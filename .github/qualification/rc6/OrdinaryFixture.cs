// Test-only ordinary caller for the disposable hosted Windows runner.
// This helper can only relaunch its own dialog fixture with fewer privileges.
// It never changes the security policy or the FileFluss admission rules.
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

internal static class OrdinaryFixture
{
    internal static void Start(string[] args)
    {
        if(Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true" ||
           Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted" || args.Length!=4)
            throw new InvalidOperationException("Disposable hosted fixture required.");
        string state=Path.GetFullPath(args[2]);
        string root=Path.GetFullPath(Environment.GetEnvironmentVariable("RUNNER_TEMP")!);
        string relative=Path.GetRelativePath(root,state);
        if(!relative.StartsWith("ff-integration-",StringComparison.Ordinal) ||
           !Directory.Exists(state) || !Directory.Exists(args[0]) ||
           !Path.GetFullPath(args[0]).Equals(Path.Combine(state,"files"),StringComparison.OrdinalIgnoreCase) ||
           args[1] is not ("open" or "multi" or "save" or "folder" or "overwrite") ||
           !args[3].StartsWith("FileFluss fixture ",StringComparison.Ordinal) ||
           args.Any(x=>x.Contains('"')||x.Contains('\r')||x.Contains('\n')))
            throw new InvalidOperationException("Invalid owned dialog fixture.");
        string exe=Environment.ProcessPath!;
        nint source=0,restricted=0,admin=0,medium=0;
        try
        {
            // Duplicate only our own primary token and remove elevated rights.
            Check(OpenProcessToken(GetCurrentProcess(),0x8b,out source));
            Check(ConvertStringSidToSid("S-1-5-32-544",out admin));
            var disable=new SidAndAttributes{Sid=admin};
            Check(CreateRestrictedToken(source,1,1,ref disable,0,0,0,0,out restricted));
            Check(ConvertStringSidToSid("S-1-16-8192",out medium));
            var label=new SidAndAttributes{Sid=medium,Attributes=0x20};
            Check(SetTokenInformation(restricted,25,ref label,(uint)Marshal.SizeOf<SidAndAttributes>()+GetLengthSid(medium)));
            var start=new StartupInfo{Size=(uint)Marshal.SizeOf<StartupInfo>()};
            var command=new StringBuilder("\""+exe+"\" "+string.Join(" ",args.Select(x=>"\""+x+"\"")));
            Check(CreateProcessAsUser(restricted,exe,command,0,0,false,0,0,state,ref start,out var child));
            CloseHandle(child.Thread);CloseHandle(child.Process);
        }
        catch(Exception e)
        {
            File.WriteAllText(Path.Combine(state,"error.txt"),e.ToString());
            Environment.ExitCode=2;
        }
        finally
        {
            if(medium!=0)LocalFree(medium);if(admin!=0)LocalFree(admin);
            if(restricted!=0)CloseHandle(restricted);if(source!=0)CloseHandle(source);
        }
    }
    private static void Check(bool success){if(!success)throw new Win32Exception(Marshal.GetLastWin32Error());}
    [StructLayout(LayoutKind.Sequential)]private struct SidAndAttributes{public nint Sid;public uint Attributes;}
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]private struct StartupInfo
    {
        public uint Size;public string? Reserved,Desktop,Title;
        public uint X,Y,XSize,YSize,XCountChars,YCountChars,FillAttribute,Flags;
        public ushort ShowWindow,ReservedSize;public nint ReservedData,StandardInput,StandardOutput,StandardError;
    }
    [StructLayout(LayoutKind.Sequential)]private struct ProcessInfo{public nint Process,Thread;public uint ProcessId,ThreadId;}
    [DllImport("kernel32.dll")]private static extern nint GetCurrentProcess();
    [DllImport("kernel32.dll")]private static extern bool CloseHandle(nint handle);
    [DllImport("kernel32.dll")]private static extern nint LocalFree(nint memory);
    [DllImport("advapi32.dll",SetLastError=true)]private static extern bool OpenProcessToken(nint process,uint access,out nint token);
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true)]private static extern bool ConvertStringSidToSid(string value,out nint sid);
    [DllImport("advapi32.dll")]private static extern uint GetLengthSid(nint sid);
    [DllImport("advapi32.dll",SetLastError=true)]private static extern bool CreateRestrictedToken(nint token,uint flags,uint disableCount,ref SidAndAttributes disable,uint deleteCount,nint delete,uint restrictCount,nint restrict,out nint result);
    [DllImport("advapi32.dll",SetLastError=true)]private static extern bool SetTokenInformation(nint token,int type,ref SidAndAttributes data,uint length);
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true)]private static extern bool CreateProcessAsUser(nint token,string application,StringBuilder command,nint processAttributes,nint threadAttributes,bool inherit,uint flags,nint environment,string directory,ref StartupInfo startup,out ProcessInfo process);
}
