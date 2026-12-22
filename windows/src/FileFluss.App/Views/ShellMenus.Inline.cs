// FileFluss Windows fork - GPL-3.0-or-later.
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using FileFluss.App.Services;
using FileFluss.App.ViewModels;
using FileFluss.App.Views.Dialogs;
using static FileFluss.Core.Localization;

namespace FileFluss.App.Views;

internal static partial class ShellMenus
{
    /// <summary>Show actual installed Shell extensions next to FileFluss commands.
    /// Keep the full native menu for entries whose owner-drawn representation or
    /// Explorer-only requirements cannot be projected faithfully into WPF.</summary>
    internal static void InsertExtensions(ContextMenu menu,MainViewModel main,PanelViewModel panel)
    {
        if(!panel.IsLocal||panel.IsOffline||panel.IsInUnlockedVault||panel.Selection.Count==0)return;
        var fallback=menu.Items.OfType<MenuItem>().FirstOrDefault(i=>AutomationProperties.GetAutomationId(i)=="NativeWindowsCommands");
        if(fallback is null)return;
        NativeContextMenu.InlineSession? session=null;
        try
        {
            var owner=main.Shell.Window;
            var paths=panel.SelectedItems.Select(x=>x.Path).ToArray();
            session=NativeContextMenu.OpenInline(owner,paths);
            if(session is null)return;
            var bound=session;
            var location=panel.Location;
            int budget=400;

            List<object> Project(IReadOnlyList<NativeContextMenu.InlineItem> entries,int depth)
            {
                var result=new List<object>();
                foreach(var entry in entries)
                {
                    if(budget--<=0)break;
                    if(entry.Separator){result.Add(new Separator());continue;}
                    var item=new MenuItem{Header=new TextBlock{Text=entry.Title},IsEnabled=entry.Enabled,
                        IsCheckable=entry.Checked,IsChecked=entry.Checked};
                    AutomationProperties.SetName(item,entry.Title);
                    AutomationProperties.SetAutomationId(item,"NativeShellCommand"+entry.Id);
                    if(entry.Icon is not null)item.Icon=new Image{Source=entry.Icon,Width=16,Height=16,SnapsToDevicePixels=true};
                    if(entry.Submenu!=0)
                    {
                        if(depth>=6)continue;
                        item.Items.Add(new MenuItem{Header=L("Loading…"),IsEnabled=false});
                        bool loaded=false;
                        item.SubmenuOpened+=(_,e)=>{
                            if(!ReferenceEquals(e.Source,item)||loaded)return;
                            loaded=true;item.Items.Clear();
                            try{foreach(var child in Project(bound.Children(entry),depth+1))item.Items.Add(child);}
                            catch(Exception ex){Core.Diagnostics.SupportLogger.Shared.Log("Shell submenu unavailable: "+ex.GetType().Name,"Shell");}
                            if(item.Items.Count==0)item.Items.Add(new MenuItem{Header=L("No command available."),IsEnabled=false});
                        };
                    }
                    else item.Click+=(_,e)=>{
                        if(!ReferenceEquals(e.Source,item))return;
                        // Input runs before the background disposal queued by
                        // Closed, including when a submenu closes before Click.
                        owner.Dispatcher.BeginInvoke(DispatcherPriority.Input,new Action(()=>{
                            try{bound.InvokeItem(entry);}
                            catch(Exception ex){MessageDialog.Error(owner,entry.Title,ex.Message);}
                            finally{if(panel.Location==location)_=panel.RefreshAsync();}
                        }));
                        e.Handled=true;
                    };
                    result.Add(item);
                }
                return ContextMenus.TrimSeparators(result);
            }

            var commands=Project(bound.RootItems(),0);
            if(commands.Count==0)return;
            int index=menu.Items.IndexOf(fallback);
            menu.Items.Insert(index++,new Separator());
            foreach(var command in commands)menu.Items.Insert(index++,command);
            menu.Items.Insert(index,new Separator());
            RoutedEventHandler? closed=null;
            closed=(_,_)=>{
                menu.Closed-=closed;
                owner.Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(bound.Dispose));
            };
            menu.Closed+=closed;
            // Ownership is now with this single opening.
            session=null;
        }
        catch(Exception ex)
        {
            Core.Diagnostics.SupportLogger.Shared.Log("Inline Shell menu unavailable: "+ex.GetType().Name,"Shell");
        }
        finally{session?.Dispose();}
    }
}
