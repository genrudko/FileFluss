// FileFluss Windows fork — GPL-3.0-or-later.
using System.Collections.ObjectModel;
using System.IO;
using FileFluss.App.Mvvm;
using FileFluss.App.Services;
using FileFluss.Core.Models;
using static FileFluss.Core.Localization;

namespace FileFluss.App.ViewModels;

/// <summary>Inactive tabs retain small snapshots only. No panel or provider is created per tab.</summary>
public sealed class NavigationTab : Observable
{
    internal NavigationTab(NavigationTabState state, string title)
    {
        State = state;
        _title = title;
    }

    internal NavigationTabState State { get; set; }
    private string _title;
    private bool _isActive;

    public string Title { get => _title; internal set => Set(ref _title, value); }
    public bool IsActive { get => _isActive; internal set => Set(ref _isActive, value); }
    public string Path => State.Location.Path;
    public bool IsCloud => State.Location.IsCloud;

    internal void Update(NavigationTabState state, string title)
    {
        State = state;
        Title = title;
        OnPropertyChanged(nameof(Path));
        OnPropertyChanged(nameof(IsCloud));
    }
}

public sealed partial class PanelViewModel
{
    public ObservableCollection<NavigationTab> Tabs { get; } = [];
    private NavigationTab _activeTab = null!;
    private bool _deferredStartupTab;
    private int _navigationRevision;

    public NavigationTab ActiveTab => _activeTab;
    internal int NavigationRevision => _navigationRevision;
    public bool CanAddTab => Tabs.Count < NavigationTabLayout.MaxTabs;
    public bool CanCloseTab => Tabs.Count > 1;
    public bool UsesRestoredTabLayout { get; private set; }

    private PanelLocation HomeLocation => PanelLocation.Local(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

    private void InitializeTabs()
    {
        _activeTab = MakeTab(CaptureTab());
        _activeTab.IsActive = true;
        Tabs.Add(_activeTab);
        Tabs.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(CanAddTab));
            OnPropertyChanged(nameof(CanCloseTab));
        };
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(Title) or nameof(Location) or nameof(Account) or "")
                UpdateActiveTabTitle();
        };
    }

    private NavigationTabState CaptureTab() => new()
    {
        Location = _location,
        History = _history.Count == 0 ? [_location] : [.. _history],
        HistoryIndex = Math.Max(0, _historyIndex),
        SortField = _sortField, SortAscending = _sortAscending, ViewMode = _viewMode,
        ShowHiddenFiles = _showHiddenFiles, TitleHint = Title,
        LocalColumnProfile = _localColumns, RemoteColumnProfile = _remoteColumns,
        GroupField=_groupField, GroupAscending=_groupAscending,
        FilterText = _filterText, FilterVisible = _isFilterVisible,
        SelectedNames = _selection.Select(r => r.Name).Take(256).ToList()
    };

    // Never ask an inactive source for a label: even a volume label on a sleeping
    // network drive can incur I/O. Use a saved caption or the account/path metadata.
    private string TabTitle(NavigationTabState state)
    {
        var l = state.Location;
        if (l.IsCloud && _services.Accounts.Find(l.AccountId!.Value) is { } account)
        {
            if (l.Path == account.EffectiveRootPath || l.Path is "" or "/") return account.DisplayName;
        }
        if (!string.IsNullOrWhiteSpace(state.TitleHint)) return state.TitleHint;
        if (l.IsPortableDevice && l.Path == "/") return (_services.Hub.For(l) as FileFluss.Core.Providers.PortableDeviceFileProvider)?.Name ?? L("Portable device");
        if (l.IsArchive) return l.ArchiveName;
        if (l.IsLocal && l.Path.Length == 0) return L("This PC");
        var trimmed = l.Path.TrimEnd('/', '\\');
        int slash = Math.Max(trimmed.LastIndexOf('/'), trimmed.LastIndexOf('\\'));
        return slash + 1 < trimmed.Length ? trimmed[(slash+1)..] : l.Path;
    }

    private NavigationTab MakeTab(NavigationTabState state) => new(state, TabTitle(state));

    private void UpdateActiveTabTitle()
    {
        if (_activeTab is null) return;
        // A title change must not clone a potentially long history or selection.
        var state = _activeTab.State with { Location = _location, TitleHint = Title };
        _activeTab.Update(state, TabTitle(state));
    }

    private void SaveActiveTab()
    {
        if (_activeTab is null) return;
        var state = CaptureTab();
        _activeTab.Update(state, TabTitle(state));
    }

    private void SetActiveTab(NavigationTab tab)
    {
        if (_activeTab is not null) _activeTab.IsActive = false;
        _activeTab = tab;
        tab.IsActive = true;
        OnPropertyChanged(nameof(ActiveTab));
    }

    private bool CanRestoreLocation(PanelLocation l)
        => (l.AccountId is not { } id || _services.Accounts.Find(id) is not null)
            && (l.ArchiveAccountId is not { } archiveId || _services.Accounts.Find(archiveId) is not null)
            && (!l.IsArchive || _services.Archives.Find(l) is not null);

    private NavigationTabState FreshState(PanelLocation l)
        => NavigationTabState.At(l,_sortField,_sortAscending,_viewMode,_showHiddenFiles) with {
            LocalColumnProfile=_localColumns, RemoteColumnProfile=_remoteColumns, GroupField=_groupField, GroupAscending=_groupAscending
        };

    private Task ApplyTabAsync(NavigationTabState state, bool defer = false)
        => NavigateCoreAsync(state.Location, false, state.SelectedNames, state, defer);

    public async Task NewTabAsync(PanelLocation? location = null)
    {
        if (!CanAddTab || CloudFileExport.IsHandingOver) return;
        SaveActiveTab();
        var state = FreshState(location ?? _location);
        var tab = MakeTab(state);
        Tabs.Insert(Tabs.IndexOf(_activeTab) + 1, tab);
        SetActiveTab(tab);
        await ApplyTabAsync(state);
    }

    public async Task ActivateTabAsync(NavigationTab tab)
    {
        if (CloudFileExport.IsHandingOver || !Tabs.Contains(tab) || ReferenceEquals(tab,_activeTab)) return;
        SaveActiveTab();
        var state = tab.State.Normalize(HomeLocation, CanRestoreLocation);
        SetActiveTab(tab);
        await ApplyTabAsync(state);
    }

    public async Task CloseTabAsync(NavigationTab? tab = null)
    {
        tab ??= _activeTab;
        int index = Tabs.IndexOf(tab);
        if (!CanCloseTab || index < 0 || CloudFileExport.IsHandingOver) return;
        int oldActive = Tabs.IndexOf(_activeTab);
        int next = NavigationTabLayout.AfterRemoval(index,oldActive,Tabs.Count);
        Tabs.RemoveAt(index);
        if (ReferenceEquals(tab,_activeTab))
        {
            var target = Tabs[next];
            SetActiveTab(target);
            await ApplyTabAsync(target.State.Normalize(HomeLocation,CanRestoreLocation));
        }
    }

    public Task CycleTabsAsync(int direction)
        => Tabs.Count < 2 ? Task.CompletedTask
            : ActivateTabAsync(Tabs[NavigationTabLayout.Cycle(Tabs.IndexOf(_activeTab),Tabs.Count,direction)]);

    public void MoveTab(NavigationTab source, NavigationTab target, bool after)
    {
        int from = Tabs.IndexOf(source), to = Tabs.IndexOf(target);
        if (from < 0 || to < 0 || from == to) return;
        int index = NavigationTabLayout.DropIndex(from,to,after);
        if (index != from) Tabs.Move(from,index);
    }

    /// <summary>Snapshot at normal shutdown. Preserve the legacy startup preference for a single tab.</summary>
    public NavigationTabLayout CaptureTabLayout()
    {
        SaveActiveTab();
        return new NavigationTabLayout {
            ActiveIndex = Tabs.IndexOf(_activeTab),
            Tabs = Tabs.Select(t => t.State.ForPersistence()).ToList()
        }.Normalize(FreshState(HomeLocation), CanRestoreLocation);
    }

    public async Task RestoreTabsAtStartupAsync(NavigationTabLayout layout, Task? indexReady)
    {
        UsesRestoredTabLayout = true;
        var normalized = layout.Normalize(FreshState(HomeLocation),CanRestoreLocation);
        var state = normalized.Tabs[normalized.ActiveIndex];
        int revision = _navigationRevision;
        bool usable = true;
        if (state.Location.IsOfflineDrive)
        {
            if (indexReady is not null) await indexReady;
            usable = _services.Search.Drives.Find(state.Location.DriveId!) is not null;
        }
        else if (state.Location.IsLocal && state.Location.Path.Length > 0)
            usable = await Task.Run(() => Directory.Exists(state.Location.Path));
        // A user navigation during the existence check wins over saved startup state.
        if (revision != _navigationRevision) return;
        if (!usable)
        {
            state = FreshState(HomeLocation);
            normalized.Tabs[normalized.ActiveIndex] = state;
        }
        Tabs.Clear();
        foreach (var item in normalized.Tabs) Tabs.Add(MakeTab(item));
        SetActiveTab(Tabs[normalized.ActiveIndex]);
        await ApplyTabAsync(state, defer: state.Location.IsCloud);
    }

    public async Task RestoreWorkspaceTabsAsync(NavigationTabLayout layout)
    {
        var normalized=layout.Normalize(FreshState(HomeLocation),CanRestoreLocation);
        var state=normalized.Tabs[normalized.ActiveIndex];
        int revision=_navigationRevision;
        if(state.Location.IsLocal && state.Location.Path.Length>0 && !await Task.Run(()=>Directory.Exists(state.Location.Path)))
        {state=FreshState(HomeLocation);normalized.Tabs[normalized.ActiveIndex]=state;}
        if(revision!=_navigationRevision)return;
        Tabs.Clear();
        foreach(var item in normalized.Tabs)Tabs.Add(MakeTab(item));
        SetActiveTab(Tabs[normalized.ActiveIndex]);
        await ApplyTabAsync(state);
    }

    public async Task ResumeStartupTabAsync()
    {
        if (!_deferredStartupTab) return;
        _deferredStartupTab = false;
        if (!CanRestoreLocation(_location))
        {
            await ApplyTabAsync(FreshState(HomeLocation));
            return;
        }
        _provider = _services.ProviderFor(_location);
        OnOfflineStateChanged();
        _ = UpdateQuotaAsync();
        await LoadAsync([], quiet: false);
    }

    public async Task ForgetAccountTabsAsync(Guid id)
    {
        bool Removed(PanelLocation l) => l.AccountId == id || l.ArchiveAccountId == id;
        var home = HomeLocation;
        foreach (var tab in Tabs.Where(t => !ReferenceEquals(t,_activeTab)).ToList())
        {
            if (Removed(tab.State.Location)) Tabs.Remove(tab);
            else
            {
                var state = tab.State.Normalize(home,l => !Removed(l) && CanRestoreLocation(l));
                tab.Update(state,TabTitle(state));
            }
        }
        if (Removed(_location))
            await ApplyTabAsync(FreshState(home));
        else
        {
            var state = CaptureTab().Normalize(home,l => !Removed(l) && CanRestoreLocation(l));
            _history.Clear();
            _history.AddRange(state.History);
            _historyIndex = state.HistoryIndex;
            OnPropertyChanged(nameof(CanGoBack));
            OnPropertyChanged(nameof(CanGoForward));
        }
    }

    /// <summary>Restore a tab's options without sorting the outgoing rows or saving its
    /// filter into the other tab. The normal navigation path owns the only active load.</summary>
    private void RestoreTabOptions(NavigationTabState state)
    {
        _history.Clear();
        _history.AddRange(state.History);
        _historyIndex = state.HistoryIndex;
        _sortField = state.SortField;
        _sortAscending = state.SortAscending;
        _showHiddenFiles = state.ShowHiddenFiles;
        _viewMode = state.ViewMode;
        _localColumns=state.LocalColumnProfile?.Normalize();
        _remoteColumns=state.RemoteColumnProfile?.Normalize();
        _groupField=state.GroupField;
        _groupAscending=state.GroupAscending;
        _filterText = state.FilterText;
        _isFilterVisible = state.FilterVisible;
        OnPropertyChanged(nameof(SortField));
        OnPropertyChanged(nameof(SortAscending));
        OnPropertyChanged(nameof(ShowHiddenFiles));
        OnPropertyChanged(nameof(ViewMode));
        OnPropertyChanged(nameof(ColumnProfile));
        OnPropertyChanged(nameof(GroupField));
        OnPropertyChanged(nameof(GroupAscending));
        OnPropertyChanged(nameof(IsGallery));
        OnPropertyChanged(nameof(FilterText));
        OnPropertyChanged(nameof(IsFilterVisible));
    }
}
