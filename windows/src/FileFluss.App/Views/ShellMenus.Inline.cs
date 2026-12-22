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
    internal const int DirectApplicationLimit=7;

    /// <summary>Project actual installed Shell commands, reconciling operations
    /// already offered by this particular FileFluss menu. Retain the native
    /// fallback for owner-drawn, unsupported and ambiguous extensions.</summary>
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
            var covered=ShellMenuPolicy.Coverage(menu.Items.Cast<object>());
            var roots=bound.RootItems();
            // The built-in sharing workflow handles modern and classic
            // Quick Share. Reuse an actual Shell icon when one is available.
            void CopyQuickShareIcon(IEnumerable<object> children)
            {
                foreach(var child in children.OfType<MenuItem>())
                {
                    if(child.Tag is ShellOperation.QuickShare&&child.Icon is null&&
                       roots.FirstOrDefault(x=>ShellMenuPolicy.Operation(x)==ShellOperation.QuickShare&&x.Icon is not null)?.Icon is {} image)
                        child.Icon=new Image{Source=image,Width=16,Height=16};
                    CopyQuickShareIcon(child.Items.Cast<object>());
                }
            }
            CopyQuickShareIcon(menu.Items.Cast<object>());

            MenuItem Leaf(NativeContextMenu.InlineItem entry,string? label=null)
            {
                string title=label??entry.Title;
                var item=new MenuItem{Header=new TextBlock{Text=title},IsEnabled=entry.Enabled,
                    IsCheckable=entry.Checked,IsChecked=entry.Checked};
                AutomationProperties.SetName(item,title);
                AutomationProperties.SetAutomationId(item,"NativeShellCommand"+entry.Id);
                if(entry.Icon is not null)item.Icon=new Image{Source=entry.Icon,Width=16,Height=16,SnapsToDevicePixels=true};
                item.Click+=(_,e)=>{
                    if(!ReferenceEquals(e.Source,item))return;
                    // The click may close the popup before invocation. Keep
                    // the original COM selection until Input dispatch ends.
                    owner.Dispatcher.BeginInvoke(DispatcherPriority.Input,new Action(()=>{
                        try{bound.InvokeItem(entry);}
                        catch(Exception ex){MessageDialog.Error(owner,entry.Title,ex.Message);}
                        finally{if(panel.Location==location)_=panel.RefreshAsync();}
                    }));
                    e.Handled=true;
                };
                return item;
            }

            MenuItem? Project(ShellMenuPolicy.Node node,int depth)
            {
                if(budget--<=0||depth>6)return null;
                if(!node.IsGroup)return Leaf(node.Preferred);
                var preferred=node.Preferred;
                var item=new MenuItem{Header=new TextBlock{Text=node.Title},IsEnabled=node.Entries.Any(e=>e.Enabled)};
                AutomationProperties.SetName(item,node.Title);
                AutomationProperties.SetAutomationId(item,"NativeShellCommand"+preferred.Id);
                if(preferred.Icon is not null)item.Icon=new Image{Source=preferred.Icon,Width=16,Height=16,SnapsToDevicePixels=true};
                item.Items.Add(new MenuItem{Header=L("Loading…"),IsEnabled=false});
                bool loaded=false;
                item.SubmenuOpened+=(_,e)=>{
                    if(!ReferenceEquals(e.Source,item)||loaded)return;
                    loaded=true;item.Items.Clear();
                    // Expand all same-caption cascades once, preserving each
                    // leaf's own parent HMENU/position/ID for exact invocation.
                    var descendants=new List<NativeContextMenu.InlineItem>();
                    foreach(var branch in node.Entries)
                    {
                        if(branch.Submenu==0){descendants.Add(branch);continue;}
                        if(!branch.Enabled)continue;
                        try{descendants.AddRange(bound.Children(branch));}
                        catch(Exception ex){Core.Diagnostics.SupportLogger.Shared.Log("Shell submenu unavailable: "+ex.GetType().Name,"Shell");}
                    }
                    // Ambiguous same-caption leaves cannot safely be called
                    // duplicates. Expose separately labelled registered
                    // variants instead of repeating an identical visible row.
                    if(node.Entries.All(x=>x.Submenu==0))
                    {
                        int n=0;
                        foreach(var leaf in node.Entries)
                        {
                            if(budget--<=0)break;
                            var label=L("Registered variant {0}",++n);
                            if(!string.IsNullOrWhiteSpace(leaf.Verb))label+=" ("+leaf.Verb+")";
                            item.Items.Add(Leaf(leaf,label));
                        }
                    }
                    else
                    {
                        foreach(var child in ShellMenuPolicy.Reconcile(descendants,covered,false,node.Title))
                            if(Project(child,depth+1) is {} projected)item.Items.Add(projected);
                    }
                    if(item.Items.Count==0)item.Items.Add(new MenuItem{Header=L("No command available."),IsEnabled=false});
                };
                return item;
            }

            var nodes=ShellMenuPolicy.Reconcile(roots,covered,true);
            var appCommands=new List<MenuItem>();
            var windowsCommands=new List<MenuItem>();
            var archive=menu.Items.OfType<MenuItem>().FirstOrDefault(i=>AutomationProperties.GetAutomationId(i)=="FileFlussArchiveCommands");
            foreach(var node in nodes)
            {
                if(Project(node,0) is not {} item)continue;
                if(ShellMenuPolicy.IsArchiveAction(node.Preferred)&&archive is not null)
                    archive.Items.Add(item);
                else if(ShellMenuPolicy.IsSecondary(node.Preferred))windowsCommands.Add(item);
                else appCommands.Add(item);
            }
            int index=menu.Items.IndexOf(fallback);
            // Preserve the full native menu as a clearly named separate
            // fallback, not a second list of the same top-level actions.
            if(windowsCommands.Count>0)
            {
                menu.Items.Remove(fallback);
                var system=new MenuItem{Header=L("Windows commands")};
                foreach(var item in windowsCommands)system.Items.Add(item);
                system.Items.Add(new Separator());
                fallback.Header=L("Full Windows context menu");
                system.Items.Add(fallback);
                menu.Items.Insert(index,system);
            }
            if(appCommands.Count>0)
            {
                // Keep applications directly accessible, but do not let an
                // unusually large installed-extension set swallow the screen.
                if(index>0&&menu.Items[index-1] is not Separator)menu.Items.Insert(index++,new Separator());
                foreach(var item in appCommands.Take(DirectApplicationLimit))menu.Items.Insert(index++,item);
                if(appCommands.Count>DirectApplicationLimit)
                {
                    var more=new MenuItem{Header=L("More application commands")};
                    foreach(var item in appCommands.Skip(DirectApplicationLimit))more.Items.Add(item);
                    menu.Items.Insert(index++,more);
                }
                if(index<menu.Items.Count&&menu.Items[index] is not Separator)menu.Items.Insert(index,new Separator());
            }
            if(nodes.Count==0)return;
            RoutedEventHandler? closed=null;
            closed=(_,_)=>{
                menu.Closed-=closed;
                owner.Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(bound.Dispose));
            };
            menu.Closed+=closed;
            session=null;
        }
        catch(Exception ex)
        {
            Core.Diagnostics.SupportLogger.Shared.Log("Inline Shell menu unavailable: "+ex.GetType().Name,"Shell");
        }
        finally{session?.Dispose();}
    }
}
