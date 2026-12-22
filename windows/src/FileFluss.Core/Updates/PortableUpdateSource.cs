// FileFluss Windows fork - GPL-3.0-or-later.
// Read-only release discovery and explicit signed-package import. The existing
// portable package signature, transaction and rollback remain the trust boundary.
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;

namespace FileFluss.Core.Updates;

internal sealed record PublishedPortable(string Tag,string Version,string Channel,string Architecture,
    Uri Page,Uri Archive,long ArchiveBytes,Uri? Manifest,string Notes);

public static class PortableUpdateSource
{
    private const string Repository="https://github.com/genrudko/FileFluss/";
    private static readonly HttpClient Assets=new(new HttpClientHandler
    {
        AllowAutoRedirect=false,AutomaticDecompression=DecompressionMethods.None,UseCookies=false
    }){Timeout=Timeout.InfiniteTimeSpan};

    static PortableUpdateSource()=>Assets.DefaultRequestHeaders.UserAgent.ParseAdd("FileFluss-Windows");

    private static string? String(JsonElement node,string name)
        =>node.TryGetProperty(name,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString():null;
    private static bool Flag(JsonElement node,string name,bool value)
        =>node.TryGetProperty(name,out var v)&&v.ValueKind==(value?JsonValueKind.True:JsonValueKind.False);

    public static string ManifestName(string version,string arch)
        =>Path.ChangeExtension(PortableUpdateManifest.ArchiveName(version,arch),".json");

    private static string ReleaseChannel(string version)=>version.Contains('-')?"rc":"stable";
    private static bool AllowedVersion(string version,string preference,string current)
        =>PortableUpdateManifest.IsNewer(version,current)&&(preference=="rc"||ReleaseChannel(version)=="stable");

    private static bool ValidTag(string tag,string version)
        =>PortableUpdateManifest.IsVersion(version)&&(tag=="win-v"+version||tag=="v"+version);

    internal static Uri AssetUri(string tag,string version,string file)
    {
        if(!ValidTag(tag,version)||!new[]{"x64","arm64"}.Any(arch=>
            file==PortableUpdateManifest.ArchiveName(version,arch)||file==ManifestName(version,arch)))
            throw new UpdateVerificationException("Unexpected release asset identity.");
        return new Uri(Repository+"releases/download/"+tag+"/"+file);
    }

    private static Uri? ExactAsset(JsonElement release,string tag,string version,string name,long maximum,out long bytes)
    {
        bytes=0;
        if(!release.TryGetProperty("assets",out var list)||list.ValueKind!=JsonValueKind.Array)return null;
        Uri? result=null;
        foreach(var asset in list.EnumerateArray())
        {
            if(asset.ValueKind!=JsonValueKind.Object||String(asset,"name")!=name)continue;
            if(result is not null||String(asset,"state")!="uploaded"||
                !asset.TryGetProperty("size",out var size)||size.ValueKind!=JsonValueKind.Number||
                !size.TryGetInt64(out bytes)||bytes<=0||bytes>maximum||
                !Uri.TryCreate(String(asset,"browser_download_url"),UriKind.Absolute,out var supplied)||
                supplied.AbsoluteUri!=AssetUri(tag,version,name).AbsoluteUri)
                return null;
            result=supplied;
        }
        return result;
    }

    internal static PublishedPortable? SelectNewest(string json,string preference,string arch,string current)
    {
        PortableUpdateManifest.RequireChannel(preference,arch);
        using var doc=JsonDocument.Parse(json,new JsonDocumentOptions{MaxDepth=32});
        if(doc.RootElement.ValueKind!=JsonValueKind.Array)
            throw new UpdateVerificationException("Unexpected GitHub release list.");
        PortableUpdateManifest.RequireUnique(doc.RootElement);
        PublishedPortable? best=null;
        foreach(var item in doc.RootElement.EnumerateArray())
        {
            if(item.ValueKind!=JsonValueKind.Object||!Flag(item,"draft",false))continue;
            var tag=String(item,"tag_name");
            if(tag is null)continue;
            string version=tag.StartsWith("win-v",StringComparison.Ordinal)?tag[5..]:
                tag.StartsWith('v')?tag[1..]:"";
            if(!ValidTag(tag,version)||!AllowedVersion(version,preference,current)||
                !Flag(item,"prerelease",ReleaseChannel(version)=="rc"))continue;
            if(!Uri.TryCreate(String(item,"html_url"),UriKind.Absolute,out var page)||
                page.AbsoluteUri!=Repository+"releases/tag/"+tag)continue;
            var archive=ExactAsset(item,tag,version,PortableUpdateManifest.ArchiveName(version,arch),
                PortableUpdateManifest.MaxArchiveBytes,out long bytes);
            if(archive is null)continue;
            var manifest=ExactAsset(item,tag,version,ManifestName(version,arch),
                PortableUpdateManifest.MaxManifestBytes,out _);
            // Prefer a complete release at the same version; a newer unsigned
            // release can be shown, but never installed automatically.
            if(best is not null&&!PortableUpdateManifest.IsNewer(version,best.Version)&&
                (version!=best.Version||best.Manifest is not null||manifest is null))continue;
            best=new(tag,version,ReleaseChannel(version),arch,page,archive,bytes,manifest,String(item,"body")??"");
        }
        return best;
    }

    internal static PortableOffer VerifyPublished(PublishedPortable item,byte[] envelope,
        Func<ReadOnlyMemory<byte>,string,string,PortableRelease?> verify)
    {
        var release=verify(envelope,item.Channel,item.Architecture);
        if(release is null||release.Version!=item.Version||release.Bytes!=item.ArchiveBytes||
            !ValidTag(item.Tag,release.Version)||release.FileName!=PortableUpdateManifest.ArchiveName(item.Version,item.Architecture))
            throw new UpdateVerificationException("Signed manifest does not match the published release.");
        return new(release,envelope){GitHubTag=item.Tag};
    }

    public static async Task<AvailableUpdate?> CheckAsync(string preference,string arch,string current,
        CancellationToken cancellation=default)
    {
        using var handler=new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false};
        return await CheckWithVerifierAsync(preference,arch,current,handler,Assets,
            PortableUpdateManifest.Verify,cancellation).ConfigureAwait(false);
    }

    // Internal transport/verification seams for disposable, in-memory test fixtures.
    internal static async Task<AvailableUpdate?> CheckWithVerifierAsync(string preference,string arch,string current,
        HttpMessageHandler releaseHandler,HttpClient assetClient,
        Func<ReadOnlyMemory<byte>,string,string,PortableRelease?> verify,CancellationToken cancellation=default)
    {
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        var json=await UpdateLookup.FetchReleaseListAsync(current,releaseHandler,limit.Token).ConfigureAwait(false);
        var item=SelectNewest(json,preference,arch,current);
        if(item is null)return null;
        PortableOffer? offer=null;
        if(item.Manifest is {} manifest)
        {
            using var response=await OpenAssetAsync(assetClient,manifest,limit.Token).ConfigureAwait(false);
            if(response.Content.Headers.ContentLength>PortableUpdateManifest.MaxManifestBytes)
                throw new UpdateVerificationException("Oversized portable update manifest.");
            await using var input=await response.Content.ReadAsStreamAsync(limit.Token).ConfigureAwait(false);
            var envelope=await ReadEnvelopeAsync(input,limit.Token).ConfigureAwait(false);
            offer=VerifyPublished(item,envelope,verify);
        }
        return new(item.Version,offer?.Release.Notes??item.Notes,item.Page,null,item.Archive,null)
            {SignedPortableOffer=offer};
    }

    public static Task<PortableOffer> OpenLocalAsync(string archive,string preference,string arch,string current,
        CancellationToken cancellation=default)
        =>OpenLocalWithVerifierAsync(archive,preference,arch,current,PortableUpdateManifest.Verify,cancellation);

    internal static async Task<PortableOffer> OpenLocalWithVerifierAsync(string archive,string preference,
        string arch,string current,Func<ReadOnlyMemory<byte>,string,string,PortableRelease?> verify,
        CancellationToken cancellation=default)
    {
        PortableUpdateManifest.RequireChannel(preference,arch);
        string path=Path.GetFullPath(archive),name=Path.GetFileName(path);
        string suffix="-"+arch+"-portable.zip";
        if(!name.StartsWith("FileFluss-",StringComparison.Ordinal)||!name.EndsWith(suffix,StringComparison.Ordinal)||
            name.Length<="FileFluss-".Length+suffix.Length)
            throw new UpdateVerificationException("Unexpected portable archive name or architecture.");
        string version=name["FileFluss-".Length..^suffix.Length];
        if(!AllowedVersion(version,preference,current)||name!=PortableUpdateManifest.ArchiveName(version,arch))
            throw new UpdateVerificationException("The selected package is not newer or is outside the selected update channel.");
        string manifest=Path.ChangeExtension(path,".json");
        await using var stream=new FileStream(manifest,FileMode.Open,FileAccess.Read,FileShare.Read,
            8192,FileOptions.Asynchronous|FileOptions.SequentialScan);
        var envelope=await ReadEnvelopeAsync(stream,cancellation).ConfigureAwait(false);
        var release=verify(envelope,ReleaseChannel(version),arch);
        if(release is null||release.Version!=version||release.FileName!=name)
            throw new UpdateVerificationException("Signed manifest does not match the selected archive.");
        if(new FileInfo(path).Length!=release.Bytes)
            throw new UpdateVerificationException("Portable package length differs from its manifest.");
        return new(release,envelope){LocalArchive=path};
    }

    private static async Task<byte[]> ReadEnvelopeAsync(Stream input,CancellationToken cancellation)
    {
        using var target=new MemoryStream();
        var buffer=new byte[8192];
        for(int n;(n=await input.ReadAsync(buffer,cancellation).ConfigureAwait(false))!=0;)
        {
            if(target.Length+n>PortableUpdateManifest.MaxManifestBytes)
                throw new UpdateVerificationException("Oversized portable update manifest.");
            target.Write(buffer,0,n);
        }
        return target.ToArray();
    }

    internal static bool IsAllowedAssetRedirect(Uri uri)
        =>uri.IsAbsoluteUri&&uri.Scheme==Uri.UriSchemeHttps&&uri.IsDefaultPort&&
            uri.UserInfo.Length==0&&uri.Fragment.Length==0&&
            uri.Host is "release-assets.githubusercontent.com" or "objects.githubusercontent.com" or "github-releases.githubusercontent.com";

    internal static async Task<HttpResponseMessage> OpenAssetAsync(HttpClient client,Uri initial,CancellationToken cancellation)
    {
        Uri uri=initial;
        for(int redirects=0;redirects<=5;redirects++)
        {
            var response=await client.GetAsync(uri,HttpCompletionOption.ResponseHeadersRead,cancellation).ConfigureAwait(false);
            int status=(int)response.StatusCode;
            if(status is 301 or 302 or 303 or 307 or 308)
            {
                var location=response.Headers.Location;
                response.Dispose();
                if(location is null||!Uri.TryCreate(uri,location,out var next)||!IsAllowedAssetRedirect(next))
                    throw new UpdateVerificationException("Unexpected GitHub asset redirect.");
                uri=next;
                continue;
            }
            try{response.EnsureSuccessStatusCode();return response;}
            catch{response.Dispose();throw;}
        }
        throw new UpdateVerificationException("Too many GitHub asset redirects.");
    }

    public static Task CopyAsync(PortableOffer offer,string destination,IProgress<double>? progress,
        CancellationToken cancellation)
        =>CopyWithVerifierAsync(offer,destination,progress,Assets,PortableUpdateManifest.Verify,cancellation);

    internal static async Task CopyWithVerifierAsync(PortableOffer offer,string destination,IProgress<double>? progress,
        HttpClient assetClient,Func<ReadOnlyMemory<byte>,string,string,PortableRelease?> verify,CancellationToken cancellation)
    {
        var release=verify(offer.SignedEnvelope,offer.Release.Channel,offer.Release.Architecture);
        if(release is null||release!=offer.Release)
            throw new UpdateVerificationException("The update offer changed.");
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        limit.CancelAfter(TimeSpan.FromMinutes(15));
        if(offer.LocalArchive is {} local&&offer.GitHubTag is null&&Path.GetFileName(local)==release.FileName)
        {
            await using var input=new FileStream(local,FileMode.Open,FileAccess.Read,FileShare.Read,
                128*1024,FileOptions.Asynchronous|FileOptions.SequentialScan);
            if(input.Length!=release.Bytes)throw new UpdateVerificationException("Portable package length differs from its manifest.");
            await CopyVerifiedAsync(input,release,destination,progress,limit.Token).ConfigureAwait(false);
        }
        else if(offer.GitHubTag is {} tag&&offer.LocalArchive is null)
        {
            using var response=await OpenAssetAsync(assetClient,AssetUri(tag,release.Version,release.FileName),limit.Token).ConfigureAwait(false);
            if(response.Content.Headers.ContentLength is long length&&length!=release.Bytes)
                throw new UpdateVerificationException("Portable package length differs from its manifest.");
            await using var input=await response.Content.ReadAsStreamAsync(limit.Token).ConfigureAwait(false);
            await CopyVerifiedAsync(input,release,destination,progress,limit.Token).ConfigureAwait(false);
        }
        else throw new UpdateVerificationException("Unexpected portable package source.");
    }

    internal static async Task CopyVerifiedAsync(Stream input,PortableRelease release,string destination,
        IProgress<double>? progress,CancellationToken cancellation)
    {
        bool created=false;
        try
        {
            await using var output=new FileStream(destination,FileMode.CreateNew,FileAccess.Write,FileShare.None,
                128*1024,FileOptions.Asynchronous|FileOptions.SequentialScan);
            created=true;
            using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer=new byte[128*1024];
            long total=0;
            for(int n;(n=await input.ReadAsync(buffer,cancellation).ConfigureAwait(false))!=0;)
            {
                total+=n;
                if(total>release.Bytes)throw new UpdateVerificationException("Portable package is longer than expected.");
                hash.AppendData(buffer,0,n);
                await output.WriteAsync(buffer.AsMemory(0,n),cancellation).ConfigureAwait(false);
                progress?.Report((double)total/release.Bytes);
            }
            if(total!=release.Bytes||Convert.ToHexStringLower(hash.GetHashAndReset())!=release.Sha256)
                throw new UpdateVerificationException("Portable package checksum mismatch.");
            await output.FlushAsync(cancellation).ConfigureAwait(false);
            output.Flush(true);
        }
        catch
        {
            if(created)try{File.Delete(destination);}catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){}
            throw;
        }
    }
}
