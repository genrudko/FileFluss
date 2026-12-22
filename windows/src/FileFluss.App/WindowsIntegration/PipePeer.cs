using System.IO;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace FileFluss.WindowsIntegration.Picker.Integration;

/// <summary>Random per-worker channel, current-user-only ACL and actual peer PID.
/// The worker does not accept commands from a different executable.</summary>
internal static class PipePeer
{
    internal static bool ServerIs(NamedPipeClientStream pipe,int expected)
        =>GetNamedPipeServerProcessId(pipe.SafePipeHandle,out uint pid)&&pid==expected&&IsFileFluss((int)pid);
    internal static bool ClientIs(NamedPipeServerStream pipe,int expected)
        =>GetNamedPipeClientProcessId(pipe.SafePipeHandle,out uint pid)&&pid==expected&&IsFileFluss((int)pid);
    internal static bool IsFileFluss(int pid)
    {
        try{
            using var process=Process.GetProcessById(pid);
            return !process.HasExited&&string.Equals(process.MainModule?.FileName,DialogSelfProcess.ExecutablePath,StringComparison.OrdinalIgnoreCase);
        }catch(Exception e)when(e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception){return false;}
    }
    [DllImport("kernel32.dll",SetLastError=true)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe,out uint id);
    [DllImport("kernel32.dll",SetLastError=true)]
    private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe,out uint id);
}
