// FileFluss Windows fork — GPL-3.0-or-later.
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using FileFluss.App.Views.Dialogs;
using FileFluss.App.ViewModels;
using FileFluss.Core.IO;
using FileFluss.Core.Models;
using FileFluss.Core.Services;
using FileFluss.Native;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using FileAttributes=System.IO.FileAttributes;
using WinRT;
using static FileFluss.Core.Localization;

namespace FileFluss.App.Services;

public static class WindowsShare
{
    private const long Limit=256L*1024*1024;
    private static bool _busy;
    public static bool CanShare(PanelViewModel panel)=>!panel.IsOffline && panel.Provider is not null &&
        panel.Selection.Count is >0 and <=100 && panel.Selection.All(r=>r.Item.Role==CloudItemRole.Normal&&!r.Item.IsSymlink&&
        (panel.IsLocal||!r.IsDirectory&&r.Item.Size>=0&&r.Item.Size<=Limit));

    public static async Task SendAsync(MainViewModel main,PanelViewModel panel,string mode)
    {
        if(_busy||!CanShare(panel)||panel.Provider is not {} provider)return;
        var owner=main.Shell.Window;
        var items=panel.SelectedItems.ToArray();
        if(!panel.IsLocal&&(items.Any(i=>i.Size<0)||items.Sum(i=>i.Size)>Limit)){
            MessageDialog.Error(owner,L("Share"),L("File exceeds the inspection limit."));return;
        }
        if(!panel.IsLocal&&(!MessageDialog.Confirm(owner,L("Share"),L("Download selected files to a private temporary folder before sharing? The limit is 256 MB; copies expire after 24 hours."),L("Continue"))))return;
        _busy=true;string? directory=null;bool handed=false;
        try{
            var paths=items.Select(i=>i.Path).ToArray();
            if(!panel.IsLocal){
                var root=Path.Combine(main.Services.DataDirectory,"share-staging");
                Directory.CreateDirectory(root);
                if((File.GetAttributes(root)&FileAttributes.ReparsePoint)!=0||!PrivateFolder.Apply(root))throw new IOException(L("Cannot create a private temporary folder."));
                directory=Path.Combine(root,Guid.NewGuid().ToString("N"));Directory.CreateDirectory(directory);
                using var ct=new CancellationTokenSource(TimeSpan.FromMinutes(10));
                var progress=new Window{Owner=owner,Title=L("Preparing files for sharing"),Width=460,Height=165,WindowStartupLocation=WindowStartupLocation.CenterOwner,ShowInTaskbar=false,ResizeMode=ResizeMode.NoResize};
                var status=new System.Windows.Controls.TextBlock{Text=L("Preparing files for sharing"),Margin=new Thickness(14),TextWrapping=TextWrapping.Wrap};
                var cancel=new System.Windows.Controls.Button{Content=L("Cancel"),Margin=new Thickness(14)};
                var body=new System.Windows.Controls.StackPanel();body.Children.Add(status);body.Children.Add(cancel);progress.Content=body;
                cancel.Click+=(_,_)=>ct.Cancel();progress.Closing+=(_,_)=>ct.Cancel();
                progress.Show();
                try{
                    var used=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    long remaining=Limit;
                    for(int i=0;i<items.Length;i++){
                        ct.Token.ThrowIfCancellationRequested();
                        status.Text=$"{i+1}/{items.Length}: {items[i].Name}";
                        var file=await FileInspection.DownloadBoundedAsync(provider,items[i],directory,remaining,null,ct.Token);
                        remaining-=new FileInfo(file).Length;
                        var name=Core.Transfers.TransferEngine.UniqueName(SafeLocalPath.FileName(items[i].Name),used);
                        used.Add(name);
                        var dest=SafeLocalPath.Destination(name,directory);File.Move(file,dest,false);
                        MarkOfTheWeb.Apply(dest);paths[i]=dest;
                    }
                }finally{progress.Close();}
            }
            if(mode=="quick"){
                // Modern Explorer extension is registered outside the classic IContextMenu.
                // Discovery verifies installed package identity and the external vendor files.
                var install=await Task.Run(QuickShareIntegration.Discover);
                // Keep staged files after any attempted handoff; a vendor may consume them
                // asynchronously even when its COM invocation reports a failure.
                handed=true;
                if(install?.RegisteredCommand==true&&NativeContextMenu.InvokePackagedQuickShare(paths))
                    Core.Diagnostics.SupportLogger.Shared.Log("Quick Share: registered Explorer command accepted selection","Share");
                else if(NativeContextMenu.InvokeQuickShare(owner,paths))
                    Core.Diagnostics.SupportLogger.Shared.Log("Quick Share: classic shell command accepted selection","Share");
                else
                    QuickShareHandoff.Show(owner,paths,install,async ()=>await ShowWindowsPaths(owner,paths));
            }else if(mode=="mail"){
                var result=SimpleMail.Compose(new WindowInteropHelper(owner).Handle,paths);
                handed=result is 0 or 1;
                if(result>1)MessageDialog.Error(owner,L("Email"),L("The installed mail client refused the attachments.")+" ("+result+")");
            }else{
                await ShowWindowsPaths(owner,paths);handed=true;
            }
        }catch(OperationCanceledException){}
        catch(Exception ex){MessageDialog.Error(owner,L("Share"),ex.Message);}
        finally{
            _busy=false;
            if(directory is not null&&!handed)TryDelete(directory);
        }
    }

    private static async Task ShowWindowsPaths(Window owner,IReadOnlyList<string> paths)
    {
        var storage=new List<IStorageItem>();
        foreach(var path in paths)storage.Add(Directory.Exists(path)?await StorageFolder.GetFolderFromPathAsync(path):await StorageFile.GetFileFromPathAsync(path));
        ShowWindows(owner,storage);
    }

    private static DataTransferManager? _manager;
    private static Windows.Foundation.TypedEventHandler<DataTransferManager,DataRequestedEventArgs>? _handler;
    private static void ShowWindows(Window owner,IReadOnlyList<IStorageItem> items){
        var hwnd=new WindowInteropHelper(owner).Handle;
        var interop=DataTransferManager.As<IDataTransferManagerInterop>();
        var iid=new Guid("a5caee9b-8708-49d1-8d36-67d25a8da00c");
        var ptr=interop.GetForWindow(hwnd,ref iid);
        DataTransferManager manager;
        try{manager=WinRT.MarshalInterface<DataTransferManager>.FromAbi(ptr);}
        finally{Marshal.Release(ptr);}
        if(_manager is not null&&_handler is not null)_manager.DataRequested-=_handler;
        _manager=manager;
        _handler=(_,args)=>{
            args.Request.Data.Properties.Title=L("Share files");
            args.Request.Data.RequestedOperation=DataPackageOperation.Copy;
            args.Request.Data.SetStorageItems(items);
        };
        manager.DataRequested+=_handler;
        interop.ShowShareUIForWindow(hwnd);
    }

    [ComImport,Guid("3A3DCD6C-3EAB-43DC-BCDE-45671CE800C8"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDataTransferManagerInterop{
        IntPtr GetForWindow(IntPtr window,ref Guid iid);
        void ShowShareUIForWindow(IntPtr window);
    }

    private static void TryDelete(string dir){
        try{
            if((File.GetAttributes(dir)&FileAttributes.ReparsePoint)!=0)return;
            foreach(var file in Directory.EnumerateFiles(dir)){
                if((File.GetAttributes(file)&FileAttributes.ReparsePoint)==0)File.Delete(file);
            }
            Directory.Delete(dir,false);
        }catch(Exception e)when(e is IOException or UnauthorizedAccessException){}
    }
    public static void Cleanup(string dataDirectory){
        var root=Path.Combine(dataDirectory,"share-staging");
        try{
            if(!Directory.Exists(root)||(File.GetAttributes(root)&FileAttributes.ReparsePoint)!=0)return;
            foreach(var dir in Directory.EnumerateDirectories(root)){
                if(Guid.TryParseExact(Path.GetFileName(dir),"N",out _)&&Directory.GetCreationTimeUtc(dir)<DateTime.UtcNow.AddDays(-1))TryDelete(dir);
            }
        }catch(Exception e)when(e is IOException or UnauthorizedAccessException){}
    }
}
