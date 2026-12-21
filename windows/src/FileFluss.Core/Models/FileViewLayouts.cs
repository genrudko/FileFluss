// FileFluss Windows fork — GPL-3.0-or-later.
namespace FileFluss.Core.Models;

/// <summary>Expanded Explorer-like layouts, retaining the serialized legacy List/Gallery values.</summary>
public static class FileViewLayouts
{
    public static IReadOnlyList<FileListViewMode> Modes { get; } =
        [FileListViewMode.ExtraLargeIcons,FileListViewMode.LargeIcons,FileListViewMode.Gallery,
         FileListViewMode.SmallIcons,FileListViewMode.CompactList,FileListViewMode.List,
         FileListViewMode.Tiles,FileListViewMode.Content];

    public static string TitleKey(FileListViewMode mode)=>mode switch {
        FileListViewMode.ExtraLargeIcons=>"Extra large icons",
        FileListViewMode.LargeIcons=>"Large icons",
        FileListViewMode.Gallery=>"Medium icons",
        FileListViewMode.SmallIcons=>"Small icons",
        FileListViewMode.CompactList=>"Compact list",
        FileListViewMode.Tiles=>"Tiles",
        FileListViewMode.Content=>"Content",
        _=>"Details"
    };

    public static bool IsGallery(FileListViewMode mode)=>mode is FileListViewMode.Gallery or
        FileListViewMode.SmallIcons or FileListViewMode.LargeIcons or FileListViewMode.ExtraLargeIcons or FileListViewMode.Tiles;

    public static GalleryTileMetrics? TileMetrics(FileListViewMode mode)=>mode switch {
        FileListViewMode.SmallIcons=>new(32,112,86),
        FileListViewMode.LargeIcons=>new(160,184,220),
        FileListViewMode.ExtraLargeIcons=>new(232,256,292),
        FileListViewMode.Tiles=>new(48,250,76),
        _=>null // legacy Gallery follows the existing row-size preference
    };
}

public sealed record FileGroupKey(string Label,FilePropertyValue Order)
{
    public override string ToString()=>Label;
}

public static class FileGrouping
{
    public static FileGroupKey Key(CloudFileItem item,FileListColumn column,FilePropertyValue value)
    {
        static FileGroupKey Unknown()=>new(Localization.L("Unknown"),FilePropertyValue.Missing);
        if(column==FileListColumn.Name)
        {
            if(string.IsNullOrEmpty(item.Name))return Unknown();
            string letter=System.Globalization.StringInfo.GetNextTextElement(item.Name).ToUpperInvariant();
            return new(letter,new(letter));
        }
        if(column==FileListColumn.Size)
        {
            if(item.IsDirectory && !value.IsKnown)return new(Localization.L("Folders"),new("Folders",-1));
            if(value.Number is not {} bytes || bytes<0)return Unknown();
            // The label is the actual range, independent of the format of a single file.
            var bounds=new long[]{0,16*1024,1024*1024,128*1024*1024,1024L*1024*1024};
            if(bytes==0)return new(Localization.L("0 bytes"),new("0",0));
            for(int i=1;i<bounds.Length;i++)
                if(bytes<bounds[i])return new($"{FileFluss.Core.Formatting.ByteFormatter.Format(bounds[i-1])} – {FileFluss.Core.Formatting.ByteFormatter.Format(bounds[i])}",new(i.ToString(),i));
            return new($"{FileFluss.Core.Formatting.ByteFormatter.Format(bounds[^1])} +",new("5",5));
        }
        if(value.Date is {} date)
        {
            var local=date.ToLocalTime();
            var month=local.ToString("yyyy-MM",System.Globalization.CultureInfo.InvariantCulture);
            return new(month,new(month,local.Year*12+local.Month));
        }
        if(!value.IsKnown)return Unknown();
        return new(value.Text,value);
    }
}
