// FileFluss Windows fork - GPL-3.0-or-later.
using System.IO;
using FileFluss.App.Services;
using FileFluss.Core.Models;
using FileFluss.Core.Providers;
using FileFluss.Core.Security;
using FileFluss.Core.Services;

namespace FileFluss.App.Tests;

public sealed class QuotaConcurrencyTests : IDisposable
{
    private readonly string _folder=Directory.CreateTempSubdirectory("ff-quota-").FullName;
    public void Dispose()=>Directory.Delete(_folder,true);

    [Fact]
    public async Task ConcurrentReadersAndInvalidatorsDoNotCorruptQuotaState()
    {
        var service=new AccountsService(new AccountStore(Path.Combine(_folder,"accounts.json")),new ProviderHub(),new MemoryCredentialStore());
        var ids=Enumerable.Range(0,128).Select(_=>Guid.NewGuid()).ToArray();
        await Task.WhenAll(Enumerable.Range(0,12).Select(worker=>Task.Run(async ()=>{
            for(int i=0;i<1000;i++)
            {
                var id=ids[(i+worker)%ids.Length];
                service.InvalidateQuota(id);
                Assert.Null(await service.QuotaAsync(id));
                Assert.Null(service.CachedQuota(id));
            }
        }))).WaitAsync(TimeSpan.FromSeconds(15));
    }

    [Fact]
    public async Task SameFlightIsSharedAndInvalidatedResponseCannotBecomeFresh()
    {
        var creds=new MemoryCredentialStore();
        var service=new AccountsService(new AccountStore(Path.Combine(_folder,"accounts.json")),new ProviderHub(),creds);
        var provider=new QuotaProbe(Guid.NewGuid(),creds);
        var id=service.Add(provider,new ConnectResult(null)).Id;
        var first=service.QuotaAsync(id);
        await provider.Started[0].Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Same(first,service.QuotaAsync(id));
        service.InvalidateQuota(id);
        provider.Results[0].SetResult(CloudStorageQuota.FromCapacity(20,100));
        Assert.Null(await first.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Null(service.CachedQuota(id));

        var next=service.QuotaAsync(id);
        await provider.Started[1].Task.WaitAsync(TimeSpan.FromSeconds(5));
        var fresh=CloudStorageQuota.FromCapacity(15,100);
        provider.Results[1].SetResult(fresh);
        Assert.Equal(fresh,await next.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(fresh,await service.QuotaAsync(id));
    }

    private sealed class QuotaProbe(Guid id, ICredentialStore credentials):CloudProvider(id,credentials)
    {
        public readonly TaskCompletionSource[] Started=Enumerable.Range(0,2).Select(_=>new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();
        public readonly TaskCompletionSource<CloudStorageQuota?>[] Results=Enumerable.Range(0,2).Select(_=>new TaskCompletionSource<CloudStorageQuota?>(TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();
        private int _calls;
        public override CloudProviderType ProviderType=>CloudProviderType.WebDav;
        protected override string CredentialKeyPrefix=>"fixture-quota";
        public override bool IsAuthenticated=>true;
        public override ConnectSpec ConnectSpec=>new(Array.Empty<ConnectMode>());
        public override Task<CloudStorageQuota?> StorageQuotaAsync(CancellationToken ct=default)
        {
            int i=Interlocked.Increment(ref _calls)-1;
            Started[i].TrySetResult();
            return Results[i].Task;
        }
        public override Task<ConnectResult> ConnectAsync(ConnectValues values,IConnectPrompt prompt,CancellationToken ct=default)=>throw new NotSupportedException();
        public override Task<IReadOnlyList<CloudFileItem>> ListDirectoryAsync(string path,CancellationToken ct=default)=>throw new NotSupportedException();
        public override Task DownloadFileAsync(string remotePath,string localPath,ByteProgress? onBytes=null,CancellationToken ct=default)=>throw new NotSupportedException();
        public override Task UploadFileAsync(string localPath,string remotePath,ByteProgress? onBytes=null,CancellationToken ct=default)=>throw new NotSupportedException();
        public override Task DeleteItemAsync(string path,CancellationToken ct=default)=>throw new NotSupportedException();
        public override Task CreateDirectoryAsync(string path,CancellationToken ct=default)=>throw new NotSupportedException();
        public override Task RenameItemAsync(string path,string newName,CancellationToken ct=default)=>throw new NotSupportedException();
        public override Task<CloudFileItem> GetFileMetadataAsync(string path,CancellationToken ct=default)=>throw new NotSupportedException();
    }
}
