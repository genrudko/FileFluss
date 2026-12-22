// FileFluss Windows fork - GPL-3.0-or-later.
// Explicit owner-initiated maintenance. Use the existing qualified Windows
// restoration API, then let all resident components stop on their own.
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using FileFluss.App.Views.Dialogs;
using FileFluss.Core.Diagnostics;
using FileFluss.Core.Updates;
using FileFluss.WindowsIntegration.Infrastructure;
using FileFluss.WindowsIntegration.Picker.Integration;
using static FileFluss.Core.Localization;

namespace FileFluss.App.Services;

internal static class PortableUpdateCoordinator
{
    internal static string Root=>Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
    internal static bool IsManaged=>!UpdateService.IsInstalledCopy()&&PortableUpdatePackage.IsManaged(Root);
    private static string ResumePath=>AppPaths.State("portable-update-resume.json");
    private sealed record ResumeProfile(string Installation,DialogIntegrationSettings Before,DialogIntegrationSettings Paused);
    internal sealed record StartupReceipt(string Transaction,PortableUpdateRequest Request);

    internal static bool HasPendingOperations(AppServices services)
        =>services.Transfers.HasRunning||CloudFileExport.IsHandingOver;

    private static void RequireIdle(AppServices services)
    {
        if(HasPendingOperations(services))throw new IOException(L("Finish transfers before updating FileFluss."));
    }

    private static DialogIntegrationSettings PausedSettings(DialogIntegrationSettings s)=>s with
    {
        Enabled=false,WinEEnabled=false,FolderReplacement=false,ContextMenu=false,StartWithWindows=false,
        LastRecovery="Windows integration restored."
    };
    private static bool SameIntent(DialogIntegrationSettings a,DialogIntegrationSettings b)
        =>DialogIntegrationStore.Same(a with{LastRecovery=b.LastRecovery,WinELastError=b.WinELastError},b);

    private static void SaveResume(ResumeProfile profile)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(ResumePath)!);
        // The temporary file is flushed before publishing the profile. A
        // crash cannot leave a half-written resume record in its final name.
        var temp=ResumePath+"."+Guid.NewGuid().ToString("N")+".tmp";
        using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None,4096,FileOptions.WriteThrough))
        {JsonSerializer.Serialize(stream,profile);stream.Flush(true);}
        File.Move(temp,ResumePath,false);
    }

    private static ResumeProfile? ReadResume()
    {
        if(!File.Exists(ResumePath))return null;
        using var stream=new FileStream(ResumePath,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(stream.Length is <=0 or >128*1024)throw new IOException("Invalid FileFluss integration resume profile.");
        return JsonSerializer.Deserialize<ResumeProfile>(stream)??throw new IOException("Empty integration resume profile.");
    }

    internal static async Task ResumeIntegrationAsync()
    {
        try
        {
            var profile=ReadResume();
            if(profile is null||!string.Equals(profile.Installation,Root,StringComparison.OrdinalIgnoreCase))return;
            var current=DialogIntegrationStore.Read();
            if(SameIntent(current,profile.Before)){File.Delete(ResumePath);return;}
            if(!SameIntent(current,profile.Paused))
            {
                SupportLogger.Shared.Log("Integration preferences changed since update preparation; the saved profile was retained, not reapplied.","Updates",LogLevel.Notice);
                return;
            }
            await IntegrationRegistration.ApplyAsync(s=>SameIntent(s,profile.Paused)?profile.Before:
                throw new IOException("Integration preferences changed during restoration."));
            File.Delete(ResumePath);
            SupportLogger.Shared.Log("Windows integration restored after update preparation.","Updates");
        }
        catch(Exception ex)
        {
            SupportLogger.Shared.Log("Integration resume needs attention: "+ex.Message,"Updates",LogLevel.Error);
        }
    }

    private static bool OtherCopiesUsingRoot()
    {
        string exe=Path.Combine(Root,PortableUpdatePackage.AppName);
        foreach(var p in Process.GetProcessesByName("FileFluss"))
        using(p)
        {
            if(p.Id==Environment.ProcessId||p.HasExited)continue;
            try
            {
                if(string.Equals(p.MainModule?.FileName,exe,StringComparison.OrdinalIgnoreCase))return true;
            }
            catch(InvalidOperationException)when(p.HasExited){}
        }
        return false;
    }

    internal static async Task PrepareAsync(AppServices services)
    {
        RequireIdle(services);
        await Task.Run(()=>{
            if(DialogGuardian.HasHiddenDialogs())throw new IOException(L("Close the open file dialogs before updating FileFluss."));
            if(File.Exists(ResumePath))throw new IOException(L("A saved Windows integration profile is awaiting restoration."));
            var prior=DialogIntegrationStore.Read();
            var paused=PausedSettings(prior);
            if(!SameIntent(prior,paused))SaveResume(new(Root,prior,paused));
            // Use the supported, already qualified recovery operation. Do
            // not stop a guardian while it has a native dialog to restore.
            IntegrationRegistration.Recover();
            var watch=Stopwatch.StartNew();
            while(OtherCopiesUsingRoot()&&watch.Elapsed<TimeSpan.FromSeconds(25))
                Thread.Sleep(150);
            if(OtherCopiesUsingRoot()||DialogGuardian.HasHiddenDialogs())
                throw new IOException(L("FileFluss background components are still running. No files were replaced."));
        });
        RequireIdle(services);
    }

    private static bool CloseNormally(Window main)
    {
        bool closed=false;
        void OnClosed(object? _,EventArgs __)=>closed=true;
        main.Closed+=OnClosed;
        main.Close();
        main.Closed-=OnClosed;
        return closed;
    }

    internal static async Task PrepareAndExitAsync(Window owner,AppServices services)
    {
        var main=Application.Current.MainWindow??owner;
        if(!MessageDialog.Confirm(owner,L("Prepare for update"),
            L("FileFluss will restore Windows integration and close all its background components. Your integration settings will be restored at the next launch from this folder."),
            L("Prepare for update")))return;
        try
        {
            main.IsEnabled=false;
            await PrepareAsync(services);
            main.IsEnabled=true;
            if(!CloseNormally(main))await ResumeIntegrationAsync();
        }
        catch(Exception ex)
        {
            main.IsEnabled=true;
            await ResumeIntegrationAsync();
            MessageDialog.Error(owner,L("Prepare for update"),ex.Message);
        }
    }

    internal static async Task<string> StageAsync(PortableOffer offer,IProgress<double>? progress,CancellationToken cancellation)
    {
        if(!IsManaged)throw new IOException("This copy is not a managed portable FileFluss package.");
        var root=Root;
        var current=UpdateService.CurrentVersion;
        if(offer.Release.Architecture!=PortableUpdateManifest.Architecture||!PortableUpdateManifest.IsNewer(offer.Release.Version,current))
            throw new UpdateVerificationException("Portable package is not newer or has the wrong architecture.");
        await Task.Run(()=>PortableUpdatePackage.ValidateDirectory(root,current,offer.Release.Architecture),cancellation);
        string transaction=PortableUpdateTransaction.Create(root);
        if(!FileFluss.Native.PrivateFolder.Apply(transaction))
            throw new IOException("The portable update staging folder could not be made private.");
        PortableUpdateTransaction.Status(transaction,"downloading");
        try
        {
            var archive=Path.Combine(transaction,PortableUpdateTransaction.ArchiveName);
            await PortableUpdateSource.CopyAsync(offer,archive,progress,cancellation);
            await Task.Run(()=>PortableUpdatePackage.Stage(archive,offer.Release,Path.Combine(transaction,PortableUpdateTransaction.StageName)),cancellation);
            cancellation.ThrowIfCancellationRequested();
            File.WriteAllBytes(Path.Combine(transaction,PortableUpdateTransaction.ManifestName),offer.SignedEnvelope);
            using var self=Process.GetCurrentProcess();
            var request=new PortableUpdateRequest(root,current,offer.Release.Version,offer.Release.Channel,offer.Release.Architecture,
                Environment.ProcessId,self.StartTime.ToUniversalTime().Ticks,Guid.NewGuid().ToString("N"));
            PortableUpdateTransaction.WriteJson(transaction,PortableUpdateTransaction.RequestName,request);
            // The updater is part of the current, validated package. The
            // transaction copy runs outside the directory it will replace.
            File.Copy(Path.Combine(root,PortableUpdatePackage.HelperName),Path.Combine(transaction,PortableUpdatePackage.HelperName),false);
            PortableUpdateTransaction.Status(transaction,"prepared");
            return transaction;
        }
        catch(Exception ex){PortableUpdateTransaction.Status(transaction,"error",ex.Message);throw;}
    }

    internal static async Task ApplyAndExitAsync(string transaction,Window owner,AppServices services)
    {
        var main=Application.Current.MainWindow??owner;
        var request=PortableUpdateTransaction.ReadRequest(transaction);
        Process? helper=null;
        var app=Application.Current;
        var originalShutdown=app.ShutdownMode;
        bool closed=false;
        try
        {
            main.IsEnabled=false;
            await PrepareAsync(services);
            RequireIdle(services);
            var info=new ProcessStartInfo(Path.Combine(transaction,PortableUpdatePackage.HelperName))
            {
                UseShellExecute=false,WorkingDirectory=transaction
            };
            info.ArgumentList.Add("--apply");
            helper=Process.Start(info)??throw new IOException("The portable updater could not start.");
            var clock=Stopwatch.StartNew();
            while(!Armed(transaction)&&!helper.HasExited&&clock.Elapsed<TimeSpan.FromSeconds(30))
                await Task.Delay(150);
            if(!Armed(transaction)||helper.HasExited)throw new IOException("The portable updater did not accept the verified package.");
            RequireIdle(services);
            // Do not write permission to swap until the normal close event
            // actually succeeded. A cancelled close leaves all files intact.
            app.ShutdownMode=ShutdownMode.OnExplicitShutdown;
            main.IsEnabled=true;
            closed=CloseNormally(main);
            if(!closed)throw new IOException("FileFluss did not close. The update was not applied.");
            using(var permit=new FileStream(Path.Combine(transaction,"proceed.txt"),FileMode.CreateNew,FileAccess.Write,FileShare.Read,4096,FileOptions.WriteThrough))
            {
                var bytes=System.Text.Encoding.UTF8.GetBytes(request.Nonce);
                permit.Write(bytes);permit.Flush(true);
            }
            app.Shutdown();
        }
        catch
        {
            if(!closed)
            {
                app.ShutdownMode=originalShutdown;
                main.IsEnabled=true;
                await ResumeIntegrationAsync();
            }
            else
            {
                // A failed authorization write must leave the helper unable
                // to swap; the old executable remains available.
                app.Shutdown(1);
            }
            throw;
        }
        finally{helper?.Dispose();}
    }

    private static bool Armed(string transaction)
    {
        try
        {
            using var doc=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(transaction,PortableUpdateTransaction.StatusName)));
            return doc.RootElement.GetProperty("state").GetString()=="armed";
        }
        catch(Exception ex)when(ex is IOException or JsonException or KeyNotFoundException){return false;}
    }

    internal static StartupReceipt? ReadStartup(string[] args)
    {
        if(args.Length!=3||args[0]!="--portable-update-start")return null;
        try
        {
            var transaction=Path.GetFullPath(args[1]);
            PortableUpdateTransaction.ValidateLocation(transaction,Root);
            var request=PortableUpdateTransaction.ReadRequest(transaction);
            if(!string.Equals(request.Installation,Root,StringComparison.OrdinalIgnoreCase)||
               request.Nonce!=args[2]||request.NewVersion!=UpdateService.CurrentVersion)return null;
            _=PortableUpdateTransaction.ReadRelease(transaction,request);
            return new(transaction,request);
        }
        catch(Exception ex)
        {
            SupportLogger.Shared.Log("Portable startup receipt refused: "+ex.Message,"Updates",LogLevel.Error);
            return null;
        }
    }

    internal static async Task StartIntegrationAsync(StartupReceipt? receipt)
    {
        if(receipt is not null)
        {
            try
            {
                PortableUpdateTransaction.WriteJson(receipt.Transaction,PortableUpdateTransaction.ReadyName,
                    new{nonce=receipt.Request.Nonce,version=UpdateService.CurrentVersion,pid=Environment.ProcessId});
            }
            catch(Exception ex){SupportLogger.Shared.Log("Portable update startup receipt failed: "+ex.Message,"Updates",LogLevel.Error);return;}
        }
        await ResumeIntegrationAsync();
        IntegrationRegistration.OnApplicationStarted();
    }
}
