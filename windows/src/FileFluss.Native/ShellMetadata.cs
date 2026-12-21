// FileFluss Windows fork — GPL-3.0-or-later.
using System.Globalization;
using System.Runtime.InteropServices;
using FileFluss.Core.Models;

namespace FileFluss.Native;

/// <summary>Read-only Windows Property System metadata. Never request GPS_OPENSLOWITEM,
/// never open a provider's remote path or an offline placeholder. The caller chooses the
/// local items explicitly and executes on a background COM apartment.</summary>
public static class ShellMetadata
{
    [StructLayout(LayoutKind.Sequential, Pack=4)]
    private struct PropertyKey { public Guid Format; public uint Id; }

    // Windows x64/ARM64 PROPVARIANT: 8-byte type/reserved header plus 16-byte union.
    [StructLayout(LayoutKind.Explicit,Size=24)]
    private struct PropVariant
    {
        [FieldOffset(0)] public ushort Type;
        [FieldOffset(8)] public ulong U64;
        [FieldOffset(8)] public long I64;
        [FieldOffset(8)] public uint U32;
        [FieldOffset(8)] public int I32;
        [FieldOffset(8)] public ushort U16;
        [FieldOffset(8)] public short I16;
        [FieldOffset(8)] public double R64;
        [FieldOffset(8)] public float R32;
    }

    [ComImport,Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index,out PropertyKey key);
        [PreserveSig] int GetValue(ref PropertyKey key,out PropVariant value);
        [PreserveSig] int SetValue(ref PropertyKey key,ref PropVariant value);
        [PreserveSig] int Commit();
    }

    [DllImport("shell32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    private static extern int SHGetPropertyStoreFromParsingName(string path,IntPtr bind,uint flags,ref Guid iid,[MarshalAs(UnmanagedType.Interface)] out IPropertyStore? store);
    [DllImport("propsys.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    private static extern int PSGetPropertyKeyFromName(string name,out PropertyKey key);
    [DllImport("propsys.dll",ExactSpelling=true)]
    private static extern int PSFormatForDisplayAlloc(ref PropertyKey key,ref PropVariant value,uint flags,out IntPtr text);
    [DllImport("ole32.dll",ExactSpelling=true)]
    private static extern int PropVariantClear(ref PropVariant value);
    [DllImport("ole32.dll",ExactSpelling=true)]
    private static extern int CoInitializeEx(IntPtr reserved,uint mode);
    [DllImport("ole32.dll",ExactSpelling=true)]
    private static extern void CoUninitialize();

    public static bool CanRead(CloudFileItem item)
    {
        // Only ordinary local drive paths. UNC/mapped shares, remote placeholders,
        // reparse points, and synthetic locations never trigger content-property reads.
        if (item.Role!=CloudItemRole.Normal || item.IsSymlink || item.DownloadStatus!=CloudDownloadStatus.Local ||
            item.NativeAttributes is not {} attrs ||
            ((uint)attrs & (0x1000u|0x400u|0x40000u|0x400000u))!=0 ||
            item.Path.Length<3 || item.Path[1]!=':' || item.Path[2]!='\\') return false;
        try
        {
            var root=Path.GetPathRoot(item.Path)!;
            if(new DriveInfo(root).DriveType!=DriveType.Fixed)return false;
            const uint excluded=0x1000u|0x400u|0x40000u|0x400000u;
            // Do not descend through directory junctions or hydration points.
            for(string? current=Path.GetFullPath(item.Path);current is not null;)
            {
                if(((uint)File.GetAttributes(current)&excluded)!=0)return false;
                if(string.Equals(current,root,StringComparison.OrdinalIgnoreCase))return true;
                current=Path.GetDirectoryName(current);
            }
            return false;
        }
        catch (Exception e) when(e is IOException or ArgumentException or UnauthorizedAccessException) { return false; }
    }

    public static IReadOnlyDictionary<FileListColumn,FilePropertyValue> Read(CloudFileItem item,
        IEnumerable<FileListColumn> columns,CancellationToken ct=default)
    {
        var result=new Dictionary<FileListColumn,FilePropertyValue>();
        if(!OperatingSystem.IsWindows() || IntPtr.Size!=8 || !CanRead(item)) return result;
        ct.ThrowIfCancellationRequested();
        // Delay handler creation until a selected property needs it; best effort,
        // no read-write access and no retrieval of offline content.
        const uint DelayCreation=0x20,BestEffort=0x40;
        int init=CoInitializeEx(IntPtr.Zero,0); // thread-pool MTA, or already initialized
        bool uninitialize=init>=0;
        if(init<0 && init!=unchecked((int)0x80010106)) return result;
        IPropertyStore? store=null;
        try
        {
            var iid=typeof(IPropertyStore).GUID;
            if(SHGetPropertyStoreFromParsingName(item.Path,IntPtr.Zero,DelayCreation|BestEffort,ref iid,out store)<0 || store is null) return result;
            foreach(var column in columns.Distinct())
            {
                ct.ThrowIfCancellationRequested();
                string? canonical=FileListColumns.Definition(column).ShellProperty;
                if(canonical is null || PSGetPropertyKeyFromName(canonical,out var key)<0) continue;
                PropVariant value=default;
                try
                {
                    if(store.GetValue(ref key,out value)<0 || value.Type is 0 or 1) continue;
                    IntPtr text=IntPtr.Zero;
                    try
                    {
                        if(PSFormatForDisplayAlloc(ref key,ref value,0,out text)<0 || text==IntPtr.Zero) continue;
                        var s=Marshal.PtrToStringUni(text);
                        if(string.IsNullOrWhiteSpace(s)) continue;
                        // Bounded display strings; raw number/date remains the sort key.
                        s=s.Length>4096?s[..4096]:s;
                        decimal? number=value.Type switch {
                            2=>value.I16,3=>value.I32,18=>value.U16,19=>value.U32,
                            20=>value.I64,21=>value.U64,
                            4 when float.IsFinite(value.R32) && Math.Abs(value.R32)<1e24f=>(decimal)value.R32,
                            5 when double.IsFinite(value.R64) && Math.Abs(value.R64)<1e24=>(decimal)value.R64,
                            _=>null };
                        DateTimeOffset? date=null;
                        if(value.Type==64 && value.I64>=0)
                        {
                            try { date=DateTimeOffset.FromFileTime(value.I64); }
                            catch(ArgumentOutOfRangeException) { }
                        }
                        result[column]=new(s,number,date);
                    }
                    finally { if(text!=IntPtr.Zero) Marshal.FreeCoTaskMem(text); }
                }
                finally { PropVariantClear(ref value); }
            }
        }
        catch(COMException) { } // an unavailable property handler is not an invented value
        finally
        {
            if(store is not null) Marshal.ReleaseComObject(store);
            if(uninitialize) CoUninitialize();
        }
        return result;
    }
}
