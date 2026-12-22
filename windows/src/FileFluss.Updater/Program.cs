// FileFluss Windows fork - GPL-3.0-or-later.
// Runs outside the package being replaced. No elevation, no arbitrary command
// execution, no process termination: only the verified FileFluss package and
// the exact sibling installation named by its local request.
using System.Diagnostics;
using System.Text.Json;
using FileFluss.Core.Updates;

internal static class Program
{
    private static int Main(string[] args)
    {
        if(args.Length!=1||args[0] is not ("--apply" or "--restore"))
        {
            Console.Error.WriteLine("Use FileFluss's update dialog. This helper only handles its own update transaction.");
            return 2;
        }
        string transaction=Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        PortableUpdateRequest? request=null;
        Mutex? gate=null;
        bool entered=false,canRestartOld=false;
        try
        {
            request=PortableUpdateTransaction.ReadRequest(transaction);
            var release=PortableUpdateTransaction.ReadRelease(transaction,request);
            using var self=Process.GetCurrentProcess();
            if(!string.Equals(self.MainModule?.FileName,Path.Combine(transaction,PortableUpdatePackage.HelperName),StringComparison.OrdinalIgnoreCase))
                throw new UpdateVerificationException("Updater is not running from its own transaction folder.");
            gate=new Mutex(false,PortableUpdateTransaction.GateName(request.Installation));
            try{entered=gate.WaitOne(0);}catch(AbandonedMutexException){entered=true;}
            if(!entered)throw new IOException("Another portable update is running.");
            if(args[0]=="--restore")
            {
                if(Console.IsInputRedirected)throw new IOException("Manual restore requires an interactive confirmation.");
                Console.WriteLine("Restore previous FileFluss version? Close FileFluss and its integration first. Type RESTORE to continue.");
                if(Console.ReadLine()!="RESTORE")return 1;
                RequireNoRunningCopy(request.Installation);
                PortableUpdateTransaction.Rollback(transaction,request);
                Console.WriteLine("Previous version restored.");
                return 0;
            }

            // The archive and unpacked files were verified before shutdown.
            // Repeat verification in the independent process before accepting
            // the request. An update is never inferred from an arbitrary path.
            PortableUpdatePackage.ValidateDirectory(request.Installation,request.OldVersion,request.Architecture);
            PortableUpdatePackage.VerifyStage(Path.Combine(transaction,PortableUpdateTransaction.ArchiveName),release,
                Path.Combine(transaction,PortableUpdateTransaction.StageName));
            PortableUpdateTransaction.Status(transaction,"armed");
            Console.WriteLine($"FileFluss {request.OldVersion} -> {request.NewVersion}");
            Console.WriteLine("Waiting for FileFluss and its background components to exit normally...");
            WaitForParent(request);
            RequireNoRunningCopy(request.Installation);
            // The main process explicitly authorizes activation only after
            // its normal window close was accepted. Timeout leaves old files.
            var permit=Path.Combine(transaction,"proceed.txt");
            if(!File.Exists(permit)||File.ReadAllText(permit)!=request.Nonce)
                throw new IOException("The update was not authorized after closing the application.");
            canRestartOld=true;
            PortableUpdateTransaction.Activate(transaction,request,release);
            Console.WriteLine("Starting the verified new version...");
            Process? launched=null;
            try
            {
                launched=Start(request.Installation,"--portable-update-start",transaction,request.Nonce);
                var timer=Stopwatch.StartNew();
                while(timer.Elapsed<TimeSpan.FromSeconds(60))
                {
                    if(Healthy(transaction,request,launched.Id))
                    {
                        PortableUpdateTransaction.Status(transaction,"healthy","New FileFluss window confirmed. Previous package retained.");
                        Console.WriteLine("Update completed. The previous package is retained for rollback.");
                        return 0;
                    }
                    if(launched.HasExited)throw new IOException("The new version exited before confirming startup.");
                    Thread.Sleep(150);
                }
                // A slow or hung application must not be killed to free its
                // binaries. Retain the intact previous version and evidence.
                PortableUpdateTransaction.Status(transaction,"needs-attention","Startup did not confirm within 60 seconds; previous package retained.");
                Console.Error.WriteLine("Startup not confirmed. Close FileFluss normally and use this transaction's Restore command.");
                return 3;
            }
            catch(Exception ex)
            {
                if(launched is null||launched.HasExited)
                {
                    RequireNoRunningCopy(request.Installation);
                    PortableUpdateTransaction.Rollback(transaction,request);
                    PortableUpdateTransaction.Status(transaction,"rolled-back",ex.Message);
                    Console.Error.WriteLine("New version did not start; previous version restored.");
                    // Release the update gate before restarting the old app.
                    gate.ReleaseMutex();entered=false;
                    using(Start(request.Installation)){}
                    return 4;
                }
                canRestartOld=false;
                throw;
            }
            finally{launched?.Dispose();}
        }
        catch(Exception ex)
        {
            Console.Error.WriteLine("FileFluss update was not completed: "+ex.Message);
            try
            {
                if(request is not null)
                {
                    // If a failure occurred between the two directory renames,
                    // make the old executable available again. Never delete
                    // user files or force a running copy to stop.
                    string previous=Path.Combine(transaction,PortableUpdateTransaction.PreviousName);
                    if(Directory.Exists(previous)&&canRestartOld)
                    {
                        RequireNoRunningCopy(request.Installation);
                        PortableUpdateTransaction.Rollback(transaction,request);
                    }
                    PortableUpdateTransaction.Status(transaction,"error",ex.Message);
                    if(canRestartOld&&Directory.Exists(request.Installation))
                    {
                        PortableUpdatePackage.ValidateDirectory(request.Installation,request.OldVersion,request.Architecture);
                        RequireNoRunningCopy(request.Installation);
                        if(entered){gate!.ReleaseMutex();entered=false;}
                        using(Start(request.Installation)){}
                    }
                }
            }
            catch(Exception recovery){Console.Error.WriteLine("Recovery needs attention: "+recovery.Message);}
            return 1;
        }
        finally
        {
            if(entered)gate?.ReleaseMutex();
            gate?.Dispose();
        }
    }

    private static void WaitForParent(PortableUpdateRequest request)
    {
        Process parent;
        try{parent=Process.GetProcessById(request.ParentPid);}
        catch(ArgumentException){return;}
        using(parent)
        {
            if(parent.HasExited)return;
            if(parent.StartTime.ToUniversalTime().Ticks!=request.ParentStarted)return;
            if(!string.Equals(parent.MainModule?.FileName,Path.Combine(request.Installation,PortableUpdatePackage.AppName),StringComparison.OrdinalIgnoreCase))
                throw new UpdateVerificationException("Update parent process identity differs.");
            if(!parent.WaitForExit(60000))throw new IOException("FileFluss is still running. No files were replaced.");
        }
    }

    private static void RequireNoRunningCopy(string root)
    {
        string exe=Path.Combine(root,PortableUpdatePackage.AppName);
        foreach(var p in Process.GetProcessesByName("FileFluss"))
        using(p)
        {
            if(p.HasExited)continue;
            // Do not guess, kill by name, or proceed when a process cannot
            // be inspected. A lock must be resolved by normal shutdown.
            if(string.Equals(p.MainModule?.FileName,exe,StringComparison.OrdinalIgnoreCase))
                throw new IOException("A FileFluss process is still using the installation.");
        }
    }

    private static Process Start(string root,params string[] args)
    {
        var info=new ProcessStartInfo(Path.Combine(root,PortableUpdatePackage.AppName)){UseShellExecute=false,WorkingDirectory=root};
        foreach(string arg in args)info.ArgumentList.Add(arg);
        return Process.Start(info)??throw new IOException("Could not start FileFluss.");
    }

    private static bool Healthy(string transaction,PortableUpdateRequest request,int process)
    {
        string receipt=Path.Combine(transaction,PortableUpdateTransaction.ReadyName);
        if(!File.Exists(receipt))return false;
        try
        {
            using var doc=JsonDocument.Parse(PortableUpdatePackage.ReadBounded(receipt,16*1024));
            var p=doc.RootElement;
            return p.GetProperty("nonce").GetString()==request.Nonce&&p.GetProperty("version").GetString()==request.NewVersion&&p.GetProperty("pid").GetInt32()==process;
        }
        catch(Exception e)when(e is IOException or JsonException or KeyNotFoundException or InvalidOperationException){return false;}
    }
}
