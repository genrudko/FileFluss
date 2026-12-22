// FileFluss Windows integration, GPL-3.0-or-later.
// Recovery and state contract adapted from UltraExplorer (MIT).
using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.Text.Json;
using Microsoft.Win32;
using FileFluss.WindowsIntegration.Infrastructure;
using FileFluss.WindowsIntegration.Services;
using FileFluss.Core.Settings;

namespace FileFluss.WindowsIntegration.Picker.Integration;

internal sealed record DialogIntegrationSettings
{
    public bool Enabled {get;init;}
    public bool OpenDialogs {get;init;}=true;
    public bool SaveDialogs {get;init;}=true;
    public bool FolderDialogs {get;init;}=true;
    public bool FolderReplacement {get;init;}
    public bool ContextMenu {get;init;}
    public bool WinEEnabled {get;init;}
    public bool Prewarm {get;init;}
    public bool StartWithWindows {get;init;}
    public bool ExternalNewTab {get;init;}=true;
    public string[] ExcludedApplications {get;init;}=[];
    public string LastRecovery {get;init;}="";
    public string WinELastError {get;init;}="";
    public bool ModeEnabled(FileDialogMode mode)=>Enabled&&(mode switch
    {
        FileDialogMode.Open=>OpenDialogs,FileDialogMode.Save=>SaveDialogs,FileDialogMode.PickFolder=>FolderDialogs,_=>false
    });
}
internal static class DialogIntegrationStore
{
    internal static string DirectoryPath=>AppPaths.State("dialog-integration");
    internal static string SessionsPath=>Path.Combine(DirectoryPath,"sessions");
    internal static string SettingsPath=>AppPaths.State("dialog-integration.json");
    internal static string LogPath=>Path.Combine(DirectoryPath,"integration.log");
    internal static string InstanceKey {get;}=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
        System.Text.Encoding.UTF8.GetBytes(WindowsIdentity.GetCurrent().User?.Value+"|"+AppPaths.StateDirectory.ToUpperInvariant())))[..24];
    private static volatile DialogIntegrationSettings? _lastRead;
    private static readonly JsonSerializerOptions Json=new(){WriteIndented=true};
    internal static bool Same(DialogIntegrationSettings a,DialogIntegrationSettings b)=>JsonSerializer.Serialize(a)==JsonSerializer.Serialize(b);
    public static DialogIntegrationSettings Read()=>ReadSteady();
    public static DialogIntegrationSettings ReadSteady()
    {
        for(int i=0;;i++)
        {
            try{return _lastRead=ReadCore();}
            catch(Exception e) when(e is IOException or UnauthorizedAccessException)
            {
                if(i>=2)return _lastRead??new();
                Thread.Sleep(10);
            }
            catch(JsonException){return _lastRead=new();}
        }
    }
    private static DialogIntegrationSettings ReadCore()
    {
        if(!File.Exists(SettingsPath))return new();
        using var stream=new FileStream(SettingsPath,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
        if(stream.Length>64*1024)throw new JsonException("Integration settings too large.");
        var s=JsonSerializer.Deserialize<DialogIntegrationSettings>(stream)??throw new JsonException("Empty integration settings.");
        return s with{ExcludedApplications=(s.ExcludedApplications??[]).Where(x=>!string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase).Take(128).ToArray(),
            LastRecovery=s.LastRecovery??"",WinELastError=s.WinELastError??""};
    }
    public static DialogIntegrationSettings Update(Func<DialogIntegrationSettings,DialogIntegrationSettings> update)
    {
        using var mutex=new Mutex(false,@"Local\FileFluss.DialogSettings."+InstanceKey);
        bool entered=false;
        try{
            try{entered=mutex.WaitOne(TimeSpan.FromSeconds(3));}catch(AbandonedMutexException){entered=true;}
            if(!entered)throw new IOException("Windows integration settings are busy.");
            var before=ReadCore();var after=update(before);
            Directory.CreateDirectory(AppPaths.StateDirectory);
            var temp=SettingsPath+"."+Guid.NewGuid().ToString("N")+".tmp";
            try{
                using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None,4096,FileOptions.WriteThrough)){
                    JsonSerializer.Serialize(stream,after,Json);stream.Flush(true);
                }
                for(int i=0;;i++)
                {
                    try{File.Move(temp,SettingsPath,true);break;}
                    catch(Exception e)when((e is IOException or UnauthorizedAccessException)&&i<20){Thread.Sleep(10);}
                }
            }finally{try{File.Delete(temp);}catch(IOException){}}
            return _lastRead=after;
        }finally{if(entered)mutex.ReleaseMutex();}
    }
    public static bool IsExcluded(string application)=>ReadSteady().ExcludedApplications.Any(x=>string.Equals(x,application,StringComparison.OrdinalIgnoreCase));
    public static void Log(string message,Exception? error=null)
    {
        try{
            Directory.CreateDirectory(DirectoryPath);
            if(new FileInfo(LogPath) is {Exists:true,Length:>262144})File.Move(LogPath,LogPath+".old",true);
            File.AppendAllText(LogPath,$"{DateTime.UtcNow:O} [{Environment.ProcessId}] {message}"+(error is null?"":" "+error.GetType().Name)+"\n");
        }catch(Exception e)when(e is IOException or UnauthorizedAccessException){}
    }
}
internal static class DialogSelfProcess
{
    public static string ExecutablePath=>Path.ChangeExtension(typeof(FileFluss.App.App).Assembly.Location,".exe");
    public static Process Start(params string[] args)
    {
        if(!File.Exists(ExecutablePath))throw new FileNotFoundException("FileFluss executable is unavailable.");
        var info=new ProcessStartInfo(ExecutablePath){UseShellExecute=false,CreateNoWindow=true};
        foreach(var arg in args)info.ArgumentList.Add(arg);
        return Process.Start(info)??throw new IOException("FileFluss integration could not start.");
    }
}
internal static class IntegrationRegistration
{
    private const string RunKey=@"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValue="FileFluss Windows Integration";
    internal static bool IsAllowed=>!AppPaths.IsTest&&string.Equals(Path.GetFileName(Environment.ProcessPath),"FileFluss.exe",StringComparison.OrdinalIgnoreCase)
        &&ShellReplacementRegistration.IsAllowed;
    private static readonly SemaphoreSlim Turn=new(1,1);
    public static async Task<DialogIntegrationSettings> ApplyAsync(Func<DialogIntegrationSettings,DialogIntegrationSettings> change)
    {
        await Turn.WaitAsync();
        try{return await Task.Run(()=>{
            var previous=DialogIntegrationStore.Read();
            var requested=change(previous);
            if(!IsAllowed&&(requested.FolderReplacement||requested.ContextMenu||requested.StartWithWindows||requested.WinEEnabled))
                throw new InvalidOperationException("System registration is not available in a test instance.");
            bool committed=false;
            try{
                if(requested.FolderReplacement!=previous.FolderReplacement)ShellReplacementRegistration.Reconcile(requested.FolderReplacement);
                if(requested.ContextMenu!=previous.ContextMenu)ShellReplacementRegistration.Reconcile(requested.ContextMenu,true);
                ApplyStartup(requested);
                var result=DialogIntegrationStore.Update(current=>DialogIntegrationStore.Same(current,previous)?requested:throw new IOException(FileFluss.Core.Localization.L("Integration settings changed. Reload this page before applying.")));
                committed=true;
                if(!result.Enabled)DialogGuardian.RestoreAll(false,"Windows dialogs restored.");
                EnsureStarted(result);
                return result;
            }catch{
                try{
                    ShellReplacementRegistration.Reconcile(previous.FolderReplacement);
                    ShellReplacementRegistration.Reconcile(previous.ContextMenu,true);
                    ApplyStartup(previous);
                    if(committed)DialogIntegrationStore.Update(current=>DialogIntegrationStore.Same(current,requested)?previous:current);
                }catch(Exception e){DialogIntegrationStore.Log("Integration registration rollback needs attention",e);}
                throw;
            }
        });}finally{Turn.Release();}
    }
    private static void ApplyStartup(DialogIntegrationSettings settings)
    {
        if(!IsAllowed)return;
        using var key=Registry.CurrentUser.CreateSubKey(RunKey,true);
        var current=key.GetValue(RunValue,null,RegistryValueOptions.DoNotExpandEnvironmentNames);
        bool ours=current is string value&&value.StartsWith('"')&&value.EndsWith("\" --dialog-agent",StringComparison.Ordinal)
            &&string.Equals(Path.GetFileName(value[1..value.IndexOf('"',1)]),"FileFluss.exe",StringComparison.OrdinalIgnoreCase);
        if(settings.StartWithWindows&&(settings.Enabled||settings.WinEEnabled))
        {
            if(current is not null&&!ours)throw new IOException("An unrelated startup value uses the FileFluss integration name.");
            key.SetValue(RunValue,"\""+DialogSelfProcess.ExecutablePath+"\" --dialog-agent");
        }
        else if(ours)key.DeleteValue(RunValue,false);
    }
    internal static void EnsureStarted(DialogIntegrationSettings settings)
    {
        if((settings.Enabled||settings.WinEEnabled)&&!DialogAgent.IsRunning)
            using(DialogSelfProcess.Start("--dialog-agent")){}
    }
    public static void OnApplicationStarted()
    {
        try{
            DialogGuardian.Heal();
            var settings=DialogIntegrationStore.Read();
            EnsureStarted(settings);
        }catch(Exception e){DialogIntegrationStore.Log("Integration startup failed",e);}
    }
    // Called explicitly by the owner or the installer, independent of the
    // main FileFluss process and of the health of its account/settings stores.
    public static void Recover()
    {
        Exception? first=null;
        void Step(Action action){try{action();}catch(Exception e){first??=e;DialogIntegrationStore.Log("Integration recovery step failed",e);}}
        Step(()=>DialogGuardian.RestoreAll(true,"Windows dialogs restored. Integration paused."));
        Step(()=>ShellReplacementRegistration.Reconcile(false));
        Step(()=>ShellReplacementRegistration.Reconcile(false,true));
        Step(()=>ApplyStartup(new()));
        Step(()=>DialogIntegrationStore.Update(s=>s with{Enabled=false,WinEEnabled=false,FolderReplacement=false,ContextMenu=false,StartWithWindows=false,LastRecovery="Windows integration restored."}));
        if(DialogGuardian.HasHiddenDialogs())throw new IOException("A native dialog has not yet been restored. Do not stop the recovery processes.");
        if(first is not null)throw new IOException("One or more integration settings could not be restored.",first);
    }
}
