// FileFluss Windows fork - GPL-3.0-or-later.
using System.Windows;
using FileFluss.App.ViewModels;
using FileFluss.Core.Models;
using FileFluss.Core.Search;
using static FileFluss.Core.Localization;

namespace FileFluss.App.Views;

public partial class PanelView
{
    private FolderSearchResults? _folderResults;
    private CancellationTokenSource? _folderSearchCancellation;
    private readonly SemaphoreSlim _folderSearchSlot=new(1,1);
    private string _folderQuery="";
    private int _folderSearchGeneration;
    public string FolderQuery=>_folderQuery;
    public bool HasFolderSearch=>_folderResults is not null;
    public event EventHandler? FolderSearchChanged;

    internal void SetFolderQuery(string query)
    {
        _folderQuery=query;
    }
    internal async Task StartFolderSearchAsync(string query)
    {
        if(Vm is not {} vm)return;
        query=query.Trim();
        if(query.Length==0){CloseFolderSearch();return;}
        if(vm.Provider is not {} provider||vm.IsVaultLocked||vm.IsLocal&&vm.CurrentPath.Length==0)return;
        if(query.Length>1024){Dialogs.MessageDialog.Error(Window.GetWindow(this),L("Search"),L("Name is too long."));return;}
        // An uncooperative remote provider is allowed only one outstanding search per pane.
        if(!await _folderSearchSlot.WaitAsync(0))
        {
            _folderSearchCancellation?.Cancel();
            _folderResults?.Finish(L("Search is stopping. Try again when it has stopped."));
            return;
        }
        try{
            CloseFolderSearch();
            var location=vm.Location;var revision=vm.NavigationRevision;
            int generation=++_folderSearchGeneration;
            _folderQuery=query;
            _folderResults=new FolderSearchResults();
            var results=_folderResults;
            results.PreviewMouseDown+=(_,_)=>Main.ActiveSide=vm.Side;
            results.GotKeyboardFocus+=(_,_)=>Main.ActiveSide=vm.Side;
            results.CloseRequested+=()=>{CloseFolderSearch();FocusList();};
            results.CancelRequested+=()=>_folderSearchCancellation?.Cancel();
            results.OpenRequested+=async item=>{
                if(!Current())return;
                CloseFolderSearch();
                Main.ActiveSide=vm.Side;
                var target=location with{Path=item.IsDirectory?item.Path:provider.GetParentPath(item.Path)};
                await vm.NavigateAsync(target,item.IsDirectory?null:item.Name);
                FocusList();
            };
            bool Current()=>generation==_folderSearchGeneration&&Vm==vm&&vm.NavigationRevision==revision&&vm.Location==location&&ReferenceEquals(vm.Provider,provider)&&!vm.IsVaultLocked;
            // Hide the real file list, clear its selection, and disable file commands.
            _marking.End();
            List.UnselectAll();Gallery.UnselectAll();vm.Selection=[];
            vm.FolderSearchActive=true;
            DirectoryBody.Visibility=Visibility.Collapsed;
            SearchOverlay.Child=results;SearchOverlay.Visibility=Visibility.Visible;
            FolderSearchChanged?.Invoke(this,EventArgs.Empty);
            results.Begin(vm.Title);
            results.FocusResults();
            bool hidden=vm.ShowHiddenFiles;
            using var cts=new CancellationTokenSource(TimeSpan.FromMinutes(2));_folderSearchCancellation=cts;
            try{
                var result=await Task.Run(()=>ScopedFolderSearch.RunAsync(provider,location.Path,query,hidden,cts.Token),cts.Token);
                if(!Current()||cts.IsCancellationRequested)return;
                string status=$"{result.Items.Count:N0} {L("Results")} · {result.Examined:N0} {L("Items examined")}";
                if(vm.IsOffline||location.IsOfflineDrive)status+=" · "+L("Cached");
                if(!result.Complete)status+=" · "+L("Incomplete result");
                if(result.Errors>0)status+=$" ({result.Errors})";
                results.ShowResult(result.Items,status);
            }catch(OperationCanceledException){if(Current())results.Finish(L("Canceled"));}
            catch(Exception e){if(Current())results.Finish(e.Message);}
            finally{if(ReferenceEquals(_folderSearchCancellation,cts))_folderSearchCancellation=null;}
        }finally{_folderSearchSlot.Release();}
    }

    internal void CloseFolderSearch()
    {
        _folderSearchGeneration++;
        _folderSearchCancellation?.Cancel();
        bool hadQuery=_folderQuery.Length>0;
        _folderQuery="";
        if(_folderResults is null){if(hadQuery)FolderSearchChanged?.Invoke(this,EventArgs.Empty);return;}
        _folderResults=null;
        SearchOverlay.Child=null;SearchOverlay.Visibility=Visibility.Collapsed;
        DirectoryBody.Visibility=Visibility.Visible;
        if(Vm is {} vm)vm.FolderSearchActive=false;
        FolderSearchChanged?.Invoke(this,EventArgs.Empty);
    }
}
