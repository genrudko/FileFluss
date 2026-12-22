// FileFluss Windows fork — GPL-3.0-or-later.
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
using System.Collections.ObjectModel;
using FileFluss.App.ViewModels;
using FileFluss.App.Views.Dialogs;
using FileFluss.Core.Models;
using FileFluss.Core.Search;
using FileFluss.Core.Providers;
using FileFluss.Core.Services;
using FileFluss.Core.Formatting;
using FileFluss.Native;
using static FileFluss.Core.Localization;

namespace FileFluss.App.Views.Search;

public sealed class AdvancedSearchWindow:Window
{
    private readonly MainViewModel _main;
    private readonly TextBox _name=new(),_extensions=new(),_min=new(),_max=new(),_propertyText=new(),_tag=new(),_content=new(),_exclude=new();
    private readonly ComboBox _mode=new(),_type=new(),_property=new(),_saved=new(),_dateField=new();
    private readonly LocalizedDatePicker _after=new(),_before=new();
    private readonly CheckBox _recursive=new(){Content=L("Include subfolders"),IsChecked=true},
        _live=new(){Content=L("Live traversal of remote sources")},_remoteContent=new(){Content=L("Read small remote text files")};
    private readonly ListBox _sources=new(){SelectionMode=SelectionMode.Multiple,MaxHeight=145};
    private readonly ObservableCollection<Hit> _hits=[];
    private readonly Preview.FilePreviewControl _preview=new();
    private readonly DataGrid _results=new(){AutoGenerateColumns=false,IsReadOnly=true,CanUserAddRows=false,EnableRowVirtualization=true};
    private readonly TextBlock _status=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(4)};
    private readonly Button _start=new(){Content=L("Search"),MinWidth=100,Margin=new Thickness(4)},
        _cancel=new(){Content=L("Cancel"),IsEnabled=false,Margin=new Thickness(4)};
    private CancellationTokenSource? _work;
    private bool _closed;
    private long _remoteBudget;
    private bool _contentIncomplete;
    private readonly DataGridTextColumn _resultDate=new();
    private const int HitLimit=10000;
    private sealed record SourceChoice(AdvancedSearchSource Source,string Caption)
    {public override string ToString()=>Caption;}
    private sealed record Option<T>(string Label,T Value){public override string ToString()=>Label;}
    private sealed record Hit(SearchResultItem Result,string Source,string Name,string Path,long? Bytes,string Date,string Property,string Tags,string Origin,DateTimeOffset? DateValue)
    {public string SizeText=>Bytes is {} n&&n>=0?ByteFormatter.Format(n):"--";}

    public AdvancedSearchWindow(MainViewModel main)
    {
        _main=main;Owner=main.Shell.Window;
        System.Windows.Automation.AutomationProperties.SetAutomationId(_name,"AdvancedSearchName");
        System.Windows.Automation.AutomationProperties.SetAutomationId(_after,"AdvancedSearchDateFrom");
        System.Windows.Automation.AutomationProperties.SetAutomationId(_before,"AdvancedSearchDateTo");
        System.Windows.Automation.AutomationProperties.SetAutomationId(_start,"AdvancedSearchStart");
        System.Windows.Automation.AutomationProperties.SetAutomationId(_results,"AdvancedSearchResults");
        System.Windows.Automation.AutomationProperties.SetAutomationId(_status,"AdvancedSearchStatus");Title=L("Advanced search");Width=1060;Height=740;MinWidth=780;MinHeight=560;
        ShowInTaskbar=false;WindowStartupLocation=WindowStartupLocation.CenterOwner;
        var root=new Grid{Margin=new Thickness(12)};
        root.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(310),MinWidth=260});
        root.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
        var fields=new StackPanel{Margin=new Thickness(0,0,10,0)};
        void Field(string title,FrameworkElement control)
        {fields.Children.Add(new TextBlock{Text=L(title),Margin=new Thickness(0,5,0,2)});fields.Children.Add(control);}
        foreach(var value in Enum.GetValues<SearchNameMode>())_mode.Items.Add(new Option<SearchNameMode>(L(value switch{
            SearchNameMode.Mask=>"File mask",SearchNameMode.Regex=>"Regular expression",_=>"Contains"}),value));
        foreach(var value in Enum.GetValues<SearchItemType>())_type.Items.Add(new Option<SearchItemType>(L(value switch{SearchItemType.Files=>"Files",SearchItemType.Folders=>"Folders",_=>"All"}),value));
        _mode.SelectedIndex=_type.SelectedIndex=0;
        Field("Name",_name);Field("Match",_mode);Field("Type",_type);Field("File extensions",_extensions);
        var sizes=new Grid();sizes.ColumnDefinitions.Add(new ColumnDefinition());sizes.ColumnDefinitions.Add(new ColumnDefinition());
        _min.ToolTip=L("Minimum bytes");_max.ToolTip=L("Maximum bytes");Grid.SetColumn(_max,1);sizes.Children.Add(_min);sizes.Children.Add(_max);
        Field("Size range (bytes)",sizes);
        foreach(var field in new[]{FileListColumn.DateModified,FileListColumn.DateCreated,FileListColumn.DateAccessed})
            _dateField.Items.Add(new Option<FileListColumn>(FileListColumns.Title(field),field));
        _dateField.SelectedIndex=0;
        Field("Date field",_dateField);Field("Date from",_after);Field("Date to",_before);
        _property.Items.Add(new Option<FileListColumn?>(L("None"),null));
        foreach(var d in FileListColumns.Catalog)_property.Items.Add(new Option<FileListColumn?>(L(d.TitleKey),d.Id));_property.SelectedIndex=0;
        Field("Property",_property);Field("Property contains",_propertyText);
        Field("Tags",_tag);Field("Text content",_content);Field("Exclude masks",_exclude);
        fields.Children.Add(_recursive);fields.Children.Add(_live);fields.Children.Add(_remoteContent);
        Field("Sources",_sources);
        var sourceButtons=new WrapPanel();
        var all=new Button{Content=L("All"),Margin=new Thickness(2)};all.Click+=(_,_)=>_sources.SelectAll();
        var current=new Button{Content=L("Current folder"),Margin=new Thickness(2)};current.Click+=(_,_)=>{_sources.UnselectAll();var currentFolder=_sources.Items.OfType<SourceChoice>().FirstOrDefault(c=>c.Source.Location==_main.ActivePanel.Location);if(currentFolder is not null)_sources.SelectedItem=currentFolder;_recursive.IsChecked=false;};
        sourceButtons.Children.Add(all);sourceButtons.Children.Add(current);fields.Children.Add(sourceButtons);
        PopulateSources();
        Field("Saved searches",_saved);
        var presetBar=new WrapPanel();var save=new Button{Content=L("Save"),Margin=new Thickness(2)};var load=new Button{Content=L("Open"),Margin=new Thickness(2)};var remove=new Button{Content=L("Remove"),Margin=new Thickness(2)};
        presetBar.Children.Add(save);presetBar.Children.Add(load);presetBar.Children.Add(remove);fields.Children.Add(presetBar);
        save.Click+=(_,_)=>SavePreset();load.Click+=(_,_)=>LoadPreset();remove.Click+=(_,_)=>RemovePreset();RefreshPresets();
        var scroll=new ScrollViewer{Content=fields,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};root.Children.Add(scroll);
        var right=new DockPanel();Grid.SetColumn(right,1);root.Children.Add(right);
        var top=new WrapPanel();top.Children.Add(_start);top.Children.Add(_cancel);
        var open=new Button{Content=L("Open in New Tab"),Margin=new Thickness(4)};open.Click+=async (_,_)=>await OpenAsync();
        var copy=new Button{Content=L("Copy Path"),Margin=new Thickness(4)};copy.Click+=(_,_)=>{if(_results.SelectedItem is Hit hit)Clipboard.SetText(hit.Path);};
        top.Children.Add(open);top.Children.Add(copy);DockPanel.SetDock(top,Dock.Top);right.Children.Add(top);
        DockPanel.SetDock(_status,Dock.Bottom);right.Children.Add(_status);
        foreach(var (label,property,width) in new[]{("Name","Name",170),("Source","Source",120),("Full path","Path",230),("Size","Bytes",100),("Date Modified","Date",140),("Property","Property",130),("Tags","Tags",120),("Origin","Origin",110)})
        {
            var column=property=="Date"?_resultDate:new DataGridTextColumn();
            column.Header=L(label);column.Binding=new Binding(property=="Bytes"?"SizeText":property);
            column.SortMemberPath=property=="Date"?"DateValue":property;column.Width=width;
            _results.Columns.Add(column);
        }
        _results.ItemsSource=_hits;_results.MouseDoubleClick+=async (_,_)=>await OpenAsync();
        var group=new Button{Content=L("Group by"),Margin=new Thickness(4)};top.Children.Add(group);
        group.Click+=(_,_)=>{
            var view=CollectionViewSource.GetDefaultView(_hits);var menu=new ContextMenu{PlacementTarget=group};
            foreach(var (label,prop) in new[]{("None",""),("Source","Source"),("Tags","Tags"),("Date Modified","Date")})
                menu.Items.Add(ContextMenus.Item(prop=="Date"?_resultDate.Header.ToString()!:L(label),null,null,()=>{view.GroupDescriptions.Clear();if(prop.Length>0)view.GroupDescriptions.Add(new PropertyGroupDescription(prop));}));
            group.ContextMenu=menu;menu.IsOpen=true;
        };
        var previewButton=new Button{Content=L("Preview pane"),Margin=new Thickness(4)};top.Children.Add(previewButton);
        var previewHost=new Border{Child=_preview,Width=280,Visibility=Visibility.Collapsed,Margin=new Thickness(8,0,0,0)};
        DockPanel.SetDock(previewHost,Dock.Right);right.Children.Add(previewHost);
        void PreviewSelection()
        {
            if(previewHost.Visibility!=Visibility.Visible)return;
            if(_results.SelectedItem is not Hit hit){_preview.ShowItem(null,false,true,null);return;}
            var r=hit.Result;
            FileProvider? provider=r.Kind==SearchResultKind.Local?LocalFileProvider.Shared:r.AccountId is {} id?_main.Services.Accounts.ProviderFor(id):null;
            bool offline=r.IsOffline||provider is null;
            _preview.ShowItem(provider,r.Kind==SearchResultKind.Local,offline,new FileRowViewModel(r.Item,r.Kind==SearchResultKind.Local,false));
        }
        previewButton.Click+=(_,_)=>{previewHost.Visibility=previewHost.Visibility==Visibility.Visible?Visibility.Collapsed:Visibility.Visible;if(previewHost.Visibility==Visibility.Visible)PreviewSelection();else _preview.ShowItem(null,false,true,null);};
        _results.SelectionChanged+=(_,_)=>PreviewSelection();
        var copyFiles=new Button{Content=L("Copy or move files"),Margin=new Thickness(4)};top.Children.Add(copyFiles);
        copyFiles.Click+=async (_,_)=>{
            if(_results.SelectedItem is not Hit hit||hit.Result.IsOffline)return;
            var r=hit.Result;
            FileProvider? provider=r.Kind==SearchResultKind.Local?LocalFileProvider.Shared:r.AccountId is {} id?_main.Services.Accounts.ProviderFor(id):null;
            if(provider is null)return;
            try{
                var current=await Task.Run(()=>provider.GetFileMetadataAsync(r.Path));
                var target=_main.SinglePaneMode?_main.ActivePanel.Location:_main.OtherPanel.Location;
                var prepare=new TransferPreparationWindow(_main,provider,[current],target,false){Owner=this};
                if(prepare.ShowDialog()==true&&prepare.Result is {} job)
                    await _main.TransferAsync(provider,[current],job.Destination,job.IsMove,_main.ActivePanel.Side,job.Options,job.PreserveDates,true);
            }catch(Exception e){MessageDialog.Error(this,L("Copy or move files"),e.Message);}
        };
        right.Children.Add(_results);Content=root;
        _start.Click+=async (_,_)=>await SearchAsync();
        _cancel.Click+=(_,_)=>_work?.Cancel();
        Closed+=(_,_)=>{_closed=true;_work?.Cancel();_preview.Dispose();};
    }

    private void PopulateSources()
    {
        var active=_main.ActivePanel.Location;
        void Add(AdvancedSearchSource source)
        {
            if(_sources.Items.OfType<SourceChoice>().Any(c=>c.Source.Location==source.Location))return;
            _sources.Items.Add(new SourceChoice(source,source.Name+" · "+source.Location.Path));
        }
        if(!active.IsArchive&&active.Path.Length>0)Add(new(L("Current folder"),active));
        foreach(var drive in _main.Services.Search.Drives.Drives)
            if(drive.IsOnline&&drive.RootPath is {} root)Add(new(drive.DisplayName,PanelLocation.Local(root),drive.Id));
            else if(drive.IsIndexed)Add(new(drive.DisplayName,PanelLocation.OfflineDrive(drive.Id,"/"),drive.Id));
        foreach(var account in _main.Services.Accounts.Accounts)Add(new(account.DisplayName,PanelLocation.Cloud(account.Id,account.EffectiveRootPath)));
        if(_sources.Items.Count>0)_sources.SelectedIndex=0;
    }
    private AdvancedSearchCriteria Criteria()
    {
        long? Number(TextBox field)=>string.IsNullOrWhiteSpace(field.Text)?null:long.TryParse(field.Text,out long n)?n:throw new ArgumentException(L("Invalid number."));
        return new(){Name=_name.Text,Mode=((Option<SearchNameMode>)_mode.SelectedItem).Value,Type=((Option<SearchItemType>)_type.SelectedItem).Value,
            Extensions=_extensions.Text,MinBytes=Number(_min),MaxBytes=Number(_max),
            DateField=((Option<FileListColumn>)_dateField.SelectedItem).Value,
            ModifiedAfter=_after.SelectedDate is {} a?new DateTimeOffset(a):null,
            ModifiedBefore=_before.SelectedDate is {} b?new DateTimeOffset(b.Date.AddTicks(TimeSpan.TicksPerDay-1)):null,
            Property=((Option<FileListColumn?>)_property.SelectedItem).Value,PropertyText=_propertyText.Text,Tag=_tag.Text,Content=_content.Text,
            Exclusions=_exclude.Text,Recursive=_recursive.IsChecked==true,Live=_live.IsChecked==true,RemoteContent=_remoteContent.IsChecked==true};
    }
    private AdvancedSearchSource[] Sources()=>_sources.SelectedItems.OfType<SourceChoice>().Select(s=>s.Source).ToArray();

    private async Task SearchAsync()
    {
        if(_work is not null)return;
        AdvancedSearchCriteria criteria;AdvancedSearchMatcher matcher;var sources=Sources();
        try{criteria=Criteria();matcher=new(criteria);if(sources.Length==0)throw new ArgumentException(L("Choose search sources."));}
        catch(Exception e){_status.Text=e.Message;return;}
        if(criteria.Live&&sources.Any(s=>s.Location.IsCloud)&&!MessageDialog.Confirm(this,L("Advanced search"),
            L("Live search lists remote folders. The search is limited and can be canceled."),L("Search")))return;
        if(criteria.RemoteContent&&!string.IsNullOrWhiteSpace(criteria.Content)&&!MessageDialog.Confirm(this,L("Advanced search"),
            L("Read small remote text files? Total downloaded content is limited to 16 MB."),L("Search")))return;
        using var cts=new CancellationTokenSource(TimeSpan.FromMinutes(5));_work=cts;_start.IsEnabled=false;_cancel.IsEnabled=true;_hits.Clear();_remoteBudget=16L*1024*1024;_contentIncomplete=false;
        _resultDate.Header=FileListColumns.Title(criteria.DateField);
        var history=(_main.Services.Settings.SearchHistory??[]).Where(h=>h.Criteria!=criteria).Prepend(new AdvancedSearchPreset(criteria.Name,criteria,sources)).Take(20).ToList();
        _main.Services.Settings.SearchHistory=history;
        long examined=0;int errors=0;bool limited=false;
        try
        {
            var snapshots=sources.Select(source=>(Source:source,Provider:_main.Services.ProviderFor(source.Location),
                Account:source.Location.AccountId is {} id?_main.Services.Accounts.Find(id):null,
                Indexed:source.IndexDriveId is {} indexId&&_main.Services.Search.Drives.Drives.Any(d=>d.Id==indexId&&d.IsIndexed))).ToList();
            await Task.Run(async ()=>{
                var seen=new HashSet<string>(StringComparer.Ordinal);
                var batch=new List<Hit>();
                foreach(var snapshot in snapshots)
                {
                    var source=snapshot.Source;
                    cts.Token.ThrowIfCancellationRequested();
                    var location=source.Location;
                    var provider=snapshot.Provider;
                    var account=snapshot.Account;
                    bool local=location.IsLocal;
                    bool offline=location.IsOfflineDrive||account?.IsEffectivelyOffline==true||location.IsCloud&&provider is null;
                    async Task Visit(CloudFileItem item,bool cached)
                    {
                        cts.Token.ThrowIfCancellationRequested();
                        if(!matcher.MatchesBasic(item))return;
                        if(!criteria.Recursive&&!(provider?.NameComparer??StringComparer.Ordinal).Equals(provider?.GetParentPath(item.Path)??Core.IO.CloudPath.Parent(item.Path),location.Path))return;
                        var key=location.Kind+":"+location.AccountId+":"+location.DriveId+":"+(local||provider?.IsCaseSensitive==false?item.Path.ToUpperInvariant():item.Path);
                        if(seen.Contains(key))return;
                        FilePropertyValue property=criteria.Property is {} column?FileProperties.FromItem(item,column):FilePropertyValue.Missing;
                        if(criteria.Property is {} field&&!property.IsKnown&&local&&!cached&&!string.IsNullOrWhiteSpace(criteria.PropertyText))
                            property=ShellMetadata.Read(item,[field],cts.Token).GetValueOrDefault(field,FilePropertyValue.Missing);
                        var scope=TagScope.For(provider);
                        if(scope is null&&account is not null)scope=TagScope.Account(account.Id,account.ProviderType.HasLastingItemIds());
                        var tags=scope is null?FileTags.None:_main.Services.Tags.Tags(scope,item.Path);
                        if(criteria.Property==FileListColumn.Tags)property=new FilePropertyValue(string.Join(", ",tags.Select(t=>t.Name)));
                        if(!matcher.MatchesExtra(property,tags))return;
                        if(!string.IsNullOrWhiteSpace(criteria.Content)&&!await ContentMatchesAsync(provider,item,criteria,offline,cts.Token))return;
                        if(seen.Count>=HitLimit){limited=true;return;}
                        seen.Add(key);
                        var result=local?SearchResultItem.Local(item,source.Name):location.IsOfflineDrive
                            ?SearchResultItem.Offline(item,OfflineSourceKind.Drive,location.DriveId!,source.Name)
                            :offline?SearchResultItem.Offline(item,OfflineSourceKind.Cloud,SearchIndex.SourceIdFor(location.AccountId!.Value),source.Name)
                            :SearchResultItem.Cloud(item,location.AccountId!.Value,source.Name,account?.ProviderType);
                        var date=FileProperties.FromItem(item,criteria.DateField).Date;
                        batch.Add(new(result,source.Name,item.Name,item.Path,item.IsDirectory?null:item.Size,
                            date?.ToString("g",Culture)??"--",property.Text??"",string.Join(", ",tags.Select(t=>t.Name)),L(cached?"Cached":"Live"),date));
                        if(batch.Count>=64)await Flush();
                    }
                    async Task Flush()
                    {
                        if(batch.Count==0)return;
                        var rows=batch.ToArray();batch.Clear();
                        await Dispatcher.InvokeAsync(()=>{if(_closed||cts.IsCancellationRequested)return;foreach(var row in rows)_hits.Add(row);_status.Text=$"{_hits.Count:N0} · {source.Name}";});
                    }
                    int remaining=Math.Max(0,criteria.EntryLimit-(int)examined);
                    if(remaining==0){limited=true;break;}
                    try
                    {
                        if(location.IsCloud&&location.AccountId is {} cloudId)
                        {
                            var cached=criteria.Live&&!offline?[]:_main.Services.Search.Index.AdvancedCloudEntries(cloudId,location.Path,remaining);
                            if(!criteria.Live&&criteria.Recursive)limited=true;
                            foreach(var entry in cached){examined++;await Visit(entry.Item,true);}
                            if(cached.Count>=remaining)limited=true;
                            if(!offline&&provider is not null&&criteria.Mode==SearchNameMode.Contains&&criteria.Name.Length>0)
                            {
                                var found=await provider.SearchFilesAsync(criteria.Name,location.Path,cts.Token);
                                if(found is not null)foreach(var item in found.Take(Math.Max(0,criteria.EntryLimit-(int)examined)))
                                {
                                    // Some servers ignore a root constraint. Filter their results too.
                                    if(location.Path!="/"&&!item.Path.StartsWith(location.Path.TrimEnd('/')+"/",provider.IsCaseSensitive?StringComparison.Ordinal:StringComparison.OrdinalIgnoreCase))continue;
                                    examined++;await Visit(item,false);
                                }
                            }
                        }
                        else if(location.IsOfflineDrive)
                        {
                            var cached=_main.Services.Search.Index.AdvancedDriveEntries(location.DriveId!,location.Path,remaining);
                            foreach(var entry in cached){examined++;await Visit(entry.ToCloudFileItem(),true);}
                            if(cached.Count>=remaining)limited=true;
                        }
                        bool indexSufficient=local&&snapshot.Indexed&&!criteria.Live&&criteria.Recursive&&
                            criteria.DateField==FileListColumn.DateModified&&string.IsNullOrWhiteSpace(criteria.Content)&&
                            (string.IsNullOrWhiteSpace(criteria.PropertyText)||criteria.Property is FileListColumn.Name or FileListColumn.Path or FileListColumn.Size or FileListColumn.Extension or FileListColumn.DateModified or FileListColumn.Tags);
                        if(indexSufficient&&source.IndexDriveId is {} driveId)
                        {
                            var entries=_main.Services.Search.Index.AdvancedDriveEntries(driveId,"/",Math.Max(1,criteria.EntryLimit-(int)examined));
                            foreach(var entry in entries.Take(Math.Max(0,criteria.EntryLimit-(int)examined)))
                            {
                                examined++;
                                // Reject malformed relative paths rather than letting an index escape its mounted source.
                                var parts=entry.Path.Split('/',StringSplitOptions.RemoveEmptyEntries);
                                if(parts.Length==0||parts.Any(part=>part is "." or ".."||part.Contains('\\')||part.Contains(':')))continue;
                                var path=Path.GetFullPath(Path.Combine(location.Path,Path.Combine(parts)));
                                var root=Path.GetFullPath(location.Path).TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar;
                                if(!path.StartsWith(root,StringComparison.OrdinalIgnoreCase))continue;
                                await Visit(entry.ToCloudFileItem() with{Path=path,Id=path},true);
                            }
                            if(entries.Count>=criteria.EntryLimit||examined>=criteria.EntryLimit)limited=true;
                        }
                        if(provider is not null&&!offline&&!indexSufficient&&(local||criteria.Live||!criteria.Recursive))
                        {
                            remaining=Math.Max(0,criteria.EntryLimit-(int)examined);
                            if(remaining>0)
                            {
                                var result=await BoundedDirectoryWalk.WalkAsync(provider,location.Path,criteria.Recursive,remaining,matcher.Excluded,item=>Visit(item,false),cts.Token);
                                examined+=result.Examined;errors+=result.Errors;limited|=!result.Complete;
                            }
                        }
                    }
                    catch(OperationCanceledException){throw;}
                    catch(Exception){errors++;}
                    await Flush();
                    if(examined>=criteria.EntryLimit||seen.Count>=HitLimit){limited=true;break;}
                }
            },cts.Token);
            if(!_closed)_status.Text=$"{_hits.Count:N0} {L("Results")} · {examined:N0} {L("Items examined")}"+(limited||_contentIncomplete||errors>0?" · "+L("Incomplete result"):"")+(errors>0?$" ({errors})":"");
        }
        catch(OperationCanceledException){if(!_closed)_status.Text=L("Canceled");}
        catch(Exception e){if(!_closed)_status.Text=e.Message;}
        finally{_work=null;_start.IsEnabled=true;_cancel.IsEnabled=false;}
    }

    private async Task<bool> ContentMatchesAsync(FileProvider? provider,CloudFileItem item,AdvancedSearchCriteria criteria,bool offline,CancellationToken ct)
    {
        if(item.IsDirectory||item.IsSymlink||item.Role!=CloudItemRole.Normal||!new[]{"txt","log","md","csv","json","xml","yaml","yml","ini","cfg","cs","py","js","ts","html","htm","fb2"}.Contains(item.Extension,StringComparer.OrdinalIgnoreCase))return false;
        if(provider is null||offline||item.Size<0||item.Size>1024*1024){_contentIncomplete=true;return false;}
        string? staged=null,directory=null;
        try
        {
            string path=item.Path;
            if(!provider.IsLocal)
            {
                if(!criteria.RemoteContent||item.Size>512*1024||item.Size>_remoteBudget){_contentIncomplete=true;return false;}
                var limit=Math.Min(512*1024,_remoteBudget);
                var root=Path.Combine(_main.Services.DataDirectory,"search-staging");
                Directory.CreateDirectory(root);
                if((File.GetAttributes(root)&FileAttributes.ReparsePoint)!=0||!PrivateFolder.Apply(root))
                    throw new IOException(L("Cannot create a private temporary folder."));
                directory=Path.Combine(root,Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(directory);
                path=staged=await FileInspection.DownloadBoundedAsync(provider,item,directory,limit,delta=>_remoteBudget=Math.Max(0,_remoteBudget-Math.Max(0,delta)),ct);
            }
            else if(item.DownloadStatus!=CloudDownloadStatus.Local||item.NativeAttributes?.HasFlag(FileAttributes.Offline)==true){_contentIncomplete=true;return false;}
            using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
            if(stream.Length>1024*1024){_contentIncomplete=true;return false;}
            // Bound reads even if a file changes after the size check.
            var bytes=new byte[1024*1024+1];int count=0;
            while(count<bytes.Length){
                int n=await stream.ReadAsync(bytes.AsMemory(count),ct);
                if(n==0)break;count+=n;
            }
            if(count>1024*1024){_contentIncomplete=true;return false;}
            using var reader=new StreamReader(new MemoryStream(bytes,0,count,false));
            return (await reader.ReadToEndAsync(ct)).Contains(criteria.Content,StringComparison.OrdinalIgnoreCase);
        }
        catch(OperationCanceledException){throw;}
        catch(Exception){_contentIncomplete=true;return false;}
        finally{
            if(staged is not null)try{File.Delete(staged);}catch(Exception e)when(e is IOException or UnauthorizedAccessException){}
            if(directory is not null)try{Directory.Delete(directory,false);}catch(Exception e)when(e is IOException or UnauthorizedAccessException){}
        }
    }
    private async Task OpenAsync()
    {
        if(_results.SelectedItem is not Hit hit)return;
        var target=hit.Result.Navigation;
        var location=target.ToPanelLocation()??(target.DriveId is {} drive?PanelLocation.OfflineDrive(drive,target.FolderPath):null);
        if(location is null)return;
        var panel=_main.ActivePanel;
        if(!panel.CanAddTab){_status.Text=L("Too many tabs.");return;}
        await panel.NewTabAsync(location);
        if(target.SelectPath is not null)await panel.NavigateAsync(location,hit.Name);
        _main.Shell.FocusPanel(panel.Side);
    }
    private void RefreshPresets()
    {
        _saved.ItemsSource=(_main.Services.Settings.SavedSearches??[]).Concat(_main.Services.Settings.SearchHistory??[]).ToList();
        _saved.DisplayMemberPath="Name";
    }
    private void SavePreset()
    {
        try
        {
            var name=MessageDialog.Prompt(this,L("Saved searches"),L("Name"),_name.Text,L("Save"));
            if(string.IsNullOrWhiteSpace(name))return;
            var preset=new AdvancedSearchPreset(name.Trim(),Criteria(),Sources());
            _=new AdvancedSearchMatcher(preset.Criteria);
            _main.Services.Settings.SavedSearches=(_main.Services.Settings.SavedSearches??[]).Where(s=>s.Name!=preset.Name).Prepend(preset).Take(50).ToList();
            RefreshPresets();
        }
        catch(Exception e){_status.Text=e.Message;}
    }
    private void LoadPreset()
    {
        if(_saved.SelectedItem is not AdvancedSearchPreset preset)return;
        var c=preset.Criteria;
        _name.Text=c.Name;_mode.SelectedIndex=(int)c.Mode;_type.SelectedIndex=(int)c.Type;
        _extensions.Text=c.Extensions;_min.Text=c.MinBytes?.ToString()??"";_max.Text=c.MaxBytes?.ToString()??"";
        _dateField.SelectedItem=_dateField.Items.OfType<Option<FileListColumn>>().FirstOrDefault(o=>o.Value==c.DateField)??_dateField.Items[0];
        _after.SelectedDate=c.ModifiedAfter?.LocalDateTime;_before.SelectedDate=c.ModifiedBefore?.LocalDateTime;
        _property.SelectedItem=_property.Items.OfType<Option<FileListColumn?>>().FirstOrDefault(o=>o.Value==c.Property);
        _propertyText.Text=c.PropertyText;_tag.Text=c.Tag;_content.Text=c.Content;_exclude.Text=c.Exclusions;
        _recursive.IsChecked=c.Recursive;_live.IsChecked=c.Live;_remoteContent.IsChecked=c.RemoteContent;
        _sources.UnselectAll();foreach(var choice in _sources.Items.OfType<SourceChoice>())
            if(preset.Sources.Any(s=>s.Location==choice.Source.Location))_sources.SelectedItems.Add(choice);
    }
    private void RemovePreset()
    {
        if(_saved.SelectedItem is AdvancedSearchPreset p)
        {
            _main.Services.Settings.SavedSearches=(_main.Services.Settings.SavedSearches??[]).Where(s=>s!=p).ToList();
            _main.Services.Settings.SearchHistory=(_main.Services.Settings.SearchHistory??[]).Where(s=>s!=p).ToList();
            RefreshPresets();
        }
    }
}
