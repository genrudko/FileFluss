// FileFluss Windows fork — GPL-3.0-or-later.
using FileFluss.Core.IO;
using FileFluss.Core.Models;
using FileFluss.Core.Security;

namespace FileFluss.Core.Providers.NetworkShares;

// Each operation owns its own protocol context. Never share a native client/handle
// concurrently between the panel, indexer and transfer workers.
internal interface IShareSession : IDisposable
{
    IReadOnlyList<CloudFileItem> List(string path, CancellationToken ct);
    CloudFileItem Stat(string path);
    void Download(string path, Stream target, long expectedBytes, ByteProgress? progress, CancellationToken ct);
    void UploadNew(string path, Stream source, Action created, ByteProgress? progress, CancellationToken ct);
    void MakeDirectory(string path);
    void Remove(string path, bool directory);
    void Rename(string path, string destination, bool replace);
    long? FreeSpace(string path);
    CloudStorageQuota? Quota(string path);
}

internal static class SharePaths
{
    internal static string Validate(string path, bool allowRoot = true)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (path.Contains('\\') || path.Any(char.IsControl) ||
            CloudPath.IsTraversalName(path))
            throw CloudProviderException.CommandFailed(Localization.L("Invalid path."));
        var normalized = CloudPath.Normalize(path);
        if (!allowRoot && normalized == "/")
            throw CloudProviderException.CommandFailed(Localization.L("The root folder cannot be modified."));
        return normalized;
    }

    internal static string Child(string parent, string name)
    {
        if (string.IsNullOrEmpty(name) || name.Contains('/') || name.Contains('\\') ||
            name.Any(char.IsControl) || CloudPath.IsTraversalName(name))
            throw CloudProviderException.CommandFailed(Localization.L("Invalid file name."));
        return CloudPath.Combine(Validate(parent), name);
    }

    internal static string Host(string host)
    {
        if (Uri.CheckHostName(host) == UriHostNameType.Unknown || host.Contains('%') ||
            host.Contains('/') || host.Contains('\\'))
            throw CloudProviderException.CommandFailed(Localization.L("Invalid path."));
        return host;
    }

    internal static void RejectLink(CloudFileItem item)
    {
        if (item.IsSymlink)
            throw CloudProviderException.CommandFailed(Localization.L("Network symbolic links and reparse points are not followed."));
    }

    // Every existing parent must be an ordinary directory. The server/export remains
    // the authority boundary: a remote writer can race pathname checks.
    internal static void CheckParents(IShareSession session, string path, CancellationToken ct)
    {
        string prefix = "/";
        foreach (var part in CloudPath.Components(CloudPath.Parent(path)))
        {
            ct.ThrowIfCancellationRequested();
            prefix = Child(prefix, part);
            var stat = session.Stat(prefix);
            RejectLink(stat);
            if (!stat.IsDirectory)
                throw CloudProviderException.NotFound(prefix);
        }
    }

    internal static CloudFileItem? TryStat(IShareSession session, string path)
    {
        try { return session.Stat(path); }
        catch (CloudProviderException e) when (e.Kind == CloudErrorKind.NotFound) { return null; }
    }
}

internal abstract class NetworkShareProvider<T> : CloudProvider where T : class
{
    private readonly SemaphoreSlim _slots = new(3, 3);
    private readonly object _stateGate = new();
    private T? _settings;
    private bool _disposed;

    protected NetworkShareProvider(Guid id, ICredentialStore credentials) : base(id, credentials)
        => _settings = Credentials.Load<T>(CredentialKey);

    protected T? Settings { get { lock (_stateGate) return _settings; } }
    public override bool IsAuthenticated => Settings is not null;
    protected abstract T Parse(ConnectValues values);
    protected abstract string AccountLabel(T settings);
    protected abstract IShareSession Open(T settings, CancellationToken ct);

    private async Task<TResult> WithSession<TResult>(T settings, Func<IShareSession, TResult> action, CancellationToken ct)
    {
        await _slots.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                lock (_stateGate) ObjectDisposedException.ThrowIf(_disposed, this);
                using var session = Open(settings, ct);
                ct.ThrowIfCancellationRequested();
                return action(session);
            }, ct).ConfigureAwait(false);
        }
        finally { _slots.Release(); }
    }

    private Task<TResult> Run<TResult>(Func<IShareSession, TResult> action, CancellationToken ct)
        => WithSession(Settings ?? throw CloudProviderException.NotAuthenticated(), action, ct);

    public override async Task<ConnectResult> ConnectAsync(ConnectValues values, IConnectPrompt prompt, CancellationToken cancellationToken = default)
    {
        T candidate = Parse(values);
        await WithSession(candidate, s =>
        {
            var root = s.Stat("/");
            SharePaths.RejectLink(root);
            if (!root.IsDirectory) throw CloudProviderException.InvalidResponse();
            return true;
        }, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        lock (_stateGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            Credentials.Save(CredentialKey, candidate);
            _settings = candidate;
        }
        return new ConnectResult(AccountLabel(candidate));
    }

    public override Task DisconnectAsync()
    {
        lock (_stateGate)
        {
            _settings = null;
            return base.DisconnectAsync();
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) lock (_stateGate) _disposed = true;
        // An existing synchronous protocol operation owns its session and closes it
        // itself. Do not destroy a context from a cancellation callback/other thread.
        base.Dispose(disposing);
    }

    public override Task<IReadOnlyList<CloudFileItem>> ListDirectoryAsync(string path, CancellationToken cancellationToken = default)
    {
        path = SharePaths.Validate(path);
        return Run(s =>
        {
            SharePaths.CheckParents(s, path, cancellationToken);
            SharePaths.RejectLink(s.Stat(path));
            return s.List(path, cancellationToken);
        }, cancellationToken);
    }

    public override Task<CloudFileItem> GetFileMetadataAsync(string path, CancellationToken cancellationToken = default)
    {
        path = SharePaths.Validate(path);
        return Run(s => { SharePaths.CheckParents(s, path, cancellationToken); return s.Stat(path); }, cancellationToken);
    }

    public override Task DownloadFileAsync(string remotePath, string localPath, ByteProgress? onBytes = null,
        CancellationToken cancellationToken = default)
    {
        remotePath = SharePaths.Validate(remotePath, false);
        return Run(s =>
        {
            SharePaths.CheckParents(s, remotePath, cancellationToken);
            var stat = s.Stat(remotePath);
            SharePaths.RejectLink(stat);
            if (stat.IsDirectory) throw CloudProviderException.InvalidResponse();
            string target = Path.GetFullPath(localPath);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            string partial = Path.Combine(Path.GetDirectoryName(target)!, ".filefluss-" + Guid.NewGuid().ToString("N") + ".part");
            bool created = false;
            try
            {
                using (var stream = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    created = true;
                    s.Download(remotePath, stream, stat.Size, onBytes, cancellationToken);
                    if (stream.Length != stat.Size) throw CloudProviderException.InvalidResponse();
                    stream.Flush(flushToDisk: true);
                }
                cancellationToken.ThrowIfCancellationRequested();
                File.Move(partial, target, overwrite: true);
            }
            finally
            {
                if (created)
                    try { File.Delete(partial); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
            return true;
        }, cancellationToken);
    }

    public override Task UploadFileAsync(string localPath, string remotePath, ByteProgress? onBytes = null,
        CancellationToken cancellationToken = default)
    {
        remotePath = SharePaths.Validate(remotePath, false);
        return Run(s =>
        {
            SharePaths.CheckParents(s, remotePath, cancellationToken);
            if (SharePaths.TryStat(s, remotePath) is { } existing)
            {
                SharePaths.RejectLink(existing);
                if (existing.IsDirectory) throw CloudProviderException.InvalidResponse();
            }
            string staged = SharePaths.Child(CloudPath.Parent(remotePath), ".filefluss-" + Guid.NewGuid().ToString("N") + ".part");
            using var source = new FileStream(localPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            bool published = false, owned = false;
            try
            {
                s.UploadNew(staged, source, () => owned = true, onBytes, cancellationToken);
                if (s.Stat(staged).Size != source.Length) throw CloudProviderException.InvalidResponse();
                cancellationToken.ThrowIfCancellationRequested();
                // Never delete the destination before a successful transfer.
                s.Rename(staged, remotePath, replace: true);
                published = true;
            }
            finally
            {
                if (owned && !published)
                    try { if (SharePaths.TryStat(s, staged) is { IsDirectory: false, IsSymlink: false }) s.Remove(staged, false); }
                    catch (CloudProviderException) { } catch (IOException) { }
            }
            return true;
        }, cancellationToken);
    }

    public override Task CreateDirectoryAsync(string path, CancellationToken cancellationToken = default)
    {
        path = SharePaths.Validate(path);
        if (path == "/") return Task.CompletedTask;
        return Run(s =>
        {
            SharePaths.CheckParents(s, path, cancellationToken);
            var existing = SharePaths.TryStat(s, path);
            if (existing is not null)
            {
                SharePaths.RejectLink(existing);
                if (existing.IsDirectory) return true;
                throw CloudProviderException.InvalidResponse();
            }
            cancellationToken.ThrowIfCancellationRequested();
            s.MakeDirectory(path);
            return true;
        }, cancellationToken);
    }

    public override Task RenameItemAsync(string path, string newName, CancellationToken cancellationToken = default)
        => MoveItemAsync(path, SharePaths.Child(CloudPath.Parent(SharePaths.Validate(path, false)), newName), cancellationToken);

    public override Task MoveItemAsync(string path, string newPath, CancellationToken cancellationToken = default)
    {
        path = SharePaths.Validate(path, false);
        newPath = SharePaths.Validate(newPath, false);
        if (path == newPath) return Task.CompletedTask;
        if (newPath.StartsWith(path + "/", IsCaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase))
            throw CloudProviderException.CommandFailed(Localization.L("Invalid path."));
        return Run(s =>
        {
            SharePaths.CheckParents(s, path, cancellationToken);
            SharePaths.CheckParents(s, newPath, cancellationToken);
            SharePaths.RejectLink(s.Stat(path));
            if (SharePaths.TryStat(s, newPath) is { } target && !NameComparer.Equals(path, newPath))
            {
                SharePaths.RejectLink(target);
                throw CloudProviderException.CommandFailed(Localization.L("A file or folder with that name already exists."));
            }
            cancellationToken.ThrowIfCancellationRequested();
            s.Rename(path, newPath, replace: false);
            return true;
        }, cancellationToken);
    }

    public override bool CanRemoveEmptyDirectory=>true;
    public override Task RemoveEmptyDirectoryAsync(string path,CancellationToken ct=default)
    {
        path=SharePaths.Validate(path,false);
        return Run(s=>{
            SharePaths.CheckParents(s,path,ct);
            var stat=s.Stat(path);SharePaths.RejectLink(stat);
            if(!stat.IsDirectory)throw CloudProviderException.CommandFailed("Not a directory.");
            ct.ThrowIfCancellationRequested();s.Remove(path,true);return true;
        },ct);
    }
    public override Task DeleteItemAsync(string path, CancellationToken cancellationToken = default)
    {
        path = SharePaths.Validate(path, false);
        return Run(s =>
        {
            SharePaths.CheckParents(s, path, cancellationToken);
            // Validate the entire subtree first. Do not silently skip a link or
            // malformed child after having deleted half of an otherwise valid tree.
            var stack = new Stack<(string Path, int Depth)>();
            var plan = new List<(string Path, bool IsDirectory)>();
            var seen = new HashSet<string>(NameComparer);
            stack.Push((path, 0));
            while (stack.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var (current, depth) = stack.Pop();
                if (depth > 256 || seen.Count >= 1000000 || !seen.Add(current))
                    throw CloudProviderException.InvalidResponse();
                var stat = s.Stat(current);
                SharePaths.RejectLink(stat);
                plan.Add((current, stat.IsDirectory));
                if (!stat.IsDirectory) continue;
                foreach (var child in s.List(current, cancellationToken))
                {
                    var childPath = SharePaths.Child(current, child.Name);
                    if (child.Path != childPath) throw CloudProviderException.InvalidResponse();
                    stack.Push((childPath, depth + 1));
                }
            }
            for (int i = plan.Count - 1; i >= 0; i--)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var (current, isDirectory) = plan[i];
                SharePaths.CheckParents(s, current, cancellationToken);
                var actual = s.Stat(current);
                SharePaths.RejectLink(actual);
                if (actual.IsDirectory != isDirectory) throw CloudProviderException.InvalidResponse();
                s.Remove(current, isDirectory);
            }
            return true;
        }, cancellationToken);
    }

    public override Task<CloudStorageQuota?> StorageQuotaAsync(CancellationToken cancellationToken = default)
        => Run(s => s.Quota("/"), cancellationToken);

    public override Task<long?> AvailableSpaceAsync(string path, CancellationToken cancellationToken = default)
    {
        path = SharePaths.Validate(path);
        return Run(s =>
        {
            SharePaths.CheckParents(s, path, cancellationToken);
            SharePaths.RejectLink(s.Stat(path));
            return s.FreeSpace(path);
        }, cancellationToken);
    }
}
