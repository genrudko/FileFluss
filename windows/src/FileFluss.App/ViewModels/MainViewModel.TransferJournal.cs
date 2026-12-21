using System.IO;
using System.Collections.Concurrent;
using FileFluss.App.Services;
using FileFluss.App.Views;
using FileFluss.App.Views.Dialogs;
using FileFluss.Core.Models;
using FileFluss.Core.Transfers;
using FileFluss.Core.Services;
using FileFluss.Native;
using static FileFluss.Core.Localization;
namespace FileFluss.App.ViewModels;

public partial class MainViewModel
{
    private void StartTransferWithJournal(TransferRequest request,PanelSide panel,PanelLocation destination,bool showDetails)
    {
        var captured=new ConcurrentBag<JournalFile>();
        // Copy/move undo is limited to newly created regular local files whose identity
        // is captured in the worker at commit time, never an overwritten destination.
        var callback=request.Committed;
        request=request with{Committed=arrival=>{
            callback?.Invoke(arrival);
            if(request.Source.IsLocal&&request.Destination.IsLocal&&!arrival.IsDirectory&&!arrival.Replaced&&
                LocalFileIdentity.Read(arrival.DestinationPath) is {} identity&&identity.Size==arrival.Size&&
                (!arrival.Moved||LocalFileIdentity.CanRenameTo(arrival.SourcePath,identity)))
                captured.Add(new JournalFile(arrival.SourcePath,arrival.DestinationPath,identity,Copy:!arrival.Moved));
        }};
        string SourceLabel(Core.Providers.FileProvider provider)=>provider is Core.Providers.CloudProvider cloud
            ?(_services.Accounts.Find(cloud.AccountId)?.DisplayName??cloud.AccountId.ToString())+": ":"";
        string from=SourceLabel(request.Source),to=SourceLabel(request.Destination);
        var progress=_services.Transfers.Start(request,panel,t=>{
            var arrivals=t.Arrivals;
            var files=captured.ToList();
            var reversible=!t.HasErrors&&!t.IsCancelled&&files.Count>0&&files.Count==arrivals.Count;
            Journal.Add(new JournalEntry(DateTimeOffset.Now,TransferProgress.OperationLabel(t.Operation),from+t.SourceDescription,
                to+t.DestinationDescription,t.StatusText,reversible?files:null));
            RefreshAfterTransfer(request.Source,destination);
        });
        progress.RetryFailed=async ()=>{
            if(!progress.IsComplete)return;
            var failures=progress.Results.Where(r=>r.Status is TransferItemStatus.Failed or TransferItemStatus.Partial).Select(r=>r.Name).ToHashSet(StringComparer.Ordinal);
            var items=request.Items.Where(i=>failures.Contains(i.Name)).ToList();
            if(items.Count==0){MessageDialog.Error(Shell.Window,L("Retry failed files"),L("No unchanged failed items can be retried."));return;}
            if(!MessageDialog.Confirm(Shell.Window,L("Retry failed files"),L("Retry failed items after checking the sources? Folders will be scanned again; existing destinations require a conflict decision."),L("Retry")))return;
            var valid=new List<CloudFileItem>();
            foreach(var item in items)
            {
                try{
                    var current=await Task.Run(()=>request.Source.GetFileMetadataAsync(item.Path));
                    if(item.IsDirectory?current.IsDirectory&&!current.IsSymlink&&item.Id==current.Id&&item.HasKnownModificationDate&&current.HasKnownModificationDate&&item.ModificationDate==current.ModificationDate:FileInspection.SameFile(item,current))valid.Add(current);
                }catch(Exception){}
            }
            if(valid.Count==0){MessageDialog.Error(Shell.Window,L("Retry failed files"),L("No unchanged failed items can be retried."));return;}
            await TransferAsync(request.Source,valid,destination,request.IsMove,panel,request.Options is {} opt?opt with{ConflictPolicy=TransferConflictPolicy.Ask,Queue=false}:null,request.PreserveModificationDates,true);
        };
        if(showDetails)TransferDetailsWindow.Show(Shell.Window,progress);
    }
}
