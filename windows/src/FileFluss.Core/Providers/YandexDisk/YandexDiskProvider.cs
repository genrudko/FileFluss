// FileFluss fork — GPL-3.0. See LICENSE at the repository root.
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using FileFluss.Core.IO;
using FileFluss.Core.Models;
using FileFluss.Core.Net;
using FileFluss.Core.Security;

namespace FileFluss.Core.Providers.YandexDisk;

[CloudProvider(CloudProviderType.YandexDisk)]
public sealed class YandexDiskProvider : CloudProvider
{
    public override bool CanRenameWithoutOverwrite=>true;
    public override bool CanMoveNatively=>true;

    private const string Api = "https://cloud-api.yandex.net/v1/disk";
    private const string OAuth = "https://oauth.yandex.ru";
    private const string Verification = OAuth + "/verification_code";
    private readonly HttpClient _http;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile Session? _session;

    internal sealed record Session(string AccessToken, string? RefreshToken = null,
        string? ClientId = null, string? ClientSecret = null, DateTimeOffset? Expires = null)
    {
        internal Guid Generation { get; init; } = Guid.NewGuid();
        public override string ToString() => "Yandex Disk credentials (redacted)";
    }

    public YandexDiskProvider(Guid accountId, ICredentialStore credentials)
        : this(accountId, credentials, null) { }

    internal YandexDiskProvider(Guid accountId, ICredentialStore credentials, HttpMessageHandler? handler)
        : base(accountId, credentials)
    {
        // Never follow an API redirect with an authorization header. Signed transfer
        // links use a separate request with no OAuth credentials.
        _http = handler is null ? CloudHttp.Create(allowAutoRedirect: false)
            : new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        _session = Credentials.Load<Session>(CredentialKey);
    }

    internal Action<Uri> OpenBrowser { get; set; } = BrowserLauncher.Open;
    public override CloudProviderType ProviderType => CloudProviderType.YandexDisk;
    protected override string CredentialKeyPrefix => "yandexDisk";
    public override bool IsAuthenticated => _session is not null;

    public override ConnectSpec ConnectSpec { get; } = new ConnectSpec(new ConnectMode[]
    {
        new("browser", "Browser Login", new ConnectField[]
        {
            new("clientId", ConnectFieldKind.Text, "Client ID"),
            new("clientSecret", ConnectFieldKind.Password, "Client Secret"),
            ConnectField.Info("Register a Yandex OAuth application with Disk read, write and info permissions. Use https://oauth.yandex.ru/verification_code as the redirect URI."),
            ConnectField.Link("Yandex OAuth", OAuth + "/"),
            ConnectField.Info("After signing in, enter the confirmation code shown in your browser.")
        }) { OpensBrowser = true },
        new("token", "Access Token", new ConnectField[]
        {
            new("token", ConnectFieldKind.Password, "Access Token"),
            ConnectField.Info("Use a Yandex Disk OAuth token with read, write and info permissions.")
        })
    });

    public override IReadOnlyDictionary<string,string> GetEditableConnectValues()
        => _session is { ClientId: { } clientId }
            ? new Dictionary<string,string> { [ConnectSpec.ModeKey] = "browser", ["clientId"] = clientId }
            : new Dictionary<string,string> { [ConnectSpec.ModeKey] = "token" };

    public override IReadOnlyDictionary<string,string> GetSavedSecretValues()
        => _session is { ClientSecret: { } secret }
            ? new Dictionary<string,string> { ["clientSecret"] = secret }
            : _session is { } stored ? new Dictionary<string,string> { ["token"] = stored.AccessToken }
            : new Dictionary<string,string>();

    private static string Query(string url, params (string Key, string Value)[] values)
        => url + (values.Length == 0 ? "" : "?" + string.Join("&", values.Select(v =>
            Uri.EscapeDataString(v.Key) + "=" + Uri.EscapeDataString(v.Value))));

    private static string PathValue(string path, bool allowRoot = true)
    {
        if (CloudPath.IsTraversalName(path) || path.Any(char.IsControl))
            throw CloudProviderException.CommandFailed(Localization.L("Invalid path."));
        var normalized = CloudPath.Normalize(path);
        if (!allowRoot && normalized == "/")
            throw CloudProviderException.CommandFailed(Localization.L("The root folder cannot be modified."));
        return "disk:" + normalized;
    }

    private static string RequiredString(JsonElement obj, string key)
        => StringOrNull(obj, key) is { Length: > 0 } value ? value : throw CloudProviderException.InvalidResponse();

    private static string? StringOrNull(JsonElement obj, string key)
        => obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(key, out var value)
            && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static long? Number(JsonElement obj, string key)
        => obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(key, out var value)
            && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long n) ? n : null;

    private static DateTimeOffset Date(JsonElement obj, string key)
        => DateTimeOffset.TryParse(StringOrNull(obj, key), CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind, out var date) ? date : CloudFileItem.UnknownDate;

    private static Uri Https(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps
            || uri.UserInfo.Length != 0 || !uri.IsDefaultPort)
            throw CloudProviderException.InvalidResponse();
        return uri;
    }

    private static bool IsApi(Uri uri) => uri.Host.Equals("cloud-api.yandex.net", StringComparison.OrdinalIgnoreCase)
        && (uri.AbsolutePath == "/v1/disk" || uri.AbsolutePath.StartsWith("/v1/disk/", StringComparison.Ordinal));

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response, CancellationToken ct)
        => await response.ReadJsonAsync<JsonElement>(ct).ConfigureAwait(false);

    private async Task<Session> ExchangeAsync(string clientId, string secret,
        (string Key, string Value)[] grant, string? oldRefresh, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, OAuth + "/token")
        {
            Content = CloudHttp.FormContent(grant.Concat(new[] { ("client_id", clientId), ("client_secret", secret) }).ToArray())
        };
        using var response = await _http.SendApiAsync(request, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            if ((int)response.StatusCode is 400 or 401 or 403)
                throw CloudProviderException.InvalidCredentials();
            CloudHttp.ThrowForStatus(response);
        }
        var result = await JsonAsync(response, ct).ConfigureAwait(false);
        var expires = Number(result, "expires_in");
        return new Session(RequiredString(result, "access_token"), StringOrNull(result, "refresh_token") ?? oldRefresh,
            clientId, secret, expires is > 0 and < 3155760000
                ? DateTimeOffset.UtcNow.AddSeconds(expires.Value) : null);
    }

    public override async Task<ConnectResult> ConnectAsync(ConnectValues values, IConnectPrompt prompt, CancellationToken cancellationToken = default)
    {
        var ct = cancellationToken;
        Session candidate;
        if (values.Mode == "token")
        {
            var token = values.GetTrimmed("token");
            if (string.IsNullOrWhiteSpace(token)) throw CloudProviderException.InvalidCredentials();
            candidate = new Session(token);
        }
        else if (values.Mode == "browser")
        {
            var clientId = values.GetTrimmed("clientId");
            var secret = values.Get("clientSecret");
            if (string.IsNullOrWhiteSpace(clientId) || string.IsNullOrWhiteSpace(secret))
                throw CloudProviderException.InvalidCredentials();
            var verifier = Pkce.CreateVerifier();
            var authorize = Query(OAuth + "/authorize", ("response_type","code"), ("client_id",clientId),
                ("redirect_uri",Verification), ("force_confirm","yes"),
                ("code_challenge",Pkce.Challenge(verifier)), ("code_challenge_method","S256"));
            prompt.ShowStatus(Localization.L("Waiting for sign-in in browser…"));
            try
            {
                OpenBrowser(new Uri(authorize));
                var code = await prompt.RequestCodeAsync(Localization.L("Confirmation code"),
                    Localization.L("Enter the confirmation code shown by Yandex in your browser."), ct).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(code)) throw new OperationCanceledException(ct);
                candidate = await ExchangeAsync(clientId, secret,
                    [("grant_type","authorization_code"),("code",code.Trim()),("code_verifier",verifier)], null, ct).ConfigureAwait(false);
            }
            finally { prompt.ShowStatus(null); }
        }
        else throw CloudProviderException.InvalidCredentials();

        // Verify the candidate before replacing any working credentials.
        using var infoResponse = await SendAuthenticatedAsync(HttpMethod.Get, new Uri(Api), candidate.AccessToken, ct).ConfigureAwait(false);
        CloudHttp.ThrowForStatus(infoResponse);
        var info = await JsonAsync(infoResponse, ct).ConfigureAwait(false);
        using var rootResponse = await SendAuthenticatedAsync(HttpMethod.Get,
            new Uri(Query(Api + "/resources", ("path","disk:/"),("limit","1"))), candidate.AccessToken, ct).ConfigureAwait(false);
        CloudHttp.ThrowForStatus(rootResponse, "/");
        var root = await JsonAsync(rootResponse, ct).ConfigureAwait(false);
        if (StringOrNull(root, "type") != "dir") throw CloudProviderException.InvalidResponse();

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try { Credentials.Save(CredentialKey, candidate); _session = candidate; }
        finally { _gate.Release(); }
        return new ConnectResult(Label(info));
    }

    private static string? Label(JsonElement info)
        => info.ValueKind == JsonValueKind.Object && info.TryGetProperty("user", out var user) ? StringOrNull(user, "display_name") ?? StringOrNull(user, "login") : null;

    private async Task<Session> ValidSessionAsync(Guid generation, string? rejectedToken, CancellationToken ct)
    {
        var current = _session ?? throw CloudProviderException.NotAuthenticated();
        if (current.Generation != generation) throw CloudProviderException.Cancelled();
        if (rejectedToken is null && (current.Expires is null || current.Expires > DateTimeOffset.UtcNow.AddMinutes(1)))
            return current;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            current = _session ?? throw CloudProviderException.NotAuthenticated();
            if (current.Generation != generation) throw CloudProviderException.Cancelled();
            if (rejectedToken is not null && current.AccessToken != rejectedToken) return current;
            if (rejectedToken is null && (current.Expires is null || current.Expires > DateTimeOffset.UtcNow.AddMinutes(1)))
                return current;
            if (current.RefreshToken is null || current.ClientId is null || current.ClientSecret is null)
                throw CloudProviderException.Unauthorized();
            Session next;
            try
            {
                next = await ExchangeAsync(current.ClientId, current.ClientSecret,
                    [("grant_type","refresh_token"),("refresh_token",current.RefreshToken)],
                    current.RefreshToken, ct).ConfigureAwait(false);
            }
            catch (CloudProviderException e) when (e.Kind == CloudErrorKind.InvalidCredentials)
            { throw CloudProviderException.Unauthorized(); }
            next = next with { Generation = generation };
            Credentials.Save(CredentialKey, next);
            _session = next;
            return next;
        }
        finally { _gate.Release(); }
    }

    private async Task<HttpResponseMessage> SendAuthenticatedAsync(HttpMethod method, Uri uri, string token, CancellationToken ct)
    {
        if (!IsApi(Https(uri.AbsoluteUri))) throw CloudProviderException.InvalidResponse();
        using var request = new HttpRequestMessage(method, uri);
        request.Headers.Authorization = new AuthenticationHeaderValue("OAuth", token);
        return await _http.SendApiAsync(request, ct).ConfigureAwait(false);
    }

    private async Task<HttpResponseMessage> RequestAsync(HttpMethod method, string url, CancellationToken ct)
    {
        var uri = Https(url);
        var generation = (_session ?? throw CloudProviderException.NotAuthenticated()).Generation;
        var session = await ValidSessionAsync(generation, null, ct).ConfigureAwait(false);
        var response = await SendAuthenticatedAsync(method, uri, session.AccessToken, ct).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.Unauthorized) return response;
        response.Dispose();
        session = await ValidSessionAsync(generation, session.AccessToken, ct).ConfigureAwait(false);
        return await SendAuthenticatedAsync(method, uri, session.AccessToken, ct).ConfigureAwait(false);
    }

    private async Task<JsonElement> GetAsync(string url, CancellationToken ct, string? path = null)
    {
        using var response = await RequestAsync(HttpMethod.Get, url, ct).ConfigureAwait(false);
        CloudHttp.ThrowForStatus(response, path);
        return await JsonAsync(response, ct).ConfigureAwait(false);
    }

    private string Resource(string path, params (string Key, string Value)[] extra)
        => Query(Api + "/resources", new[] { ("path",PathValue(path)) }.Concat(extra).ToArray());

    private static CloudFileItem Map(JsonElement item)
    {
        var path = RequiredString(item, "path");
        if (!path.StartsWith("disk:/", StringComparison.Ordinal)) throw CloudProviderException.InvalidResponse();
        path = path[5..];
        if (PathValue(path) != "disk:" + path) throw CloudProviderException.InvalidResponse();
        var name = RequiredString(item, "name");
        if (path != "/" && (name != CloudPath.Name(path) || name.Contains('/') || name.Contains('\\')))
            throw CloudProviderException.InvalidResponse();
        var kind = RequiredString(item, "type");
        if (kind is not ("dir" or "file")) throw CloudProviderException.InvalidResponse();
        var directory = kind == "dir";
        var size = directory ? 0 : Number(item,"size") ?? throw CloudProviderException.InvalidResponse();
        if (size < 0) throw CloudProviderException.InvalidResponse();
        return new CloudFileItem(StringOrNull(item,"resource_id") ?? path, name, path, directory, size,
            Date(item,"modified"))
        { CreationDate = Date(item,"created"), IsHidden = CloudFileItem.IsDotHidden(name) };
    }

    public override async Task<IReadOnlyList<CloudFileItem>> ListDirectoryAsync(string path, CancellationToken cancellationToken = default)
    {
        var ct = cancellationToken;
        var normalized = CloudPath.Normalize(path);
        var list = new List<CloudFileItem>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        const int pageSize = 200;
        var offset = 0;
        for (int page = 0; page < 10000; page++)
        {
            var data = await GetAsync(Resource(path, ("limit",pageSize.ToString(CultureInfo.InvariantCulture)),
                ("offset",offset.ToString(CultureInfo.InvariantCulture))), ct, path).ConfigureAwait(false);
            if (StringOrNull(data, "type") != "dir" ||
                !data.TryGetProperty("_embedded", out var embedded) ||
                !embedded.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
                throw CloudProviderException.InvalidResponse();
            if (Number(embedded,"offset") is { } actual && actual != offset)
                throw CloudProviderException.InvalidResponse();
            foreach (var item in items.EnumerateArray())
            {
                var mapped = Map(item);
                if (CloudPath.Parent(mapped.Path) != normalized || !seen.Add(mapped.Path))
                    throw CloudProviderException.InvalidResponse();
                list.Add(mapped);
            }
            var count = items.GetArrayLength();
            offset = checked(offset + count);
            var total = Number(embedded,"total");
            if (total.HasValue ? offset >= total.Value : count < pageSize) return list;
            if (count == 0) throw CloudProviderException.InvalidResponse();
        }
        throw CloudProviderException.InvalidResponse();
    }

    public override async Task<CloudFileItem> GetFileMetadataAsync(string path, CancellationToken cancellationToken = default)
    {
        var item = Map(await GetAsync(Resource(path,("limit","0")), cancellationToken, path).ConfigureAwait(false));
        if (item.Path != CloudPath.Normalize(path)) throw CloudProviderException.InvalidResponse();
        return item;
    }

    private async Task<Uri> TransferLinkAsync(string action, string path, CancellationToken ct)
    {
        var parameters = action == "upload"
            ? new[] { ("path",PathValue(path,false)), ("overwrite","true") }
            : new[] { ("path",PathValue(path,false)) };
        var link = await GetAsync(Query(Api + "/resources/" + action, parameters), ct, path).ConfigureAwait(false);
        return Https(RequiredString(link,"href"));
    }

    private async Task<HttpResponseMessage> DownloadResponseAsync(Uri uri, CancellationToken ct)
    {
        for (int redirect = 0; redirect < 6; redirect++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            var response = await _http.SendTransferAsync(request, ct).ConfigureAwait(false);
            if ((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308)) return response;
            using (response)
            {
                var location = response.Headers.Location ?? throw CloudProviderException.InvalidResponse();
                uri = Https(new Uri(uri, location).AbsoluteUri);
            }
        }
        throw CloudProviderException.InvalidResponse();
    }

    public override async Task DownloadFileAsync(string remotePath, string localPath, ByteProgress? onBytes = null,
        CancellationToken cancellationToken = default)
    {
        var ct = cancellationToken;
        var uri = await TransferLinkAsync("download", remotePath, ct).ConfigureAwait(false);
        using var response = await DownloadResponseAsync(uri, ct).ConfigureAwait(false);
        CloudHttp.ThrowForStatus(response, remotePath);
        await HttpTransfer.SaveToFileAsync(response, localPath, onBytes, ct).ConfigureAwait(false);
    }

    public override async Task UploadFileAsync(string localPath, string remotePath, ByteProgress? onBytes = null,
        CancellationToken cancellationToken = default)
    {
        var ct = cancellationToken;
        var uri = await TransferLinkAsync("upload", remotePath, ct).ConfigureAwait(false);
        using var request = new HttpRequestMessage(HttpMethod.Put, uri)
        { Content = ProgressStreamContent.FromFile(localPath, onBytes) };
        using var response = await _http.SendTransferAsync(request, ct).ConfigureAwait(false);
        CloudHttp.ThrowForStatus(response, remotePath);
        await WaitOperationAsync(response, ct).ConfigureAwait(false);
    }

    private async Task WaitOperationAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.StatusCode != HttpStatusCode.Accepted) return;
        var link = await JsonAsync(response, ct).ConfigureAwait(false);
        var operation = Https(RequiredString(link, "href"));
        if (!IsApi(operation) || !operation.AbsolutePath.StartsWith("/v1/disk/operations/",StringComparison.Ordinal))
            throw CloudProviderException.InvalidResponse();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(10));
        try
        {
            while (true)
            {
                var state = await GetAsync(operation.AbsoluteUri, timeout.Token).ConfigureAwait(false);
                switch (RequiredString(state,"status"))
                {
                    case "success": return;
                    case "failed": throw CloudProviderException.CommandFailed(Localization.L("The server operation failed."));
                    case "in-progress": await Task.Delay(TimeSpan.FromSeconds(1), timeout.Token).ConfigureAwait(false); break;
                    default: throw CloudProviderException.InvalidResponse();
                }
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        { throw CloudProviderException.Network(new TimeoutException(Localization.L("The request timed out."))); }
    }

    private async Task MutateAsync(HttpMethod method, string url, string path, CancellationToken ct)
    {
        using var response = await RequestAsync(method, url, ct).ConfigureAwait(false);
        CloudHttp.ThrowForStatus(response, path);
        await WaitOperationAsync(response, ct).ConfigureAwait(false);
    }

    public override Task DeleteItemAsync(string path, CancellationToken cancellationToken = default)
        => MutateAsync(HttpMethod.Delete, Query(Api+"/resources",("path",PathValue(path,false)),("permanently","false")),
            path, cancellationToken);

    public override async Task CreateDirectoryAsync(string path, CancellationToken cancellationToken = default)
    {
        if (CloudPath.IsRoot(path)) return;
        using var response = await RequestAsync(HttpMethod.Put,
            Query(Api+"/resources",("path",PathValue(path,false))), cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.Conflict)
        {
            if ((await GetFileMetadataAsync(path,cancellationToken).ConfigureAwait(false)).IsDirectory) return;
        }
        CloudHttp.ThrowForStatus(response,path);
        await WaitOperationAsync(response,cancellationToken).ConfigureAwait(false);
    }

    public override Task RenameItemAsync(string path, string newName, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(newName) || newName.Contains('/') || newName.Contains('\\') || CloudPath.IsTraversalName(newName))
            throw CloudProviderException.CommandFailed(Localization.L("Invalid file name."));
        return MoveItemAsync(path, CloudPath.Combine(CloudPath.Parent(path),newName),cancellationToken);
    }

    public override Task MoveItemAsync(string path, string newPath, CancellationToken cancellationToken = default)
        => TransferWithinAsync("move",path,newPath,cancellationToken);

    public override Task CopyItemAsync(string path, string newPath, CancellationToken cancellationToken = default)
        => TransferWithinAsync("copy",path,newPath,cancellationToken);

    private Task TransferWithinAsync(string action, string path, string newPath, CancellationToken ct)
        => MutateAsync(HttpMethod.Post, Query(Api+"/resources/"+action,("from",PathValue(path,false)),
            ("path",PathValue(newPath,false)),("overwrite","false")),path,ct);

    public override async Task<CloudStorageQuota?> StorageQuotaAsync(CancellationToken cancellationToken = default)
    {
        if (!IsAuthenticated) return null;
        var data = await GetAsync(Api,cancellationToken).ConfigureAwait(false);
        var used = Number(data,"used_space");
        var total = Number(data,"total_space");
        if (used is null or < 0 || total is null or < 0) throw CloudProviderException.InvalidResponse();
        return new CloudStorageQuota(used.Value,total);
    }

    public override async Task<string?> RefreshAccountLabelAsync(CancellationToken cancellationToken = default)
        => IsAuthenticated ? Label(await GetAsync(Api,cancellationToken).ConfigureAwait(false)) : null;

    public override ShareLinkCapabilities ShareLinkCapabilities { get; } = new()
    { CanCreate = true, CanQueryExisting = true, CanRemove = true };

    public override async Task<CloudShareLink?> ExistingShareLinkAsync(string path,CancellationToken cancellationToken = default)
    {
        var data = await GetAsync(Resource(path,("limit","0")),cancellationToken,path).ConfigureAwait(false);
        return StringOrNull(data,"public_url") is { Length: > 0 } link ? new CloudShareLink(Https(link)) : null;
    }

    public override async Task<CloudShareLink> CreateShareLinkAsync(string path, ShareLinkOptions options, CancellationToken cancellationToken = default)
    {
        if (options.Password is not null || options.Expiry is not null || !options.AllowDownload)
            throw CloudProviderException.NotImplemented();
        await MutateAsync(HttpMethod.Put,Query(Api+"/resources/publish",("path",PathValue(path,false))),
            path,cancellationToken).ConfigureAwait(false);
        return await ExistingShareLinkAsync(path,cancellationToken).ConfigureAwait(false)
            ?? throw CloudProviderException.InvalidResponse();
    }

    public override Task RemoveShareLinkAsync(string path,CancellationToken cancellationToken = default)
        => MutateAsync(HttpMethod.Put,Query(Api+"/resources/unpublish",("path",PathValue(path,false))),path,cancellationToken);

    public override async Task DisconnectAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try { _session = null; await base.DisconnectAsync().ConfigureAwait(false); }
        finally { _gate.Release(); }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _http.Dispose(); }
        base.Dispose(disposing);
    }
}
