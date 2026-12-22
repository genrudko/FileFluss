// FileFluss picker UI. Uses the existing filesystem provider, row visuals,
// favorite model, resources and scoped search; never creates AppServices.
using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using FileFluss.App.ViewModels;
using FileFluss.Core.Models;
using FileFluss.Core.Providers;
using FileFluss.Core.Search;
using FileFluss.Core.Settings;
using FileFluss.WindowsIntegration.Infrastructure;
using FileFluss.WindowsIntegration.Models;
using static FileFluss.Core.Localization;

namespace FileFluss.WindowsIntegration.Picker.Integration;

public partial class IntegrationPickerWindow:Window
{
    private sealed class Tab(string path){internal string Path=path;internal Stack<string> Back=new();internal Stack<string> Forward=new();}
    private sealed record Place(string Name,string Path);
    private readonly FileDialogSession _session;
    private readonly AppSettings _settings;
    private readonly List<Tab> _tabs=[];
    private int _activeTab;
    private readonly TaskCompletionSource<FileDialogResult> _result=new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CancellationTokenSource _lifetime=new();
    private readonly SemaphoreSlim _diskSlot=new(1,1);
    private readonly SemaphoreSlim _treeSlot=new(1,1);
    private CancellationTokenSource? _work;
    private IReadOnlyList<CloudFileItem> _items=[];
    private bool _sync,_closed,_accepting,_loading,_searching,_contractReady;
    private bool _externalBusy;
    private readonly GridView _details;
    internal FileDialogSession Session=>_session;
    internal Task<FileDialogResult> PickerResult=>_result.Task;
    internal bool ContractReady {get=>_contractReady;set{_contractReady=value;UpdateAccept();}}
    internal bool ExternalBusy {get=>_externalBusy;set{if(_externalBusy==value)return;_externalBusy=value;UpdateAccept();}}
    internal bool IsEditingNativeOptions=>TypeBox.IsDropDownOpen||OptionsHost.IsKeyboardFocusWithin;
    internal bool IsBusy=>_loading||_accepting;
    internal IntegrationPickerWindow(FileDialogSession session,NativeOptionsView options,AppSettings settings)
    {
        _session=session;_settings=settings;
        InitializeComponent();
        Title=session.Title+" — FileFluss";
        _details=(GridView)Files.View;
        OptionsHost.Content=options;
        NameCaption.Text=session.FileNameLabel;
        AcceptButton.Content=session.OkLabel;
        NameBox.Text=session.FileNameText;
        AutomationProperties.SetName(NameBox,session.FileNameLabel);
        TypeBox.ItemsSource=session.Filters;TypeBox.SelectedIndex=session.SelectedFilterIndex;
        TypeBox.Visibility=TypeCaption.Visibility=session.ShowsFileTypes?Visibility.Visible:Visibility.Collapsed;
        Files.SelectionMode=session.AllowsMultipleSelection?SelectionMode.Extended:SelectionMode.Single;
        HiddenToggle.IsChecked=settings.ShowHiddenFiles;
        ViewMode.ItemsSource=new[]{L("Details"),L("List"),L("Large Icons")};ViewMode.SelectedIndex=0;
        _tabs.Add(new(session.CurrentFolder));
        BuildPlaces();RebuildTabs();
        BackButton.Click+=async (_,_)=>await HistoryAsync(false);
        ForwardButton.Click+=async (_,_)=>await HistoryAsync(true);
        UpButton.Click+=async (_,_)=>await NavigateAsync(LocalFileProvider.Shared.GetParentPath(_session.CurrentFolder));
        RefreshButton.Click+=async (_,_)=>await NavigateAsync(_session.CurrentFolder,false,retainSelection:true);
        EditAddressButton.Click+=(_,_)=>EditAddress();
        CrumbScroll.PreviewMouseWheel+=(_,e)=>{CrumbScroll.ScrollToHorizontalOffset(CrumbScroll.HorizontalOffset-e.Delta);e.Handled=true;};
        AddressBox.LostKeyboardFocus+=(_,_)=>FinishAddress();
        AddressBox.KeyDown+=async (_,e)=>{
            if(e.Key==Key.Escape){e.Handled=true;FinishAddress();Files.Focus();}
            if(e.Key==Key.Enter){e.Handled=true;var path=AddressBox.Text;FinishAddress();await NavigateAsync(path);}
        };
        SearchButton.Click+=async (_,_)=>await SearchAsync();
        ClearSearchButton.Click+=async (_,_)=>await NavigateAsync(_session.CurrentFolder,false);
        SearchBox.KeyDown+=async (_,e)=>{if(e.Key==Key.Enter){e.Handled=true;await SearchAsync();}else if(e.Key==Key.Escape){e.Handled=true;await NavigateAsync(_session.CurrentFolder,false);}};
        NewTabButton.Click+=async (_,_)=>{
            if(IsBusy||_tabs.Count>=16)return;_tabs.Add(new(_session.CurrentFolder));await SwitchTabAsync(_tabs.Count-1);
        };
        CloseTabButton.Click+=async (_,_)=>{
            if(IsBusy||_tabs.Count<=1)return;int old=_activeTab;
            int next=old==0?1:old-1;if(await SwitchTabAsync(next)){_tabs.RemoveAt(old);_activeTab=next>old?next-1:next;RebuildTabs();}
        };
        NameBox.TextChanged+=(_,_)=>{if(!_sync&&!_accepting){_session.FileNameText=NameBox.Text;_session.MarkInteraction();}UpdateAccept();};
        TypeBox.SelectionChanged+=(_,_)=>{if(!_sync&&!_accepting&&TypeBox.SelectedIndex>=0)_session.SelectedFilterIndex=TypeBox.SelectedIndex;};
        session.PropertyChanged+=(_,e)=>{
            if(e.PropertyName==nameof(FileDialogSession.FileNameText)&&NameBox.Text!=session.FileNameText){
                bool wasSync=_sync;_sync=true;NameBox.Text=session.FileNameText;_sync=wasSync;
            }
            UpdateAccept();
        };
        session.FilterChanged+=()=>{if(!_loading)ShowRows();};
        Files.SelectionChanged+=(_,_)=>{
            if(_sync||_loading||_accepting)return;
            ReportVisibleSelection();
            UpdateAccept();
        };
        Files.MouseDoubleClick+=async (_,e)=>{
            if(e.OriginalSource is DependencyObject source&&ItemsControl.ContainerFromElement(Files,source) is ListViewItem)
                await ActivateSelectionAsync();
        };
        Files.PreviewKeyDown+=async (_,e)=>{if(e.Key==Key.Enter){e.Handled=true;await ActivateSelectionAsync();}};
        HiddenToggle.Checked+=(_,_)=>ShowRows();HiddenToggle.Unchecked+=(_,_)=>ShowRows();
        ViewMode.SelectionChanged+=(_,_)=>ChangeView();
        NewFolderButton.Click+=async (_,_)=>await NewFolderAsync();
        AcceptButton.Click+=async (_,_)=>await AcceptAsync();
        CancelButton.Click+=(_,_)=>_result.TrySetResult(session.Cancelled());
        NameBox.KeyDown+=async (_,e)=>{if(e.Key==Key.Enter){e.Handled=true;await AcceptAsync();}};
        PreviewMouseDown+=async (_,e)=>{
            if(e.ChangedButton is not (MouseButton.XButton1 or MouseButton.XButton2))return;
            e.Handled=true;await HistoryAsync(e.ChangedButton==MouseButton.XButton2);
        };
        PreviewMouseUp+=(_,e)=>{if(e.ChangedButton is MouseButton.XButton1 or MouseButton.XButton2)e.Handled=true;};
        PreviewKeyDown+=(_,e)=>{
            if(e.Key==Key.Escape&&!TypeBox.IsDropDownOpen&&!ViewMode.IsDropDownOpen&&!AddressBox.IsKeyboardFocusWithin&&!SearchBox.IsKeyboardFocusWithin){e.Handled=true;_result.TrySetResult(session.Cancelled());}
            if(Keyboard.Modifiers==ModifierKeys.Alt&&(e.Key==Key.D||e.SystemKey==Key.D)){e.Handled=true;EditAddress();}
            if(Keyboard.Modifiers==ModifierKeys.Control&&e.Key==Key.E){e.Handled=true;SearchBox.Focus();SearchBox.SelectAll();}
        };
        Closing+=(_,e)=>{if(!_closed){e.Cancel=true;_result.TrySetResult(session.Cancelled());}};
        Closed+=(_,_)=>{_lifetime.Cancel();_work?.Cancel();};
    }
    internal async Task<bool> InitializeAsync()=>await NavigateAsync(_session.CurrentFolder,false,preserveName:true);
    internal void CloseFromCaller()
    {
        if(_closed)return;_closed=true;_lifetime.Cancel();_work?.Cancel();
        _result.TrySetResult(FileDialogResult.Failed("Returned to Windows."));
        Close();
    }
    internal void ReleaseKeyboard(){NameBox.Focus();NameBox.SelectAll();}
    private void RebuildTabs()
    {
        TabsHost.Children.Clear();
        for(int i=0;i<_tabs.Count;i++)
        {
            int index=i;
            var tab=_tabs[i];var button=new Button{Content=Caption(tab.Path),ToolTip=tab.Path,MaxWidth=220,Padding=new Thickness(9,4,9,4),Margin=new Thickness(0,0,3,0)};
            AutomationProperties.SetAutomationId(button,"PickerTabSelect");
            if(i==_activeTab)
            {
                button.SetResourceReference(BackgroundProperty,"SelectedTabBrush");
                button.SetResourceReference(BorderBrushProperty,"RowSelectedBorderBrush");
                button.SetResourceReference(ForegroundProperty,"RowSelectedTextBrush");
                button.BorderThickness=new Thickness(1);
                button.FontWeight=FontWeights.SemiBold;
                AutomationProperties.SetItemStatus(button,L("Selected tab"));
            }
            button.Click+=async (_,_)=>await SwitchTabAsync(index);
            TabsHost.Children.Add(button);
        }
        CloseTabButton.IsEnabled=_tabs.Count>1;NewTabButton.IsEnabled=_tabs.Count<16;
        BackButton.IsEnabled=_tabs[_activeTab].Back.Count>0;
        ForwardButton.IsEnabled=_tabs[_activeTab].Forward.Count>0;
    }
    private static string Caption(string path)=>path.Length==0?L("This PC"):
        Path.GetFileName(Path.TrimEndingDirectorySeparator(path)) is {Length:>0} name?name:path;
    private async Task<bool> SwitchTabAsync(int index)
    {
        if(IsBusy||index<0||index>=_tabs.Count)return false;
        int previous=_activeTab;_activeTab=index;
        if(!await NavigateAsync(_tabs[index].Path,false)){_activeTab=previous;RebuildTabs();return false;}
        return true;
    }
    private async Task HistoryAsync(bool forward)
    {
        if(IsBusy)return;var tab=_tabs[_activeTab];var source=forward?tab.Forward:tab.Back;var dest=forward?tab.Back:tab.Forward;
        if(source.Count==0)return;string old=tab.Path;
        if(await NavigateAsync(source.Peek(),false)){source.Pop();dest.Push(old);RebuildTabs();}
    }
    private void BuildPlaces()
    {
        var roots=new[]{new Place(L("This PC"),"")}
            .Concat((_settings.LeftFavorites??SidebarFavorite.DefaultLocalFavorites()).Concat(_settings.RightFavorites??[])
                .Where(f=>f.Location.Kind=="local"&&Path.IsPathFullyQualified(f.Location.Path))
                .Select(f=>new Place(L(f.DisplayName),f.Location.Path)))
            .DistinctBy(p=>p.Path,StringComparer.OrdinalIgnoreCase);
        foreach(var place in roots)PlacesTree.Items.Add(TreeNode(place));
        PlacesTree.SelectedItemChanged+=async (_,_)=>{if(PlacesTree.SelectedItem is TreeViewItem{Tag:Place p}&&!IsBusy)await NavigateAsync(p.Path);};
    }
    private TreeViewItem TreeNode(Place place)
    {
        var node=new TreeViewItem{Header=place.Name,Tag=place,ToolTip=place.Path};node.Items.Add(new TreeViewItem{Header="…",IsEnabled=false});
        node.Expanded+=async (_,e)=>{
            if(!ReferenceEquals(e.OriginalSource,node)||node.Items.Count!=1||node.Items[0] is not TreeViewItem{IsEnabled:false})return;
            if(!await _treeSlot.WaitAsync(0))return;
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);timeout.CancelAfter(TimeSpan.FromSeconds(4));
            Task<IReadOnlyList<CloudFileItem>>? read=null;
            try{
                read=LocalFileProvider.Shared.ListDirectoryAsync(place.Path,timeout.Token);
                var children=await read.WaitAsync(timeout.Token);
                if(_closed)return;node.Items.Clear();
                foreach(var item in children.Where(x=>x.IsDirectory&&(HiddenToggle.IsChecked==true||!x.IsHidden)).OrderBy(x=>x.Name,StringComparer.CurrentCultureIgnoreCase).Take(256))
                    node.Items.Add(TreeNode(new(item.Name,item.Path)));
            }catch(Exception e2)when(e2 is not OutOfMemoryException){if(!_closed)StatusLine.Text=L("Folder could not be read");}
            finally{ReleaseWhenDone(_treeSlot,read);}
        };
        return node;
    }
    private static void ReleaseWhenDone(SemaphoreSlim slot,Task? task)
    {
        if(task is null||task.IsCompleted){_ = task?.Exception;slot.Release();}
        else _=task.ContinueWith(t=>{_=t.Exception;slot.Release();},TaskScheduler.Default);
    }
    private async Task<bool> NavigateAsync(string path,bool history=true,bool preserveName=false,bool retainSelection=false)
    {
        if(_closed||_accepting||!await _diskSlot.WaitAsync(0))return false;
        Task<IReadOnlyList<CloudFileItem>>? read=null;
        using var cts=CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);cts.CancelAfter(TimeSpan.FromSeconds(6));_work=cts;
        _loading=true;UpdateAccept();StatusLine.Text=L("Loading…");
        try{
            if(path==L("This PC"))path="";
            if(path.Length>0){
                path=Path.GetFullPath(path.Trim('"'),Path.IsPathFullyQualified(_session.CurrentFolder)?_session.CurrentFolder:Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
                if(!Path.IsPathFullyQualified(path)||NativeDialogRules.WindowsReadsAsAnother(path))throw new IOException("Unsupported path.");
            }
            read=LocalFileProvider.Shared.ListDirectoryAsync(path,cts.Token);
            var items=await read.WaitAsync(cts.Token);
            if(_closed)return false;
            var tab=_tabs[_activeTab];
            if(history&&!string.Equals(tab.Path,path,StringComparison.OrdinalIgnoreCase)){tab.Back.Push(tab.Path);tab.Forward.Clear();}
            // Refresh preserves the choice in this folder. Navigating (even
            // to a new tab of the same folder) must not inherit stale rows.
            if(!retainSelection)
            {
                var previousName=_session.FileNameText;
                _session.ClearChoice();
                if(preserveName||_session.Request.IsSave)_session.FileNameText=previousName;
            }
            _session.CurrentFolder=tab.Path=path;
            _items=items;_searching=false;SearchBox.Text="";
            RebuildCrumbs();if(!preserveName)RebuildTabs();ShowRows(retainSelection);
            return true;
        }catch(Exception e)when(e is not OutOfMemoryException){if(!_closed)StatusLine.Text=L("Folder could not be read");return false;}
        finally{_loading=false;if(ReferenceEquals(_work,cts))_work=null;ReleaseWhenDone(_diskSlot,read);UpdateAccept();}
    }
    private void RebuildCrumbs()
    {
        Crumbs.Children.Clear();
        void Segment(string caption,string path)
        {
            var b=new Button{Content=caption,Style=(Style)FindResource("CrumbButton"),ToolTip=path,Height=30};
            b.Click+=async (_,_)=>await NavigateAsync(path);
            if(Crumbs.Children.Count>0)Crumbs.Children.Add(new TextBlock{Text="›",VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(2,0,2,0)});
            Crumbs.Children.Add(b);
        }
        Segment(L("This PC"),"");
        var folder=_session.CurrentFolder;
        if(folder.Length>0)
        {
            string root=Path.GetPathRoot(folder)??folder;string current=root;Segment(root,root);
            foreach(string part in folder[root.Length..].Split(Path.DirectorySeparatorChar,StringSplitOptions.RemoveEmptyEntries))
            {current=Path.Combine(current,part);Segment(part,current);}
        }
        CrumbScroll.ScrollToRightEnd();
        SearchBox.ToolTip=L("Search in {0}",Caption(folder));
        ScopeLabel.Text=folder.Length==0?L("This PC"):folder;
        UpButton.IsEnabled=folder.Length>0;
        SearchButton.IsEnabled=folder.Length>0;
        NewFolderButton.IsEnabled=folder.Length>0;
    }
    private void EditAddress(){if(IsBusy)return;AddressBox.Text=_session.CurrentFolder;CrumbScroll.Visibility=Visibility.Hidden;AddressBox.Visibility=Visibility.Visible;AddressBox.Focus();AddressBox.SelectAll();}
    private void FinishAddress(){AddressBox.Visibility=Visibility.Collapsed;CrumbScroll.Visibility=Visibility.Visible;}
    private void ChangeView()
    {
        if(ViewMode.SelectedIndex==0){Files.View=_details;Files.ItemTemplate=null;return;}
        Files.View=null;
        var panel=new FrameworkElementFactory(typeof(StackPanel));panel.SetValue(StackPanel.OrientationProperty,Orientation.Horizontal);
        var icon=new FrameworkElementFactory(typeof(Image));double size=ViewMode.SelectedIndex==2?40:20;
        icon.SetValue(WidthProperty,size);icon.SetValue(HeightProperty,size);icon.SetValue(MarginProperty,new Thickness(0,0,8,0));icon.SetBinding(Image.SourceProperty,new Binding("Icon"));panel.AppendChild(icon);
        var label=new FrameworkElementFactory(typeof(TextBlock));label.SetBinding(TextBlock.TextProperty,new Binding("DisplayName"));label.SetValue(VerticalAlignmentProperty,VerticalAlignment.Center);panel.AppendChild(label);
        Files.ItemTemplate=new DataTemplate{VisualTree=panel};
    }
    private void ReportVisibleSelection()
    {
        var selected=Files.SelectedItems.OfType<FileRowViewModel>()
            .Select(row=>new SelectionItem(row.Path,row.IsDirectory,row.Item.Size)).ToArray();
        if(_session.HasPendingSelection&&!selected.Any(row=>row.IsDirectory==_session.PicksFolders))
        {
            // An unhighlighted previous selection must not be submitted as
            // an exact path. A Save name remains editable, as in Explorer.
            var name=_session.FileNameText;
            _session.ClearChoice();
            if(_session.Request.IsSave)_session.FileNameText=name;
        }
        _session.ReportSelection(selected);
    }

    private void ShowRows(bool retainSelection=true)
    {
        if(_closed)return;
        _sync=true;
        try{
            var selected=retainSelection
                ?Files.SelectedItems.OfType<FileRowViewModel>().Select(r=>r.Path).ToHashSet(StringComparer.OrdinalIgnoreCase)
                :new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var pending=_session.PendingSelection.ToArray();
            Files.ItemsSource=_items.Where(i=>(HiddenToggle.IsChecked==true||!i.IsHidden)
                &&(i.IsDirectory||(!_session.PicksFolders&&_session.CurrentFilter.Matches(i.Name))))
                .OrderByDescending(i=>i.IsDirectory).ThenBy(i=>i.Name,StringComparer.CurrentCultureIgnoreCase)
                .Select(i=>new FileRowViewModel(i,true,_settings.HideFileExtensions)).ToArray();
            var visible=Files.Items.OfType<FileRowViewModel>().ToArray();
            var retained=visible.Where(r=>selected.Contains(r.Path)).ToArray();
            if(Files.SelectionMode==SelectionMode.Single)Files.SelectedItem=retained.FirstOrDefault();
            else foreach(var row in retained)Files.SelectedItems.Add(row);
            if(pending.Length>0)ReportVisibleSelection();
            StatusLine.Text=$"{Files.Items.Count:N0} {L("Items")}";
            ScopeLabel.Text=_searching?L("Search results"):_session.CurrentFolder;
        }finally{_sync=false;}
        UpdateAccept();
    }
    private async Task SearchAsync()
    {
        string query=SearchBox.Text.Trim(),folder=_session.CurrentFolder;
        if(query.Length==0){await NavigateAsync(folder,false);return;}
        if(folder.Length==0||query.Length>1024||_accepting||!await _diskSlot.WaitAsync(0))return;
        using var cts=CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);cts.CancelAfter(TimeSpan.FromMinutes(2));_work=cts;
        Task<ScopedFolderSearch.Result>? read=null;_loading=true;UpdateAccept();StatusLine.Text=L("Searching in {0}…",Caption(folder));
        try{
            bool showHidden=HiddenToggle.IsChecked==true;
            read=Task.Run(()=>ScopedFolderSearch.RunAsync(LocalFileProvider.Shared,folder,query,showHidden,cts.Token),cts.Token);
            var result=await read.WaitAsync(cts.Token);
            if(_closed)return;
            _session.ClearChoice();_items=result.Items;_searching=true;ShowRows(false);
            if(!result.Complete)StatusLine.Text+=" · "+L("Incomplete result");
        }catch(Exception e)when(e is not OutOfMemoryException){if(!_closed)StatusLine.Text=L("Search did not finish");}
        finally{_loading=false;if(ReferenceEquals(_work,cts))_work=null;ReleaseWhenDone(_diskSlot,read);UpdateAccept();}
    }
    private async Task ActivateSelectionAsync()
    {
        if(IsBusy)return;
        if(Files.SelectedItem is FileRowViewModel {IsDirectory:true} row)await NavigateAsync(row.Path);
        else await AcceptAsync();
    }
    private void UpdateAccept()
    {
        if(!IsInitialized)return;
        AcceptButton.IsEnabled=_contractReady&&!_externalBusy&&!_accepting&&!_loading&&_session.CanAccept;
        Files.IsEnabled=!_accepting&&!_loading;
        NameBox.IsEnabled=!_accepting;TypeBox.IsEnabled=!_accepting&&!_externalBusy;
        HiddenToggle.IsEnabled=!_accepting;ViewMode.IsEnabled=!_accepting;
        PlacesTree.IsEnabled=!_accepting;
    }
    private async Task AcceptAsync()
    {
        if(!AcceptButton.IsEnabled||_closed)return;
        _accepting=true;UpdateAccept();
        try{
            var selection=Files.SelectedItems.OfType<FileRowViewModel>().Select(r=>r.Path).ToArray();
            var prepared=await Task.Run(()=>{
                var action=_session.Prepare(selection);
                return (Action:action,Verdict:action.Kind==FileDialogActionKind.Accept?_session.Validate(action.Paths):null);
            }).WaitAsync(TimeSpan.FromSeconds(5),_lifetime.Token);
            if(_closed)return;
            _accepting=false;
            switch(prepared.Action.Kind)
            {
                case FileDialogActionKind.Navigate:await NavigateAsync(prepared.Action.Folder);break;
                case FileDialogActionKind.Filter:
                    if(prepared.Action.Folder.Length==0||await NavigateAsync(prepared.Action.Folder))_session.ApplyTypedPattern(prepared.Action.Pattern);
                    break;
                case FileDialogActionKind.Accept:
                    if(prepared.Verdict is {IsAccept:true} verdict)
                    {
                        if(NativeDialogRules.HandBackProblem(verdict.Paths) is {} problem){StatusLine.Text=problem;break;}
                        _accepting=true;_result.TrySetResult(_session.Accepted(verdict.Paths));
                    }
                    else StatusLine.Text=prepared.Verdict?.Message??L("Choose a file or folder");
                    break;
            }
        }catch(TimeoutException){_result.TrySetResult(FileDialogResult.Failed("The filesystem did not answer in time."));}
        catch(OperationCanceledException){}
        catch(Exception e){StatusLine.Text=e.Message;}
        finally{if(!_result.Task.IsCompleted)_accepting=false;UpdateAccept();}
    }
    private async Task NewFolderAsync()
    {
        if(IsBusy||_session.CurrentFolder.Length==0)return;
        // Creation is an explicit ordinary filesystem operation; no save target is
        // ever pre-created or overwritten by the picker.
        var dialog=new Window{Title=L("New Folder"),Owner=this,Width=360,SizeToContent=SizeToContent.Height,WindowStartupLocation=WindowStartupLocation.CenterOwner,ShowInTaskbar=false,ResizeMode=ResizeMode.NoResize};
        var name=new TextBox{Margin=new Thickness(0,0,0,8)};
        var ok=new Button{Content=L("Create"),IsDefault=true,MinWidth=92};
        var panel=new StackPanel{Margin=new Thickness(16),Children={name,ok}};dialog.Content=panel;
        ok.Click+=(_,_)=>dialog.DialogResult=true;
        if(dialog.ShowDialog()!=true)return;
        string folder=name.Text.Trim();
        if(folder.Length==0||folder is "." or ".."||folder.EndsWith('.')||folder.EndsWith(' ')||folder.IndexOfAny(Path.GetInvalidFileNameChars())>=0){StatusLine.Text=L("Invalid name");return;}
        string target=Path.Combine(_session.CurrentFolder,folder);
        try{
            await Task.Run(()=>{if(File.Exists(target)||Directory.Exists(target))throw new IOException(L("Already exists"));Directory.CreateDirectory(target);}).WaitAsync(TimeSpan.FromSeconds(5),_lifetime.Token);
            await NavigateAsync(_session.CurrentFolder,false);
        }catch(Exception e){StatusLine.Text=e.Message;}
    }
}
