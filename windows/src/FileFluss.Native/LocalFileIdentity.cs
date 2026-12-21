// FileFluss Windows fork — GPL-3.0-or-later.
using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;

namespace FileFluss.Native;

/// <summary>Stable NTFS/Windows file identity plus change-sensitive metadata. A missing
/// identity means no reversible operation, not a path-only guess.</summary>
public sealed record LocalFileIdentity(uint Volume,ulong Index,long Size,long LastWrite,long Created)
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Information
    {
        public uint Attributes;
        public uint CreationLow,CreationHigh,AccessLow,AccessHigh,WriteLow,WriteHigh;
        public uint VolumeSerial,SizeHigh,SizeLow,Links,IndexHigh,IndexLow;
    }
    [DllImport("kernel32.dll",SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file,out Information information);

    [DllImport("kernel32.dll", EntryPoint="CreateFileW", CharSet=CharSet.Unicode, ExactSpelling=true, SetLastError=true)]
    private static extern SafeFileHandle OpenPath(string path,uint access,uint share,nint security,uint disposition,uint flags,nint template);

    [DllImport("kernel32.dll", EntryPoint="MoveFileExW", CharSet=CharSet.Unicode, ExactSpelling=true, SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool MoveFileEx(string from,string to,uint flags);

    private static string ExtendedPath(string path)
    {
        var full=Path.GetFullPath(path);
        if(full.StartsWith(@"\\?\",StringComparison.Ordinal))return full;
        if(full.StartsWith(@"\\",StringComparison.Ordinal))return @"\\?\UNC\"+full[2..];
        return @"\\?\"+full;
    }

    /// <summary>Check the actual destination directory's volume, not merely its drive
    /// letter: mounted volumes and mapped shares may have different identities.</summary>
    public static bool CanRenameTo(string destination,LocalFileIdentity identity)
    {
        try
        {
            var parent=Path.GetDirectoryName(Path.GetFullPath(destination));
            if(parent is null||identity.Volume==0)return false;
            using var handle=OpenPath(ExtendedPath(parent),0,7,0,3,0x02000000,0);
            return !handle.IsInvalid&&GetFileInformationByHandle(handle,out var info)&&
                info.VolumeSerial==identity.Volume;
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {return false;}
    }

    /// <summary>Rename only: no overwrite and no implicit copy/delete across volumes.
    /// The kernel enforces this even if the mount changes after the preflight.</summary>
    public static void RenameWithinVolume(string from,string to)
    {
        if(!MoveFileEx(ExtendedPath(from),ExtendedPath(to),0))
        {
            var error=new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            throw new IOException(error.Message,error);
        }
    }

    public static LocalFileIdentity? Read(string path)
    {
        try
        {
            var attrs=File.GetAttributes(path);
            if((attrs&(FileAttributes.Directory|FileAttributes.ReparsePoint|FileAttributes.Offline))!=0)return null;
            using var handle=File.OpenHandle(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
            if(!GetFileInformationByHandle(handle,out var info))return null;
            ulong index=((ulong)info.IndexHigh<<32)|info.IndexLow;
            if(index==0)return null;
            return new(info.VolumeSerial,index,((long)info.SizeHigh<<32)|info.SizeLow,
                ((long)info.WriteHigh<<32)|info.WriteLow,((long)info.CreationHigh<<32)|info.CreationLow);
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException){return null;}
    }
}
