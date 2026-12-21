// FileFluss Windows fork — GPL-3.0-or-later.
using System.Text.RegularExpressions;
using FileFluss.Core.Models;
using FileFluss.Core.Providers;
using FileFluss.Core.Storage;
using static FileFluss.Core.Localization;
namespace FileFluss.Core.Transfers;

public enum TransferConflictPolicy { Ask, Replace, Skip, KeepBoth, Newer }

/// <summary>Filters use names or forward-slash relative paths. Directory exclusions prune
/// the whole subtree. An active filter is copy-only: no source deletion is allowed.</summary>
public sealed record TransferFilter(string Include="",string Exclude="",long? MinimumBytes=null,long? MaximumBytes=null,
    DateTimeOffset? After=null,DateTimeOffset? Before=null)
{
    public bool IsActive=>!string.IsNullOrWhiteSpace(Include)||!string.IsNullOrWhiteSpace(Exclude)||
        MinimumBytes.HasValue||MaximumBytes.HasValue||After.HasValue||Before.HasValue;
    public TransferFilterMatcher Compile()=>new(this);
}
public sealed class TransferFilterMatcher
{
    private readonly TransferFilter _filter;
    private readonly Regex[] _include,_exclude;
    public TransferFilterMatcher(TransferFilter filter){
        if(filter.MinimumBytes<0||filter.MaximumBytes<0||filter.MinimumBytes>filter.MaximumBytes||filter.After>filter.Before)
            throw new ArgumentException(L("Invalid filter range."));
        _filter=filter;_include=Compile(filter.Include);_exclude=Compile(filter.Exclude);
    }
    private static Regex[] Compile(string value){
        if(value.Length>4096)throw new ArgumentException(L("Filter is too long."));
        var parts=value.Split(';',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
        if(parts.Length>64)throw new ArgumentException(L("Filter is too long."));
        return parts.Select(p=>new Regex("^"+Regex.Escape(p.Replace('\\','/')).Replace("\\*",".*").Replace("\\?",".")+"$",
            RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100))).ToArray();
    }
    private static bool Matches(Regex[] patterns,string name,string path)=>patterns.Any(p=>p.IsMatch(name)||p.IsMatch(path));
    public bool Excluded(CloudFileItem item,string relativePath)=>Matches(_exclude,item.Name,relativePath);
    public bool Includes(CloudFileItem item,string relativePath){
        if(Excluded(item,relativePath)||item.IsSymlink||item.Role!=CloudItemRole.Normal)return false;
        if(item.IsDirectory)return true;
        if(_include.Length>0&&!Matches(_include,item.Name,relativePath))return false;
        if((_filter.MinimumBytes.HasValue||_filter.MaximumBytes.HasValue)&&item.Size<0)return false;
        if(item.Size<_filter.MinimumBytes||item.Size>_filter.MaximumBytes)return false;
        if((_filter.After.HasValue||_filter.Before.HasValue)&&!item.HasKnownModificationDate)return false;
        return !(item.ModificationDate<_filter.After||item.ModificationDate>_filter.Before);
    }
}
public sealed record TransferOptions(TransferFilter Filter,bool VerifyIntegrity=false,int ParallelFiles=4,long BytesPerSecond=0,
    TransferConflictPolicy ConflictPolicy=TransferConflictPolicy.Ask,bool Queue=false)
{
    public TransferOptions Normalize()=>this with{ParallelFiles=Math.Clamp(ParallelFiles,1,8),BytesPerSecond=Math.Clamp(BytesPerSecond,0,10L*1024*1024*1024)};
}
public sealed record TransferEstimate(long Files,long Folders,long Bytes,long? Available,bool Complete,int Excluded);
public sealed record TransferArrival(string SourcePath,string DestinationPath,bool Replaced,bool Moved,bool IsDirectory,long Size);

/// <summary>Conservative gross byte count. Does not assume overwritten files will free
/// space, and reports unknown values rather than inventing totals.</summary>
public static class TransferPreparation
{
    public static async Task<TransferEstimate> EstimateAsync(FileProvider source,IReadOnlyList<CloudFileItem> items,
        FileProvider destination,string path,TransferFilter filter,CancellationToken ct)
    {
        var matcher=filter.Compile();long files=0,folders=0,bytes=0;int excluded=0;bool complete=true;
        var pending=new Stack<(CloudFileItem Item,string Key,int Depth)>();
        foreach(var item in items.Reverse())pending.Push((item,item.Name,0));
        var seen=new HashSet<string>(source.NameComparer);int count=0;
        while(pending.TryPop(out var entry)){
            ct.ThrowIfCancellationRequested();
            if(++count>250000||entry.Depth>128){complete=false;break;}
            var item=entry.Item;
            if(!matcher.Includes(item,entry.Key)){excluded++;continue;}
            if(item.IsDirectory){
                if(!seen.Add(item.Path)){complete=false;continue;}folders++;
                try{
                    foreach(var child in await source.ListDirectoryAsync(item.Path,ct).ConfigureAwait(false)){
                        if(!source.NameComparer.Equals(source.GetParentPath(child.Path),item.Path)){complete=false;continue;}
                        pending.Push((child,entry.Key+"/"+child.Name,entry.Depth+1));
                    }
                }catch(OperationCanceledException){throw;}catch(Exception){complete=false;}
            }else{
                files++;if(item.Size<0)complete=false;else bytes=checked(bytes+item.Size);
            }
        }
        var available=await SpaceCheck.AvailableSpaceAsync(destination,path,ct).ConfigureAwait(false);
        return new(files,folders,bytes,available,complete,excluded);
    }

    public static ConflictChoice ResolvePolicy(TransferConflictPolicy policy,CloudFileItem source,CloudFileItem destination)=>policy switch{
        TransferConflictPolicy.Replace=>ConflictChoice.Replace,
        TransferConflictPolicy.KeepBoth=>ConflictChoice.KeepBoth,
        TransferConflictPolicy.Newer=>Newer(source,destination),
        _=>ConflictChoice.Skip
    };
    public static ConflictChoice Newer(CloudFileItem source,CloudFileItem destination)=>
        !source.IsDirectory&&!destination.IsDirectory&&source.HasKnownModificationDate&&destination.HasKnownModificationDate&&
        source.ModificationDate>destination.ModificationDate?ConflictChoice.Replace:ConflictChoice.Skip;
}
