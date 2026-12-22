// FileFluss Windows fork - GPL-3.0-or-later.
using FileFluss.Core.Models;
using FileFluss.Core.Providers;

namespace FileFluss.Core.Search;

/// <summary>One explicit, bounded search rooted at one folder of one provider.
/// Never fan out to another drive/account or follow symlinks. No content downloads.</summary>
public static class ScopedFolderSearch
{
    public const int EntryLimit=50000,HitLimit=5000;
    public sealed record Result(IReadOnlyList<CloudFileItem> Items,long Examined,bool Complete,int Errors);

    public static async Task<Result> RunAsync(FileProvider provider,string root,string query,bool showHidden,
        CancellationToken ct,int entryLimit=EntryLimit,int hitLimit=HitLimit)
    {
        query=query.Trim();
        if(query.Length==0||query.Length>1024)throw new ArgumentException("Invalid search query.",nameof(query));
        if(provider.IsLocal&&string.IsNullOrEmpty(root))throw new ArgumentException("A physical folder is required.",nameof(root));
        var matcher=new AdvancedSearchMatcher(new AdvancedSearchCriteria{
            Name=query,Mode=query.IndexOfAny(['*','?'])>=0?SearchNameMode.Mask:SearchNameMode.Contains});
        var results=new List<CloudFileItem>();
        var paths=new HashSet<string>(provider.NameComparer);
        bool hitLimited=false;
        var walk=await BoundedDirectoryWalk.WalkAsync(provider,root,true,Math.Clamp(entryLimit,1,EntryLimit),
            item=>!showHidden&&item.IsHidden,item=>{
                if(matcher.MatchesBasic(item)&&paths.Add(item.Path)){
                    if(results.Count<Math.Clamp(hitLimit,1,HitLimit))results.Add(item);
                    else hitLimited=true;
                }
                return Task.CompletedTask;
            },ct).ConfigureAwait(false);
        return new(results,walk.Examined,walk.Complete&&!hitLimited,walk.Errors);
    }
}
