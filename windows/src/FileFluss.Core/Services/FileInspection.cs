// FileFluss Windows fork — GPL-3.0-or-later.
using System.Security.Cryptography;
using FileFluss.Core.Models;
using FileFluss.Core.Providers;

namespace FileFluss.Core.Services;

public sealed record FolderInspection(long Files,long Folders,long Bytes,bool Complete,int Errors);

public static class FileInspection
{
    /// <summary>Explicit bounded traversal. Never follows links or synthetic containers.
    /// A partial result is labeled incomplete and is never used as a destructive-operation proof.</summary>
    public static async Task<FolderInspection> InspectFolderAsync(FileProvider provider,CloudFileItem root,
        Action<FolderInspection>? progress=null,CancellationToken ct=default,int limit=100000)
    {
        if(!root.IsDirectory||root.IsSymlink||root.Role!=CloudItemRole.Normal)
            throw new ArgumentException("Expected an ordinary directory.");
        limit=Math.Clamp(limit,1,1000000);
        long files=0,folders=0,bytes=0;int errors=0,visited=0;
        var pending=new Stack<(string Path,int Depth)>();pending.Push((root.Path,0));
        var seen=new HashSet<string>(provider.NameComparer);
        while(pending.TryPop(out var folder))
        {
            ct.ThrowIfCancellationRequested();
            if(folder.Depth>128||!seen.Add(folder.Path)){errors++;continue;}
            IReadOnlyList<CloudFileItem> children;
            try{children=await provider.ListDirectoryAsync(folder.Path,ct).ConfigureAwait(false);}
            catch(OperationCanceledException){throw;}
            catch(Exception){errors++;continue;}
            foreach(var child in children)
            {
                ct.ThrowIfCancellationRequested();
                if(++visited>limit)return new(files,folders,bytes,false,errors);
                if(child.IsSymlink||child.Role!=CloudItemRole.Normal||!provider.NameComparer.Equals(provider.GetParentPath(child.Path),folder.Path)){errors++;continue;}
                if(child.IsDirectory){folders++;pending.Push((child.Path,folder.Depth+1));}
                else{files++;bytes=checked(bytes+Math.Max(0,child.Size));if(child.Size<0)errors++;}
            }
            progress?.Invoke(new(files,folders,bytes,false,errors));
        }
        return new(files,folders,bytes,errors==0,errors);
    }

    public static bool SameFile(CloudFileItem a,CloudFileItem b)
        => !a.IsDirectory&&!b.IsDirectory&&!a.IsSymlink&&!b.IsSymlink&&a.Size==b.Size
            && a.HasKnownModificationDate&&b.HasKnownModificationDate&&a.ModificationDate==b.ModificationDate
            && a.Id==b.Id;

    /// <summary>One isolated temporary file, used only after explicit request. Both advertised
    /// size and actual byte count are checked. Do not retain or execute the downloaded content.</summary>
    public static async Task<string> DownloadBoundedAsync(FileProvider provider,CloudFileItem item,string directory,long maxBytes,
        ByteProgress? progress,CancellationToken ct)
    {
        if(item.IsDirectory||item.IsSymlink||item.Role!=CloudItemRole.Normal||item.Size<0||item.Size>maxBytes)
            throw new IOException(Localization.L("File exceeds the inspection limit."));
        Directory.CreateDirectory(directory);
        var ext=item.Extension;
        if(ext.Length>16||ext.Any(c=>!char.IsAsciiLetterOrDigit(c)))ext=string.Empty;
        var target=Path.Combine(directory,Guid.NewGuid().ToString("N")+(ext.Length==0?"":"."+ext));
        long received=0;
        try
        {
            await provider.DownloadFileAsync(item.Path,target,delta=>{
                ct.ThrowIfCancellationRequested();
                if(delta>0&&Interlocked.Add(ref received,delta)>maxBytes)throw new IOException(Localization.L("File exceeds the inspection limit."));
                progress?.Invoke(delta);
            },ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            var size=new FileInfo(target).Length;
            if(size>maxBytes||size!=item.Size)throw new IOException(Localization.L("File changed during inspection."));
            return target;
        }
        catch{try{File.Delete(target);}catch(IOException){}throw;}
    }

    public static async Task<string> Sha256Async(FileProvider provider,CloudFileItem item,string directory,
        Action<long>? progress=null,CancellationToken ct=default,long remoteLimit=512L*1024*1024)
    {
        var before=await provider.GetFileMetadataAsync(item.Path,ct).ConfigureAwait(false);
        if(!SameFile(item,before))throw new IOException(Localization.L("File changed during inspection."));
        if (provider is PortableDeviceFileProvider device)
        {
            var digest = await device.HashAsync(item.Path, progress, ct).ConfigureAwait(false);
            var after = await provider.GetFileMetadataAsync(item.Path, ct).ConfigureAwait(false);
            if (!SameFile(before, after)) throw new IOException(Localization.L("File changed during inspection."));
            return digest;
        }
        string? staged=null;
        try
        {
            var path=provider.IsLocal?item.Path:staged=await DownloadBoundedAsync(provider,before,directory,remoteLimit,null,ct).ConfigureAwait(false);
            using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,128*1024,FileOptions.Asynchronous|FileOptions.SequentialScan);
            using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            byte[] buffer=new byte[128*1024];long readBytes=0;
            int n;
            while((n=await stream.ReadAsync(buffer,ct).ConfigureAwait(false))!=0)
            {hash.AppendData(buffer,0,n);readBytes+=n;progress?.Invoke(readBytes);}
            if(readBytes!=before.Size)throw new IOException(Localization.L("File changed during inspection."));
            var after=await provider.GetFileMetadataAsync(item.Path,ct).ConfigureAwait(false);
            if(!SameFile(before,after))throw new IOException(Localization.L("File changed during inspection."));
            return Convert.ToHexStringLower(hash.GetHashAndReset());
        }
        finally{if(staged is not null)try{File.Delete(staged);}catch(IOException){}}
    }
}
