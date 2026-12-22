// FileFluss Windows fork — GPL-3.0-or-later.
using System.IO;
using System.Windows.Controls;
using FileFluss.App.Services;
using FileFluss.App.ViewModels;
using FileFluss.App.Views.Dialogs;
using FileFluss.Native;
using static FileFluss.Core.Localization;
namespace FileFluss.App.Views;

internal static partial class ShellMenus
{
    public static MenuItem New(MainViewModel main,PanelViewModel panel){
        var menu=new MenuItem{Header=L("New"),IsEnabled=panel.CanCreateFolders};
        menu.Items.Add(ContextMenus.Item(L("New Folder"),null,null,()=>_=main.NewFolderAsync(panel)));
        if(!panel.IsLocal||panel.IsReadOnly)return menu;
        var placeholder=new MenuItem{Header=L("Loading…"),IsEnabled=false};menu.Items.Add(placeholder);
        bool loaded=false;
        menu.SubmenuOpened+=async (_,_)=>{
            if(loaded)return;loaded=true;
            try{
                var templates=await Task.Run(ShellNew.ReadTemplates);
                menu.Items.Remove(placeholder);
                foreach(var template in templates)menu.Items.Add(ContextMenus.Item(template.Extension==".txt"?L(template.Label):template.Label,null,null,()=>_=Create(main,panel,template)));
                menu.Items.Add(ContextMenus.Item(L("Shortcut"),null,null,()=>_=Create(main,panel,null)));
            }catch(Exception ex){placeholder.Header=ex.Message;}
        };
        return menu;
    }
    private static async Task Create(MainViewModel main,PanelViewModel panel,ShellNew.Template? template){
        if(!panel.IsLocal||panel.IsReadOnly||panel.CurrentPath.Length==0)return;
        var location=panel.Location;
        var ext=template?.Extension??".lnk";
        var name=MessageDialog.Prompt(main.Shell.Window,L("New"),L("File name"),L("New")+ext,L("Create"));if(name is null)return;
        if(!name.EndsWith(ext,StringComparison.OrdinalIgnoreCase))name+=ext;
        try{
            if(template is not null)await Task.Run(()=>ShellNew.Create(location.Path,name,template));
            else{
                var target=MessageDialog.Prompt(main.Shell.Window,L("Shortcut"),L("Target path"),"",L("Create"));if(target is null)return;
                ShellNew.CreateShortcut(location.Path,name,target);
            }
            main.Journal.Add(new(DateTimeOffset.Now,"Create",location.Path,Path.Combine(location.Path,name),"Succeeded"));
            if(panel.Location==location)await panel.RefreshAsync();
        }catch(Exception ex){main.Journal.Add(new(DateTimeOffset.Now,"Create",location.Path,Path.Combine(location.Path,name),"Failed"));MessageDialog.Error(main.Shell.Window,L("New"),ex.Message);}
    }
    public static MenuItem Share(MainViewModel main,PanelViewModel panel){
        var menu=new MenuItem{Header=L("Share"),IsEnabled=WindowsShare.CanShare(panel)};
        menu.Items.Add(ContextMenus.Item(L("Windows sharing"),null,null,()=>_=WindowsShare.SendAsync(main,panel,"windows"),ShellOperation.Share));
        menu.Items.Add(ContextMenus.Item(L("Quick Share"),null,null,()=>_=WindowsShare.SendAsync(main,panel,"quick"),ShellOperation.QuickShare));
        var email=ContextMenus.Item(L("Email"),null,null,()=>_=WindowsShare.SendAsync(main,panel,"mail"));
        email.IsEnabled=panel.Selection.All(r=>!r.IsDirectory);menu.Items.Add(email);return menu;
    }
    public static void ShowNative(MainViewModel main,PanelViewModel panel){
        if(!panel.IsLocal||panel.Selection.Count==0)return;
        try{
            if(!NativeContextMenu.Show(main.Shell.Window,panel.SelectedItems.Select(i=>i.Path).ToArray()))
                MessageDialog.Error(main.Shell.Window,L("Windows commands"),L("No command available."));
        }catch(Exception ex){MessageDialog.Error(main.Shell.Window,L("Windows commands"),ex.Message);}
        _=panel.RefreshAsync();
    }
}
