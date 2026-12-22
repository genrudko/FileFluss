using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Microsoft.Win32;
using FileFluss.WindowsIntegration.Picker.Integration;
using static FileFluss.Core.Localization;
using static FileFluss.App.Views.Settings.SettingsKit;

namespace FileFluss.App.Views.Settings;

internal sealed class WindowsIntegrationPage : StackPanel
{
    private DialogIntegrationSettings _draft, _original;
    private readonly TextBlock _status=Caption("");
    private readonly ListBox _excluded=new(){MinHeight=80,MaxHeight=180};
    private readonly Dictionary<string,CheckBox> _switches=[];
    private bool _sync;
    private readonly Button _apply;
    private readonly Button _restore;

    public WindowsIntegrationPage()
    {
        _draft=_original=DialogIntegrationStore.Read();
        Children.Add(Caption(L("Optional Windows integration. All changes require Apply. The desktop and taskbar remain managed by Windows Explorer.")));
        Children.Add(Heading(L("File manager")));
        Add("FolderReplacement",L("Open folders and drives in FileFluss"),L("Use FileFluss for ordinary filesystem folder requests. Keep the executable at a permanent location."),_draft.FolderReplacement,v=>_draft=_draft with{FolderReplacement=v});
        Add("ContextMenu",L("Add Open in FileFluss to the context menu"),null,_draft.ContextMenu,v=>_draft=_draft with{ContextMenu=v});
        Add("WinEEnabled",L("Open FileFluss with Win + E"),L("The resident integration must be running. Windows keeps its shortcut if the registration fails."),_draft.WinEEnabled,v=>_draft=_draft with{WinEEnabled=v});
        Add("ExternalNewTab",L("Open external folders in a new tab"),null,_draft.ExternalNewTab,v=>_draft=_draft with{ExternalNewTab=v});
        Children.Add(Heading(L("File dialogs")));
        Add("Enabled",L("Replace compatible Windows file dialogs"),L("The calling application still validates the choice, file type and overwrite confirmation. Unsupported and elevated dialogs remain native."),_draft.Enabled,v=>_draft=_draft with{Enabled=v});
        Add("OpenDialogs",L("Open file dialogs"),null,_draft.OpenDialogs,v=>_draft=_draft with{OpenDialogs=v});
        Add("SaveDialogs",L("Save file dialogs"),null,_draft.SaveDialogs,v=>_draft=_draft with{SaveDialogs=v});
        Add("FolderDialogs",L("Folder selection dialogs"),null,_draft.FolderDialogs,v=>_draft=_draft with{FolderDialogs=v});
        Children.Add(Caption(L("Only filesystem paths are returned to other applications: local drives, mapped drives and UNC shares. Internal cloud paths are not supported.")));
        var actions=new StackPanel{Orientation=Orientation.Horizontal};
        actions.Children.Add(Button(L("Add application"),()=>{
            var picker=new OpenFileDialog{Filter="Applications (*.exe)|*.exe",CheckFileExists=true};
            if(picker.ShowDialog(Window.GetWindow(this))==true){_draft=_draft with{ExcludedApplications=NativeDialogRules.WithExclusion(_draft.ExcludedApplications,picker.FileName)};RefreshExceptions();}
        }));
        actions.Children.Add(Button(L("Remove"),()=>{
            if(_excluded.SelectedItem is string path){_draft=_draft with{ExcludedApplications=_draft.ExcludedApplications.Where(p=>!string.Equals(p,path,StringComparison.OrdinalIgnoreCase)).ToArray()};RefreshExceptions();}
        }));
        var exceptions=new StackPanel{Children={_excluded,actions}};
        AutomationProperties.SetAutomationId(_excluded,"IntegrationExceptions");
        Children.Add(Card(L("Application exceptions"),L("These applications always use their Windows dialogs."),null,exceptions));
        Children.Add(Heading(L("Background integration")));
        Add("StartWithWindows",L("Start integration with Windows"),null,_draft.StartWithWindows,v=>_draft=_draft with{StartWithWindows=v});
        Add("Prewarm",L("Keep a prepared dialog worker"),L("Optional: keep one worker ready to reduce startup time, using additional memory."),_draft.Prewarm,v=>_draft=_draft with{Prewarm=v});
        Children.Add(Heading(L("Recovery")));
        Children.Add(Caption(L("Use the FileFluss tray menu or Ctrl + Alt + Shift + Esc to restore Windows. Before moving or deleting a portable copy, restore Windows first.")));
        _apply=new Button{Content=L("Apply"),MinWidth=110,Padding=new Thickness(12,5,12,5),Margin=new Thickness(0,0,8,0)};
        if(Application.Current.TryFindResource("AccentButtonStyle") is Style accent)_apply.Style=accent;
        _restore=new Button{Content=L("Restore Windows integration"),Padding=new Thickness(12,5,12,5)};
        AutomationProperties.SetAutomationId(_apply,"IntegrationApply");
        AutomationProperties.SetAutomationId(_restore,"IntegrationRestore");
        _apply.Click+=async (_,_)=>await ApplyAsync(false);
        _restore.Click+=async (_,_)=>await ApplyAsync(true);
        var buttons=new WrapPanel{Margin=new Thickness(0,8,0,4),Children={_apply,_restore}};
        Children.Add(buttons);Children.Add(_status);
        Refresh();
    }

    private void Add(string key,string title,string? description,bool value,Action<bool> edit)
    {
        var box=new CheckBox{IsChecked=value};
        if(Application.Current.TryFindResource("ToggleSwitchStyle") is Style style)box.Style=style;
        AutomationProperties.SetAutomationId(box,"Integration"+key);
        box.Checked+=(_,_)=>{if(!_sync)edit(true);};
        box.Unchecked+=(_,_)=>{if(!_sync)edit(false);};
        _switches[key]=box;
        Children.Add(Card(title,description,box));
    }
    private void RefreshExceptions()=>_excluded.ItemsSource=_draft.ExcludedApplications;
    private void Refresh()
    {
        _sync=true;
        try
        {
            foreach(var (key,box) in _switches)
                box.IsChecked=typeof(DialogIntegrationSettings).GetProperty(key)?.GetValue(_draft) is true;
            RefreshExceptions();
            _status.Text=DialogAgent.IsRunning?L("Integration process is running."):L("Integration process is not running.");
            if(!string.IsNullOrEmpty(_draft.LastRecovery))_status.Text+=Environment.NewLine+_draft.LastRecovery;
            if(!string.IsNullOrEmpty(_draft.WinELastError))_status.Text+=Environment.NewLine+_draft.WinELastError;
        }
        finally{_sync=false;}
    }
    private async Task ApplyAsync(bool restore)
    {
        if(restore&&MessageBox.Show(Window.GetWindow(this),L("Restore Windows file dialogs, folder commands and Win + E?"),L("Restore Windows integration"),MessageBoxButton.YesNo,MessageBoxImage.Question)!=MessageBoxResult.Yes)return;
        IsEnabled=false;
        try
        {
            if(restore)await Task.Run(IntegrationRegistration.Recover);
            else await IntegrationRegistration.ApplyAsync(current=>DialogIntegrationStore.Same(current,_original)?_draft:throw new IOException(L("Integration settings changed. Reload this page before applying.")));
            _draft=_original=DialogIntegrationStore.Read();
            Refresh();
            _status.Text=L("Settings applied.")+Environment.NewLine+_status.Text;
        }
        catch(Exception ex)
        {
            _draft=_original=DialogIntegrationStore.Read();
            Refresh();
            _status.Text=ex.Message+Environment.NewLine+_status.Text;
        }
        finally{IsEnabled=true;}
    }
}
