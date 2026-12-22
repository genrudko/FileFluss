// FileFluss Windows fork — GPL-3.0-or-later.
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FileFluss.App.Services;
using FileFluss.App.ViewModels;
using FileFluss.Core.Models;
using FileFluss.Core.Providers;
using static FileFluss.Core.Localization;

namespace FileFluss.App.Views;

public partial class SidebarView
{
    private sealed record TreeEntry(SidebarEntry Entry,int Depth)
    {
        public PanelLocation Location=>Entry.Location!;
    }
    private readonly Dictionary<TreeViewItem,CancellationTokenSource> _treeLoads=[];
    private readonly Dictionary<string,TreeViewItem> _treeRoots=[];
    private readonly Dictionary<string,TreeViewItem> _treeGroups=[];
    private readonly SemaphoreSlim _treeGate=new(2);
    private int _treeRevision;
    private bool _treeSync,_treeRebuildPending,_treeVisible;
    private TreeViewItem? _treePressed;
    private Point _treeDragStart;

    private bool TreeEnabled=>Main is not null && Vm is {IsCompact:false} && Main.Services.Settings.ShowFolderTree;
    private void InitializeFolderTree()
    {
        if(Vm is not {} vm)return;
        foreach(var collection in new[]{vm.Drives,vm.Accounts})
            collection.CollectionChanged+=(_,_)=>QueueFolderTreeRebuild();
        Main.Services.SettingsStore.Changed+=(_,name)=>{
            if(name is null or nameof(Core.Settings.AppSettings.ShowFolderTree))QueueFolderTreeRebuild();
        };
        vm.PropertyChanged+=(_,e)=>{
            if(e.PropertyName==nameof(SidebarViewModel.IsCompact)&&TreeEnabled!=_treeVisible)QueueFolderTreeRebuild();
        };
        Core.Localization.LanguageChanged+=(_,_)=>QueueFolderTreeRebuild();
        Panel.PropertyChanged+=(_,e)=>{
            if(e.PropertyName==nameof(PanelViewModel.Location))SynchronizeFolderTree();
        };
        // WPF can select a parent automatically when a branch is collapsed, its children
        // are replaced or focus is restored. Selection alone must never change a tab's path.
        // Navigate only when a row is explicitly activated by mouse or keyboard.
        FolderTree.PreviewMouseLeftButtonDown+=(_,e)=>{
            _treePressed=TreeItemAt(e.OriginalSource as DependencyObject);
            _treeDragStart=e.GetPosition(FolderTree);
            if(IsExpander(e.OriginalSource as DependencyObject))_treePressed=null;
        };
        FolderTree.PreviewMouseLeftButtonUp+=async (_,e)=>{
            var pressed=_treePressed;_treePressed=null;
            var movement=e.GetPosition(FolderTree)-_treeDragStart;
            if(!_treeSync&&pressed is {Tag:TreeEntry entry}&&ReferenceEquals(pressed,TreeItemAt(e.OriginalSource as DependencyObject))&&
                !IsExpander(e.OriginalSource as DependencyObject)&&
                Math.Abs(movement.X)<SystemParameters.MinimumHorizontalDragDistance&&
                Math.Abs(movement.Y)<SystemParameters.MinimumVerticalDragDistance)
                await NavigateTreeAsync(entry);
        };
        FolderTree.PreviewMouseMove+=(_,e)=>{
            if(e.LeftButton!=MouseButtonState.Pressed||_treePressed is not {Tag:TreeEntry {Entry:{Kind:SidebarEntryKind.Account} entry}})return;
            if(Math.Abs(e.GetPosition(FolderTree).Y-_treeDragStart.Y)<SystemParameters.MinimumVerticalDragDistance)return;
            _treePressed=null;
            DragDrop.DoDragDrop(FolderTree,new DataObject(AccountFormat,entry),DragDropEffects.Move);
            ClearHover();
        };
        FolderTree.PreviewMouseDown+=async (_,e)=>{
            if(e.ChangedButton!=MouseButton.Middle||TreeItemAt(e.OriginalSource as DependencyObject)?.Tag is not TreeEntry entry)return;
            e.Handled=true;Main.ActiveSide=Panel.Side;await Panel.NewTabAsync(entry.Location);Main.Shell.FocusPanel(Panel.Side);
        };
        FolderTree.PreviewKeyDown+=async (_,e)=>{
            if(e.Key==Key.Enter && FolderTree.SelectedItem is TreeViewItem{Tag:TreeEntry entry})
            {e.Handled=true;if(!e.IsRepeat)await NavigateTreeAsync(entry);}
        };
        FolderTree.MouseRightButtonUp+=(_,e)=>{
            if(Vm is not {} model||TreeItemAt(e.OriginalSource as DependencyObject) is not {Tag:TreeEntry entry} item)return;
            var menu=BuildEntryMenu(entry.Entry,model);menu.PlacementTarget=item;menu.IsOpen=true;e.Handled=true;
        };
        FolderTree.DragOver+=OnTreeDragOver;
        FolderTree.DragEnter+=OnTreeDragOver;
        FolderTree.DragLeave+=(_,_)=>ClearHover();
        FolderTree.Drop+=OnTreeDrop;
        Unloaded+=(_,_)=>{foreach(var node in _treeLoads.Keys.ToArray())node.IsExpanded=false;CancelTreeLoads();};
        Loaded+=(_,_)=>QueueFolderTreeRebuild();
        RebuildFolderTree();
    }

    private async Task NavigateTreeAsync(TreeEntry entry)
    {
        Main.ActiveSide=Panel.Side;
        if(!SameLocation(entry.Location,Panel.Location))await Panel.NavigateAsync(entry.Location);
        // Keep tree focus for keyboard traversal; the file list is still available via Tab.
    }

    private void ApplyNavigationVisibility()
    {
        if(Vm is not {} vm||Main is null)return;
        bool tree=TreeEnabled;
        FolderTreeSection.Visibility=tree?Visibility.Visible:Visibility.Collapsed;
        DrivesHeader.Visibility=CloudHeader.Visibility=tree?Visibility.Collapsed:Visibility.Visible;
        DrivesList.Visibility=!tree&&vm.IsSectionExpanded("drives")?Visibility.Visible:Visibility.Collapsed;
        AccountsList.Visibility=tree?Visibility.Collapsed:Visibility.Visible;
        CloudSection.Visibility=tree||vm.IsSectionExpanded("cloud")?Visibility.Visible:Visibility.Collapsed;
    }

    private void QueueFolderTreeRebuild()
    {
        if(!Dispatcher.CheckAccess()){Dispatcher.BeginInvoke(QueueFolderTreeRebuild);return;}
        if(_treeRebuildPending)return;
        _treeRebuildPending=true;
        Dispatcher.BeginInvoke(()=>{
            _treeRebuildPending=false;RebuildFolderTree();
        },DispatcherPriority.Background);
    }

    private void CancelTreeLoads()
    {
        _treeRevision++;
        foreach(var load in _treeLoads.Values)load.Cancel();
        _treeLoads.Clear();
    }

    private void CancelBranch(TreeViewItem node)
    {
        foreach(var child in Descendants(node).Prepend(node))
            if(_treeLoads.Remove(child,out var cts))cts.Cancel();
    }

    internal static string RootKey(PanelLocation loc)=>loc.IsLocal
        ? "local:"+loc.Path.TrimEnd('\\','/').ToUpperInvariant()
        : loc.Kind+":"+loc.AccountId+":"+loc.DriveId+":"+loc.Path.TrimEnd('/');
    internal static bool SameLocation(PanelLocation a,PanelLocation b)=>RootKey(a)==RootKey(b);
    internal static bool IsTreeAncestor(PanelLocation parent,PanelLocation location)
    {
        if(parent.Kind!=location.Kind||parent.AccountId!=location.AccountId||parent.DriveId!=location.DriveId)return false;
        if(SameLocation(parent,location))return true;
        if(parent.IsLocal)
            return parent.Path.Length>0&&location.Path.StartsWith(parent.Path.TrimEnd('\\','/')+"\\",StringComparison.OrdinalIgnoreCase);
        return location.Path.StartsWith(parent.Path.TrimEnd('/')+"/",StringComparison.Ordinal);
    }

    private void RebuildFolderTree()
    {
        if(Vm is not {} vm||Main is null)return;
        _treeVisible=TreeEnabled;
        ApplyNavigationVisibility();
        bool before=_treeSync;_treeSync=true;
        try{
            if(!_treeVisible){
                CancelTreeLoads();FolderTree.Items.Clear();_treeRoots.Clear();_treeGroups.Clear();return;
            }
            var entries=vm.Drives.Concat(vm.Accounts).Where(e=>e.Location is not null)
                .DistinctBy(e=>RootKey(e.Location!)).ToArray();
            var keys=entries.Select(e=>RootKey(e.Location!)).ToHashSet();
            foreach(var key in _treeRoots.Keys.Where(k=>!keys.Contains(k)).ToArray()){
                CancelBranch(_treeRoots[key]);_treeRoots.Remove(key);
            }
            var groups=new[]{
                (Key:"drives",Title:"This PC",Entries:entries.Where(e=>e.Kind==SidebarEntryKind.Drive&&!e.IsNetwork).ToArray()),
                (Key:"network",Title:"Network",Entries:entries.Where(e=>e.IsNetwork).ToArray()),
                (Key:"cloud",Title:"Cloud Accounts",Entries:entries.Where(e=>e.Kind==SidebarEntryKind.Account&&!e.IsNetwork).ToArray())
            };
            // Detach roots that changed groups before attaching them elsewhere.
            foreach(var group in groups)
                if(_treeGroups.TryGetValue(group.Key,out var previous))
                {
                    var members=group.Entries.Select(e=>RootKey(e.Location!)).ToHashSet();
                    for(int i=previous.Items.Count-1;i>=0;i--)
                        if(previous.Items[i] is TreeViewItem {Tag:TreeEntry entry}&&!members.Contains(RootKey(entry.Location)))
                            previous.Items.RemoveAt(i);
                }
            var orderedGroups=new List<TreeViewItem>();
            foreach(var group in groups){
                if(!_treeGroups.TryGetValue(group.Key,out var branch)){
                    var key=group.Key;
                    branch=new TreeViewItem{FontWeight=FontWeights.SemiBold,IsExpanded=vm.IsSectionExpanded(key)};
                    AutomationProperties.SetAutomationId(branch,"SidebarGroup"+key);
                    branch.Expanded+=(_,e)=>{if(ReferenceEquals(e.OriginalSource,branch))Vm?.SetSectionExpanded(key,true);};
                    branch.Collapsed+=(_,e)=>{if(ReferenceEquals(e.OriginalSource,branch))Vm?.SetSectionExpanded(key,false);};
                    _treeGroups[key]=branch;
                }
                branch.Header=L(group.Title);AutomationProperties.SetName(branch,L(group.Title));
                var nodes=new List<TreeViewItem>();
                foreach(var entry in group.Entries){
                    var key=RootKey(entry.Location!);
                    if(!_treeRoots.TryGetValue(key,out var node))_treeRoots[key]=node=TreeNode(new(entry,1));
                    else
                    {
                        if(node.Tag is TreeEntry old&&(old.Entry.IsOffline!=entry.IsOffline||
                            old.Entry.IsConnected!=entry.IsConnected||old.Entry.Account?.ProviderType!=entry.Account?.ProviderType||
                            !ReferenceEquals(old.Entry.Account?.Connection,entry.Account?.Connection)))
                        {
                            node.IsExpanded=false;CancelBranch(node);AddPlaceholder(node,"Expand to list folders");
                        }
                        UpdateTreeHeader(node,new(entry,1));
                    }
                    nodes.Add(node);
                }
                // Root identity, expanded branches and pending loads survive drive/quota/account refresh.
                ReconcileItems(branch,nodes);
                if(group.Entries.Length>0||group.Key=="drives")orderedGroups.Add(branch);
            }
            ReconcileItems(FolderTree,orderedGroups);
            SynchronizeFolderTree();
        }finally{_treeSync=before;}
    }

    private static void ReconcileItems(ItemsControl parent,IReadOnlyList<TreeViewItem> desired)
    {
        for(int i=parent.Items.Count-1;i>=0;i--)
            if(parent.Items[i] is not TreeViewItem item||!desired.Contains(item))parent.Items.RemoveAt(i);
        for(int i=0;i<desired.Count;i++){
            if(i<parent.Items.Count&&ReferenceEquals(parent.Items[i],desired[i]))continue;
            var node=desired[i];
            if(parent.Items.Contains(node))parent.Items.Remove(node);
            else if(ItemsControl.ItemsControlFromItemContainer(node) is ItemsControl old&&old!=parent&&old.Items.Contains(node))
                old.Items.Remove(node);
            parent.Items.Insert(i,node);
        }
    }

    private sealed class HeaderWidth : IValueConverter
    {
        public object Convert(object value,Type type,object parameter,CultureInfo culture)
            => Math.Max(115,(value is double width?width:220)-28-24*(int)parameter);
        public object ConvertBack(object value,Type type,object parameter,CultureInfo culture)=>Binding.DoNothing;
    }
    private void UpdateTreeHeader(TreeViewItem node,TreeEntry entry)
    {
        node.Tag=entry;
        var header=node.Header as ContentControl;
        if(header is null){
            header=new ContentControl{ContentTemplate=(DataTemplate)FindResource("TreeEntryTemplate"),
                HorizontalContentAlignment=HorizontalAlignment.Stretch,Focusable=false};
            header.SetBinding(WidthProperty,new Binding(nameof(ActualWidth)){
                Source=FolderTree,Converter=new HeaderWidth(),ConverterParameter=entry.Depth});
            node.Header=header;
        }
        header.Content=entry.Entry;
        node.SetBinding(ToolTipProperty,new Binding(nameof(SidebarEntry.ToolTip)){Source=entry.Entry});
        AutomationProperties.SetName(node,entry.Entry.Title);
        if(entry.Entry.Kind is SidebarEntryKind.Drive or SidebarEntryKind.Account)
            AutomationProperties.SetAutomationId(node,"SidebarResourceRoot");
    }

    private TreeViewItem TreeNode(TreeEntry entry)
    {
        var node=new TreeViewItem{FontWeight=FontWeights.Normal,HorizontalContentAlignment=HorizontalAlignment.Stretch,Padding=new Thickness(0,1,0,1)};
        UpdateTreeHeader(node,entry);
        AddPlaceholder(node,"Expand to list folders");
        node.Expanded+=async (_,e)=>{
            if(ReferenceEquals(e.OriginalSource,node)&&node.Tag is TreeEntry current)await ExpandTreeNodeAsync(node,current);
        };
        node.Collapsed+=(_,e)=>{
            if(!ReferenceEquals(e.OriginalSource,node))return;
            CancelBranch(node);AddPlaceholder(node,"Expand to list folders");
        };
        return node;
    }

    private static void AddPlaceholder(TreeViewItem node,string key)
    {node.Items.Clear();node.Items.Add(new TreeViewItem{Header=L(key),IsEnabled=false});}

    private static IEnumerable<TreeViewItem> Descendants(ItemsControl parent)
    {
        foreach(var child in parent.Items.OfType<TreeViewItem>())
        {yield return child;foreach(var sub in Descendants(child))yield return sub;}
    }

    private async Task ExpandTreeNodeAsync(TreeViewItem node,TreeEntry entry)
    {
        if(_treeLoads.ContainsKey(node)||node.Items.OfType<TreeViewItem>().Any(i=>i.Tag is TreeEntry))return;
        if(entry.Depth>=96){AddPlaceholder(node,"More folders — open this location");return;}
        var provider=Main.Services.ProviderFor(entry.Location);
        if(provider is null){AddPlaceholder(node,"Not connected");return;}
        int revision=_treeRevision;
        using var cts=new CancellationTokenSource(TimeSpan.FromSeconds(30));
        _treeLoads[node]=cts;AddPlaceholder(node,"Loading…");
        bool Current()=>revision==_treeRevision&&node.IsExpanded&&_treeLoads.TryGetValue(node,out var active)&&ReferenceEquals(active,cts);
        try{
            IReadOnlyList<CloudFileItem> items;
            await _treeGate.WaitAsync(cts.Token);
            try{items=await Task.Run(()=>provider.ListDirectoryAsync(entry.Location.Path,cts.Token),cts.Token);}
            finally{_treeGate.Release();}
            if(cts.IsCancellationRequested||!Current())return;
            node.Items.Clear();
            int limit=Math.Min(1000,Math.Max(0,10000-Descendants(FolderTree).Count()));
            var folders=items.Where(i=>i.IsDirectory&&!i.IsSymlink&&!provider.NameComparer.Equals(i.Path,entry.Location.Path))
                .DistinctBy(i=>i.Path,provider.NameComparer).OrderBy(i=>i.Name,StringComparer.CurrentCultureIgnoreCase).Take(limit+1).ToList();
            // The root may have received fresh account metadata while the listing was in flight.
            var parent=(node.Tag as TreeEntry)?.Entry??entry.Entry;
            foreach(var item in folders.Take(limit)){
                var child=new SidebarEntry{Kind=SidebarEntryKind.Folder,Title=item.Name,Location=entry.Location with {Path=item.Path},
                    Glyph=Glyphs.Folder,ToolTip=item.Path,Account=parent.Account,IsOffline=parent.IsOffline,
                    IsNetwork=parent.IsNetwork,IsConnected=null};
                node.Items.Add(TreeNode(new(child,entry.Depth+1)));
            }
            if(folders.Count>limit)node.Items.Add(new TreeViewItem{Header=L("More folders — open this location"),IsEnabled=false});
            if(node.Items.Count==0)AddPlaceholder(node,"Empty");
            SynchronizeFolderTree();
        }catch(OperationCanceledException){
            if(Current())AddPlaceholder(node,"Canceled");
        }catch(Exception e){
            if(Current()){node.Items.Clear();node.Items.Add(new TreeViewItem{Header=e.Message,IsEnabled=false});}
        }finally{
            if(_treeLoads.TryGetValue(node,out var current)&&ReferenceEquals(current,cts))_treeLoads.Remove(node);
        }
    }

    private void SynchronizeFolderTree()
    {
        if(!TreeEnabled)return;
        var before=_treeSync;_treeSync=true;
        try{
            var location=Panel.Location.ArchiveContainer??Panel.Location;
            var existing=Descendants(FolderTree).Where(n=>n.Tag is TreeEntry e&&IsTreeAncestor(e.Location,location))
                .OrderByDescending(n=>((TreeEntry)n.Tag).Location.Path.Length).FirstOrDefault();
            // No synthetic duplicate root for the active directory. Use the nearest loaded ancestor.
            if(existing is not null)existing.IsSelected=true;
            else if(FolderTree.SelectedItem is TreeViewItem selected)selected.IsSelected=false;
        }finally{_treeSync=before;}
    }

    private static DependencyObject? ParentOf(DependencyObject? obj)=>obj switch{
        Visual visual=>VisualTreeHelper.GetParent(visual),
        FrameworkContentElement content=>content.Parent,
        _=>obj is null?null:LogicalTreeHelper.GetParent(obj)
    };
    private static TreeViewItem? TreeItemAt(DependencyObject? obj)
    {
        for(;obj is not null;obj=ParentOf(obj))if(obj is TreeViewItem item)return item;
        return null;
    }
    private static bool IsExpander(DependencyObject? obj)
    {
        for(;obj is not null&&obj is not TreeViewItem;obj=ParentOf(obj))if(obj is ToggleButton)return true;
        return false;
    }

    private DragDropEffects TreeEffect(SidebarEntry entry,DragEventArgs e)
    {
        if(DraggedRow(e.Data) is { } row)
            return row.Format==AccountFormat&&entry.Kind==SidebarEntryKind.Account&&entry.IsNetwork==row.Entry.IsNetwork&&
                Vm?.Accounts.Any(a=>a.Account?.Id==row.Entry.Account?.Id)==true
                ? e.AllowedEffects&DragDropEffects.Move:DragDropEffects.None;
        var payload=DragPayload.From(e.Data);
        return entry.AcceptsDrops&&(payload is not null||e.Data.GetDataPresent(DataFormats.FileDrop))&&
            (payload is null||entry.Location is {} target&&!SameLocation(payload.SourceFolder,target))
            ? TransferEffect(e.AllowedEffects,e.KeyStates):DragDropEffects.None;
    }
    private void OnTreeDragOver(object sender,DragEventArgs e)
    {
        e.Handled=true;
        var entry=(TreeItemAt(e.OriginalSource as DependencyObject)?.Tag as TreeEntry)?.Entry;
        e.Effects=entry is null?DragDropEffects.None:TreeEffect(entry,e);
        Highlight(e.Effects==DragDropEffects.None?null:entry);
        if(e.Effects!=DragDropEffects.None&&DraggedRow(e.Data) is null)
        {
            if(!ReferenceEquals(entry,_springEntry)){_springEntry=entry;_springTimer.Stop();_springTimer.Start();}
        }
        else{_springTimer.Stop();_springEntry=null;}
    }
    private async void OnTreeDrop(object sender,DragEventArgs e)
    {
        e.Handled=true;ClearHover();
        if(Vm is not {} vm||TreeItemAt(e.OriginalSource as DependencyObject) is not {Tag:TreeEntry entry} node){e.Effects=DragDropEffects.None;return;}
        e.Effects=TreeEffect(entry.Entry,e);if(e.Effects==DragDropEffects.None)return;
        if(DraggedRow(e.Data) is {Entry.Account.Id:var id}){
            var index=vm.Accounts.IndexOf(entry.Entry);
            if(index>=0){
                var header=node.Header as FrameworkElement;
                if(header is not null&&e.GetPosition(header).Y>header.ActualHeight/2)index++;
                vm.MoveAccount(id,index);
            }
            return;
        }
        try{await TransferIntoAsync(vm,entry.Entry.Title,entry.Location,e);}
        catch(Exception failure)when(failure is not OperationCanceledException){TaskFailures.ShowFailure(failure,L("Transfer"),Window.GetWindow(this));}
    }
}
