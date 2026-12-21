// FileFluss Windows fork — GPL-3.0-or-later.
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using FileFluss.Core.IO;
using FileFluss.Core.Models;
using FileFluss.Core.Security;
using SMBLibrary;
using SMBLibrary.Client;
using SMBLibrary.SMB2;
using SmbAttributes = SMBLibrary.FileAttributes;

namespace FileFluss.Core.Providers.NetworkShares;

internal sealed record SmbSettings(string Host, string Share, string Domain, string User, string Password, bool RequireEncryption)
{
    public override string ToString() => "SMB credentials (redacted)";
}

[CloudProvider(CloudProviderType.Smb)]
internal sealed class SmbProvider : NetworkShareProvider<SmbSettings>
{
    public override bool CanRenameWithoutOverwrite=>true;
    public override bool CanMoveNatively=>true;

    private readonly Func<SmbSettings, CancellationToken, IShareSession> _factory;
    public SmbProvider(Guid id, ICredentialStore credentials) : this(id, credentials, (s, ct) => new SmbSession(s, ct)) { }
    internal SmbProvider(Guid id, ICredentialStore credentials, Func<SmbSettings, CancellationToken, IShareSession> factory) : base(id, credentials)
        => _factory = factory;

    public override CloudProviderType ProviderType => CloudProviderType.Smb;
    protected override string CredentialKeyPrefix => "smb";
    public override bool IsCaseSensitive => false;
    public override ConnectSpec ConnectSpec { get; } = new(
        new ConnectField("host", ConnectFieldKind.Text, "Server"),
        new ConnectField("share", ConnectFieldKind.Text, "Share name"),
        new ConnectField("domain", ConnectFieldKind.Text, "Domain") { Required = false },
        new ConnectField("user", ConnectFieldKind.Text, "Username"),
        new ConnectField("password", ConnectFieldKind.Password, "Password"),
        new ConnectField("encryption", ConnectFieldKind.Checkbox, "Require SMB encryption") { Required = false, DefaultValue = "false" },
        ConnectField.Info("SMB 2/3 with NTLMv2 and mandatory signing. Guest accounts and DFS referrals are not supported. Use SMB encryption or a trusted private network.")
    );

    protected override SmbSettings Parse(ConnectValues values)
    {
        var host = SharePaths.Host(values.GetTrimmed("host"));
        var share = values.GetTrimmed("share");
        var user = values.GetTrimmed("user");
        var password = values.Get("password");
        SmbSession.ValidateComponent(share);
        if (string.IsNullOrEmpty(user) || string.IsNullOrEmpty(password) ||
            user.Any(char.IsControl) || values.Get("domain").Any(char.IsControl))
            throw CloudProviderException.InvalidCredentials();
        return new(host, share, values.GetTrimmed("domain"), user, password, values.GetBool("encryption"));
    }
    protected override string AccountLabel(SmbSettings s) => $"{s.Host}/{s.Share}";
    protected override IShareSession Open(SmbSettings s, CancellationToken ct) => _factory(s, ct);

    public override IReadOnlyDictionary<string,string> GetEditableConnectValues()
        => Settings is { } s ? new Dictionary<string,string> {
            ["host"]=s.Host, ["share"]=s.Share, ["domain"]=s.Domain,
            ["user"]=s.User, ["encryption"]=s.RequireEncryption.ToString()
        } : base.GetEditableConnectValues();

    public override IReadOnlyDictionary<string,string> GetSavedSecretValues()
        => Settings is { } s ? new Dictionary<string,string> { ["password"]=s.Password } : base.GetSavedSecretValues();
}

// The exact pinned SMBLibrary release exposes no public negotiated security getters.
// Inspect only the documented, reviewed fields, fail closed on version/ABI drift.
// Do not modify the library's negotiated state or relax its validation.
internal static class SmbSecurityContract
{
    private static FieldInfo RequireField(Type type, string name, Type expected)
    {
        var field = type.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
        if (field is null || field.FieldType != expected)
            throw CloudProviderException.CommandFailed(Localization.L("SMB security requirements were not met."));
        return field;
    }

    internal static void VerifyAbi()
    {
        if (typeof(SMB2Client).Assembly.GetName().Version != new Version(1, 5, 8, 1))
            throw CloudProviderException.CommandFailed(Localization.L("SMB security requirements were not met."));
        _ = RequireField(typeof(SMB2Client), "m_signingRequired", typeof(bool));
        _ = RequireField(typeof(SMB2Client), "m_signingKey", typeof(byte[]));
        _ = RequireField(typeof(SMB2Client), "m_dialect", typeof(SMB2Dialect));
        _ = RequireField(typeof(SMB2FileStore), "m_encryptShareData", typeof(bool));
    }
    internal static void VerifySignedSession(SMB2Client client)
    {
        VerifyAbi();
        var type = typeof(SMB2Client);
        var dialect = (SMB2Dialect)RequireField(type,"m_dialect",typeof(SMB2Dialect)).GetValue(client)!;
        bool signed = (bool)RequireField(type,"m_signingRequired",typeof(bool)).GetValue(client)!;
        bool keyPresent = RequireField(type,"m_signingKey",typeof(byte[])).GetValue(client) is byte[] { Length: > 0 };
        if (dialect is not (SMB2Dialect.SMB202 or SMB2Dialect.SMB210 or SMB2Dialect.SMB300 or SMB2Dialect.SMB302 or SMB2Dialect.SMB311)
            || !signed || !keyPresent)
            throw CloudProviderException.CommandFailed(Localization.L("SMB security requirements were not met."));
    }

    internal static SMB2FileStore VerifyShare(ISMBFileStore? store, bool encryption)
    {
        // A DFS store can transparently forward credentials and operations to other servers.
        if (store is not SMB2FileStore direct || store.GetType() != typeof(SMB2FileStore) ||
            encryption && RequireField(typeof(SMB2FileStore),"m_encryptShareData",typeof(bool)).GetValue(direct) is not true)
            throw CloudProviderException.CommandFailed(Localization.L("SMB security requirements were not met."));
        return direct;
    }
}

internal sealed class SmbSession : IShareSession
{
    private const int TimeoutMs = 8000;
    private readonly SMB2Client _client = new(TimeoutMs, true, false);
    private readonly SMB2FileStore _store;
    private bool _closed;
    private const CreateOptions NoFollow = CreateOptions.FILE_OPEN_REPARSE_POINT;
    private const ShareAccess ShareAll = ShareAccess.Read | ShareAccess.Write | ShareAccess.Delete;

    internal SmbSession(SmbSettings settings, CancellationToken ct)
    {
        try
        {
            SmbSecurityContract.VerifyAbi();
            ValidateComponent(settings.Share);
            var addresses = Dns.GetHostAddressesAsync(SharePaths.Host(settings.Host), ct).GetAwaiter().GetResult();
            var ip = addresses.FirstOrDefault(x => x.AddressFamily == AddressFamily.InterNetwork)
                ?? addresses.FirstOrDefault() ?? throw CloudProviderException.InvalidResponse();
            ct.ThrowIfCancellationRequested();
            if (!_client.Connect(ip, SMBTransportType.DirectTCPTransport))
                throw CloudProviderException.Network(new IOException(Localization.L("The request timed out.")));
            ct.ThrowIfCancellationRequested();
            Check(_client.Login(settings.Domain, settings.User, settings.Password, AuthenticationMethod.NTLMv2), "/");
            SmbSecurityContract.VerifySignedSession(_client);
            var share = _client.TreeConnect(settings.Share, out var status);
            Check(status, "/");
            _store = SmbSecurityContract.VerifyShare(share, settings.RequireEncryption);
            ct.ThrowIfCancellationRequested();
        }
        catch (SocketException e) { Disconnect(); throw CloudProviderException.Network(e); }
        catch { Disconnect(); throw; }
    }

    internal static void ValidateComponent(string name)
    {
        // SMB treats colons as alternate data streams and trailing dots/spaces
        // inconsistently. Do not alias a different object or interpret a wildcard.
        if (name.Length == 0 || name.Length > 255 || name.EndsWith('.') || name.EndsWith(' ') ||
            name.Any(c => char.IsControl(c) || "<>:\"/\\|?*".Contains(c)) || name is "." or "..")
            throw CloudProviderException.CommandFailed(Localization.L("Invalid file name."));
    }

    private static string Wire(string path)
    {
        var parts = CloudPath.Components(SharePaths.Validate(path));
        foreach (var part in parts) ValidateComponent(part);
        return string.Join('\\', parts);
    }

    internal static void Check(NTStatus status, string path)
    {
        if (status == NTStatus.STATUS_SUCCESS) return;
        throw status switch
        {
            NTStatus.STATUS_OBJECT_NAME_NOT_FOUND or NTStatus.STATUS_OBJECT_PATH_NOT_FOUND or NTStatus.STATUS_NO_SUCH_FILE => CloudProviderException.NotFound(path),
            NTStatus.STATUS_LOGON_FAILURE or NTStatus.STATUS_WRONG_PASSWORD => CloudProviderException.InvalidCredentials(),
            NTStatus.STATUS_ACCESS_DENIED => CloudProviderException.CommandFailed(Localization.L("Access denied.")),
            NTStatus.STATUS_DISK_FULL or (NTStatus)0xC0000044u => CloudProviderException.QuotaExceeded(),
            NTStatus.STATUS_IO_TIMEOUT => CloudProviderException.Network(new IOException(Localization.L("The request timed out."))),
            _ => CloudProviderException.CommandFailed("SMB: " + status)
        };
    }

    private object Handle(string path, AccessMask access, CreateDisposition disposition = CreateDisposition.FILE_OPEN, CreateOptions options = 0)
    {
        Check(_store.CreateFile(out var handle, out _, Wire(path), access | AccessMask.SYNCHRONIZE,
            0, ShareAll, disposition, options | NoFollow | CreateOptions.FILE_SYNCHRONOUS_IO_NONALERT, null), path);
        return handle ?? throw CloudProviderException.InvalidResponse();
    }

    private TResult Use<TResult>(string path, AccessMask access, Func<object,TResult> action,
        CreateDisposition disposition = CreateDisposition.FILE_OPEN, CreateOptions options = 0)
    {
        var h = Handle(path, access, disposition, options);
        Exception? error = null;
        try { return action(h); }
        catch (Exception e) { error = e; throw; }
        finally
        {
            try { Check(_store.CloseFile(h), path); }
            catch (Exception) when (error is not null) { }
        }
    }

    private static DateTimeOffset Date(DateTime? value) => value is not { Year: >= 1602 } date
        ? CloudFileItem.UnknownDate : new DateTimeOffset(DateTime.SpecifyKind(date, DateTimeKind.Utc));

    private static CloudFileItem Map(string path, long size, bool dir, bool link, DateTime? modified, DateTime? created)
        => new(path, CloudPath.Name(path), path, dir && !link, dir || link ? 0 : size, Date(modified))
        { CreationDate = Date(created), IsSymlink = link, IsHidden = CloudFileItem.IsDotHidden(CloudPath.Name(path)) };

    public CloudFileItem Stat(string path)
        => Use(path, (AccessMask)FileAccessMask.FILE_READ_ATTRIBUTES, h =>
        {
            Check(_store.GetFileInformation(out var value, h, FileInformationClass.FileAllInformation), path);
            if (value is not FileAllInformation data || data.StandardInformation.EndOfFile < 0)
                throw CloudProviderException.InvalidResponse();
            var basic = data.BasicInformation;
            return Map(path, data.StandardInformation.EndOfFile, data.StandardInformation.Directory,
                basic.FileAttributes.HasFlag(SmbAttributes.ReparsePoint), basic.LastWriteTime.Time, basic.CreationTime.Time)
                with { IsHidden = basic.FileAttributes.HasFlag(SmbAttributes.Hidden) || CloudFileItem.IsDotHidden(CloudPath.Name(path)),
                    NativeAttributes = (System.IO.FileAttributes)(uint)basic.FileAttributes, AccessDate = Date(basic.LastAccessTime.Time) };
        });

    public IReadOnlyList<CloudFileItem> List(string path, CancellationToken ct)
        => Use(path, (AccessMask)DirectoryAccessMask.FILE_LIST_DIRECTORY | (AccessMask)DirectoryAccessMask.FILE_READ_ATTRIBUTES, h =>
        {
            ct.ThrowIfCancellationRequested();
            var status = _store.QueryDirectory(out var rows, h, "*", FileInformationClass.FileDirectoryInformation);
            if (status is not (NTStatus.STATUS_NO_MORE_FILES or NTStatus.STATUS_NO_SUCH_FILE)) Check(status, path);
            var results = new List<CloudFileItem>();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in rows)
            {
                ct.ThrowIfCancellationRequested();
                if (row is not FileDirectoryInformation file) throw CloudProviderException.InvalidResponse();
                if (file.FileName is "." or "..") continue;
                ValidateComponent(file.FileName);
                if (!names.Add(file.FileName) || file.EndOfFile < 0) throw CloudProviderException.InvalidResponse();
                var child = SharePaths.Child(path, file.FileName);
                results.Add(Map(child, file.EndOfFile, file.FileAttributes.HasFlag(SmbAttributes.Directory),
                    file.FileAttributes.HasFlag(SmbAttributes.ReparsePoint), file.LastWriteTime, file.CreationTime)
                    with { IsHidden = file.FileAttributes.HasFlag(SmbAttributes.Hidden) || CloudFileItem.IsDotHidden(file.FileName),
                        NativeAttributes=(System.IO.FileAttributes)(uint)file.FileAttributes, AccessDate=Date(file.LastAccessTime) });
            }
            return (IReadOnlyList<CloudFileItem>)results;
        }, options: CreateOptions.FILE_DIRECTORY_FILE);

    private static int Chunk(uint size)
        => size == 0 ? throw CloudProviderException.InvalidResponse() : (int)Math.Min(256u*1024u, size);

    public void Download(string path, Stream target, long expectedBytes, ByteProgress? progress, CancellationToken ct)
        => Use(path, (AccessMask)FileAccessMask.FILE_READ_DATA | (AccessMask)FileAccessMask.FILE_READ_ATTRIBUTES, h =>
        {
            long offset = 0;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                int request = (int)Math.Min(Chunk(_store.MaxReadSize), Math.Max(1L, expectedBytes-offset));
                var status = _store.ReadFile(out var bytes, h, offset, request);
                if (status == NTStatus.STATUS_END_OF_FILE) break;
                Check(status,path);
                if (bytes is null) throw CloudProviderException.InvalidResponse();
                if (bytes.Length == 0) break;
                if (bytes.Length > request || offset > expectedBytes - bytes.Length) throw CloudProviderException.InvalidResponse();
                target.Write(bytes); offset = checked(offset + bytes.Length); progress?.Invoke(bytes.Length);
            }
            return true;
        }, options: CreateOptions.FILE_NON_DIRECTORY_FILE);

    public void UploadNew(string path, Stream source, Action created, ByteProgress? progress, CancellationToken ct)
        => Use(path, (AccessMask)FileAccessMask.FILE_WRITE_DATA | (AccessMask)FileAccessMask.FILE_READ_ATTRIBUTES, h =>
        {
            created();
            var buffer = new byte[Chunk(_store.MaxWriteSize)];
            long offset = 0;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                int count = source.Read(buffer);
                if (count == 0) break;
                int sent = 0;
                while (sent < count)
                {
                    ct.ThrowIfCancellationRequested();
                    var bytes = sent == 0 && count == buffer.Length ? buffer : buffer.AsSpan(sent, count-sent).ToArray();
                    Check(_store.WriteFile(out var n,h,offset,bytes),path);
                    if (n <= 0 || n > bytes.Length) throw CloudProviderException.InvalidResponse();
                    offset = checked(offset+n); sent += n; progress?.Invoke(n);
                }
            }
            Check(_store.FlushFileBuffers(h),path);
            return true;
        }, CreateDisposition.FILE_CREATE, CreateOptions.FILE_NON_DIRECTORY_FILE);

    public void MakeDirectory(string path)
        => Use(path, (AccessMask)DirectoryAccessMask.FILE_READ_ATTRIBUTES, _ => true,
            CreateDisposition.FILE_CREATE, CreateOptions.FILE_DIRECTORY_FILE);

    public void Remove(string path, bool directory)
        => Use(path, AccessMask.DELETE, h =>
        {
            Check(_store.SetFileInformation(h, new FileDispositionInformation { DeletePending = true }),path);
            return true;
        }, options: directory ? CreateOptions.FILE_DIRECTORY_FILE : CreateOptions.FILE_NON_DIRECTORY_FILE);

    public void Rename(string path, string destination, bool replace)
        => Use(path, AccessMask.DELETE, h =>
        {
            Check(_store.SetFileInformation(h, new FileRenameInformationType2
                { FileName = Wire(destination), RootDirectory = 0, ReplaceIfExists = replace }), path);
            return true;
        });

    public long? FreeSpace(string path) => ReadSpace(path).Free;
    public CloudStorageQuota? Quota(string path)
    {
        var space = ReadSpace(path);
        return CloudStorageQuota.FromCapacity(space.Free, space.Total);
    }

    private (long? Free, long? Total) ReadSpace(string path)
    {
        var status = _store.GetFileSystemInformation(out var result, FileSystemInformationClass.FileFsFullSizeInformation);
        if (status != NTStatus.STATUS_SUCCESS)
        {
            // Some servers don't expose full-size info. Only known unsupported classes
            // should fall back; permission and transport failures remain visible.
            if (status is not (NTStatus.STATUS_INVALID_INFO_CLASS or NTStatus.STATUS_NOT_SUPPORTED)) Check(status, path);
            status = _store.GetFileSystemInformation(out result, FileSystemInformationClass.FileFsSizeInformation);
            if (status is NTStatus.STATUS_INVALID_INFO_CLASS or NTStatus.STATUS_NOT_SUPPORTED) return (null,null);
            Check(status,path);
        }
        return result switch
        {
            FileFsFullSizeInformation full when full.CallerAvailableAllocationUnits >= 0 =>
                (checked(full.CallerAvailableAllocationUnits * full.SectorsPerAllocationUnit * full.BytesPerSector),
                 full.TotalAllocationUnits > 0 ? checked(full.TotalAllocationUnits * full.SectorsPerAllocationUnit * full.BytesPerSector) : null),
            FileFsSizeInformation size when size.AvailableAllocationUnits >= 0 =>
                (checked(size.AvailableAllocationUnits * size.SectorsPerAllocationUnit * size.BytesPerSector),
                 size.TotalAllocationUnits > 0 ? checked(size.TotalAllocationUnits * size.SectorsPerAllocationUnit * size.BytesPerSector) : null),
            _ => throw CloudProviderException.InvalidResponse()
        };
    }

    private void Disconnect()
    {
        try { _client.Disconnect(); } catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException or InvalidOperationException) { }
    }

    public void Dispose()
    {
        if (_closed) return;
        _closed = true;
        // Closing the transport ends the server session and any remaining handles.
        Disconnect();
    }
}
