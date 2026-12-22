// FileFluss Windows fork — GPL-3.0-or-later.
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using FileFluss.App.Views.Dialogs;
using FileFluss.Core.Models;
using FileFluss.Core.Settings;
using static FileFluss.Core.Localization;

namespace FileFluss.App;

public partial class MainWindow
{
    private bool _restoringWorkspace;
    private WorkspaceProfile CaptureWorkspace(string name)
    {
        var s=_services.Settings;
        var bounds=WindowState==WindowState.Normal?new Rect(Left,Top,Width,Height):RestoreBounds;
        return new WorkspaceProfile{
            Name=name,Left=_vm.Left.CaptureTabLayout(),Right=_vm.Right.CaptureTabLayout(),
            ActiveSide=_vm.ActiveSide,SinglePane=_vm.SinglePaneMode,LeftSidebarWidth=s.LeftSidebarWidth,RightSidebarWidth=s.RightSidebarWidth,
            UseRibbon=s.UseRibbon,RibbonCollapsed=s.RibbonCollapsed,ShowTree=s.ShowFolderTree,ShowTreeCapacity=s.ShowTreeCapacity,
            ShowPreview=s.ShowPreviewPane,ShowDetails=s.ShowDetailsPane,PreviewWidth=s.PreviewPaneWidth,LeftPaneRatio=s.LeftPaneRatio,
            Placement=new WindowPlacement(bounds.Left,bounds.Top,bounds.Width,bounds.Height,WindowState==WindowState.Maximized)
        }.Normalize();
    }
    private void SaveWorkspace()
    {
        var name=MessageDialog.Prompt(this,L("Workspaces"),L("Workspace name"),string.Empty,L("Save"));
        if(string.IsNullOrWhiteSpace(name))return;
        name=name.Trim();
        if(name.Length>100){MessageDialog.Error(this,L("Workspaces"),L("Name is too long."));return;}
        var all=(_services.Settings.Workspaces??[]).ToList();
        var old=all.FirstOrDefault(x=>string.Equals(x.Name,name,StringComparison.CurrentCultureIgnoreCase));
        if(old is not null)
        {
            if(!MessageDialog.Confirm(this,L("Workspaces"),L("Replace the saved workspace?"),L("Replace")))return;
            all.Remove(old);
        }
        else if(all.Count>=WorkspaceProfile.MaxProfiles)return;
        all.Add(CaptureWorkspace(name) with {Id=old?.Id??Guid.NewGuid()});
        _services.Settings.Workspaces=all;
    }

    private async Task RestoreWorkspaceAsync(WorkspaceProfile profile)
    {
        if(_restoringWorkspace||Services.CloudFileExport.IsHandingOver)return;
        _restoringWorkspace=true;
        var previous=CaptureWorkspace(L("Previous workspace"));
        try
        {
            await ApplyWorkspaceAsync(profile);
            _previousWorkspace=previous;
        }
        catch(Exception e)
        {
            MessageDialog.Error(this,L("Workspaces"),e.Message);
            try{await ApplyWorkspaceAsync(previous);}catch(Exception error){MessageDialog.Error(this,L("Workspaces"),error.Message);}
        }
        finally{_restoringWorkspace=false;}
    }
    private WorkspaceProfile? _previousWorkspace;
    private async Task ApplyWorkspaceAsync(WorkspaceProfile raw)
    {
        var profile=raw.Normalize();
        _services.SettingsStore.Batch(s=>{
            s.SinglePaneMode=profile.SinglePane;s.LeftSidebarWidth=profile.LeftSidebarWidth;s.RightSidebarWidth=profile.RightSidebarWidth;
            s.UseRibbon=profile.UseRibbon;s.RibbonCollapsed=profile.RibbonCollapsed;s.ShowFolderTree=profile.ShowTree;s.ShowTreeCapacity=profile.ShowTreeCapacity;
            s.ShowPreviewPane=profile.ShowPreview;s.ShowDetailsPane=profile.ShowDetails;s.PreviewPaneWidth=profile.PreviewWidth;s.LeftPaneRatio=profile.LeftPaneRatio;
            if(profile.Placement is {} placement)s.MainWindow=placement;
        });
        ApplySidebarWidths();
        _vm.ActiveSide=profile.ActiveSide;
        ApplyPaneMode();
        RestorePlacement();
        await _vm.Left.RestoreWorkspaceTabsAsync(profile.Left);
        await _vm.Right.RestoreWorkspaceTabsAsync(profile.Right);
        FocusPanel(profile.ActiveSide);
    }

    private MenuItem WorkspaceMenu()
    {
        var menu=new MenuItem{Header=L("Workspaces")};
        void Item(string title,Action action)=>menu.Items.Add(Views.ContextMenus.Item(L(title),null,null,action));
        Item("Save workspace…",SaveWorkspace);
        if(_previousWorkspace is {} previous)Item("Previous workspace",()=>_=RestoreWorkspaceAsync(previous));
        Item("Import workspace…",ImportWorkspace);
        Item("Export current workspace…",()=>ExportWorkspace(CaptureWorkspace(L("Workspace"))));
        menu.Items.Add(new Separator());
        foreach(var profile in (_services.Settings.Workspaces??[]).Take(WorkspaceProfile.MaxProfiles))
        {
            var entry=new MenuItem{Header=profile.Name};
            entry.Items.Add(Views.ContextMenus.Item(L("Open"),null,null,()=>_=RestoreWorkspaceAsync(profile)));
            entry.Items.Add(Views.ContextMenus.Item(L("Rename"),null,null,()=>RenameWorkspace(profile)));
            entry.Items.Add(Views.ContextMenus.Item(L("Export"),null,null,()=>ExportWorkspace(profile)));
            entry.Items.Add(Views.ContextMenus.Item(L("Remove"),null,null,()=>{
                if(MessageDialog.Confirm(this,L("Workspaces"),L("Remove the saved workspace?"),L("Remove")))
                    _services.Settings.Workspaces=(_services.Settings.Workspaces??[]).Where(x=>x.Id!=profile.Id).ToList();
            }));
            menu.Items.Add(entry);
        }
        return menu;
    }

    private void RenameWorkspace(WorkspaceProfile profile)
    {
        var name=MessageDialog.Prompt(this,L("Workspaces"),L("Workspace name"),profile.Name,L("Rename"))?.Trim();
        if(string.IsNullOrWhiteSpace(name)||name.Length>100)return;
        var all=_services.Settings.Workspaces??[];
        if(all.Any(x=>x.Id!=profile.Id&&string.Equals(x.Name,name,StringComparison.CurrentCultureIgnoreCase)))
        {MessageDialog.Error(this,L("Workspaces"),L("Name already exists."));return;}
        _services.Settings.Workspaces=all.Select(x=>x.Id==profile.Id?x with {Name=name}:x).ToList();
    }

    private void ExportWorkspace(WorkspaceProfile profile)
    {
        var dialog=new SaveFileDialog{Filter="FileFluss workspace (*.ffworkspace)|*.ffworkspace",FileName="workspace.ffworkspace",AddExtension=true};
        if(dialog.ShowDialog(this)!=true)return;
        try{File.WriteAllText(dialog.FileName,WorkspaceProfile.Export(profile));}
        catch(Exception e){MessageDialog.Error(this,L("Workspaces"),e.Message);}
    }
    private void ImportWorkspace()
    {
        var dialog=new OpenFileDialog{Filter="FileFluss workspace (*.ffworkspace)|*.ffworkspace",CheckFileExists=true};
        if(dialog.ShowDialog(this)!=true)return;
        try
        {
            if(new FileInfo(dialog.FileName).Length>4*1024*1024)throw new InvalidDataException();
            var profile=WorkspaceProfile.Import(File.ReadAllText(dialog.FileName));
            var all=(_services.Settings.Workspaces??[]).ToList();
            if(all.Count>=WorkspaceProfile.MaxProfiles)throw new InvalidDataException(L("Too many workspaces."));
            var baseName=profile.Name;
            for(int i=2;all.Any(x=>string.Equals(x.Name,profile.Name,StringComparison.CurrentCultureIgnoreCase));i++)
                profile=profile with {Name=baseName[..Math.Min(baseName.Length,90)]+" ("+i+")"};
            all.Add(profile);_services.Settings.Workspaces=all;
        }
        catch(Exception e){MessageDialog.Error(this,L("Workspaces"),e.Message);}
    }
}
