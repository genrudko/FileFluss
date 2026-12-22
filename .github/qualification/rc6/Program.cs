// An ordinary, independent caller. Its real Windows chooser remains the
// authority; this fixture never writes a selected save target.
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.Json;
using System.Windows;
using Microsoft.Win32;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if(args.Length==2&&args[0]=="--shell-probe")
        {
            var path=args[1];
            if(!Path.IsPathFullyQualified(path)||!Path.GetExtension(path).StartsWith(".ffsmoke",StringComparison.Ordinal)||
               !File.Exists(path))return;
            File.WriteAllText(path+".shell-receipt.json",JsonSerializer.Serialize(new{Selected=path}));
            return;
        }
        if(args.Length==5&&args[0]=="--ordinary-fixture")
        {
            OrdinaryFixture.Start(args[1..]);
            return;
        }
        if(args.Length!=4)return;
        var folder=args[0];var mode=args[1];var state=args[2];var title=args[3];
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        var owner=new Window{Title=title+" caller",Width=420,Height=220,WindowStartupLocation=WindowStartupLocation.CenterScreen,Content="FileFluss disposable native dialog test"};
        owner.Loaded+=async (_,_)=>{
            try
            {
                using var process=Process.GetCurrentProcess();
                File.WriteAllText(Path.Combine(state,"ready.json"),JsonSerializer.Serialize(new{Pid=process.Id,Started=process.StartTime.ToUniversalTime().Ticks.ToString(),Integrity=Integrity()}));
                for(int i=0;i<200&&!File.Exists(Path.Combine(state,"show"));i++)await Task.Delay(100);
                if(!File.Exists(Path.Combine(state,"show")))throw new TimeoutException("Fixture was not started.");
                bool? accepted;string[] paths;
                if(mode=="folder")
                {
                    var dialog=new OpenFolderDialog{Title=title,InitialDirectory=folder,Multiselect=false,ClientGuid=Guid.NewGuid()};
                    accepted=dialog.ShowDialog(owner);paths=dialog.FolderNames;
                }
                else if(mode=="save"||mode=="overwrite")
                {
                    var dialog=new SaveFileDialog{Title=title,InitialDirectory=folder,FileName="new-result",Filter="Text documents (*.txt)|*.txt|All files (*.*)|*.*",DefaultExt=".txt",AddExtension=true,OverwritePrompt=true,ClientGuid=Guid.NewGuid()};
                    accepted=dialog.ShowDialog(owner);paths=dialog.FileNames;
                }
                else
                {
                    var dialog=new OpenFileDialog{Title=title,InitialDirectory=folder,Filter="Text documents (*.txt)|*.txt|All files (*.*)|*.*",Multiselect=mode=="multi",CheckFileExists=true,ClientGuid=Guid.NewGuid()};
                    accepted=dialog.ShowDialog(owner);paths=dialog.FileNames;
                }
                File.WriteAllText(Path.Combine(state,"result.json"),JsonSerializer.Serialize(new{Accepted=accepted==true,Paths=paths}));
                app.Shutdown();
            }
            catch(Exception e)
            {
                File.WriteAllText(Path.Combine(state,"error.txt"),e.ToString());
                app.Shutdown(2);
            }
        };
        app.Run(owner);
    }
    private static uint Integrity()
    {
        using var identity=WindowsIdentity.GetCurrent();
        GetTokenInformation(identity.AccessToken.DangerousGetHandle(),25,0,0,out uint size);
        if(size==0)return 0;
        var buffer=Marshal.AllocHGlobal((int)size);
        try{
            if(!GetTokenInformation(identity.AccessToken.DangerousGetHandle(),25,buffer,size,out _))return 0;
            var sid=Marshal.ReadIntPtr(buffer);
            var count=Marshal.ReadByte(GetSidSubAuthorityCount(sid));
            return count==0?0:(uint)Marshal.ReadInt32(GetSidSubAuthority(sid,(uint)count-1));
        }finally{Marshal.FreeHGlobal(buffer);}
    }
    [DllImport("advapi32.dll")]private static extern bool GetTokenInformation(nint token,int type,nint data,uint size,out uint needed);
    [DllImport("advapi32.dll")]private static extern nint GetSidSubAuthorityCount(nint sid);
    [DllImport("advapi32.dll")]private static extern nint GetSidSubAuthority(nint sid,uint index);
}
