// FileFluss Windows fork — GPL-3.0-or-later.
using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using FileFluss.App.ViewModels;
using FileFluss.Core.Models;
using FileFluss.Core.Providers;
using static FileFluss.Core.Localization;

namespace FileFluss.App.Views;

public partial class SidebarView
{
    private sealed record TreeEntry(PanelLocation Location,string Title);
    private readonly Dictionary<TreeViewItem,CancellationTokenSource> _treeLoads=[];
    private int _treeRevision;
    private readonly SemaphoreSlim _treeGate=new(2);
    private bool _treeSync;

    private void InitializeFolderTree()
    {
        if(Vm is not {} vm)return;
        foreach(var collection in new[]{vm.Drives,vm.Accounts})
            collection.CollectionChanged+=(_,_)=>RebuildFolderTree();
        Main.Services.SettingsStore.Changed+=(_,name)=>{
            if(name is null or nameof(Core.Settings.AppSettings.ShowFolderTree))RebuildFolderTree();
        };
        vm.PropertyChanged+=(_,e)=>{if(e.PropertyName==nameof(SidebarViewModel.IsCompact))RebuildFolderTree();};
        Panel.PropertyChanged+=(_,e)=>{
            if(e.PropertyName==nameof(PanelViewModel.Location))SynchronizeFolderTree();
        };
        FolderTree.SelectedItemChanged+=(_,_)=>{
            if(_treeSync||FolderTree.SelectedItem is not TreeViewItem{Tag:TreeEntry entry})return;
            // Selection follows the path without starting a listing. Double-click/Enter navigates.
        };
        FolderTree.MouseDoubleClick+=async (_,e)=>{
            if(FolderTree.SelectedItem is TreeViewItem{Tag:TreeEntry entry}&&e.OriginalSource is DependencyObject)
                await NavigateTreeAsync(entry);
        };
        FolderTree.PreviewKeyDown+=async (_,e)=>{
            if(e.Key==Key.Enter && FolderTree.SelectedItem is TreeViewItem{Tag:TreeEntry entry})
            {e.Handled=true;await NavigateTreeAsync(entry);}
        };
        Unloaded+=(_,_)=>CancelTreeLoads();
        RebuildFolderTree();
    }
    private async Task NavigateTreeAsync(TreeEntry entry)
    {
        Main.ActiveSide=Panel.Side;
        await Panel.NavigateAsync(entry.Location);
        Main.Shell.FocusPanel(Panel.Side);
    }

    private void CancelTreeLoads()
    {
        _treeRevision++;
        foreach(var load in _treeLoads.Values)load.Cancel();
        _treeLoads.Clear();
    }

    private void RebuildFolderTree()
    {
        if(Vm is not {} vm||Main is null)return;
        bool visible=Main.Services.Settings.ShowFolderTree&&!vm.IsCompact;
        FolderTreeSection.Visibility=visible?Visibility.Visible:Visibility.Collapsed;
        CancelTreeLoads();
        FolderTree.Items.Clear();
        if(!visible)return;
        foreach(var entry in vm.Drives.Concat(vm.Accounts).Where(e=>e.Location is not null))
            FolderTree.Items.Add(TreeNode(new(entry.Location!,entry.Title)));
        SynchronizeFolderTree();
    }

    private TreeViewItem TreeNode(TreeEntry entry)
    {
        var node=new TreeViewItem{Header=entry.Title,Tag=entry,ToolTip=entry.Location.Path};
        node.Items.Add(new TreeViewItem{Header=L("Expand to list folders"),IsEnabled=false});
        node.Expanded+=async (_,e)=>{
            if(ReferenceEquals(e.OriginalSource,node))await ExpandTreeNodeAsync(node,entry);
        };
        node.Collapsed+=(_,e)=>{
            if(!ReferenceEquals(e.OriginalSource,node))return;
            // Release collapsed subtree, including in-flight descendants, to bound memory.
            foreach(var child in Descendants(node).Prepend(node))
                if(_treeLoads.Remove(child,out var cts))cts.Cancel();
            node.Items.Clear();node.Items.Add(new TreeViewItem{Header=L("Expand to list folders"),IsEnabled=false});
        };
        return node;
    }
    private static IEnumerable<TreeViewItem> Descendants(ItemsControl parent)
    {
        foreach(var child in parent.Items.OfType<TreeViewItem>())
        {yield return child;foreach(var sub in Descendants(child))yield return sub;}
    }

    private async Task ExpandTreeNodeAsync(TreeViewItem node,TreeEntry entry)
    {
        if(_treeLoads.ContainsKey(node)||node.Items.OfType<TreeViewItem>().Any(i=>i.Tag is TreeEntry))return;
        var provider=Main.Services.ProviderFor(entry.Location);
        if(provider is null){node.Items.Clear();node.Items.Add(new TreeViewItem{Header=L("Not connected"),IsEnabled=false});return;}
        int revision=_treeRevision;
        using var cts=new CancellationTokenSource(TimeSpan.FromSeconds(30));
        _treeLoads[node]=cts;
        node.Items.Clear();node.Items.Add(new TreeViewItem{Header=L("Loading…"),IsEnabled=false});
        try
        {
            IReadOnlyList<CloudFileItem> items;
            await _treeGate.WaitAsync(cts.Token);
            try{items=await Task.Run(()=>provider.ListDirectoryAsync(entry.Location.Path,cts.Token),cts.Token);}
            finally{_treeGate.Release();}
            if(cts.IsCancellationRequested||revision!=_treeRevision||!node.IsExpanded)return;
            node.Items.Clear();
            int limit=Math.Min(1000,Math.Max(0,10000-Descendants(FolderTree).Count()));
            var folders=items.Where(i=>i.IsDirectory&&!i.IsSymlink).OrderBy(i=>i.Name,StringComparer.CurrentCultureIgnoreCase).Take(limit+1).ToList();
            foreach(var item in folders.Take(limit))node.Items.Add(TreeNode(new(entry.Location with {Path=item.Path},item.Name)));
            if(folders.Count>limit)node.Items.Add(new TreeViewItem{Header=L("More folders — open this location"),IsEnabled=false});
            if(node.Items.Count==0)node.Items.Add(new TreeViewItem{Header=L("Empty"),IsEnabled=false});
            SynchronizeFolderTree();
        }
        catch(OperationCanceledException){}
        catch(Exception e)
        {
            if(revision==_treeRevision&&node.IsExpanded){node.Items.Clear();node.Items.Add(new TreeViewItem{Header=e.Message,IsEnabled=false});}
        }
        finally
        {
            if(_treeLoads.TryGetValue(node,out var current)&&ReferenceEquals(current,cts))_treeLoads.Remove(node);
        }
    }

    private void SynchronizeFolderTree()
    {
        if(FolderTreeSection.Visibility!=Visibility.Visible)return;
        _treeSync=true;
        try
        {
            var location=Panel.Location;
            var existing=Descendants(FolderTree).FirstOrDefault(n=>n.Tag is TreeEntry e&&e.Location==location);
            if(existing is null)
            {
                // Add only the current path as a transient root, not an automatic recursive scan.
                foreach(var transient in FolderTree.Items.OfType<TreeViewItem>().Where(i=>i.Uid=="active-folder").ToList())
                {foreach(var child in Descendants(transient).Prepend(transient))if(_treeLoads.Remove(child,out var pending))pending.Cancel();FolderTree.Items.Remove(transient);}
                if(location.IsArchive||location.Path.Length==0)return;
                existing=TreeNode(new(location,Panel.Title));existing.Uid="active-folder";
                FolderTree.Items.Insert(0,existing);
            }
            existing.IsSelected=true;
        }
        finally{_treeSync=false;}
    }
}
