// FileFluss Windows fork — GPL-3.0-or-later.
using System.Globalization;
using FileFluss.Core.Formatting;

namespace FileFluss.Core.Models;

/// <summary>Property values never cause I/O. Optional typed values from a local property
/// reader use the same representation. Numeric and date sorting use raw values, not captions.</summary>
public readonly record struct FilePropertyValue(string Text, decimal? Number = null, DateTimeOffset? Date = null)
{
    public bool IsKnown => !string.IsNullOrEmpty(Text);
    public static FilePropertyValue Missing => new(string.Empty);
    public static FilePropertyValue ForDate(DateTimeOffset date) => date>CloudFileItem.UnknownDate ? new(date.ToString("g",CultureInfo.CurrentCulture),Date:date) : Missing;
    public static FilePropertyValue ForNumber(long? value,string? formatted=null) => value is { } n ? new(formatted??n.ToString(CultureInfo.CurrentCulture),n) : Missing;
    public static int Compare(FilePropertyValue a,FilePropertyValue b)
    {
        if(a.IsKnown!=b.IsKnown) return a.IsKnown?1:-1;
        if(a.Number is {} an && b.Number is {} bn) return an.CompareTo(bn);
        if(a.Date is {} ad && b.Date is {} bd) return ad.CompareTo(bd);
        return CultureInfo.CurrentCulture.CompareInfo.Compare(a.Text??string.Empty,b.Text??string.Empty,CompareOptions.IgnoreCase | CompareOptions.NumericOrdering);
    }
}

public static class FileProperties
{
    public static FilePropertyValue FromItem(CloudFileItem item,FileListColumn column,long? folderSize=null,string? kind=null,string? tags=null)
        => column switch {
            FileListColumn.Name=>new(item.Name),
            FileListColumn.Path=>new(item.Path),
            FileListColumn.Extension=>new(item.Extension),
            FileListColumn.Size=>FilePropertyValue.ForNumber(item.IsDirectory?folderSize:item.Size,
                (item.IsDirectory?folderSize:item.Size) is {} n?ByteFormatter.Format(n):null),
            FileListColumn.DateModified=>FilePropertyValue.ForDate(item.ModificationDate),
            FileListColumn.DateCreated=>FilePropertyValue.ForDate(item.CreationDate),
            FileListColumn.DateAccessed=>FilePropertyValue.ForDate(item.AccessDate),
            FileListColumn.Attributes=>item.NativeAttributes is {} a ? new(a.ToString(),(long)a) : FilePropertyValue.Missing,
            FileListColumn.Permissions=>item.UnixMode is {} mode ? new(Convert.ToString((int)(mode&0xFFF),8).PadLeft(4,'0'),mode&0xFFF) : FilePropertyValue.Missing,
            FileListColumn.Checksum=>new(item.Checksum??string.Empty),
            FileListColumn.Owner=>new(item.Owner??string.Empty),
            FileListColumn.Tags=>new(tags??string.Empty),
            FileListColumn.Kind=>new(kind??item.KindOverride??string.Empty),
            _=>FilePropertyValue.Missing
        };
}
