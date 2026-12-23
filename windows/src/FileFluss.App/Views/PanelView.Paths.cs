using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using FileFluss.App.ViewModels;
using FileFluss.Core.IO;
using FileFluss.Core.Models;
using FileFluss.Core.Providers;
using static FileFluss.Core.Localization;
namespace FileFluss.App.Views;

public partial class PanelView
{
    private CancellationTokenSource? _pathLookup;
    private readonly Popup _suggestions=new(){Placement=PlacementMode.Bottom,StaysOpen=true,AllowsTransparency=false};
    private readonly ListBox _suggestionList=new(){MaxHeight=280,Focusable=false,IsTabStop=false};
    private bool _acceptingSuggestion;
    private readonly SemaphoreSlim _pathLookupSlot=new(1,1);
    private void InitializePathSuggestions()
    {
        _suggestions.PlacementTarget=PathEditor;
        var border=new Border{Child=_suggestionList,BorderThickness=new Thickness(1)};
        border.SetResourceReference(Border.BackgroundProperty,"SolidBackgroundFillColorBaseBrush");
        border.SetResourceReference(Border.BorderBrushProperty,"DividerStrokeColorDefaultBrush");
        _suggestions.Child=border;
        _suggestionList.PreviewMouseLeftButtonDown+=(_,e)=>{
            if(ItemsControl.ContainerFromElement(_suggestionList,e.OriginalSource as DependencyObject) is ListBoxItem {Content:string path})
            {e.Handled=true;UsePathSuggestion(path);}
        };
        PathEditor.TextChanged+=(_,_)=>{if(PathEditor.IsVisible&&!_acceptingSuggestion)SuggestPaths(false);};
        PathEditor.PreviewKeyDown+=(_,e)=>{
            if(e.Key==Key.Space&&Keyboard.Modifiers.HasFlag(ModifierKeys.Control)){e.Handled=true;SuggestPaths(true);return;}
            if(!_suggestions.IsOpen)return;
            if(e.Key is Key.Down or Key.Up)
            {e.Handled=true;_suggestionList.SelectedIndex=Math.Clamp(_suggestionList.SelectedIndex+(e.Key==Key.Down?1:-1),0,Math.Max(0,_suggestionList.Items.Count-1));_suggestionList.ScrollIntoView(_suggestionList.SelectedItem);}
            else if(e.Key==Key.Tab&&_suggestionList.SelectedItem is string p){e.Handled=true;UsePathSuggestion(p);}
            else if(e.Key==Key.Escape){e.Handled=true;StopPathSuggestions();}
        };
        Unloaded+=(_,_)=>StopPathSuggestions();
    }

    private void UsePathSuggestion(string path)
    {
        _acceptingSuggestion=true;
        try{PathEditor.Text=path;PathEditor.CaretIndex=path.Length;PathEditor.Focus();}
        finally{_acceptingSuggestion=false;StopPathSuggestions();}
    }
    private void StopPathSuggestions(){_pathLookup?.Cancel();_suggestions.IsOpen=false;}
    private async void SuggestPaths(bool explicitRemote)
    {
        StopPathSuggestions();
        if(Vm is not {} vm||vm.Provider is not {} provider||!PathEditor.IsVisible)return;
        var location=vm.Location;string query=PathEditor.Text.Trim();
        if(query.Length==0)return;
        using var cts=new CancellationTokenSource(TimeSpan.FromSeconds(7));_pathLookup=cts;
        var token=cts.Token;
        try{
            await Task.Delay(250,token);
            bool local=provider.IsLocal;
            if(!local&&!explicitRemote)return; // Ctrl+Space is explicit permission to list a remote folder.
            string parent,prefix;
            if(local)
            {
                if(!Path.IsPathFullyQualified(query))return;
                if(!explicitRemote&&query.StartsWith(@"\\",StringComparison.Ordinal))return;
                parent=query.EndsWith(Path.DirectorySeparatorChar)?query:Path.GetDirectoryName(query)??"";
                prefix=query.EndsWith(Path.DirectorySeparatorChar)?"":Path.GetFileName(query);
                if(parent.Length==0)return;
            }
            else
            {
                if(CloudPath.IsTraversalName(query)||query.Any(char.IsControl))return;
                string absolute=query.StartsWith('/')?query:CloudPath.Combine(location.Path,query);
                parent=CloudPath.Normalize(absolute.EndsWith('/')?absolute:CloudPath.Parent(absolute));prefix=absolute.EndsWith('/')?"":CloudPath.Name(absolute);
            }
            // One outstanding operation per panel, including a provider that ignores cancellation.
            if(!await _pathLookupSlot.WaitAsync(0,token))return;
            List<string> results;
            try{
                results=await Task.Run(async ()=>{
                    if(local&&!explicitRemote)
                    {
                        var root=Path.GetPathRoot(parent);
                        if(root is null||new DriveInfo(root).DriveType!=DriveType.Fixed)return new List<string>();
                        for(string? p=parent;p is not null;p=Path.GetDirectoryName(p))
                            if((File.GetAttributes(p)&(FileAttributes.ReparsePoint|FileAttributes.Offline))!=0)return new List<string>();
                    }
                    var rows=await provider.ListDirectoryAsync(parent,token);
                    return rows.Where(i=>i.IsDirectory&&!i.IsSymlink&&i.Role==CloudItemRole.Normal&&provider.NameComparer.Equals(provider.GetParentPath(i.Path),parent.TrimEnd(local?'\\':'/'))||
                        i.IsDirectory&&!i.IsSymlink&&i.Role==CloudItemRole.Normal&&provider.NameComparer.Equals(provider.GetParentPath(i.Path),parent))
                        .Where(i=>i.Name.StartsWith(prefix,provider.IsCaseSensitive?StringComparison.Ordinal:StringComparison.OrdinalIgnoreCase))
                        .OrderBy(i=>i.Name,provider.NameComparer).Take(80).Select(i=>i.Path+(local?"\\":"/")).ToList();
                },token);
            }finally{_pathLookupSlot.Release();}
            if(token.IsCancellationRequested||!PathEditor.IsVisible||Vm?.Location!=location||query!=PathEditor.Text.Trim()||results.Count==0)return;
            _suggestionList.ItemsSource=results;_suggestionList.SelectedIndex=0;
            _suggestionList.MinWidth=Math.Max(220,PathEditor.ActualWidth);_suggestions.IsOpen=true;
        }catch(OperationCanceledException){}catch(Exception){}
        finally{if(ReferenceEquals(_pathLookup,cts))_pathLookup=null;}
    }

    private async void OnCrumbChildrenClick(object sender,RoutedEventArgs e)
    {
        if(sender is not Button button||button.Tag is not BreadcrumbSegment segment||Vm is not {} vm||Main.Services.ProviderFor(segment.Location) is not {} provider)return;
        var menu=new ContextMenu{PlacementTarget=button,Placement=PlacementMode.Bottom};
        menu.Items.Add(new MenuItem{Header=L("Loading…"),IsEnabled=false});menu.IsOpen=true;button.ContextMenu=menu;
        using var cts=new CancellationTokenSource(TimeSpan.FromSeconds(15));
        menu.Closed+=(_,_)=>{try{cts.Cancel();}catch(ObjectDisposedException){}};
        try{
            var rows=await Task.Run(()=>provider.ListDirectoryAsync(segment.Location.Path,cts.Token),cts.Token);
            if(segment.Location.IsLocal&&segment.Location.Path.Length==0)
                rows=rows.Concat(Main.Services.PortableDeviceRows()).ToArray();
            if(cts.IsCancellationRequested||!menu.IsOpen||Vm!=vm)return;
            menu.Items.Clear();
            var folders=rows.Where(i=>i.IsDirectory&&!i.IsSymlink&&(i.Role!=CloudItemRole.VirtualContainer||i.NavigationLocation is not null)).OrderBy(i=>i.Name,provider.NameComparer).Take(201).ToList();
            foreach(var folder in folders.Take(200))
            {
                var item=new MenuItem{Header=folder.Name};item.Click+=async (_,_)=>{Main.ActiveSide=vm.Side;await vm.NavigateAsync(segment.Location.AtItem(folder));FocusList();};
                menu.Items.Add(item);
            }
            if(folders.Count>200)menu.Items.Add(new MenuItem{Header=L("More folders — open this location"),IsEnabled=false});
            if(folders.Count==0)menu.Items.Add(new MenuItem{Header=L("No folders"),IsEnabled=false});
        }catch(OperationCanceledException){}catch(Exception ex){if(menu.IsOpen){menu.Items.Clear();menu.Items.Add(new MenuItem{Header=ex.Message,IsEnabled=false});}}
    }
}
