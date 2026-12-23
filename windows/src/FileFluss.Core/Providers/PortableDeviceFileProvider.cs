// FileFluss Windows portable-device adapter, GPL-3.0-or-later.
using System.Security.Cryptography;
using System.Text;
using FileFluss.Core.Models;
using static FileFluss.Core.Localization;

namespace FileFluss.Core.Providers;

/// <summary>A session is confined to one serialized operation on one connected device.</summary>
public interface IPortableDeviceSession : IDisposable
{
    IReadOnlyList<PortableDeviceEntry> List(string path, CancellationToken ct);
    void Download(string path, Stream target);
    void Upload(string path, Stream source);
    void CreateDirectory(string path);
    void Rename(string path, string name);
    void Delete(string path, bool directory, bool recursive);
    (long Free, long Total)? Capacity(string path);
}

public sealed record PortableDeviceEntry(string Id, string Name, bool IsDirectory, long Size,
    DateTimeOffset Modified, DateTimeOffset Created);

/// <summary>WPD paths are not Windows file-system paths. Never pass them to File or Directory APIs.</summary>
public sealed class PortableDeviceFileProvider : FileProvider
{
    private readonly Func<bool, IPortableDeviceSession> _open;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile bool _retired;
    internal void Retire() => _retired = true;
    private void RequireConnected()
    {
        if (_retired) throw CloudProviderException.CommandFailed(L("Portable device not connected."));
    }
    public string DeviceId { get; }
    public string Name { get; }
    public Guid CacheId { get; }
    public override bool IsCaseSensitive => false;
    public override bool CanRenameWithoutOverwrite => true;
    public override bool CanRemoveEmptyDirectory => true;

    public PortableDeviceFileProvider(string deviceId, string name, Func<bool, IPortableDeviceSession> open)
    {
        DeviceId = deviceId;
        Name = name;
        _open = open;
        CacheId = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes("FileFluss WPD " + deviceId))[..16]);
    }

    public static string KeyFor(string id) =>
        "wpd:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id.ToUpperInvariant())));

    private static void CheckName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name is "." or ".." ||
            name.Any(c => char.IsControl(c) || "<>:\"/\\|?*".Contains(c)) ||
            name.EndsWith(' ') || name.EndsWith('.'))
            throw CloudProviderException.CommandFailed(L("Unsupported or ambiguous device file name."));
    }

    private static string[] Parts(string path)
    {
        if (path == "/") return [];
        if (!path.StartsWith('/') || path.EndsWith('/'))
            throw CloudProviderException.CommandFailed(L("Unsupported or ambiguous device file name."));
        var parts = path[1..].Split('/');
        foreach (var part in parts) CheckName(part);
        return parts;
    }

    private static void RequireWritable(string path)
    {
        if (Parts(path).Length < 2)
            throw CloudProviderException.CommandFailed(L("Choose a storage folder on the portable device."));
    }

    public override string CombinePath(string directory, string name)
    {
        CheckName(name);
        return base.CombinePath(directory, name);
    }

    private async Task<T> Run<T>(bool write, Func<IPortableDeviceSession,T> action, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                RequireConnected();
                using var session = _open(write);
                RequireConnected();
                var result = action(session);
                RequireConnected();
                return result;
            }, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception) when (ct.IsCancellationRequested) { throw new OperationCanceledException(ct); }
        catch (CloudProviderException) { throw; }
        catch (Exception ex) { throw CloudProviderException.CommandFailed(ex.Message, ex); }
        finally { _gate.Release(); }
    }

    private IReadOnlyList<PortableDeviceEntry> Children(IPortableDeviceSession s, string path, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var rows = s.List(path, ct);
        var names = new HashSet<string>(NameComparer);
        foreach (var row in rows)
        {
            CheckName(row.Name);
            if (!names.Add(row.Name))
                throw CloudProviderException.CommandFailed(L("Unsupported or ambiguous device file name."));
        }
        return rows;
    }

    // Resolve each ancestor from a fresh listing. A path-only WPD API must not pick
    // an arbitrary object when two objects have the same displayed name.
    private (string Path, PortableDeviceEntry Entry)? Find(IPortableDeviceSession s, string path, CancellationToken ct)
    {
        string actual = "/";
        PortableDeviceEntry? entry = null;
        var parts = Parts(path);
        for (int i = 0; i < parts.Length; i++)
        {
            entry = Children(s, actual, ct).SingleOrDefault(e => NameComparer.Equals(e.Name, parts[i]));
            if (entry is null || (i + 1 < parts.Length && !entry.IsDirectory)) return null;
            actual = CombinePath(actual, entry.Name);
        }
        return entry is null ? null : (actual, entry);
    }

    private (string Path, PortableDeviceEntry Entry) Require(IPortableDeviceSession s, string path, CancellationToken ct)
        => Find(s, path, ct) ?? throw CloudProviderException.NotFound(path);

    private string DirectoryPath(IPortableDeviceSession s, string path, CancellationToken ct)
    {
        if (IsRoot(path)) return "/";
        var row = Require(s, path, ct);
        if (!row.Entry.IsDirectory) throw CloudProviderException.NotFound(path);
        return row.Path;
    }

    private CloudFileItem Item(string path, PortableDeviceEntry row) =>
        new(row.Id, row.Name, path, row.IsDirectory, row.IsDirectory ? 0 : row.Size, row.Modified)
        { CreationDate = row.Created, Role = Parts(path).Length == 1 ? CloudItemRole.DriveRoot : CloudItemRole.Normal };

    public override Task<IReadOnlyList<CloudFileItem>> ListDirectoryAsync(string path, CancellationToken cancellationToken = default)
        => Run<IReadOnlyList<CloudFileItem>>(false, s =>
        {
            var actual = DirectoryPath(s, path, cancellationToken);
            return Children(s, actual, cancellationToken).Select(e => Item(CombinePath(actual, e.Name), e)).ToArray();
        }, cancellationToken);

    public override Task<CloudFileItem> GetFileMetadataAsync(string path, CancellationToken cancellationToken = default)
        => Run(false, s =>
        {
            if (IsRoot(path)) return new CloudFileItem(DeviceId, Name, "/", true, 0, CloudFileItem.UnknownDate)
                { Role = CloudItemRole.VirtualContainer };
            var row = Require(s, path, cancellationToken);
            return Item(row.Path, row.Entry);
        }, cancellationToken);

    public override Task DownloadFileAsync(string remotePath, string localPath, ByteProgress? onBytes = null, CancellationToken cancellationToken = default)
        => Run(false, s =>
        {
            var row = Require(s, remotePath, cancellationToken);
            if (row.Entry.IsDirectory || row.Entry.Size < 0) throw CloudProviderException.NotFound(remotePath);
            var parent = Path.GetDirectoryName(localPath);
            if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
            string partial = localPath + ".fileflusspart-" + Guid.NewGuid().ToString("N");
            try
            {
                using (var stream = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    s.Download(row.Path, new ProgressStream(stream, onBytes, cancellationToken, row.Entry.Size));
                    cancellationToken.ThrowIfCancellationRequested();
                    if (stream.Length != row.Entry.Size) throw new IOException(L("Incomplete portable device transfer."));
                }
                cancellationToken.ThrowIfCancellationRequested();
                RequireConnected();
                File.Move(partial, localPath, true);
            }
            finally { if (File.Exists(partial)) File.Delete(partial); }
            return true;
        }, cancellationToken);

    public override Task UploadFileAsync(string localPath, string remotePath, ByteProgress? onBytes = null, CancellationToken cancellationToken = default)
        => Run(true, s =>
        {
            RequireWritable(remotePath);
            var parent = DirectoryPath(s, GetParentPath(remotePath), cancellationToken);
            var name = GetName(remotePath);
            var target = CombinePath(parent, name);
            if (Children(s, parent, cancellationToken).Any(e => NameComparer.Equals(e.Name, name)))
                throw new IOException(L("File already exists."));
            using var source = new FileStream(localPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            s.Upload(target, new ProgressStream(source, onBytes, cancellationToken));
            cancellationToken.ThrowIfCancellationRequested();
            var arrived = Require(s, target, cancellationToken).Entry;
            if (arrived.IsDirectory || arrived.Size != source.Length || source.Position != source.Length)
                throw new IOException(L("Incomplete portable device transfer."));
            // Never remove an uncertain object after a disconnect. The transfer engine
            // retains the source and handles staged replacements.
            return true;
        }, cancellationToken);

    public override Task CreateDirectoryAsync(string path, CancellationToken cancellationToken = default)
        => Run(true, s =>
        {
            RequireWritable(path);
            var parent = DirectoryPath(s, GetParentPath(path), cancellationToken);
            var existing = Children(s, parent, cancellationToken).SingleOrDefault(e => NameComparer.Equals(e.Name, GetName(path)));
            if (existing is { IsDirectory: true }) return true;
            if (existing is not null) throw new IOException(L("File already exists."));
            cancellationToken.ThrowIfCancellationRequested();
            s.CreateDirectory(CombinePath(parent, GetName(path)));
            return true;
        }, cancellationToken);

    public override Task RenameItemAsync(string path, string newName, CancellationToken cancellationToken = default)
        => Run(true, s =>
        {
            RequireWritable(path);
            CheckName(newName);
            var row = Require(s, path, cancellationToken);
            if (row.Entry.Name == newName) return true;
            if (Children(s, GetParentPath(row.Path), cancellationToken).Any(e => NameComparer.Equals(e.Name, newName)))
                throw new IOException(L("File already exists."));
            cancellationToken.ThrowIfCancellationRequested();
            s.Rename(row.Path, newName);
            return true;
        }, cancellationToken);

    private Task DeleteAsync(string path, bool emptyOnly, CancellationToken ct)
        => Run(true, s =>
        {
            RequireWritable(path);
            var row = Require(s, path, ct);
            if (emptyOnly && (!row.Entry.IsDirectory || Children(s, row.Path, ct).Count != 0))
                throw new IOException(L("Directory is not empty."));
            ct.ThrowIfCancellationRequested();
            s.Delete(row.Path, row.Entry.IsDirectory, !emptyOnly);
            return true;
        }, ct);

    public override Task DeleteItemAsync(string path, CancellationToken cancellationToken = default)
        => DeleteAsync(path, false, cancellationToken);
    public override Task RemoveEmptyDirectoryAsync(string path, CancellationToken ct = default)
        => DeleteAsync(path, true, ct);

    public Task<(long Free,long Total)?> CapacityAsync(string path, CancellationToken ct = default)
        => Run(false, s =>
        {
            var capacity = s.Capacity(DirectoryPath(s, path, ct));
            return capacity is { } c && c.Total > 0 && c.Free >= 0 && c.Free <= c.Total ? capacity : null;
        }, ct);
    public override async Task<long?> AvailableSpaceAsync(string path, CancellationToken cancellationToken = default)
        => (await CapacityAsync(path, cancellationToken).ConfigureAwait(false))?.Free;

    internal Task<string> HashAsync(string path, Action<long>? progress, CancellationToken ct)
        => Run(false, s =>
        {
            var row = Require(s, path, ct);
            if (row.Entry.IsDirectory || row.Entry.Size < 0) throw CloudProviderException.NotFound(path);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            using var sink = new HashSink(hash, row.Entry.Size, progress, ct);
            s.Download(row.Path, sink);
            ct.ThrowIfCancellationRequested();
            if (sink.Length != row.Entry.Size) throw new IOException(L("Incomplete portable device transfer."));
            return Convert.ToHexStringLower(hash.GetHashAndReset());
        }, ct);

    private sealed class HashSink(IncrementalHash hash, long expected, Action<long>? progress, CancellationToken ct) : Stream
    {
        private long _total;
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => _total;
        public override long Position { get => _total; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count)
        {
            ct.ThrowIfCancellationRequested();
            if (count > expected - _total) throw new IOException(L("Incomplete portable device transfer."));
            hash.AppendData(buffer, offset, count);
            _total += count;
            progress?.Invoke(_total);
        }
    }

    private sealed class ProgressStream(Stream inner, ByteProgress? progress, CancellationToken ct, long? expectedBytes = null) : Stream
    {
        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => inner.CanSeek;
        public override bool CanWrite => inner.CanWrite;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set { ct.ThrowIfCancellationRequested(); inner.Position = value; } }
        public override void Flush() => inner.Flush();
        public override long Seek(long offset, SeekOrigin origin) { ct.ThrowIfCancellationRequested(); return inner.Seek(offset, origin); }
        public override void SetLength(long value) => inner.SetLength(value);
        public override int Read(byte[] buffer, int offset, int count)
        {
            ct.ThrowIfCancellationRequested();
            int read = inner.Read(buffer, offset, count);
            progress?.Invoke(read);
            return read;
        }
        public override void Write(byte[] buffer, int offset, int count)
        {
            ct.ThrowIfCancellationRequested();
            if (expectedBytes is { } limit && count > limit - inner.Position)
                throw new IOException(L("Incomplete portable device transfer."));
            inner.Write(buffer, offset, count);
            progress?.Invoke(count);
        }
    }
}
