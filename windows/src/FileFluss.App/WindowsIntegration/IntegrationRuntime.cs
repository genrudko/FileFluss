using System.IO;
using System.Windows;
using FileFluss.App.Services;
using FileFluss.Core.Settings;
using FileFluss.WindowsIntegration.Infrastructure;

namespace FileFluss.WindowsIntegration.Picker.Integration;

internal static class IntegrationRuntime
{
    internal static bool IsHelper(string[] args)=>args.Length>0&&args[0] is "--dialog-agent" or "--dialog-guardian" or "--dialog-proxy" or "--dialog-worker" or "--dialog-recover";
    internal static async Task RunAsync(Application app,string[] args)
    {
        app.ShutdownMode=ShutdownMode.OnExplicitShutdown;
        try
        {
            var prefs=AppPaths.IsTest?new AppSettings():SettingsStore.ReadSnapshot(Path.Combine(SettingsStore.DataDirectory,"settings.json"));
            FileFluss.Core.Localization.Use(prefs.Language);
            ThemeBrushes.Install(app);
            switch(args[0])
            {
                case "--dialog-agent" when args.Length==1:
                    var agent=new DialogAgent(app);
                    app.Exit+=(_,_)=>agent.Dispose();
                    agent.Start();
                    return;
                case "--dialog-guardian" when args.Length==1:
                    await DialogGuardian.RunAsync();
                    break;
                case "--dialog-proxy" when args.Length==2&&long.TryParse(args[1],out var hwnd)&&hwnd!=0:
                    await new NativeDialogProxy(app,(nint)hwnd).RunAsync();
                    break;
                case "--dialog-worker" when args.Length==3&&int.TryParse(args[2],out var pid)&&pid>0:
                    await DialogWarmWorker.RunAsync(app,args[1],pid);
                    break;
                case "--dialog-recover" when args.Length==1:
                    await Task.Run(IntegrationRegistration.Recover);
                    break;
                default:
                    app.Shutdown(2);
                    return;
            }
            app.Shutdown();
        }
        catch(Exception ex)
        {
            DialogIntegrationStore.Log("Integration helper stopped",ex);
            app.Shutdown(2);
        }
    }
}
