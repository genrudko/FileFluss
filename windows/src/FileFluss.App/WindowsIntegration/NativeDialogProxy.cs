// FileFluss integration controller, based on the MIT UltraExplorer native picker.
// A fully captured native contract and an armed recovery lease are prerequisites
// for presenting the picker. Windows retains the final validation and result.
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using FileFluss.Core.Settings;
using FileFluss.WindowsIntegration.Infrastructure;
using FileFluss.WindowsIntegration.Models;

namespace FileFluss.WindowsIntegration.Picker.Integration;

internal sealed class NativeDialogProxy(Application app, nint original, long recognised = 0)
{
    private readonly AutomationThread _thread = new();
    private NativeDialogAutomation? _automation;
    private DialogLease? _lease;
    private IntegrationPickerWindow? _picker;
    private NativeDialogSnapshot? _snapshot;
    private volatile bool _active;
    private bool _hidden, _finishing;
    private int _queued;
    private int _optionRevision,_passiveReads;
    private Task _pending = Task.CompletedTask;
    private readonly ObservableCollection<NativeOptionViewModel> _options = [];
    private readonly DispatcherTimer _pulse = new(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(200)};
    private long _nextOptions;
    public bool CanReuseWorker { get; private set; } = true;
    private bool Owns() => _active && _lease is { IsProtected: true } lease && DialogLease.BelongsToWindow(lease.Record);
    private bool Allowed() => Owns() && _snapshot is {} s && DialogIntegrationStore.ReadSteady().ModeEnabled(s.Mode)
        && !DialogIntegrationStore.IsExcluded(s.ApplicationPath);
    private bool Foreground() => AppPaths.IsTest || DialogNative.IsForegroundDialog(original)
        || (_picker is {IsActive:true});
    private async Task<T> Read<T>(Func<T> action, int seconds=8)
    {
        try{return await _thread.Run(action).WaitAsync(TimeSpan.FromSeconds(seconds));}
        catch(TimeoutException){CanReuseWorker=false;throw;}
    }
    public async Task RunAsync()
    {
        app.Dispatcher.VerifyAccess();
        var clock=Stopwatch.StartNew();
        var timings=new List<string>();
        double previous=0;
        void Stage(string name){double now=clock.Elapsed.TotalMilliseconds;timings.Add(name+"="+(now-previous).ToString("F0",System.Globalization.CultureInfo.InvariantCulture));previous=now;}
        try
        {
            if(!DialogIntegrationStore.ReadSteady().Enabled || !DialogAdmission.IsTarget(original,true))return;
            uint pid=DialogNative.ProcessId(original);
            Stage("admission");
            _lease=await DialogLease.ArmAsync(original);
            Stage("lease");
            _active=true;
            _pulse.Tick+=Pulse;
            _pulse.Start();
            if(!Owns()||_lease.Record.NativeProcess!=pid||!Foreground())return;
            _snapshot=await Read(()=>{_automation=new();return _automation.Capture(original,_lease,()=>_active);});
            Stage("capture");
            if(!Allowed()||!Foreground()||_snapshot.ProcessId!=pid)return;
            var request=NativeDialogRules.RequestFor(_snapshot);
            var session=await Task.Run(()=>new FileDialogSession(request)).WaitAsync(TimeSpan.FromSeconds(6));
            if(!Allowed()||!ViewAllPath.Equals(session.CurrentFolder,_snapshot.Folder))return;
            var prefs=AppPaths.IsTest?new AppSettings():SettingsStore.ReadSnapshot(Path.Combine(SettingsStore.DataDirectory,"settings.json"));
            Stage("session-and-settings");
            var view=new NativeOptionsView();
            Synchronize(_snapshot.Options);
            view.SetOptions(_snapshot.ApplicationPath,_snapshot.Mode,_options);
            view.UseWindows+=UseWindows;
            _picker=new IntegrationPickerWindow(session,view,prefs);
            Stage("picker-construction");
            if(!await _picker.InitializeAsync()||!Allowed()||!Foreground())return;
            Stage("listing-and-layout");
            // Do not replace a chooser which changed while the listing loaded.
            var latest=await Read(()=>_automation!.Capture(original,_lease,()=>_active));
            Stage("contract-recheck");
            if(!Allowed()||!Foreground()||latest.ProcessId!=pid||
                latest.FileName!=_snapshot.FileName||!NativeDialogRules.SameContract(request,NativeDialogRules.RequestFor(latest)))return;
            _snapshot=latest;
            Synchronize(latest.Options);
            var monitor=DialogNative.MonitorOf(original);
            var bounds=DialogNative.WindowBounds(original);
            if(monitor is not {} m||bounds is not {} b)return;
            var target=NativeDialogRules.ProxyBounds(b,m.Work,m.Scale);
            _picker.MinWidth=Math.Min(_picker.MinWidth,target.Width/m.Scale);
            _picker.MinHeight=Math.Min(_picker.MinHeight,target.Height/m.Scale);
            _picker.Width=target.Width/m.Scale;_picker.Height=target.Height/m.Scale;
            var handle=new WindowInteropHelper(_picker).EnsureHandle();
            _lease.AttachProxy(handle);
            DialogNative.Place(handle,target);
            var rendered=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _picker.ContentRendered+=(_,_)=>rendered.TrySetResult(true);
            _picker.Show();
            DialogNative.Place(handle,target);
            await rendered.Task.WaitAsync(TimeSpan.FromSeconds(3));
            if(!Allowed()||!Foreground()||!DialogNative.IsWindowEnabled(original))return;
            if(!DialogNative.Hide(original))return;
            _hidden=true;
            if(DialogNative.MayActivate&&!DialogNative.BringForward(handle,original))return;
            if(DialogNative.MayActivate)_picker.ReleaseKeyboard();
            session.FilterChanged+=()=>QueueOptions(()=>_automation!.SetFilter(session.FileTypeIndex));
            _picker.ContractReady=true;
            _nextOptions=Environment.TickCount64+2000;
            Stage("render-and-activation");
            var basis=recognised>0?"recognition":"proxy-start";
            var total=recognised>0?Stopwatch.GetElapsedTime(recognised).TotalMilliseconds:clock.Elapsed.TotalMilliseconds;
            DialogIntegrationStore.Log("Picker ready: "+_snapshot.Mode+"; elapsed "+total.ToString("F0",System.Globalization.CultureInfo.InvariantCulture)+" ms; basis="+basis+"; "+string.Join(";",timings));
            var result=await _picker.PickerResult;
            _finishing=true;
            _picker.ContractReady=false;
            await _pending.WaitAsync(TimeSpan.FromSeconds(8));
            if(result.Error is not null||!Allowed())return;
            if(result.Accepted)
            {
                if(NativeDialogRules.HandBackProblem(result.Paths) is not null)return;
                _=NativeDialogRules.TypedResult(result);
                await Read(()=>{_automation!.PrepareSubmit(result);return true;});
                if(!Allowed())return;
                RestoreNative();
                if(DialogNative.IsHidden(original))return;
                _picker.CloseFromCaller();
                await Read(()=>{_automation!.Submit(result);return true;});
                // Folder dialogs can navigate on the first click. Confirm only
                // the exact selected folder, never a warning or unrelated window.
                if(_snapshot.Mode==FileDialogMode.PickFolder&&result.FirstPath is {} folder)
                {
                    for(int i=0;i<20&&Allowed()&&DialogNative.IsWindow(original);i++)
                    {
                        await Task.Delay(150);
                        if(await Read(()=>_automation!.FinishFolderNavigation(folder),3))break;
                    }
                }
                DialogIntegrationStore.Log("Selection handed to the native dialog for validation.");
            }
            else
            {
                RestoreNative();
                if(DialogNative.IsHidden(original))return;
                _picker.CloseFromCaller();
                if(Allowed())DialogNative.Click(original,2);
                DialogIntegrationStore.Log("Cancellation handed to the native dialog.");
            }
            if(DialogNative.IsWindow(original))DialogNative.BringOwnedPromptForward(original);
        }
        catch(Exception ex)
        {
            if(ex is TimeoutException)CanReuseWorker=false;
            DialogIntegrationStore.Log("Native dialog retained or restored",ex);
        }
        finally
        {
            _finishing=true;_active=false;_pulse.Stop();
            if(_passiveReads>0)DialogIntegrationStore.Log("Passive option refreshes: "+_passiveReads);
            try{RestoreNative();}finally
            {
                _picker?.CloseFromCaller();
                try{_lease?.Dispose();}
                finally{_ = _thread.Run(()=>_automation?.Dispose());_thread.Dispose();}
            }
        }
    }
    private void RestoreNative()
    {
        if(_lease is null)return;
        // Never activate over a program the user switched to.
        _lease.Restore(_hidden&&Foreground());
        _hidden=DialogLease.BelongsToWindow(_lease.Record)&&DialogNative.IsHidden(original);
    }
    private void Fallback()
    {
        _active=false;
        _picker?.CloseFromCaller();
        RestoreNative();
    }
    private void UseWindows(bool exclude)
    {
        if(_finishing)return;
        try
        {
            if(exclude&&_snapshot is {} s)
                DialogIntegrationStore.Update(p=>p with {ExcludedApplications=NativeDialogRules.WithExclusion(p.ExcludedApplications,s.ApplicationPath)});
        }
        catch(Exception ex){DialogIntegrationStore.Log("Application exception was not saved",ex);}
        finally{Fallback();}
    }
    private void Synchronize(NativeOptionSnapshot[] options)
    {
        if(_options.Select(x=>(x.Key,x.Kind)).SequenceEqual(options.Select(x=>(x.Key,x.Kind))))
            for(int i=0;i<options.Length;i++)_options[i].Synchronize(options[i]);
        else
        {
            _options.Clear();
            foreach(var option in options)_options.Add(new(option,OptionChanged));
        }
    }
    private void OptionChanged(NativeOptionSnapshot option)
    {
        if(_finishing||!_hidden)return;
        if(option.Kind==NativeOptionKind.Button)
        {
            _pending=OpenNativeOptionAsync(option,_pending);
            return;
        }
        QueueOptions(()=>{_automation!.SetOption(option);return _automation.ReadOptions();});
    }
    private async Task OpenNativeOptionAsync(NativeOptionSnapshot option,Task previous)
    {
        try
        {
            if(_picker is not null)_picker.ExternalBusy=true;
            await previous;
            if(!Allowed())return;
            var button=await Read(()=>_automation!.GetOptionButton(option));
            if(!Allowed())return;
            _finishing=true;RestoreNative();
            DialogNative.PostOptionButton(original,button);
        }
        catch(Exception ex){DialogIntegrationStore.Log("Native application option retained",ex);}
        finally{Fallback();}
    }
    private void QueueOptions(Func<NativeOptionSnapshot[]> action)
    {
        if(_finishing||!_hidden||!Allowed())return;
        _optionRevision++;
        _queued++;
        if(_picker is not null)_picker.ExternalBusy=true;
        _pending=ApplyOptionsAsync(action,_pending,true,_optionRevision);
    }
    private void QueuePassiveRefresh()
    {
        if(_finishing||!_hidden||!Allowed()||!_pending.IsCompleted||_queued!=0||
           _picker is not {IsEditingNativeOptions:false})return;
        _pending=ApplyOptionsAsync(()=>_automation!.ReadOptions(),_pending,false,_optionRevision);
    }
    private async Task ApplyOptionsAsync(Func<NativeOptionSnapshot[]> action,Task previous,bool writes,int revision)
    {
        try
        {
            await previous;
            if(!Allowed())return;
            var updated=await Read(action);
            if(!writes)_passiveReads++;
            // A newer user edit supersedes any older read-back. Do not
            // overwrite a live option editor or an open selector.
            if(Allowed()&&!_finishing&&revision==_optionRevision&&
               (writes||_picker is {IsEditingNativeOptions:false}))Synchronize(updated);
        }
        catch(Exception ex){DialogIntegrationStore.Log("Native options changed",ex);Fallback();}
        finally{if(writes&&--_queued==0&&_picker is not null)_picker.ExternalBusy=false;}
    }
    private void Pulse(object? sender,EventArgs args)
    {
        try
        {
            _lease?.Pulse();
            if(!Owns()){Fallback();return;}
            if(_snapshot is null)return;
            if(!Allowed()){Fallback();return;}
            if(_finishing||!_hidden)return;
            if(!DialogNative.IsHidden(original)||!DialogNative.IsWindowEnabled(original)){Fallback();return;}
            if(_picker is {WindowState:WindowState.Minimized}){Fallback();return;}
            if(DialogNative.MayActivate&&DialogNative.IsForegroundDialog(original)&&_picker is {} w)
            {
                if(!DialogNative.BringForward(new WindowInteropHelper(w).Handle,original)){Fallback();return;}
            }
            if(!_pending.IsCompleted||Environment.TickCount64<_nextOptions)return;
            _nextOptions=Environment.TickCount64+2000;
            QueuePassiveRefresh();
        }
        catch(Exception ex){DialogIntegrationStore.Log("Picker watchdog returned the native dialog",ex);Fallback();}
    }
}
