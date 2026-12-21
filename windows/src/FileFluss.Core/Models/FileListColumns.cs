// Copyright (C) 2026 Rana GmbH — GPLv3. See LICENSE at the repository root.
using static FileFluss.Core.Localization;

namespace FileFluss.Core.Models;

/// <summary>One shared catalogue for column chooser, sorting, grouping, search and details.
/// Missing provider properties remain missing, never fabricated as zero.</summary>
public sealed record FileColumnDefinition(FileListColumn Id, string TitleKey, SortField SortField, string CategoryKey, double DefaultWidth, string? ShellProperty);

public static class FileListColumns
{
    public static IReadOnlyList<FileColumnDefinition> Catalog { get; } =
    [
        new(FileListColumn.Name, "Name", SortField.Name, "General", 280, null),
        new(FileListColumn.DateModified, "Date Modified", SortField.Date, "General", 145, null),
        new(FileListColumn.DateCreated, "Date Created", SortField.DateCreated, "General", 145, null),
        new(FileListColumn.Size, "Size", SortField.Size, "General", 100, null),
        new(FileListColumn.Kind, "Kind", SortField.Kind, "General", 150, null),
        new(FileListColumn.Extension, "File extension", SortField.Extension, "General", 90, null),
        new(FileListColumn.Path, "Full path", SortField.Path, "General", 300, null),
        new(FileListColumn.DateAccessed, "Date Accessed", SortField.DateAccessed, "General", 145, null),
        new(FileListColumn.Attributes, "Attributes", SortField.Attributes, "General", 125, null),
        new(FileListColumn.Permissions, "Permissions", SortField.Permissions, "General", 125, null),
        new(FileListColumn.Owner, "Owner", SortField.Owner, "General", 145, "System.FileOwner"),
        new(FileListColumn.Checksum, "Checksum", SortField.Checksum, "General", 280, null),
        new(FileListColumn.Tags, "Tags", SortField.Tags, "General", 150, null),
        new(FileListColumn.Title, "Title", SortField.Title, "Documents", 200, "System.Title"),
        new(FileListColumn.Author, "Author", SortField.Author, "Documents", 170, "System.Author"),
        new(FileListColumn.Subject, "Subject", SortField.Subject, "Documents", 180, "System.Subject"),
        new(FileListColumn.Comment, "Comment", SortField.Comment, "Documents", 220, "System.Comment"),
        new(FileListColumn.PageCount, "Pages", SortField.PageCount, "Documents", 80, "System.Document.PageCount"),
        new(FileListColumn.WordCount, "Word count", SortField.WordCount, "Documents", 100, "System.Document.WordCount"),
        new(FileListColumn.Company, "Company", SortField.Company, "Documents", 160, "System.Company"),
        new(FileListColumn.Dimensions, "Dimensions", SortField.Dimensions, "Images", 125, "System.Image.Dimensions"),
        new(FileListColumn.Width, "Image width", SortField.Width, "Images", 100, "System.Image.HorizontalSize"),
        new(FileListColumn.Height, "Image height", SortField.Height, "Images", 100, "System.Image.VerticalSize"),
        new(FileListColumn.DateTaken, "Date taken", SortField.DateTaken, "Images", 145, "System.Photo.DateTaken"),
        new(FileListColumn.Camera, "Camera model", SortField.Camera, "Images", 180, "System.Photo.CameraModel"),
        new(FileListColumn.CameraMaker, "Camera maker", SortField.CameraMaker, "Images", 165, "System.Photo.CameraManufacturer"),
        new(FileListColumn.BitDepth, "Bit depth", SortField.BitDepth, "Images", 90, "System.Image.BitDepth"),
        new(FileListColumn.IsoSpeed, "ISO speed", SortField.IsoSpeed, "Images", 100, "System.Photo.ISOSpeed"),
        new(FileListColumn.FNumber, "F-number", SortField.FNumber, "Images", 100, "System.Photo.FNumber"),
        new(FileListColumn.Duration, "Duration", SortField.Duration, "Media", 115, "System.Media.Duration"),
        new(FileListColumn.Bitrate, "Bit rate", SortField.Bitrate, "Media", 110, "System.Audio.EncodingBitrate"),
        new(FileListColumn.Artist, "Artist", SortField.Artist, "Media", 175, "System.Music.Artist"),
        new(FileListColumn.Album, "Album", SortField.Album, "Media", 180, "System.Music.AlbumTitle"),
        new(FileListColumn.Genre, "Genre", SortField.Genre, "Media", 125, "System.Music.Genre"),
        new(FileListColumn.TrackNumber, "Track number", SortField.TrackNumber, "Media", 95, "System.Music.TrackNumber"),
        new(FileListColumn.Year, "Year", SortField.Year, "Media", 80, "System.Media.Year"),
        new(FileListColumn.Codec, "Video codec", SortField.Codec, "Media", 135, "System.Video.Compression"),
        new(FileListColumn.FrameWidth, "Video width", SortField.FrameWidth, "Media", 100, "System.Video.FrameWidth"),
        new(FileListColumn.FrameHeight, "Video height", SortField.FrameHeight, "Media", 100, "System.Video.FrameHeight"),
        new(FileListColumn.FrameRate, "Frame rate", SortField.FrameRate, "Media", 100, "System.Video.FrameRate"),
        new(FileListColumn.Rating, "Rating", SortField.Rating, "Media", 90, "System.Rating"),
    ];

    private static readonly IReadOnlyDictionary<FileListColumn,FileColumnDefinition> ById = Catalog.ToDictionary(c=>c.Id);
    private static readonly IReadOnlyDictionary<SortField,FileColumnDefinition> BySort = Catalog.ToDictionary(c=>c.SortField);

    public static IReadOnlyList<FileListColumn> Defaults { get; } = [FileListColumn.Name,FileListColumn.DateModified,FileListColumn.Size];

    // Every source can display known properties. Unsupported values are "--".
    // This lets a saved profile be reused without extra per-file remote requests.
    public static IReadOnlyList<FileListColumn> Toggleable(bool cloud) => Catalog.Where(c=>c.Id!=FileListColumn.Name).Select(c=>c.Id).ToList();

    public static FileColumnDefinition Definition(FileListColumn column) => ById.GetValueOrDefault(column) ?? ById[FileListColumn.Name];
    public static FileColumnDefinition Definition(SortField field) => BySort.GetValueOrDefault(field) ?? ById[FileListColumn.Name];
    public static bool IsKnown(FileListColumn column) => ById.ContainsKey(column);
    public static string Title(FileListColumn column) => L(Definition(column).TitleKey);
    public static SortField SortFieldFor(FileListColumn column) => Definition(column).SortField;

    public static List<FileListColumn> Visible(IEnumerable<FileListColumn>? stored,bool cloud)
    {
        var result = (stored ?? Defaults).Where(IsKnown).Distinct().ToList();
        if (!result.Contains(FileListColumn.Name)) result.Insert(0,FileListColumn.Name);
        return result;
    }

    public static List<FileListColumn> Toggle(IEnumerable<FileListColumn>? stored,FileListColumn column,bool cloud)
    {
        var visible=Visible(stored,cloud);
        if (column==FileListColumn.Name || !IsKnown(column)) return visible;
        if (visible.Remove(column)) return visible;
        var rank=(int)column;
        int index=visible.FindIndex(c=>c!=FileListColumn.Name && (int)c>rank);
        visible.Insert(index<0?visible.Count:index,column);
        return visible;
    }

    public static string WidthKey(bool cloud,FileListColumn column) => (cloud?"cloud.":"local.")+column;
}

/// <summary>Per-tab column settings. A null profile inherits the legacy application defaults.
/// Widths are bounded to prevent corrupt settings from producing unusable panels.</summary>
public sealed record FileColumnProfile
{
    public List<FileListColumn> VisibleColumns { get; init; } = [..FileListColumns.Defaults];
    public Dictionary<string,double> Widths { get; init; } = [];
    public bool AutoSizeName { get; init; } = true;

    public FileColumnProfile Normalize()
        => this with {
            VisibleColumns=FileListColumns.Visible(VisibleColumns,false),
            Widths=(Widths ?? []).Where(p=>Enum.TryParse<FileListColumn>(p.Key,out var column) && FileListColumns.IsKnown(column) && double.IsFinite(p.Value))
                .GroupBy(p=>Enum.Parse<FileListColumn>(p.Key).ToString()).ToDictionary(g=>g.Key,g=>Math.Clamp(g.Last().Value,24,1600))
        };

    public double Width(FileListColumn column) => Widths.GetValueOrDefault(column.ToString(),FileListColumns.Definition(column).DefaultWidth);
}
