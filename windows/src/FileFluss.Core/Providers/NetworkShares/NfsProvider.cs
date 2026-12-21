// FileFluss Windows fork — GPL-3.0-or-later.
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using FileFluss.Core.IO;
using FileFluss.Core.Models;
using FileFluss.Core.Security;

namespace FileFluss.Core.Providers.NetworkShares;

internal sealed record NfsSettings(string Host, string Export, int Version, int Uid, int Gid, bool TrustedNetwork);

[CloudProvider(CloudProviderType.Nfs)]
internal sealed class NfsProvider : NetworkShareProvider<NfsSettings>
{
    private readonly Func<NfsSettings,CancellationToken,IShareSession> _factory;
    public NfsProvider(Guid id, ICredentialStore credentials) : this(id, credentials, (s,ct) => new NfsSession(s,ct)) { }
    internal NfsProvider(Guid id, ICredentialStore credentials, Func<NfsSettings,CancellationToken,IShareSession> factory) : base(id,credentials)
        => _factory = factory;

    public override CloudProviderType ProviderType => CloudProviderType.Nfs;
    protected override string CredentialKeyPrefix => "nfs";
    public override ConnectSpec ConnectSpec { get; } = new(
        new ConnectField("host", ConnectFieldKind.Text, "Server"),
        new ConnectField("export", ConnectFieldKind.Text, "Export path") { Placeholder = "/export" },
        new ConnectField("version", ConnectFieldKind.Choice, "NFS version")
        {
            DefaultValue = "3", Choices = [new("3","NFSv3"), new("4","NFSv4.0")]
        },
        new ConnectField("uid", ConnectFieldKind.Number, "User ID (UID)") { DefaultValue = "65534" },
        new ConnectField("gid", ConnectFieldKind.Number, "Group ID (GID)") { DefaultValue = "65534" },
        ConnectField.Warning("NFS AUTH_SYS does not authenticate the user or encrypt traffic. Only use a trusted network or VPN."),
        new ConnectField("trusted", ConnectFieldKind.Checkbox, "I trust this NFS network") { Required = false, DefaultValue = "false" }
    );

    protected override NfsSettings Parse(ConnectValues values)
    {
        var host = SharePaths.Host(values.GetTrimmed("host"));
        var export = values.GetTrimmed("export");
        if (!export.StartsWith('/')) throw CloudProviderException.CommandFailed(Localization.L("Invalid path."));
        export = SharePaths.Validate(export);
        if (!int.TryParse(values.GetTrimmed("version","3"), out int version) || version is not (3 or 4) || !int.TryParse(values.GetTrimmed("uid","65534"), out int uid) || uid < 0 ||
            !int.TryParse(values.GetTrimmed("gid","65534"), out int gid) || gid < 0)
            throw CloudProviderException.CommandFailed(Localization.L("Invalid NFS version or identity."));
        if (!values.GetBool("trusted"))
            throw CloudProviderException.CommandFailed(Localization.L("Confirm that the NFS network is trusted."));
        return new(host,export,version,uid,gid,true);
    }
    protected override string AccountLabel(NfsSettings s) => $"{s.Host}:{s.Export}";
    protected override IShareSession Open(NfsSettings settings,CancellationToken ct) => _factory(settings,ct);
    public override IReadOnlyDictionary<string,string> GetEditableConnectValues()
        => Settings is { } s ? new Dictionary<string,string> {
            ["host"]=s.Host,["export"]=s.Export,["version"]=s.Version.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["uid"]=s.Uid.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["gid"]=s.Gid.ToString(System.Globalization.CultureInfo.InvariantCulture),["trusted"]=s.TrustedNetwork.ToString()
        } : base.GetEditableConnectValues();
}

// Fixed-width ABI, built against the pinned libnfs source by the packaging scripts.
// No dependence on platform-specific errno values, timeval or struct nfsdirent layout.
// Native code is loaded only from the application's own directory.
internal static class NfsNative
{
    private const string Library = "filefluss_nfs";
    static NfsNative()
    {
        NativeLibrary.SetDllImportResolver(typeof(NfsNative).Assembly, (name,assembly,search) =>
        {
            if (name != Library) return IntPtr.Zero;
            string file = OperatingSystem.IsWindows() ? "filefluss_nfs.dll" :
                OperatingSystem.IsMacOS() ? "libfilefluss_nfs.dylib" : "libfilefluss_nfs.so";
            string path = Path.Combine(AppContext.BaseDirectory,file);
            if (!File.Exists(path)) throw new DllNotFoundException(file);
            return NativeLibrary.Load(path, assembly, DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.SafeDirectories);
        });
    }
    [StructLayout(LayoutKind.Sequential)]
    internal struct Stat { public ulong Size, Mode, Modified, Inode; }

    [DllImport(Library, CallingConvention=CallingConvention.Cdecl)] internal static extern int ff_nfs_abi();
    [DllImport(Library, CallingConvention=CallingConvention.Cdecl)]
    internal static extern int ff_nfs_connect(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string host,[MarshalAs(UnmanagedType.LPUTF8Str)] string export,
        int version,int uid,int gid,out IntPtr context);
    [DllImport(Library, CallingConvention=CallingConvention.Cdecl)]
    internal static extern int ff_nfs_connect_ex(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string host,[MarshalAs(UnmanagedType.LPUTF8Str)] string export,
        int version,int uid,int gid,out IntPtr context,[Out] byte[] error,uint errorCapacity);
    [DllImport(Library, CallingConvention=CallingConvention.Cdecl)] internal static extern void ff_nfs_disconnect(IntPtr context);
    [DllImport(Library, CallingConvention=CallingConvention.Cdecl)]
    internal static extern int ff_nfs_stat(IntPtr context,[MarshalAs(UnmanagedType.LPUTF8Str)] string path,out Stat stat);
    [DllImport(Library, CallingConvention=CallingConvention.Cdecl)]
    internal static extern int ff_nfs_opendir(IntPtr context,[MarshalAs(UnmanagedType.LPUTF8Str)] string path,out IntPtr directory);
    [DllImport(Library, CallingConvention=CallingConvention.Cdecl)] internal static extern IntPtr ff_nfs_readdir(IntPtr context,IntPtr directory);
    [DllImport(Library, CallingConvention=CallingConvention.Cdecl)] internal static extern void ff_nfs_closedir(IntPtr context,IntPtr directory);
    [DllImport(Library, CallingConvention=CallingConvention.Cdecl)]
    internal static extern int ff_nfs_open(IntPtr context,[MarshalAs(UnmanagedType.LPUTF8Str)] string path,int create,out IntPtr handle);
    [DllImport(Library, CallingConvention=CallingConvention.Cdecl)]
    internal static extern int ff_nfs_read(IntPtr context,IntPtr handle,[Out] byte[] bytes,uint count,ulong offset);
    [DllImport(Library, CallingConvention=CallingConvention.Cdecl)]
    internal static extern int ff_nfs_write(IntPtr context,IntPtr handle,byte[] bytes,uint count,ulong offset);
    [DllImport(Library, CallingConvention=CallingConvention.Cdecl)] internal static extern int ff_nfs_flush(IntPtr context,IntPtr handle);
    [DllImport(Library, CallingConvention=CallingConvention.Cdecl)] internal static extern int ff_nfs_close(IntPtr context,IntPtr handle);
    [DllImport(Library, CallingConvention=CallingConvention.Cdecl)]
    internal static extern int ff_nfs_mkdir(IntPtr context,[MarshalAs(UnmanagedType.LPUTF8Str)] string path);
    [DllImport(Library, CallingConvention=CallingConvention.Cdecl)]
    internal static extern int ff_nfs_remove(IntPtr context,[MarshalAs(UnmanagedType.LPUTF8Str)] string path,int directory);
    [DllImport(Library, CallingConvention=CallingConvention.Cdecl)]
    internal static extern int ff_nfs_rename(IntPtr context,[MarshalAs(UnmanagedType.LPUTF8Str)] string path,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string destination,int replace);
    [DllImport(Library, CallingConvention=CallingConvention.Cdecl)]
    internal static extern int ff_nfs_space(IntPtr context,[MarshalAs(UnmanagedType.LPUTF8Str)] string path,out ulong available);
    [DllImport(Library, CallingConvention=CallingConvention.Cdecl)]
    internal static extern int ff_nfs_capacity(IntPtr context,[MarshalAs(UnmanagedType.LPUTF8Str)] string path,out ulong available,out ulong total);
}

internal sealed class NfsSession : IShareSession
{
    private IntPtr _context;
    private const int Chunk = 256*1024;
    internal NfsSession(NfsSettings settings,CancellationToken ct)
    {
        if (!settings.TrustedNetwork || settings.Version is not (3 or 4) || settings.Uid < 0 || settings.Gid < 0)
            throw CloudProviderException.CommandFailed(Localization.L("Confirm that the NFS network is trusted."));
        try
        {
            if (NfsNative.ff_nfs_abi()!=1) throw CloudProviderException.InvalidResponse();
            if (!settings.Export.StartsWith('/')) throw CloudProviderException.InvalidResponse();
            var export = SharePaths.Validate(settings.Export);
            // The Windows build of libnfs has an IPv4 transport. Resolve once, without
            // giving the native library an unbounded DNS lookup or a parsed NFS URL.
            var addresses = Dns.GetHostAddressesAsync(SharePaths.Host(settings.Host),ct).GetAwaiter().GetResult();
            var ip = addresses.FirstOrDefault(x=>x.AddressFamily==AddressFamily.InterNetwork)
                ?? throw CloudProviderException.CommandFailed(Localization.L("NFS requires an IPv4 address."));
            ct.ThrowIfCancellationRequested();
            var detail = new byte[2048];
            int result = NfsNative.ff_nfs_connect_ex(ip.ToString(),export,settings.Version,settings.Uid,settings.Gid,out _context,detail,(uint)detail.Length);
            int end = Array.IndexOf(detail,(byte)0);
            string message = System.Text.Encoding.UTF8.GetString(detail,0,end < 0 ? detail.Length : end);
            Check(result,"/",message);
            if (_context==IntPtr.Zero) throw CloudProviderException.InvalidResponse();
            ct.ThrowIfCancellationRequested();
        }
        catch (Exception e) when (e is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
        { Dispose(); throw CloudProviderException.CommandFailed(Localization.L("The bundled NFS library is missing or incompatible."),e); }
        catch (SocketException e) { Dispose(); throw CloudProviderException.Network(e); }
        catch { Dispose(); throw; }
    }
    internal static void Check(int result,string path,string? nativeDetail = null)
    {
        if (result>=0) return;
        string? detail = string.IsNullOrWhiteSpace(nativeDetail) ? null :
            new string(nativeDetail.Where(c => !char.IsControl(c)).Take(1024).ToArray()).Trim();
        throw result switch {
            -10001 => CloudProviderException.NotFound(path),
            -10002 => CloudProviderException.CommandFailed(Localization.L("Access denied.")),
            -10003 => CloudProviderException.QuotaExceeded(),
            -10004 => CloudProviderException.Network(new IOException(Localization.L("The request timed out."))),
            -10005 => CloudProviderException.CommandFailed(Localization.L("A file or folder with that name already exists.")),
            -10006 => CloudProviderException.CommandFailed(Localization.L("Network symbolic links and reparse points are not followed.")),
            _ => CloudProviderException.CommandFailed("NFS: "+result.ToString(System.Globalization.CultureInfo.InvariantCulture)+(string.IsNullOrEmpty(detail) ? "" : " — "+detail))
        };
    }

    private static string Wire(string path) => SharePaths.Validate(path);

    public CloudFileItem Stat(string path)
    {
        Check(NfsNative.ff_nfs_stat(_context,Wire(path),out var info),path);
        var kind = info.Mode & 0xF000;
        bool dir=kind==0x4000, file=kind==0x8000;
        var date=info.Modified<=253402300799UL ? DateTimeOffset.FromUnixTimeSeconds((long)info.Modified) : CloudFileItem.UnknownDate;
        if(file && info.Size>long.MaxValue) throw CloudProviderException.InvalidResponse();
        return new(path,CloudPath.Name(path),path,dir,file?(long)info.Size:0,date)
        { IsSymlink=!dir&&!file,IsHidden=CloudFileItem.IsDotHidden(CloudPath.Name(path)),UnixMode=(uint)(info.Mode & 0xFFF) };
    }

    public IReadOnlyList<CloudFileItem> List(string path,CancellationToken ct)
    {
        Check(NfsNative.ff_nfs_opendir(_context,Wire(path),out var directory),path);
        if (directory==IntPtr.Zero) throw CloudProviderException.InvalidResponse();
        try
        {
            var results = new List<CloudFileItem>();
            var names = new HashSet<string>(StringComparer.Ordinal);
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                var ptr=NfsNative.ff_nfs_readdir(_context,directory);
                if(ptr==IntPtr.Zero)break;
                var name=DecodeName(ptr);
                if(name is "." or "..")continue;
                if(!names.Add(name)||results.Count>=1000000)throw CloudProviderException.InvalidResponse();
                results.Add(Stat(SharePaths.Child(path,name)));
            }
            return results;
        }
        finally { NfsNative.ff_nfs_closedir(_context,directory); }
    }

    // Reject malformed byte names rather than aliasing a different remote file.
    private static string DecodeName(IntPtr pointer)
    {
        int length = 0;
        while (length <= 255 && Marshal.ReadByte(pointer,length) != 0) length++;
        if (length == 0 || length > 255) throw CloudProviderException.InvalidResponse();
        byte[] bytes = new byte[length];
        Marshal.Copy(pointer,bytes,0,length);
        try { return new System.Text.UTF8Encoding(false,true).GetString(bytes); }
        catch (System.Text.DecoderFallbackException) { throw CloudProviderException.InvalidResponse(); }
    }

    private void Use(string path,bool create,Action<IntPtr> action)
    {
        Check(NfsNative.ff_nfs_open(_context,Wire(path),create?1:0,out var handle),path);
        if(handle==IntPtr.Zero)throw CloudProviderException.InvalidResponse();
        Exception? error=null;
        try { action(handle); }
        catch(Exception e) { error=e;throw; }
        finally
        {
            int result=NfsNative.ff_nfs_close(_context,handle);
            if(error is null)Check(result,path);
        }
    }

    public void Download(string path,Stream target,long expectedBytes,ByteProgress? progress,CancellationToken ct)
        => Use(path,false,h=>
        {
            byte[] buffer=new byte[Chunk]; ulong offset=0;
            while(true)
            {
                ct.ThrowIfCancellationRequested();
                uint request=(uint)Math.Min(buffer.Length, Math.Max(1L, expectedBytes-(long)offset));
                int count=NfsNative.ff_nfs_read(_context,h,buffer,request,offset);
                Check(count,path);
                if(count==0)break;
                if(count>request || offset+(uint)count>(ulong)expectedBytes)throw CloudProviderException.InvalidResponse();
                target.Write(buffer,0,count);offset=checked(offset+(uint)count);progress?.Invoke(count);
            }
        });

    public void UploadNew(string path,Stream source,Action created,ByteProgress? progress,CancellationToken ct)
        => Use(path,true,h=>
        {
            created();
            byte[] buffer=new byte[Chunk];ulong offset=0;
            while(true)
            {
                ct.ThrowIfCancellationRequested();
                int count=source.Read(buffer);
                if(count==0)break;
                int sent=0;
                while(sent<count)
                {
                    ct.ThrowIfCancellationRequested();
                    byte[] data=sent==0?buffer:buffer.AsSpan(sent,count-sent).ToArray();
                    int written=NfsNative.ff_nfs_write(_context,h,data,(uint)(count-sent),offset);
                    Check(written,path);
                    if(written<=0||written>count-sent)throw CloudProviderException.InvalidResponse();
                    offset=checked(offset+(uint)written);sent+=written;progress?.Invoke(written);
                }
            }
            Check(NfsNative.ff_nfs_flush(_context,h),path);
        });
    public void MakeDirectory(string path)=>Check(NfsNative.ff_nfs_mkdir(_context,Wire(path)),path);
    public void Remove(string path,bool directory)=>Check(NfsNative.ff_nfs_remove(_context,Wire(path),directory?1:0),path);
    public void Rename(string path,string destination,bool replace)
        => Check(NfsNative.ff_nfs_rename(_context,Wire(path),Wire(destination),replace?1:0),path);
    public CloudStorageQuota? Quota(string path)
    {
        Check(NfsNative.ff_nfs_capacity(_context,Wire(path),out var available,out var total),path);
        return CloudStorageQuota.FromBlocks(available,total,1);
    }
    public long? FreeSpace(string path)
    {
        Check(NfsNative.ff_nfs_space(_context,Wire(path),out var available),path);
        if(available>long.MaxValue)return long.MaxValue;
        return (long)available;
    }
    public void Dispose()
    {
        var context=_context;_context=IntPtr.Zero;
        if(context!=IntPtr.Zero)NfsNative.ff_nfs_disconnect(context);
    }
}
