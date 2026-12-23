using FileFluss.Core.Models;
using FileFluss.Core.Providers;
using FileFluss.Core.Services;
using FileFluss.Core.Transfers;
using System.Text.Json;

namespace FileFluss.Core.Tests.Providers;

public sealed class PortableDeviceTests : IDisposable
{
    private readonly string _tmp = Directory.CreateTempSubdirectory("ff-wpd-").FullName;
    public void Dispose() => Directory.Delete(_tmp, true);

    private sealed class Device
    {
        public readonly Dictionary<string,(PortableDeviceEntry Entry, byte[] Bytes)> Entries = new(StringComparer.Ordinal);
        public bool Connected = true;
        public bool InterruptDownload;
        public bool InterruptUpload;
        public bool CorruptUpload;
        public int Deletes;
        public DateTimeOffset Stamp = new(2026,1,1,0,0,0,TimeSpan.Zero);
        public Device() { Add("/Storage", true, []); Add("/Storage/Books", true, []); Add("/Storage/Books/book.epub", false, [1,2,3,4]); }
        public void Add(string path,bool directory,byte[] bytes)
        {
            Entries.Add(path, (new(Guid.NewGuid().ToString(),path[(path.LastIndexOf('/')+1)..],directory,bytes.LongLength,Stamp,Stamp),bytes));
        }
        public PortableDeviceFileProvider Provider(string rawId="fixture-reader")
            => new(PortableDeviceFileProvider.KeyFor(rawId),"Reader", _ =>
                Connected ? new Session(this) : throw new IOException("Disconnected"));
    }

    private sealed class Session(Device d) : IPortableDeviceSession
    {
        public IReadOnlyList<PortableDeviceEntry> List(string path,CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return d.Entries.Where(x => Parent(x.Key)==path).Select(x=>x.Value.Entry).ToArray();
        }
        private static string Parent(string path)=>path.LastIndexOf('/')==0?"/":path[..path.LastIndexOf('/')];
        public void Download(string path,Stream target)
        {
            var bytes=d.Entries[path].Bytes;
            if(d.InterruptDownload){target.Write(bytes,0,1);throw new IOException("Disconnected");}
            target.Write(bytes);
        }
        public void Upload(string path,Stream source)
        {
            using var memory=new MemoryStream();
            if(d.InterruptUpload){d.Connected=false;throw new IOException("Disconnected");}
            source.CopyTo(memory);
            var bytes=memory.ToArray();
            if(d.CorruptUpload && bytes.Length>0)bytes[0]^=255;
            d.Add(path,false,bytes);
        }
        public void CreateDirectory(string path)=>d.Add(path,true,[]);
        public void Rename(string path,string name)
        {
            string target=Parent(path).TrimEnd('/')+"/"+name;
            foreach(var pair in d.Entries.Where(x=>x.Key==path||x.Key.StartsWith(path+"/",StringComparison.Ordinal)).ToArray())
            {
                d.Entries.Remove(pair.Key);
                d.Entries.Add(target+pair.Key[path.Length..],pair.Key==path?(pair.Value.Entry with{Name=name},pair.Value.Bytes):pair.Value);
            }
        }
        public void Delete(string path,bool directory,bool recursive)
        {
            var children=d.Entries.Keys.Where(k=>k.StartsWith(path+"/",StringComparison.Ordinal)).ToArray();
            if(children.Length>0&&!recursive)throw new IOException("Not empty");
            foreach(var child in children)d.Entries.Remove(child);
            d.Entries.Remove(path);
            d.Deletes++;
        }
        public (long Free,long Total)? Capacity(string path)=>(500L,1000L);
        public void Dispose(){}
    }

    [Fact]
    public async Task DiscoveryLocationAndStorageRootAreNotLocalPaths()
    {
        var device=new Device();
        var provider=device.Provider();
        var hub=new ProviderHub();
        hub.SetPortableDevices([provider]);
        var location=PanelLocation.PortableDevice(provider.DeviceId);
        Assert.False(location.IsLocal);
        Assert.False(location.IsCloud);
        Assert.Same(provider,hub.For(location));
        var roundTrip=JsonSerializer.Deserialize<PanelLocation>(JsonSerializer.Serialize(location));
        Assert.Equal(location,roundTrip);
        var storage=Assert.Single(await provider.ListDirectoryAsync("/"));
        Assert.Equal("/Storage",storage.Path);
        Assert.False(storage.IsModifiable);
        await Assert.ThrowsAsync<CloudProviderException>(()=>provider.DeleteItemAsync(storage.Path));
        Assert.Equal(0,device.Deletes);
        hub.SetPortableDevices([]);
        Assert.Null(hub.For(location));
        await Assert.ThrowsAsync<CloudProviderException>(() => provider.ListDirectoryAsync("/"));
        var replacement = device.Provider();
        hub.SetPortableDevices([replacement]);
        Assert.Single(await replacement.ListDirectoryAsync("/"));
        await Assert.ThrowsAsync<CloudProviderException>(() => provider.ListDirectoryAsync("/"));
    }

    [Fact]
    public async Task BrowseCreateUploadRenameDownloadDeleteAndCapacity()
    {
        var d=new Device();var p=d.Provider();
        var book=Assert.Single(await p.ListDirectoryAsync("/Storage/Books"));
        Assert.Equal(4,book.Size);
        Assert.Equal(book.Id,(await p.GetFileMetadataAsync("/storage/books/BOOK.EPUB")).Id);
        await p.CreateDirectoryAsync("/Storage/New");
        await p.CreateDirectoryAsync("/Storage/New");
        string source=Path.Combine(_tmp,"source.txt");
        await File.WriteAllBytesAsync(source,[9,8,7]);
        long uploaded=0,downloaded=0;
        await p.UploadFileAsync(source,"/Storage/New/a.txt",delta=>uploaded+=delta);
        Assert.Equal(3,uploaded);
        await Assert.ThrowsAsync<CloudProviderException>(()=>p.UploadFileAsync(source,"/Storage/New/a.txt"));
        await p.RenameItemAsync("/Storage/New/a.txt","b.txt");
        await Assert.ThrowsAsync<CloudProviderException>(()=>p.RemoveEmptyDirectoryAsync("/Storage/New"));
        string target=Path.Combine(_tmp,"target.txt");
        await p.DownloadFileAsync("/Storage/New/b.txt",target,delta=>downloaded+=delta);
        Assert.Equal(3,downloaded);
        Assert.Equal(new byte[]{9,8,7},await File.ReadAllBytesAsync(target));
        Assert.Equal(500,await p.AvailableSpaceAsync("/Storage/New"));
        await p.DeleteItemAsync("/Storage/New/b.txt");
        await p.RemoveEmptyDirectoryAsync("/Storage/New");
        Assert.False(d.Entries.ContainsKey("/Storage/New"));
    }

    [Theory]
    [InlineData("/Storage/../book.epub")]
    [InlineData("/Storage//Books")]
    [InlineData("/Storage/Books/bad:name")]
    [InlineData("/Storage/Books/")]
    public async Task InvalidPathsAreRejected(string path)
    {
        var d=new Device();var p=d.Provider();
        await Assert.ThrowsAsync<CloudProviderException>(()=>p.GetFileMetadataAsync(path));
        Assert.Equal(0,d.Deletes);
    }

    [Fact]
    public async Task DuplicateNamesAreRejectedRatherThanSelectingFirstObject()
    {
        var d=new Device();var p=d.Provider();
        d.Add("/Storage/Books/BOOK.EPUB",false,[7]);
        await Assert.ThrowsAsync<CloudProviderException>(()=>p.DeleteItemAsync("/Storage/Books/book.epub"));
        Assert.Equal(0,d.Deletes);
    }

    [Fact]
    public async Task DeviceHashUsesStreamNotASecondStagedCopy()
    {
        var d=new Device();var p=d.Provider();
        var item=Assert.Single(await p.ListDirectoryAsync("/Storage/Books"));
        string hash=await FileInspection.Sha256Async(p,item,_tmp,remoteLimit:1);
        Assert.Equal(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(new byte[]{1,2,3,4})),hash);
        Assert.Empty(Directory.GetFiles(_tmp));
    }

    [Fact]
    public async Task InterruptedDownloadRetainsPriorLocalFile()
    {
        var d=new Device{InterruptDownload=true};var p=d.Provider();
        string target=Path.Combine(_tmp,"book.epub");
        await File.WriteAllTextAsync(target,"previous");
        await Assert.ThrowsAsync<CloudProviderException>(()=>p.DownloadFileAsync("/Storage/Books/book.epub",target));
        Assert.Equal("previous",await File.ReadAllTextAsync(target));
        Assert.Single(Directory.GetFiles(_tmp));
    }

    [Fact]
    public async Task CancelledDownloadLeavesNoPartial()
    {
        var d=new Device();var p=d.Provider();using var cts=new CancellationTokenSource();
        string target=Path.Combine(_tmp,"book.epub");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>p.DownloadFileAsync("/Storage/Books/book.epub",target,_=>cts.Cancel(),cts.Token));
        Assert.Empty(Directory.GetFiles(_tmp));
    }

    private static async Task<TransferProgress> Run(TransferRequest request)
    {
        var progress=TransferEngine.CreateProgress(request,PanelSide.Right);
        await TransferEngine.RunAsync(request,progress);
        return progress;
    }

    [Theory]
    [InlineData(false,false)]
    [InlineData(true,false)]
    [InlineData(false,true)]
    public async Task MoveFromDiskDeletesOnlyAfterVerifiedArrival(bool interrupt,bool corrupt)
    {
        var d=new Device{InterruptUpload=interrupt,CorruptUpload=corrupt};var p=d.Provider();
        string file=Path.Combine(_tmp,"moving.txt");
        await File.WriteAllBytesAsync(file,[1,2,3]);
        var item=await LocalFileProvider.Shared.GetFileMetadataAsync(file);
        var progress=await Run(new TransferRequest(LocalFileProvider.Shared,[item],p,"/Storage/Books",IsMove:true));
        Assert.Equal(interrupt||corrupt,File.Exists(file));
        Assert.Equal(interrupt||corrupt?1:0,progress.FailureCount);
        if(!interrupt&&!corrupt)Assert.Equal(new byte[]{1,2,3},d.Entries["/Storage/Books/moving.txt"].Bytes);
    }

    [Fact]
    public async Task VerifiedMoveOutOfDeviceCopiesBytesThenDeletesSource()
    {
        var d=new Device();var p=d.Provider();
        var book=Assert.Single(await p.ListDirectoryAsync("/Storage/Books"));
        var progress=await Run(new TransferRequest(p,[book],LocalFileProvider.Shared,_tmp,IsMove:true));
        Assert.Equal(0,progress.FailureCount);
        Assert.Equal(new byte[]{1,2,3,4},await File.ReadAllBytesAsync(Path.Combine(_tmp,"book.epub")));
        Assert.False(d.Entries.ContainsKey(book.Path));
        Assert.Equal(1,d.Deletes);
    }

    [Fact]
    public async Task MoveBetweenDevicesWithSameFriendlyNameUsesDistinctProviders()
    {
        var source=new Device();var destination=new Device();
        var p=source.Provider("one");var q=destination.Provider("two");
        Assert.NotEqual(p.DeviceId,q.DeviceId);
        Assert.NotEqual(p.CacheId,q.CacheId);
        await q.CreateDirectoryAsync("/Storage/Target");
        var book=Assert.Single(await p.ListDirectoryAsync("/Storage/Books"));
        var progress=await Run(new TransferRequest(p,[book],q,"/Storage/Target",IsMove:true));
        Assert.Equal(0,progress.FailureCount);
        Assert.False(source.Entries.ContainsKey(book.Path));
        Assert.True(destination.Entries.ContainsKey("/Storage/Books/book.epub"));
        Assert.Equal(new byte[]{1,2,3,4},destination.Entries["/Storage/Target/book.epub"].Bytes);
    }
}
