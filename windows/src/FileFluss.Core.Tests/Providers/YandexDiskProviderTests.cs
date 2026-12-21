// FileFluss fork — GPL-3.0.
using System.Net;
using FileFluss.Core.Models;
using FileFluss.Core.Providers;
using FileFluss.Core.Providers.YandexDisk;
using FileFluss.Core.Security;
using FileFluss.Core.Tests.Support;

namespace FileFluss.Core.Tests.Providers;

public sealed class YandexDiskProviderTests
{
    private readonly Guid _id = Guid.NewGuid();
    private readonly MemoryCredentialStore _store = new();
    private readonly FakeHttpHandler _http = new();
    private string Key => $"yandexDisk.{_id}";

    private YandexDiskProvider Provider(string token = "test-token")
    {
        _store.Save(Key, new YandexDiskProvider.Session(token));
        return new YandexDiskProvider(_id, _store, _http);
    }

    [Fact]
    public void RegistryAndCredentialRestoration()
    {
        using var provider = CloudProviderRegistry.Create(CloudProviderType.YandexDisk, _id, _store);
        Assert.IsType<YandexDiskProvider>(provider);
        Assert.False(provider.IsAuthenticated);
        using var restored = Provider();
        Assert.True(restored.IsAuthenticated);
        Assert.Empty(_http.Requests);
        Assert.DoesNotContain("test-token", restored.GetEditableConnectValues().Values);
    }

    [Fact]
    public async Task TokenConnectionValidatesAndKeepsPreviousCredentialsOnFailure()
    {
        _http.OnJson(HttpMethod.Get, "cloud-api.yandex.net/v1/disk?", "{}");
        _http.OnJson(HttpMethod.Get, "/resources?path=disk%3A%2F&limit=1", """{"type":"dir"}""");
        _http.On(HttpMethod.Get, "cloud-api.yandex.net/v1/disk", (request, _) =>
            request.Headers.Authorization?.Parameter == "new-token"
                ? FakeHttpHandler.Json("""{"user":{"display_name":"Test"}}""")
                : FakeHttpHandler.Json("{}", HttpStatusCode.Unauthorized));
        using var provider = Provider();
        var result = await provider.ConnectAsync(new ConnectValues("token", new Dictionary<string,string> { ["token"]="new-token" }), new ScriptedConnectPrompt());
        Assert.Equal("Test",result.AccountLabel);
        Assert.Equal("new-token",_store.Load<YandexDiskProvider.Session>(Key)!.AccessToken);
        await Assert.ThrowsAsync<CloudProviderException>(() =>
            provider.ConnectAsync(new ConnectValues("token", new Dictionary<string,string> { ["token"]="bad-token" }),new ScriptedConnectPrompt()));
        Assert.Equal("new-token",_store.Load<YandexDiskProvider.Session>(Key)!.AccessToken);
    }

    [Fact]
    public async Task ListingFollowsPaginationAndMapsMetadata()
    {
        _http.OnJson(HttpMethod.Get, "offset=0",
            """{"type":"dir","_embedded":{"offset":0,"total":2,"items":[{"name":"Фото","path":"disk:/Фото","type":"dir"}]}}""");
        _http.OnJson(HttpMethod.Get, "offset=1",
            """{"type":"dir","_embedded":{"offset":1,"total":2,"items":[{"name":"a.txt","path":"disk:/a.txt","type":"file","size":12,"modified":"2026-01-02T03:04:05Z"}]}}""");
        using var provider = Provider();
        var items = await provider.ListDirectoryAsync("/");
        Assert.Equal(2,items.Count);
        Assert.True(items[0].IsDirectory);
        Assert.Equal("/Фото",items[0].Path);
        Assert.Equal(12,items[1].Size);
        Assert.All(_http.Requests, r => Assert.Equal("OAuth test-token",r.Headers["Authorization"]));
    }

    [Fact]
    public async Task RejectsListingOutsideRequestedDirectory()
    {
        _http.OnJson(HttpMethod.Get, "/resources?", """{"type":"dir","_embedded":{"total":1,"items":[{"name":"elsewhere","path":"disk:/elsewhere","type":"dir"}]}}""");
        using var provider=Provider();
        var error=await Assert.ThrowsAsync<CloudProviderException>(()=>provider.ListDirectoryAsync("/sub"));
        Assert.Equal(CloudErrorKind.InvalidResponse,error.Kind);
    }

    [Fact]
    public async Task SignedTransfersNeverCarryOAuthHeader()
    {
        _http.OnJson(HttpMethod.Get,"/resources/download", """{"href":"https://transfer.example.test/download"}""");
        _http.OnBytes(HttpMethod.Get,"transfer.example.test/download",[1,2,3]);
        _http.OnJson(HttpMethod.Get,"/resources/upload", """{"href":"https://transfer.example.test/upload"}""");
        _http.OnText(HttpMethod.Put,"transfer.example.test/upload","",HttpStatusCode.Created);
        using var provider=Provider();
        var tmp=Path.Combine(Path.GetTempPath(),"ff-yandex-"+Guid.NewGuid().ToString("N"));
        try
        {
            long down=0,up=0;
            await provider.DownloadFileAsync("/test.bin",tmp,b=>down+=b);
            Assert.Equal(new byte[]{1,2,3},await File.ReadAllBytesAsync(tmp));
            Assert.Equal(3,down);
            await provider.UploadFileAsync(tmp,"/test.bin",b=>up+=b);
            Assert.Equal(3,up);
            Assert.All(_http.Requests.Where(r=>r.Uri.Host=="transfer.example.test"),r=>Assert.False(r.Headers.ContainsKey("Authorization")));
        }
        finally { File.Delete(tmp); }
    }

    [Fact]
    public async Task DeleteUsesTrashAndWaitsForOperation()
    {
        _http.OnJson(HttpMethod.Delete,"permanently=false", """{"href":"https://cloud-api.yandex.net/v1/disk/operations/op1"}""",HttpStatusCode.Accepted);
        _http.OnJson(HttpMethod.Get,"/operations/op1", """{"status":"success"}""");
        using var provider=Provider();
        await provider.DeleteItemAsync("/file");
        Assert.Equal(2,_http.Requests.Count);
        await Assert.ThrowsAsync<CloudProviderException>(()=>provider.DeleteItemAsync("/"));
        Assert.Equal(2,_http.Requests.Count);
    }

    [Fact]
    public async Task RejectsForeignOperationLinkWithoutLeakingToken()
    {
        _http.OnJson(HttpMethod.Delete,"permanently=false", """{"href":"https://transfer.example.test/op"}""",HttpStatusCode.Accepted);
        using var provider=Provider();
        await Assert.ThrowsAsync<CloudProviderException>(()=>provider.DeleteItemAsync("/file"));
        Assert.Single(_http.Requests);
    }

    [Fact]
    public async Task CopyMoveAndQuota()
    {
        _http.OnJson(HttpMethod.Post,"/resources/copy","{}",HttpStatusCode.Created);
        _http.OnJson(HttpMethod.Post,"/resources/move","{}",HttpStatusCode.Created);
        _http.OnJson(HttpMethod.Get,"/v1/disk", """{"used_space":123,"total_space":1000}""");
        using var provider=Provider();
        await provider.CopyItemAsync("/a","/b");
        await provider.RenameItemAsync("/b","c");
        var quota=await provider.StorageQuotaAsync();
        Assert.Equal(877,quota!.FreeBytes);
        Assert.All(_http.Requests.Where(r=>r.Method==HttpMethod.Post),r=>Assert.Contains("overwrite=false",r.Uri.Query));
    }

    [Fact]
    public async Task ConcurrentExpiredTokenRefreshIsSingleFlight()
    {
        _store.Save(Key,new YandexDiskProvider.Session("expired","refresh","app","secret",DateTimeOffset.UtcNow.AddMinutes(-2)));
        _http.OnJson(HttpMethod.Post,"oauth.yandex.ru/token", """{"access_token":"fresh","refresh_token":"rotated","expires_in":3600}""");
        _http.OnJson(HttpMethod.Get,"/v1/disk", """{"used_space":0,"total_space":100}""");
        using var provider=new YandexDiskProvider(_id,_store,_http);
        await Task.WhenAll(Enumerable.Range(0,8).Select(_=>provider.StorageQuotaAsync()));
        Assert.Single(_http.Requests, r=>r.Method==HttpMethod.Post);
        Assert.Equal("rotated",_store.Load<YandexDiskProvider.Session>(Key)!.RefreshToken);
        Assert.All(_http.Requests.Where(r=>r.Method==HttpMethod.Get),r=>Assert.Equal("OAuth fresh",r.Headers["Authorization"]));
    }

    [Fact]
    public async Task BrowserCodeUsesPkceAndDoesNotNeedLocalCallback()
    {
        _http.OnJson(HttpMethod.Post, "oauth.yandex.ru/token",
            """{"access_token":"access","refresh_token":"refresh","expires_in":3600}""");
        _http.OnJson(HttpMethod.Get, "/resources?path=disk%3A%2F&limit=1", """{"type":"dir"}""");
        _http.OnJson(HttpMethod.Get, "cloud-api.yandex.net/v1/disk", """{"user":{"login":"account"}}""");
        using var provider = new YandexDiskProvider(_id, _store, _http);
        Uri? opened = null;
        provider.OpenBrowser = uri => opened = uri;
        var prompt = new ScriptedConnectPrompt();
        prompt.Codes.Enqueue("code123");
        var result = await provider.ConnectAsync(new ConnectValues("browser", new Dictionary<string,string>
        { ["clientId"] = "app", ["clientSecret"] = "secret" }), prompt);
        Assert.Equal("account", result.AccountLabel);
        Assert.NotNull(opened);
        Assert.Equal("oauth.yandex.ru", opened.Host);
        Assert.Contains("redirect_uri=https%3A%2F%2Foauth.yandex.ru%2Fverification_code", opened.Query);
        Assert.Contains("code_challenge_method=S256", opened.Query);
        Assert.DoesNotContain("secret", opened.Query);
        var token = _http.Single(HttpMethod.Post, "/token");
        Assert.Contains("code=code123", token.Body);
        Assert.Contains("code_verifier=", token.Body);
        Assert.Equal("refresh", _store.Load<YandexDiskProvider.Session>(Key)!.RefreshToken);
        Assert.Null(prompt.StatusLines.Last());
    }

    [Fact]
    public async Task ManualTokenUnauthorizedDoesNotRetryWithoutRefreshCredentials()
    {
        _http.OnJson(HttpMethod.Get, "/resources?", "{}", HttpStatusCode.Unauthorized);
        using var provider = Provider();
        var error = await Assert.ThrowsAsync<CloudProviderException>(() => provider.GetFileMetadataAsync("/secret"));
        Assert.Equal(CloudErrorKind.Unauthorized, error.Kind);
        Assert.Single(_http.Requests);
    }

    [Fact]
    public async Task MissingResourceIsNotFound()
    {
        _http.OnJson(HttpMethod.Get, "/resources?", "{}", HttpStatusCode.NotFound);
        using var provider = Provider();
        var error = await Assert.ThrowsAsync<CloudProviderException>(() => provider.GetFileMetadataAsync("/missing"));
        Assert.Equal(CloudErrorKind.NotFound, error.Kind);
    }

    [Fact]
    public async Task SharingUsesPublishAndUnpublish()
    {
        _http.OnJson(HttpMethod.Put, "/resources/publish?", "{}");
        _http.OnJson(HttpMethod.Get, "/resources?", """{"public_url":"https://disk.yandex.ru/d/test"}""");
        _http.OnJson(HttpMethod.Put, "/resources/unpublish?", "{}");
        using var provider = Provider();
        var link = await provider.CreateShareLinkAsync("/test", new ShareLinkOptions());
        Assert.NotNull(link);
        Assert.Contains("disk.yandex.ru/d/test", link.ToString());
        await provider.RemoveShareLinkAsync("/test");
        Assert.Equal(3, _http.Requests.Count);
    }
}
