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
