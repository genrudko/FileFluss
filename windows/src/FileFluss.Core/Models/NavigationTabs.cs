// FileFluss Windows fork — GPL-3.0-or-later.
using System.Text.Json.Serialization;

namespace FileFluss.Core.Models;

/// <summary>A tab owns navigation state only, not a provider, watcher, listing or task.</summary>
public sealed record NavigationTabState
{
    public PanelLocation Location { get; init; } = PanelLocation.Local(string.Empty);
    public List<PanelLocation> History { get; init; } = [];
    public int HistoryIndex { get; init; }
    public SortField SortField { get; init; } = SortField.Name;
    public bool SortAscending { get; init; } = true;
    public FileListViewMode ViewMode { get; init; } = FileListViewMode.List;
    public bool ShowHiddenFiles { get; init; }
    public FileColumnProfile? LocalColumnProfile { get; init; }
    public FileColumnProfile? RemoteColumnProfile { get; init; }
    public SortField? GroupField { get; init; }
    public bool GroupAscending { get; init; } = true;
    public string TitleHint { get; init; } = string.Empty;

    // Restore these while switching tabs, but do not retain selections/search text on disk.
    [JsonIgnore] public string FilterText { get; init; } = string.Empty;
    [JsonIgnore] public bool FilterVisible { get; init; }
    [JsonIgnore] public List<string> SelectedNames { get; init; } = [];

    public const int MaxHistory = 256;

    public static NavigationTabState At(PanelLocation location, SortField sort, bool ascending,
        FileListViewMode viewMode, bool hidden)
        => new() { Location = location, History = [location], SortField = sort,
            SortAscending = ascending, ViewMode = viewMode, ShowHiddenFiles = hidden };

    public NavigationTabState Normalize(PanelLocation fallback, Func<PanelLocation, bool> available)
    {
        bool Valid(PanelLocation? location) => IsValidLocation(location) && available(location!);
        var location = Valid(Location) ? Location : fallback;
        var history = new List<PanelLocation>();
        int index = -1;
        if (History is not null && HistoryIndex >= 0 && HistoryIndex < History.Count
            && History[HistoryIndex] == location)
        {
            // Keep the current position when bounding a long or malformed saved history.
            int start = Math.Max(0, HistoryIndex - MaxHistory / 2);
            start = Math.Min(start, Math.Max(0, History.Count - MaxHistory));
            int end = Math.Min(History.Count, start + MaxHistory);
            for (int i = start; i < end; i++)
            {
                if (!Valid(History[i])) continue;
                if (i == HistoryIndex) index = history.Count;
                history.Add(History[i]);
            }
        }
        if (index < 0)
        {
            history = [location];
            index = 0;
        }
        return this with {
            Location = location, History = history, HistoryIndex = index,
            SortField = Enum.IsDefined(SortField) ? SortField : SortField.Name,
            ViewMode = Enum.IsDefined(ViewMode) ? ViewMode : FileListViewMode.List,
            LocalColumnProfile = LocalColumnProfile?.Normalize(), RemoteColumnProfile = RemoteColumnProfile?.Normalize(),
            GroupField = GroupField is { } group && Enum.IsDefined(group) ? group : null,
            TitleHint = location == Location ? TitleHint ?? string.Empty : string.Empty,
            FilterText = FilterText ?? string.Empty, SelectedNames = SelectedNames ?? []
        };
    }

    private static bool IsValidLocation(PanelLocation? location)
        => location is { Path: not null } && location.Kind switch {
            "local" => location.AccountId is null && (location.Path.Length == 0 || System.IO.Path.IsPathFullyQualified(location.Path)),
            "cloud" => location.AccountId is { } id && id != Guid.Empty,
            "offline-drive" => !string.IsNullOrEmpty(location.DriveId),
            "portable-device" => location.AccountId is null && location.DriveId?.StartsWith("wpd:", StringComparison.Ordinal) == true && location.Path.StartsWith('/'),
            "archive" => !string.IsNullOrEmpty(location.ArchivePath),
            _ => false
        };

    /// <summary>Archives are session resources: as in legacy startup, remember the containing folder.</summary>
    public NavigationTabState ForPersistence()
    {
        static PanelLocation Remember(PanelLocation l) => l.ArchiveContainer ?? l;
        return this with {
            Location = Remember(Location),
            History = History.Select(Remember).ToList(),
            TitleHint = Location.IsArchive ? string.Empty : TitleHint,
            FilterText = string.Empty, FilterVisible = false, SelectedNames = []
        };
    }
}

public sealed record NavigationTabLayout
{
    public const int MaxTabs = 64;
    public List<NavigationTabState> Tabs { get; init; } = [];
    public int ActiveIndex { get; init; }

    public NavigationTabLayout Normalize(NavigationTabState fallback, Func<PanelLocation, bool> available)
    {
        var tabs = (Tabs ?? []).Take(MaxTabs)
            .Select(t => (t ?? fallback).Normalize(fallback.Location, available)).ToList();
        if (tabs.Count == 0) tabs.Add(fallback);
        return new NavigationTabLayout { Tabs = tabs, ActiveIndex = Math.Clamp(ActiveIndex, 0, tabs.Count - 1) };
    }

    public static int Cycle(int index, int count, int direction)
        => count <= 0 ? 0 : (index + (direction < 0 ? -1 : 1) + count) % count;

    public static int AfterRemoval(int removed, int active, int countBefore)
        => countBefore <= 1 ? 0 : removed == active ? Math.Min(removed, countBefore - 2)
            : active - (removed < active ? 1 : 0);

    public static int DropIndex(int source, int target, bool after)
        => target + (after ? 1 : 0) - (source < target + (after ? 1 : 0) ? 1 : 0);
}
