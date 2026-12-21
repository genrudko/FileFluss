// FileFluss Windows fork — GPL-3.0-or-later.
using FileFluss.Core.IO;
using FileFluss.Core.Models;
using FileFluss.Core.Providers;
using FileFluss.Core.Providers.NetworkShares;
using FileFluss.Core.Security;
using SMBLibrary;
using SMBLibrary.Client;

namespace FileFluss.Core.Tests.Providers;

public sealed class NetworkShareProviderTests
{
    internal static ConnectValues SmbValues(string host="localhost",string share="fixture",bool encrypt=false,string password="test-password")
        => new("default",new Dictionary<string,string> {
            ["host"]=host,["share"]=share,["user"]="fftest",["domain"]="WORKGROUP",
            ["password"]=password,["encryption"]=encrypt.ToString()
        });
    internal static ConnectValues NfsValues(string host="localhost",string version="3",bool trusted=true)
        => new("default",new Dictionary<string,string> {
            ["host"]=host,["export"]="/fixture",["version"]=version,["uid"]="1000",["gid"]="1000",["trusted"]=trusted.ToString()
        });

    [Fact]
    public void RegisteredWithoutOpeningTheNetwork()
    {
        var store=new MemoryCredentialStore();
        using var smb=CloudProviderRegistry.Create(CloudProviderType.Smb,Guid.NewGuid(),store);
        using var nfs=CloudProviderRegistry.Create(CloudProviderType.Nfs,Guid.NewGuid(),store);
        Assert.IsType<SmbProvider>(smb);Assert.IsType<NfsProvider>(nfs);
        Assert.False(smb.IsAuthenticated);Assert.False(nfs.IsAuthenticated);
        Assert.Equal(ProviderCategory.OtherProtocols,CloudProviderType.Smb.Category());
        Assert.Equal(ProviderCategory.OtherProtocols,CloudProviderType.Nfs.Category());
        SmbSecurityContract.VerifyAbi();
        using var dummy=new DummySmbClient();
        Assert.Throws<CloudProviderException>(()=>SmbSecurityContract.VerifySignedSession(dummy.Client));
        Assert.Throws<CloudProviderException>(()=>SmbSecurityContract.VerifyShare(null,false));
        Assert.Throws<CloudProviderException>(()=>SmbSecurityContract.VerifyShare(new SMB2FileStore(dummy.Client,1,false),true));
    }

    [Fact]
    public void BundledNfsAbiLoads()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("FILEFLUSS_NATIVE_NFS_SMOKE") == "1",
            "Native library smoke is enabled by the Windows qualification workflow.");
        Assert.Equal(1, NfsNative.ff_nfs_abi());
        // Invalid version must be rejected before attempting any network access.
        Assert.True(NfsNative.ff_nfs_connect("127.0.0.1", "/", 2, 0, 0, out var context) < 0);
        Assert.Equal(IntPtr.Zero, context);
        byte[] error = new byte[256];
        Assert.True(NfsNative.ff_nfs_connect_ex("127.0.0.1", "/", 2, 0, 0, out context, error, (uint)error.Length) < 0);
        Assert.Equal(IntPtr.Zero, context);
        int end = Array.IndexOf(error, (byte)0);
        Assert.True(end > 0);
        Assert.Contains("Invalid NFS connection arguments", System.Text.Encoding.UTF8.GetString(error, 0, end));
    }

    private sealed class DummySmbClient : IDisposable
    {
        public SMB2Client Client {get;}=new();
        public void Dispose()=>Client.Disconnect();
    }

    [Theory]
    [InlineData("/a/../outside")]
    [InlineData("/./file")]
    [InlineData("/a\\b")]
    [InlineData("/x\0bad")]
    public void InvalidPathsRejected(string path)
        => Assert.Throws<CloudProviderException>(()=>SharePaths.Validate(path));

    [Theory]
    [InlineData("a:stream")]
    [InlineData("a.")]
    [InlineData("a ")]
    [InlineData("a*")]
    [InlineData("a\\b")]
    public void SmbAliasesAndWildcardsRejected(string name)
        => Assert.Throws<CloudProviderException>(()=>SmbSession.ValidateComponent(name));

    [Fact]
    public async Task CredentialsPersistOnlyAfterSuccessfulConnection()
    {
        var store=new MemoryCredentialStore();var id=Guid.NewGuid();var session=new MemoryShare();
        using var p=new SmbProvider(id,store,(s,_)=>s.Password=="test-password"?session:throw CloudProviderException.InvalidCredentials());
        await p.ConnectAsync(SmbValues(),SilentConnectPrompt.Instance);
        Assert.True(p.IsAuthenticated);
        Assert.DoesNotContain("test-password",p.GetEditableConnectValues().Values);
        await Assert.ThrowsAsync<CloudProviderException>(()=>p.ConnectAsync(SmbValues(password:"bad"),SilentConnectPrompt.Instance));
        Assert.Equal("test-password",store.Load<SmbSettings>($"smb.{id}")!.Password);
        Assert.DoesNotContain("test-password",store.Load<SmbSettings>($"smb.{id}")!.ToString());
        await p.DisconnectAsync();Assert.False(p.IsAuthenticated);
        Assert.Null(store.Load<SmbSettings>($"smb.{id}"));
    }

    [Fact]
    public async Task NfsTrustAndVersionValidationBeforeNetwork()
    {
        using var p=new NfsProvider(Guid.NewGuid(),new MemoryCredentialStore(),(_,_)=>throw new InvalidOperationException("Network called"));
        await Assert.ThrowsAsync<CloudProviderException>(()=>p.ConnectAsync(NfsValues(trusted:false),SilentConnectPrompt.Instance));
        await Assert.ThrowsAsync<CloudProviderException>(()=>p.ConnectAsync(NfsValues(version:"2"),SilentConnectPrompt.Instance));
        await Assert.ThrowsAsync<CloudProviderException>(()=>p.ConnectAsync(NfsValues(version:"bogus"),SilentConnectPrompt.Instance));
        Assert.False(p.IsAuthenticated);
    }

    [Fact]
    public async Task ProtectsRootAndRejectsTraversalThroughLink()
    {
        var session=new MemoryShare();
        session.Put("/link",true,[],true);
        using var p=new SmbProvider(Guid.NewGuid(),new MemoryCredentialStore(),(_,_)=>session);
        await p.ConnectAsync(SmbValues(),SilentConnectPrompt.Instance);
        await Assert.ThrowsAsync<CloudProviderException>(()=>p.DeleteItemAsync("/"));
        await Assert.ThrowsAsync<CloudProviderException>(()=>p.MoveItemAsync("/","/other"));
        await Assert.ThrowsAsync<CloudProviderException>(()=>p.ListDirectoryAsync("/link"));
        await Assert.ThrowsAsync<CloudProviderException>(()=>p.CreateDirectoryAsync("/link/child"));
        await Assert.ThrowsAsync<CloudProviderException>(()=>p.DeleteItemAsync("/link"));
        Assert.Empty(session.Removed);
    }

    [Fact]
    public async Task FailedUploadDoesNotDestroyDestinationOrUnownedTemporaryFile()
    {
        var session=new MemoryShare();
        session.Put("/existing",false,[9,8,7]);
        using var p=new SmbProvider(Guid.NewGuid(),new MemoryCredentialStore(),(_,_)=>session);
        await p.ConnectAsync(SmbValues(),SilentConnectPrompt.Instance);
        var file=Path.GetTempFileName();
        try
        {
            await File.WriteAllBytesAsync(file,[1,2,3]);
            session.FailUploadAfterCreate=true;
            await Assert.ThrowsAsync<CloudProviderException>(()=>p.UploadFileAsync(file,"/existing"));
            Assert.Equal(new byte[]{9,8,7},session.Bytes("/existing"));
            Assert.Single(session.Removed);
            Assert.DoesNotContain(session.Paths,x=>x.EndsWith(".part",StringComparison.Ordinal));
            session.FailUploadAfterCreate=false;session.Collision=true;
            await Assert.ThrowsAsync<CloudProviderException>(()=>p.UploadFileAsync(file,"/existing"));
            Assert.Equal(new byte[]{9,8,7},session.Bytes("/existing"));
            Assert.Single(session.Paths,x=>x.EndsWith(".part",StringComparison.Ordinal));
            Assert.Single(session.Removed);
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public async Task ShortDownloadKeepsOriginalLocalFile()
    {
        var session=new MemoryShare();
        session.Put("/file",false,[1,2,3]);session.ShortDownload=true;
        using var p=new SmbProvider(Guid.NewGuid(),new MemoryCredentialStore(),(_,_)=>session);
        await p.ConnectAsync(SmbValues(),SilentConnectPrompt.Instance);
        var folder=Directory.CreateTempSubdirectory("ff-share-test-");
        try
        {
            string target=Path.Combine(folder.FullName,"existing");
            await File.WriteAllBytesAsync(target,[9,8,7]);
            await Assert.ThrowsAsync<CloudProviderException>(()=>p.DownloadFileAsync("/file",target));
            Assert.Equal(new byte[]{9,8,7},await File.ReadAllBytesAsync(target));
            Assert.Single(Directory.GetFiles(folder.FullName));
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public async Task DeleteValidatesEntireTreeBeforeFirstRemoval()
    {
        var session=new MemoryShare();
        session.Put("/parent",true,[]);session.Put("/parent/a",false,[1]);
        session.Put("/parent/link",true,[],true);
        using var p=new NfsProvider(Guid.NewGuid(),new MemoryCredentialStore(),(_,_)=>session);
        await p.ConnectAsync(NfsValues(),SilentConnectPrompt.Instance);
        await Assert.ThrowsAsync<CloudProviderException>(()=>p.DeleteItemAsync("/parent"));
        Assert.Empty(session.Removed);
    }

    [Fact]
    public async Task CancellationBeforeOperationDoesNotOpenSession()
    {
        int opened=0;
        using var p=new SmbProvider(Guid.NewGuid(),new MemoryCredentialStore(),(_,_)=>{opened++;return new MemoryShare();});
        await p.ConnectAsync(SmbValues(),SilentConnectPrompt.Instance);
        using var cts=new CancellationTokenSource();cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>p.ListDirectoryAsync("/",cts.Token));
        Assert.Equal(1,opened);
    }

    [Fact]
    public async Task ShareQuotaUsesReportedCapacity()
    {
        var session = new MemoryShare();
        using var smb = new SmbProvider(Guid.NewGuid(), new MemoryCredentialStore(), (_,_)=>session);
        using var nfs = new NfsProvider(Guid.NewGuid(), new MemoryCredentialStore(), (_,_)=>session);
        await smb.ConnectAsync(SmbValues(), SilentConnectPrompt.Instance);
        await nfs.ConnectAsync(NfsValues(), SilentConnectPrompt.Instance);
        foreach (var provider in new CloudProvider[] {smb,nfs})
        {
            var quota = Assert.IsType<CloudStorageQuota>(await provider.StorageQuotaAsync());
            Assert.Equal(2000000,quota.TotalBytes);
            Assert.Equal(1000000,quota.FreeBytes);
            Assert.Equal(0.5,quota.UsedFraction);
        }
    }

    [Fact]
    public void ProtocolStatusMapping()
    {
        Assert.Equal(CloudErrorKind.NotFound,Assert.Throws<CloudProviderException>(()=>SmbSession.Check(NTStatus.STATUS_OBJECT_NAME_NOT_FOUND,"/x")).Kind);
        Assert.Equal(CloudErrorKind.QuotaExceeded,Assert.Throws<CloudProviderException>(()=>SmbSession.Check(NTStatus.STATUS_DISK_FULL,"/x")).Kind);
        Assert.Equal(CloudErrorKind.NotFound,Assert.Throws<CloudProviderException>(()=>NfsSession.Check(-10001,"/x")).Kind);
        Assert.Equal(CloudErrorKind.NetworkError,Assert.Throws<CloudProviderException>(()=>NfsSession.Check(-10004,"/x")).Kind);
    }

    private sealed class MemoryShare : IShareSession
    {
        private readonly Dictionary<string,(bool Dir,byte[] Bytes,bool Link)> _data=new() {["/"]=(true,[],false)};
        public bool FailUploadAfterCreate,Collision,ShortDownload;
        public List<string> Removed {get;}=[];
        public IEnumerable<string> Paths=>_data.Keys;
        public byte[] Bytes(string path)=>_data[path].Bytes;
        public void Put(string p,bool dir,byte[] data,bool link=false)=>_data[p]=(dir,data,link);
        public CloudFileItem Stat(string path)
        {
            if(!_data.TryGetValue(path,out var v))throw CloudProviderException.NotFound(path);
            return new(path,CloudPath.Name(path),path,v.Dir,v.Bytes.Length,DateTimeOffset.UtcNow){IsSymlink=v.Link};
        }
        public IReadOnlyList<CloudFileItem> List(string path,CancellationToken ct)
            =>_data.Keys.Where(x=>x!=path&&CloudPath.Parent(x)==path).Select(Stat).ToList();
        public void Download(string path,Stream target,long expectedBytes,ByteProgress? progress,CancellationToken ct)
        { var b=Bytes(path);int n=ShortDownload?b.Length-1:b.Length;target.Write(b,0,n);progress?.Invoke(n); }
        public void UploadNew(string path,Stream source,Action created,ByteProgress? progress,CancellationToken ct)
        {
            if(Collision){Put(path,false,[42]);throw CloudProviderException.InvalidResponse();}
            Put(path,false,[]);created();
            if(FailUploadAfterCreate)throw CloudProviderException.InvalidResponse();
            using var m=new MemoryStream();source.CopyTo(m);Put(path,false,m.ToArray());progress?.Invoke(m.Length);
        }
        public void MakeDirectory(string path)=>Put(path,true,[]);
        public void Remove(string path,bool directory){Removed.Add(path);_data.Remove(path);}
        public void Rename(string path,string destination,bool replace)
        { if(!replace&&_data.ContainsKey(destination))throw CloudProviderException.InvalidResponse();_data[destination]=_data[path];_data.Remove(path); }
        public long? FreeSpace(string path)=>1000000;
        public CloudStorageQuota? Quota(string path)=>CloudStorageQuota.FromCapacity(1000000,2000000);
        public void Dispose(){}
    }
}

public sealed class NetworkShareFixtureTests
{
    private static string Host(string name)
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("FILEFLUSS_NETWORK_FIXTURE")=="1","Private disposable protocol fixture not enabled.");
        var host=Environment.GetEnvironmentVariable(name);
        Assert.False(string.IsNullOrEmpty(host));
        Assert.True(System.Net.IPAddress.TryParse(host,out var ip)&&ip.AddressFamily==System.Net.Sockets.AddressFamily.InterNetwork);
        var a=ip!.GetAddressBytes();
        Assert.True(a[0]==10||a[0]==172&&a[1]>=16&&a[1]<=31||a[0]==192&&a[1]==168,"Only private fixture addresses allowed.");
        return host!;
    }
    private const string Password="FileFluss-fixture-only-2026";

    [Fact]
    public async Task Smb2RoundTrip()
    {
        using var p=new SmbProvider(Guid.NewGuid(),new MemoryCredentialStore());
        await p.ConnectAsync(NetworkShareProviderTests.SmbValues(Host("FILEFLUSS_TEST_SMB2_HOST"),password:Password),SilentConnectPrompt.Instance);
        await Exercise(p);
    }

    [Fact]
    public async Task Smb3RoundTripAndEncryption()
    {
        string host=Host("FILEFLUSS_TEST_SMB3_HOST");
        using var p=new SmbProvider(Guid.NewGuid(),new MemoryCredentialStore());
        await p.ConnectAsync(NetworkShareProviderTests.SmbValues(host,"encrypted",true,Password),SilentConnectPrompt.Instance);
        await Exercise(p);
        using var q=new SmbProvider(Guid.NewGuid(),new MemoryCredentialStore());
        await Assert.ThrowsAsync<CloudProviderException>(()=>q.ConnectAsync(NetworkShareProviderTests.SmbValues(host,password:"wrong"),SilentConnectPrompt.Instance));
        Assert.False(q.IsAuthenticated);
    }

    [Theory]
    [InlineData("3")]
    [InlineData("4")]
    public async Task NfsRoundTrip(string version)
    {
        using var p=new NfsProvider(Guid.NewGuid(),new MemoryCredentialStore());
        await p.ConnectAsync(NetworkShareProviderTests.NfsValues(Host("FILEFLUSS_TEST_NFS_HOST"),version),SilentConnectPrompt.Instance);
        await Exercise(p);
    }

    private static async Task Exercise(CloudProvider p)
    {
        string root="/ff-test-"+Guid.NewGuid().ToString("N");
        string file=root+"/данные.bin", moved=root+"/новое.bin";
        var local=Directory.CreateTempSubdirectory("ff-network-fixture-");
        string source=Path.Combine(local.FullName,"source"),dest=Path.Combine(local.FullName,"download");
        try
        {
            byte[] data=new byte[700123];new Random(17).NextBytes(data);
            await File.WriteAllBytesAsync(source,data);
            await p.CreateDirectoryAsync(root);
            await p.CreateDirectoryAsync(root);
            long up=0,down=0;
            await p.UploadFileAsync(source,file,n=>Interlocked.Add(ref up,n));
            Assert.Equal(data.Length,up);
            Assert.Equal(data.Length,(await p.GetFileMetadataAsync(file)).Size);
            Assert.Contains(await p.ListDirectoryAsync(root),x=>x.Path==file&&!x.IsDirectory);
            await p.DownloadFileAsync(file,dest,n=>Interlocked.Add(ref down,n));
            Assert.Equal(data.Length,down);Assert.Equal(data,await File.ReadAllBytesAsync(dest));
            await p.RenameItemAsync(file,"новое.bin");
            Assert.Equal(data.Length,(await p.GetFileMetadataAsync(moved)).Size);
            Assert.Equal(CloudErrorKind.NotFound,(await Assert.ThrowsAsync<CloudProviderException>(()=>p.GetFileMetadataAsync(file))).Kind);
            await File.WriteAllBytesAsync(source,[5,6,7,8]);
            await p.UploadFileAsync(source,moved);
            await p.DownloadFileAsync(moved,dest);
            Assert.Equal(new byte[]{5,6,7,8},await File.ReadAllBytesAsync(dest));
            // Cancel during transfer, not only before it starts. Existing files survive.
            await File.WriteAllBytesAsync(source,data);
            using (var cts = new CancellationTokenSource())
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                    p.UploadFileAsync(source,moved,_=>cts.Cancel(),cts.Token));
            Assert.DoesNotContain(await p.ListDirectoryAsync(root),x=>x.Name.EndsWith(".part",StringComparison.Ordinal));
            await p.DownloadFileAsync(moved,dest);
            Assert.Equal(new byte[]{5,6,7,8},await File.ReadAllBytesAsync(dest));
            await p.CreateDirectoryAsync(root+"/sub");
            await p.MoveItemAsync(moved,root+"/sub/moved.bin");
            Assert.Equal(4,(await p.GetFileMetadataAsync(root+"/sub/moved.bin")).Size);
            long? free=await p.AvailableSpaceAsync(root);
            Assert.True(free is null or >=0);
            var quota = await p.StorageQuotaAsync();
            if (p.ProviderType == CloudProviderType.Nfs)
            {
                // The disposable Ganesha MEM FSAL reports zero total/free/available
                // blocks for both v3 and v4. Do not invent capacity for it.
                Assert.Null(quota);
            }
            else
            {
                Assert.NotNull(quota);
                Assert.True(quota.TotalBytes > 0);
                Assert.True(quota.FreeBytes >= 0 && quota.FreeBytes <= quota.TotalBytes);
            }
            await p.DeleteItemAsync(root);
            Assert.Equal(CloudErrorKind.NotFound,(await Assert.ThrowsAsync<CloudProviderException>(()=>p.GetFileMetadataAsync(root))).Kind);
        }
        finally
        {
            local.Delete(true);
            try { await p.DeleteItemAsync(root); }
            catch(CloudProviderException e) when(e.Kind==CloudErrorKind.NotFound) {}
        }
    }
}
