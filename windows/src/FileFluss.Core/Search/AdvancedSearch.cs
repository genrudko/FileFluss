// FileFluss Windows fork — GPL-3.0-or-later.
using System.Text.RegularExpressions;
using FileFluss.Core.Models;
using FileFluss.Core.Providers;

namespace FileFluss.Core.Search;

public enum SearchNameMode { Contains, Mask, Regex }
public enum SearchItemType { All, Files, Folders }
public sealed record AdvancedSearchCriteria
{
    public string Name {get;init;}="";
    public SearchNameMode Mode {get;init;}
    public SearchItemType Type {get;init;}
    public string Extensions {get;init;}="";
    public long? MinBytes {get;init;}
    public long? MaxBytes {get;init;}
    public FileListColumn DateField {get;init;}=FileListColumn.DateModified;
    public DateTimeOffset? ModifiedAfter {get;init;}
    public DateTimeOffset? ModifiedBefore {get;init;}
    public FileListColumn? Property {get;init;}
    public string PropertyText {get;init;}="";
    public string Tag {get;init;}="";
    public string Content {get;init;}="";
    public string Exclusions {get;init;}="";
    public bool Recursive {get;init;}=true;
    public bool Live {get;init;}
    public bool RemoteContent {get;init;}
    public int EntryLimit {get;init;}=50000;
}

public sealed record AdvancedSearchSource(string Name,PanelLocation Location,string? IndexDriveId=null);
public sealed record AdvancedSearchPreset(string Name,AdvancedSearchCriteria Criteria,IReadOnlyList<AdvancedSearchSource> Sources);

/// <summary>One predicate shared by cached, native search and explicit live traversal.
/// Unknown sizes/dates/properties cannot satisfy a constraint.</summary>
public sealed class AdvancedSearchMatcher
{
    private readonly AdvancedSearchCriteria _criteria;
    private readonly Regex? _name;
    private readonly Regex[] _exclusions;
    private readonly HashSet<string> _extensions;
    public AdvancedSearchMatcher(AdvancedSearchCriteria criteria)
    {
        _criteria=criteria;
        if(criteria.MinBytes<0||criteria.MaxBytes<0||criteria.MinBytes>criteria.MaxBytes||
           criteria.ModifiedAfter>criteria.ModifiedBefore)throw new ArgumentException(Localization.L("Invalid search range."));
        if(!string.IsNullOrEmpty(criteria.Name)&&criteria.Mode!=SearchNameMode.Contains)
            _name=MakeRegex(criteria.Mode==SearchNameMode.Mask?Mask(criteria.Name):criteria.Name);
        _extensions=(criteria.Extensions??"").Split([';',',',' '],StringSplitOptions.RemoveEmptyEntries)
            .Select(s=>s.TrimStart('.')).ToHashSet(StringComparer.OrdinalIgnoreCase);
        _exclusions=(criteria.Exclusions??"").Split([';','\n'],StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries)
            .Take(100).Select(s=>MakeRegex(Mask(s))).ToArray();
    }
    private static Regex MakeRegex(string expression)=>new(expression,RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
    private static string Mask(string expression)=>"^"+Regex.Escape(expression).Replace("\\*",".*").Replace("\\?",".")+"$";
    public bool Excluded(CloudFileItem item)=>_exclusions.Any(r=>r.IsMatch(item.Name)||r.IsMatch(item.Path));
    public bool MatchesBasic(CloudFileItem item)
    {
        if(item.Role!=CloudItemRole.Normal||item.IsSymlink||Excluded(item))return false;
        if(_criteria.Type==SearchItemType.Files&&item.IsDirectory||_criteria.Type==SearchItemType.Folders&&!item.IsDirectory)return false;
        if(!string.IsNullOrEmpty(_criteria.Name)&&!(_name?.IsMatch(item.Name)??item.Name.Contains(_criteria.Name,StringComparison.OrdinalIgnoreCase)))return false;
        if(_extensions.Count>0&&(item.IsDirectory||!_extensions.Contains(item.Extension)))return false;
        if((_criteria.MinBytes is not null||_criteria.MaxBytes is not null)&&(item.IsDirectory||item.Size<0))return false;
        if(item.Size<_criteria.MinBytes||item.Size>_criteria.MaxBytes)return false;
        if(_criteria.ModifiedAfter is null&&_criteria.ModifiedBefore is null)return true;
        var date=FileProperties.FromItem(item,_criteria.DateField).Date;
        return date is {} known&&!(known<_criteria.ModifiedAfter||known>_criteria.ModifiedBefore);
    }
    public bool MatchesExtra(FilePropertyValue property,IReadOnlyList<FileTag> tags)
        => (string.IsNullOrWhiteSpace(_criteria.PropertyText)||property.IsKnown&&property.Text.Contains(_criteria.PropertyText,StringComparison.CurrentCultureIgnoreCase))
           && (string.IsNullOrWhiteSpace(_criteria.Tag)||tags.Any(t=>t.Name.Contains(_criteria.Tag,StringComparison.CurrentCultureIgnoreCase)));
}

/// <summary>Explicit bounded traversal, shared by advanced search and transfer preparation.</summary>
public static class BoundedDirectoryWalk
{
    public sealed record Result(long Examined,bool Complete,int Errors);
    public static async Task<Result> WalkAsync(FileProvider provider,string root,bool recursive,int limit,
        Func<CloudFileItem,bool> exclude,Func<CloudFileItem,Task> visit,CancellationToken ct)
    {
        var stack=new Stack<(string Path,int Depth)>();stack.Push((root,0));
        var seen=new HashSet<string>(provider.NameComparer);
        long examined=0;int errors=0;
        while(stack.TryPop(out var folder))
        {
            ct.ThrowIfCancellationRequested();
            if(folder.Depth>128||!seen.Add(folder.Path)){errors++;continue;}
            IReadOnlyList<CloudFileItem> items;
            try{items=await provider.ListDirectoryAsync(folder.Path,ct).ConfigureAwait(false);}
            catch(OperationCanceledException){throw;}
            catch(Exception){errors++;continue;}
            foreach(var item in items)
            {
                ct.ThrowIfCancellationRequested();
                if(++examined>limit)return new(examined-1,false,errors);
                if(!provider.NameComparer.Equals(provider.GetParentPath(item.Path),folder.Path)){errors++;continue;}
                if(item.Role!=CloudItemRole.Normal||item.IsSymlink||exclude(item))continue;
                await visit(item).ConfigureAwait(false);
                if(recursive&&item.IsDirectory)stack.Push((item.Path,folder.Depth+1));
            }
        }
        return new(examined,errors==0,errors);
    }
}
