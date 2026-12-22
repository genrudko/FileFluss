using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using FileFluss.Core.Updates;

namespace FileFluss.Core.Tests;

public sealed class PortableUpdateSourceTests
{
    private const string Repo="https://github.com/genrudko/FileFluss/";
    private const string Current="1.0.0-rc.8";
    private const string Next="1.0.0-rc.9";
    private static readonly byte[] Archive=[1,2,3,4,5];

    private static object Asset(string version,string name,long size,string? url=null)
        =>new{name,size,state="uploaded",browser_download_url=url??Repo+"releases/download/win-v"+version+"/"+name};

    private static object Release(string version,bool manifest=true,bool draft=false,bool? prerelease=null,
        string? archiveUrl=null,string arch="x64",bool duplicate=false,long archiveBytes=5)
    {
        string file=PortableUpdateManifest.ArchiveName(version,arch);
        var assets=new List<object>{Asset(version,file,archiveBytes,archiveUrl)};
        if(duplicate)assets.Add(Asset(version,file,archiveBytes,archiveUrl));
        if(manifest)assets.Add(Asset(version,PortableUpdateSource.ManifestName(version,arch),300));
        return new{tag_name="win-v"+version,html_url=Repo+"releases/tag/win-v"+version,
            draft,prerelease=prerelease??version.Contains('-'),body="release notes",assets};
    }

    private static string List(params object[] releases)=>JsonSerializer.Serialize(releases);

    private static byte[] Envelope(RSA key,string version=Next,string channel="rc",byte[]? archive=null,
        string arch="x64")
    {
        archive??=Archive;
        byte[] payload=JsonSerializer.SerializeToUtf8Bytes(new{format=1,product=PortableUpdateManifest.Product,
            channel,architecture=arch,version,file=PortableUpdateManifest.ArchiveName(version,arch),
            bytes=archive.LongLength,sha256=Convert.ToHexStringLower(SHA256.HashData(archive)),
            commit=new string('b',40),qualifiedRun=42,notes="verified fixture"});
        return JsonSerializer.SerializeToUtf8Bytes(new{payload=Convert.ToBase64String(payload),
            signature=Convert.ToBase64String(key.SignData(payload,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1))});
    }

    private static Func<ReadOnlyMemory<byte>,string,string,PortableRelease?> Verifier(RSA key)
    {
        byte[] spki=key.ExportSubjectPublicKeyInfo();
        return (envelope,channel,arch)=>PortableUpdateManifest.VerifyWithKey(envelope,channel,arch,spki);
    }

    [Fact]
    public void StableNeverSeesPrereleaseAndRcUsesSemanticOrder()
    {
        string json=List(Release("1.1.0-rc.9"),Release("1.0.1"),Release("1.1.0-rc.10"));
        Assert.Equal("1.0.1",PortableUpdateSource.SelectNewest(json,"stable","x64",Current)!.Version);
        Assert.Equal("1.1.0-rc.10",PortableUpdateSource.SelectNewest(json,"rc","x64",Current)!.Version);
    }

    [Fact]
    public void NoWrongRepositoryDraftArchitectureDuplicateAssetOrDowngrade()
    {
        string json=List(Release(Next,draft:true),Release(Next,prerelease:false),
            Release(Next,archiveUrl:"https://github.com/other/FileFluss/releases/download/win-v"+Next+"/"+
                PortableUpdateManifest.ArchiveName(Next,"x64")),
            Release(Next,archiveUrl:Repo+"releases/download/win-v"+Next+"/unrelated.zip"),
            Release(Next,arch:"arm64"),Release(Next,duplicate:true),Release(Current),
            Release("1.0.0-rc.7"),Release(Next,archiveBytes:PortableUpdateManifest.MaxArchiveBytes+1));
        Assert.Null(PortableUpdateSource.SelectNewest(json,"rc","x64",Current));
    }

    [Fact]
    public void NoManifestIsNotificationOnlyAndNewerReleaseIsNotHidden()
    {
        string json=List(Release("1.0.0-rc.10",manifest:false),Release(Next));
        var candidate=PortableUpdateSource.SelectNewest(json,"rc","x64",Current);
        Assert.NotNull(candidate);
        Assert.Equal("1.0.0-rc.10",candidate.Version);
        Assert.Null(candidate.Manifest);
    }

    [Fact]
    public void StablePackageCanAdvanceRcUser()
    {
        var candidate=PortableUpdateSource.SelectNewest(List(Release("1.0.0")),"rc","x64",Current);
        Assert.NotNull(candidate);
        Assert.Equal("stable",candidate.Channel);
    }

    [Fact]
    public void PublishedManifestMustMatchVersionAndArchiveSize()
    {
        using var key=RSA.Create(2048);
        var item=PortableUpdateSource.SelectNewest(List(Release(Next)),"rc","x64",Current)!;
        Assert.Throws<UpdateVerificationException>(()=>PortableUpdateSource.VerifyPublished(item,
            Envelope(key,version:"1.0.0-rc.10"),Verifier(key)));
        Assert.Throws<UpdateVerificationException>(()=>PortableUpdateSource.VerifyPublished(item,
            Envelope(key,archive:[1,2]),Verifier(key)));
        using var wrong=RSA.Create(2048);
        Assert.Throws<UpdateVerificationException>(()=>PortableUpdateSource.VerifyPublished(item,
            Envelope(wrong),Verifier(key)));
    }

    [Fact]
    public async Task UnsignedReleaseDoesNotReadAssetsOrBecomeInstallable()
    {
        using var key=RSA.Create(2048);
        using var list=new Handler(_=>new(HttpStatusCode.OK){Content=new StringContent(List(Release(Next,manifest:false)))});
        using var assets=new Handler(_=>throw new InvalidOperationException("Unsigned release must not fetch an asset"));
        using var http=new HttpClient(assets);
        var update=await PortableUpdateSource.CheckWithVerifierAsync("rc","x64",Current,list,http,Verifier(key));
        Assert.NotNull(update);
        Assert.Null(update.SignedPortableOffer);
        Assert.Empty(assets.Requests);
        Assert.Equal("api.github.com",list.Requests.Single().Host);
    }

    [Fact]
    public async Task SignedPublishedPackageCanBeReadAndCopiedThroughExpectedRedirect()
    {
        using var key=RSA.Create(2048);
        using var temp=new Temp();
        byte[] envelope=Envelope(key);
        using var list=new Handler(_=>new(HttpStatusCode.OK){Content=new StringContent(List(Release(Next)))});
        using var assets=new Handler(uri=>{
            if(uri.Host=="github.com")
            {
                var response=new HttpResponseMessage(HttpStatusCode.Redirect);
                response.Headers.Location=new Uri("https://release-assets.githubusercontent.com/fixture/"+
                    (uri.AbsolutePath.EndsWith(".json",StringComparison.Ordinal)?"manifest.json":"archive.zip"));
                return response;
            }
            return new(HttpStatusCode.OK){Content=new ByteArrayContent(
                uri.AbsolutePath.EndsWith(".json",StringComparison.Ordinal)?envelope:Archive)};
        });
        using var http=new HttpClient(assets);
        var update=await PortableUpdateSource.CheckWithVerifierAsync("rc","x64",Current,list,http,Verifier(key));
        Assert.NotNull(update);
        var offer=update.SignedPortableOffer;
        Assert.NotNull(offer);
        string dest=Path.Combine(temp.Path,"verified.zip");
        await PortableUpdateSource.CopyWithVerifierAsync(offer,dest,null,http,Verifier(key),default);
        Assert.Equal(Archive,await File.ReadAllBytesAsync(dest));
        Assert.Equal(new[]{"github.com","release-assets.githubusercontent.com","github.com","release-assets.githubusercontent.com"},
            assets.Requests.Select(uri=>uri.Host));
    }

    [Theory]
    [InlineData("http://release-assets.githubusercontent.com/x")]
    [InlineData("https://release-assets.githubusercontent.com.evil.example/x")]
    [InlineData("https://example.com/x")]
    [InlineData("https://user@release-assets.githubusercontent.com/x")]
    [InlineData("https://release-assets.githubusercontent.com:8443/x")]
    public async Task UnapprovedRedirectIsNotFollowed(string redirect)
    {
        using var handler=new Handler(_=>{
            var response=new HttpResponseMessage(HttpStatusCode.Redirect);
            response.Headers.Location=new Uri(redirect);
            return response;
        });
        using var http=new HttpClient(handler);
        var uri=PortableUpdateSource.AssetUri("win-v"+Next,Next,PortableUpdateManifest.ArchiveName(Next,"x64"));
        await Assert.ThrowsAsync<UpdateVerificationException>(()=>PortableUpdateSource.OpenAssetAsync(http,uri,default));
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task LocalSignedPackageIsCopiedWithoutNetworkAndSourceIsRetained()
    {
        using var key=RSA.Create(2048);
        using var temp=new Temp();
        var archive=Path.Combine(temp.Path,PortableUpdateManifest.ArchiveName(Next,"x64"));
        await File.WriteAllBytesAsync(archive,Archive);
        await File.WriteAllBytesAsync(Path.ChangeExtension(archive,".json"),Envelope(key));
        var offer=await PortableUpdateSource.OpenLocalWithVerifierAsync(archive,"rc","x64",Current,Verifier(key));
        Assert.Equal(archive,offer.LocalArchive);
        Assert.Null(offer.GitHubTag);
        using var handler=new Handler(_=>throw new InvalidOperationException("Local import must not contact GitHub"));
        using var http=new HttpClient(handler);
        string dest=Path.Combine(temp.Path,"staged.zip");
        await PortableUpdateSource.CopyWithVerifierAsync(offer,dest,null,http,Verifier(key),default);
        Assert.Equal(Archive,await File.ReadAllBytesAsync(dest));
        Assert.Equal(Archive,await File.ReadAllBytesAsync(archive));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task LocalMissingManifestWrongChannelArchitectureOrVersionIsRejected()
    {
        using var key=RSA.Create(2048);
        using var temp=new Temp();
        var archive=Path.Combine(temp.Path,PortableUpdateManifest.ArchiveName(Next,"x64"));
        await File.WriteAllBytesAsync(archive,Archive);
        await Assert.ThrowsAsync<FileNotFoundException>(()=>PortableUpdateSource.OpenLocalWithVerifierAsync(
            archive,"rc","x64",Current,Verifier(key)));
        await File.WriteAllBytesAsync(Path.ChangeExtension(archive,".json"),Envelope(key));
        await Assert.ThrowsAsync<UpdateVerificationException>(()=>PortableUpdateSource.OpenLocalWithVerifierAsync(
            archive,"stable","x64",Current,Verifier(key)));
        await Assert.ThrowsAsync<UpdateVerificationException>(()=>PortableUpdateSource.OpenLocalWithVerifierAsync(
            archive,"rc","arm64",Current,Verifier(key)));
        await Assert.ThrowsAsync<UpdateVerificationException>(()=>PortableUpdateSource.OpenLocalWithVerifierAsync(
            archive,"rc","x64",Next,Verifier(key)));
        await File.WriteAllBytesAsync(Path.ChangeExtension(archive,".json"),new byte[PortableUpdateManifest.MaxManifestBytes+1]);
        await Assert.ThrowsAsync<UpdateVerificationException>(()=>PortableUpdateSource.OpenLocalWithVerifierAsync(
            archive,"rc","x64",Current,Verifier(key)));
    }

    [Fact]
    public async Task LocalSameLengthTamperingIsRejectedAndNoPartialArchiveSurvives()
    {
        using var key=RSA.Create(2048);
        using var temp=new Temp();
        var archive=Path.Combine(temp.Path,PortableUpdateManifest.ArchiveName(Next,"x64"));
        await File.WriteAllBytesAsync(archive,Archive);
        await File.WriteAllBytesAsync(Path.ChangeExtension(archive,".json"),Envelope(key));
        var offer=await PortableUpdateSource.OpenLocalWithVerifierAsync(archive,"rc","x64",Current,Verifier(key));
        await File.WriteAllBytesAsync(archive,[5,4,3,2,1]);
        using var http=new HttpClient(new Handler(_=>throw new InvalidOperationException("Unexpected network access")));
        string dest=Path.Combine(temp.Path,"stage.zip");
        await Assert.ThrowsAsync<UpdateVerificationException>(()=>PortableUpdateSource.CopyWithVerifierAsync(
            offer,dest,null,http,Verifier(key),default));
        Assert.False(File.Exists(dest));
        Assert.True(File.Exists(archive));
    }

    [Fact]
    public async Task ChangedOfferCannotCopyAndExistingDestinationIsNotDeleted()
    {
        using var key=RSA.Create(2048);
        using var temp=new Temp();
        var item=PortableUpdateSource.SelectNewest(List(Release(Next)),"rc","x64",Current)!;
        var offer=PortableUpdateSource.VerifyPublished(item,Envelope(key),Verifier(key));
        using var http=new HttpClient(new Handler(_=>throw new InvalidOperationException("Changed offer must not download")));
        string dest=Path.Combine(temp.Path,"existing.zip");
        await File.WriteAllTextAsync(dest,"owner data");
        await Assert.ThrowsAsync<UpdateVerificationException>(()=>PortableUpdateSource.CopyWithVerifierAsync(
            offer with{Release=offer.Release with{Bytes=6}},dest,null,http,Verifier(key),default));
        Assert.Equal("owner data",await File.ReadAllTextAsync(dest));
        using var input=new MemoryStream(Archive);
        await Assert.ThrowsAsync<IOException>(()=>PortableUpdateSource.CopyVerifiedAsync(input,offer.Release,dest,null,default));
        Assert.Equal("owner data",await File.ReadAllTextAsync(dest));
    }

    private sealed class Handler(Func<Uri,HttpResponseMessage> respond):HttpMessageHandler
    {
        public List<Uri> Requests{get;}=[];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Requests.Add(request.RequestUri!);
            return Task.FromResult(respond(request.RequestUri!));
        }
    }

    private sealed class Temp:IDisposable
    {
        public string Path{get;}=Directory.CreateTempSubdirectory("filefluss-source-test-").FullName;
        public void Dispose()=>Directory.Delete(Path,true);
    }
}
