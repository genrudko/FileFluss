using System.IO;
// FileFluss adapter for UltraExplorer's visible, out-of-process listener.
using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using FileFluss.WindowsIntegration.Infrastructure;
using FileFluss.WindowsIntegration.Services;
namespace FileFluss.WindowsIntegration.Picker.Integration;

internal static class DialogAdmission
{
    // Tests have an explicit isolated state AND exact owned fixture PID.
    // No test setting broadens the production process/user/integrity boundary.
    internal static bool IsTarget(nint window,bool requireForeground)
    {
        if(window==0||!DialogNative.IsWindow(window)||DialogNative.GetAncestor(window,2)!=window)return false;
        uint pid=DialogNative.ProcessId(window);
        if(AppPaths.IsTest)
        {
            if(!uint.TryParse(Environment.GetEnvironmentVariable("FILEFLUSS_INTEGRATION_DIALOG_TEST_ONLY_PROCESS"),out uint fixture)||pid!=fixture)return false;
            if(!long.TryParse(Environment.GetEnvironmentVariable("FILEFLUSS_INTEGRATION_FIXTURE_STARTED"),out long started))return false;
            try{using var p=Process.GetProcessById((int)pid);if(p.StartTime.ToUniversalTime().Ticks!=started)return false;}
            catch(Exception e)when(e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception){return false;}
        }
        else if(requireForeground&&DialogNative.GetForegroundWindow()!=window)return false;
        if(!DialogNative.LooksLikeFileDialog(window)||DialogNative.IsHidden(window)||!DialogNative.IsWindowEnabled(window))return false;
        var app=DialogNative.AccessibleApplication(window);
        return app is not null&&!DialogIntegrationStore.IsExcluded(app)&&
            !Path.GetFileName(app).Equals("FileFluss.exe",StringComparison.OrdinalIgnoreCase)&&
            !Path.GetFileName(app).Equals("CredentialUIBroker.exe",StringComparison.OrdinalIgnoreCase)&&
            !Path.GetFileName(app).Equals("consent.exe",StringComparison.OrdinalIgnoreCase);
    }
}
internal sealed class DialogAgent:IDisposable
{
    private static string MutexName=>@"Local\FileFluss.DialogAgent."+DialogIntegrationStore.InstanceKey;
    internal static bool IsRunning{get{if(!Mutex.TryOpenExisting(MutexName,out var existing))return false;existing.Dispose();return true;}}
    private readonly Application _app;
    private readonly Mutex _mutex=new(false,MutexName);
    private readonly DispatcherTimer _poll=new(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(200)};
    private readonly Dictionary<nint,Process> _seen=[];
    private DialogEventThread? _listener;
    private DialogAgentTray? _tray;
    private DialogWarmClient? _warm;
    private WinExplorerShortcutService? _shortcut;
    private bool _owns,_disposed;
    private ushort _atom;
    private long _ticks,_lastWarm;
    internal DialogAgent(Application app){_app=app;}
    public void Start()
    {
        try{_owns=_mutex.WaitOne(0);}catch(AbandonedMutexException){_owns=true;}
        if(!_owns){_app.Shutdown();return;}
        DialogGuardian.Heal();
        if(!AppPaths.IsTest)_tray=new(OpenSettings,Recover,true);
        _atom=DialogNative.ReserveLeasePropertyAtom();
        _listener=new DialogEventThread(OnEvent);
        if(!_listener.Started)throw new IOException("Windows dialog listener failed.");
        _poll.Tick+=(_,_)=>Poll();_poll.Start();
        Poll();
    }
    private void OnEvent(nint hook,uint kind,nint window,int objectId,int childId,uint thread,uint time)
    {
        if(_disposed||window==0||objectId!=0||childId!=0)return;
        if(kind==DialogNative.ObjectDestroyEvent)
        {
            _app.Dispatcher.BeginInvoke(()=>Forget(window),DispatcherPriority.Background);return;
        }
        if(DialogNative.ClassName(window)=="#32770"&&DialogNative.GetAncestor(window,2)==window)
            _app.Dispatcher.BeginInvoke(()=>Probe(window),DispatcherPriority.Send);
    }
    private void Poll()
    {
        if(_disposed)return;
        var settings=DialogIntegrationStore.ReadSteady();
        if(!settings.Enabled&&!settings.WinEEnabled){Dispose();_app.Shutdown();return;}
        if(++_ticks%5==0)
        {
            foreach(var handle in _seen.Keys.ToArray())if(!DialogNative.IsWindow(handle))Forget(handle);
            if(_ticks%10==0)DialogGuardian.Heal();
            if(settings.Enabled)DialogGuardian.EnsureRunning();
        }
        if(settings.Enabled&&settings.Prewarm)
        {
            if((_warm is null||_warm.NeedsRestart)&&Environment.TickCount64-_lastWarm>3000){
                _lastWarm=Environment.TickCount64;_warm?.Dispose();_warm=new DialogWarmClient((window,pid)=>{
                    if(DialogNative.ProcessId(window)==pid&&!DialogNative.IsHidden(window)){Forget(window);Probe(window);}
                });_= _warm.StartAsync();
            }
        }
        else{_warm?.Dispose();_warm=null;}
        if(settings.WinEEnabled&&!AppPaths.IsTest)
        {
            if(_shortcut is null)
            {
                _shortcut=new WinExplorerShortcutService(()=>{
                    if(DialogIntegrationStore.ReadSteady().WinEEnabled)
                        using(DialogSelfProcess.Start("--shell-request","--home")){}
                });
                if(!_shortcut.Start())ShortcutFailure();
            }
            else if(!_shortcut.IsReady)ShortcutFailure();
        }
        else{_shortcut?.Dispose();_shortcut=null;}
        if(!settings.Enabled)return;
        if(AppPaths.IsTest)DialogNative.EnumWindows((w,_)=>{Probe(w);return true;},0);
        else Probe(DialogNative.GetForegroundWindow());
    }
    private void ShortcutFailure()
    {
        string error=_shortcut?.LastError??"Windows declined the shortcut.";
        _shortcut?.Dispose();_shortcut=null;
        DialogIntegrationStore.Update(s=>s with{WinEEnabled=false,WinELastError=error});
        DialogIntegrationStore.Log("Win+E returned to Windows.");
    }
    private void Probe(nint window)
    {
        if(_disposed||!DialogIntegrationStore.ReadSteady().Enabled||_seen.ContainsKey(window)||
            DialogNative.GetProp(window,DialogNative.LeaseProperty)!=0||!DialogAdmission.IsTarget(window,true))return;
        if(_seen.Values.Count(p=>!p.HasExited)>=8)return;
        try{
            var at=Stopwatch.GetTimestamp();
            var warm=_warm?.TryDispatch(window,at);
            var worker=warm??DialogSelfProcess.Start("--dialog-proxy",window.ToInt64().ToString(System.Globalization.CultureInfo.InvariantCulture));
            _seen[window]=worker;
            DialogIntegrationStore.Log("Picker dispatch: "+(warm is null?"cold":"warm")+"; worker="+worker.Id);
        }catch(Exception e){DialogIntegrationStore.Log("Picker could not be started; Windows dialog stays available.",e);}
    }
    private void Forget(nint window){if(_seen.Remove(window,out var process))process.Dispose();}
    private static void OpenSettings(){using(DialogSelfProcess.Start("--settings","windows-integration")){}}
    private void Recover()
    {
        try{IntegrationRegistration.Recover();}catch(Exception e){DialogIntegrationStore.Log("Recovery needs attention.",e);}
        Dispose();_app.Shutdown();
    }
    public void Dispose()
    {
        if(_disposed)return;_disposed=true;_poll.Stop();
        _listener?.Dispose();_tray?.Dispose();_shortcut?.Dispose();_warm?.Dispose();
        foreach(var process in _seen.Values)process.Dispose();_seen.Clear();
        DialogNative.ReleaseLeasePropertyAtom(_atom);
        if(_owns)_mutex.ReleaseMutex();_mutex.Dispose();
    }
}
