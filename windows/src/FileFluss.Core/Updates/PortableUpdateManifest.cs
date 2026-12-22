// FileFluss Windows fork - GPL-3.0-or-later.
// Signed, bounded, same-origin portable update feed. This does not change the
// existing Authenticode trust path for the installed Inno Setup edition.
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FileFluss.Core.Updates;

public sealed record PortableRelease(string Channel,string Architecture,string Version,string FileName,
    long Bytes,string Sha256,string Commit,long QualifiedRun,string Notes);

public static partial class PortableUpdateManifest
{
    public const int MaxManifestBytes=128*1024;
    public const long MaxArchiveBytes=512L*1024*1024;
    internal const string Product="FileFluss.Windows.Portable";
    [GeneratedRegex(@"\A(0|[1-9]\d{0,4})\.(0|[1-9]\d{0,4})\.(0|[1-9]\d{0,4})(?:-(alpha|beta|rc)\.(0|[1-9]\d{0,4}))?\z",RegexOptions.CultureInvariant)]
    private static partial Regex VersionPattern();
    [GeneratedRegex(@"\A[0-9a-f]{64}\z",RegexOptions.CultureInvariant)]
    private static partial Regex HashPattern();
    [GeneratedRegex(@"\A[0-9a-f]{40}\z",RegexOptions.CultureInvariant)]
    private static partial Regex CommitPattern();

    public static bool IsVersion(string value)=>VersionPattern().IsMatch(value);
    internal static bool IsHash(string value)=>HashPattern().IsMatch(value);
    public static string Architecture=>System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture switch
    {
        System.Runtime.InteropServices.Architecture.X64=>"x64",
        System.Runtime.InteropServices.Architecture.Arm64=>"arm64",
        _=>throw new PlatformNotSupportedException("FileFluss portable updates require x64 or arm64.")
    };
    public static string ChannelFor(string version,string? preference)=>preference is "stable" or "rc"?preference:version.Contains('-')?"rc":"stable";
    public static string ArchiveName(string version,string arch)=>"FileFluss-"+version+"-"+arch+"-portable.zip";
    public static Uri FeedUri(string channel,string arch)
    {
        RequireChannel(channel,arch);
        return new Uri(new Uri(PortableUpdateTrust.FeedBase),channel+"-"+arch+".json");
    }
    public static Uri ArchiveUri(PortableRelease release)
    {
        RequireChannel(release.Channel,release.Architecture);
        if(!IsVersion(release.Version)||release.FileName!=ArchiveName(release.Version,release.Architecture))
            throw new UpdateVerificationException("Unexpected portable archive name.");
        return new Uri(new Uri(PortableUpdateTrust.FeedBase),release.FileName);
    }
    private static void RequireChannel(string channel,string arch)
    {
        if(channel is not ("stable" or "rc")||arch is not ("x64" or "arm64"))
            throw new UpdateVerificationException("Unsupported portable update channel or architecture.");
    }
    internal static void RequireUnique(JsonElement node)
    {
        if(node.ValueKind==JsonValueKind.Object)
        {
            var names=new HashSet<string>(StringComparer.Ordinal);
            foreach(var p in node.EnumerateObject())
            {
                if(!names.Add(p.Name))throw new UpdateVerificationException("Duplicate update metadata property.");
                RequireUnique(p.Value);
            }
        }
        else if(node.ValueKind==JsonValueKind.Array)
            foreach(var v in node.EnumerateArray())RequireUnique(v);
    }

    /// <summary>Trust is pinned in the application, never supplied by a feed.</summary>
    public static PortableRelease? Verify(ReadOnlyMemory<byte> envelope,string channel,string arch)
        =>VerifyWithKey(envelope,channel,arch,Convert.FromBase64String(PortableUpdateTrust.PublicKeySpki));

    // Internal seam for isolated test keys; no production setting overrides trust.
    internal static PortableRelease? VerifyWithKey(ReadOnlyMemory<byte> envelope,string channel,string arch,byte[] publicKey)
    {
        RequireChannel(channel,arch);
        if(envelope.Length is 0 or >MaxManifestBytes)throw new UpdateVerificationException("Update manifest is too large or empty.");
        try
        {
            using var outer=JsonDocument.Parse(envelope,new JsonDocumentOptions{MaxDepth=12});
            RequireUnique(outer.RootElement);
            var payload=outer.RootElement.GetProperty("payload").GetBytesFromBase64();
            var signature=outer.RootElement.GetProperty("signature").GetBytesFromBase64();
            using var rsa=RSA.Create();
            rsa.ImportSubjectPublicKeyInfo(publicKey,out int consumed);
            if(consumed!=publicKey.Length||rsa.KeySize<2048||
                !rsa.VerifyData(payload,signature,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1))
                throw new UpdateVerificationException("The portable release manifest signature is invalid.");
            using var document=JsonDocument.Parse(payload,new JsonDocumentOptions{MaxDepth=12});
            var p=document.RootElement;
            RequireUnique(p);
            if(p.GetProperty("format").GetInt32()!=1||p.GetProperty("product").GetString()!=Product||
               p.GetProperty("channel").GetString()!=channel||p.GetProperty("architecture").GetString()!=arch)
                throw new UpdateVerificationException("Manifest is for a different product, channel or architecture.");
            var version=p.GetProperty("version").GetString();
            if(version is null)return null; // signed empty channel
            var file=p.GetProperty("file").GetString()??"";
            var bytes=p.GetProperty("bytes").GetInt64();
            var sha=p.GetProperty("sha256").GetString()??"";
            var commit=p.GetProperty("commit").GetString()??"";
            var run=p.GetProperty("qualifiedRun").GetInt64();
            var notes=p.GetProperty("notes").GetString()??"";
            if(!IsVersion(version)||(channel=="stable"&&version.Contains('-'))||
               file!=ArchiveName(version,arch)||bytes is <=0 or >MaxArchiveBytes||
               !IsHash(sha)||!CommitPattern().IsMatch(commit)||run<=0||notes.Length>12000)
                throw new UpdateVerificationException("Invalid signed portable release metadata.");
            return new(channel,arch,version,file,bytes,sha,commit,run,notes);
        }
        catch(Exception ex) when(ex is JsonException or FormatException or InvalidOperationException or CryptographicException or KeyNotFoundException or ArgumentException)
        {throw new UpdateVerificationException("Malformed portable release manifest: "+ex.GetType().Name);}
    }
    public static bool IsNewer(string next,string current)
    {
        if(!IsVersion(next)||!IsVersion(current))return false;
        static (Version Core,int Rank,int Revision) Parts(string v)
        {
            var pair=v.Split('-',2);
            if(pair.Length==1)return(Version.Parse(pair[0]),3,0);
            var pre=pair[1].Split('.');
            return(Version.Parse(pair[0]),pre[0] switch{"alpha"=>0,"beta"=>1,_=>2},int.Parse(pre[1],System.Globalization.CultureInfo.InvariantCulture));
        }
        return Parts(next).CompareTo(Parts(current))>0;
    }
}

public sealed record PortableOffer(PortableRelease Release,byte[] SignedEnvelope);

public static class PortableUpdateFeed
{
    private static readonly HttpClient Http=new(new HttpClientHandler
    {
        AllowAutoRedirect=false,
        AutomaticDecompression=DecompressionMethods.None
    }){Timeout=Timeout.InfiniteTimeSpan};

    public static async Task<PortableOffer?> CheckAsync(string channel,string arch,string current,CancellationToken cancellation=default)
    {
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        using var response=await Http.GetAsync(PortableUpdateManifest.FeedUri(channel,arch),HttpCompletionOption.ResponseHeadersRead,limit.Token);
        response.EnsureSuccessStatusCode();
        if(response.Content.Headers.ContentLength>PortableUpdateManifest.MaxManifestBytes)
            throw new UpdateVerificationException("Oversized portable update manifest.");
        await using var source=await response.Content.ReadAsStreamAsync(limit.Token);
        using var target=new MemoryStream();
        var buffer=new byte[8192];
        for(int n;(n=await source.ReadAsync(buffer,limit.Token))!=0;)
        {
            if(target.Length+n>PortableUpdateManifest.MaxManifestBytes)throw new UpdateVerificationException("Oversized portable update manifest.");
            target.Write(buffer,0,n);
        }
        byte[] signed=target.ToArray();
        var release=PortableUpdateManifest.Verify(signed,channel,arch);
        return release is not null&&PortableUpdateManifest.IsNewer(release.Version,current)?new(release,signed):null;
    }

    public static async Task DownloadAsync(PortableOffer offer,string destination,IProgress<double>? progress,CancellationToken cancellation)
    {
        // Revalidate the retained signed envelope rather than trusting a
        // mutable URL or a caller-supplied checksum.
        var release=PortableUpdateManifest.Verify(offer.SignedEnvelope,offer.Release.Channel,offer.Release.Architecture);
        if(release!=offer.Release)throw new UpdateVerificationException("The update offer changed.");
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        limit.CancelAfter(TimeSpan.FromMinutes(15));
        bool created=false;
        try
        {
            using var response=await Http.GetAsync(PortableUpdateManifest.ArchiveUri(release!),HttpCompletionOption.ResponseHeadersRead,limit.Token);
            response.EnsureSuccessStatusCode();
            if(response.Content.Headers.ContentLength is long length&&length!=release!.Bytes)
                throw new UpdateVerificationException("Portable package length differs from its manifest.");
            await using var input=await response.Content.ReadAsStreamAsync(limit.Token);
            await using var output=new FileStream(destination,FileMode.CreateNew,FileAccess.Write,FileShare.None,128*1024,FileOptions.Asynchronous|FileOptions.SequentialScan);
            created=true;
            using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer=new byte[128*1024];
            long total=0;
            for(int n;(n=await input.ReadAsync(buffer,limit.Token))!=0;)
            {
                total+=n;
                if(total>release!.Bytes)throw new UpdateVerificationException("Portable package is longer than expected.");
                hash.AppendData(buffer,0,n);
                await output.WriteAsync(buffer.AsMemory(0,n),limit.Token);
                progress?.Report((double)total/release.Bytes);
            }
            if(total!=release!.Bytes||Convert.ToHexStringLower(hash.GetHashAndReset())!=release.Sha256)
                throw new UpdateVerificationException("Portable package checksum mismatch.");
            await output.FlushAsync(limit.Token);
            output.Flush(true);
        }
        catch
        {
            if(created)try{File.Delete(destination);}catch(IOException){}
            throw;
        }
    }
}
