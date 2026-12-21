// FileFluss Windows fork — GPL-3.0-or-later.
using FileFluss.App.Services;
using FileFluss.Core.Models;
using FileFluss.Core.Providers;
using FileFluss.Core.Services;
using FileFluss.Native;

namespace FileFluss.App.ViewModels;
public sealed partial class MainViewModel
{
    public OperationJournal Journal=>_services.Journal;
    public async Task RecordBatchRenameAsync(FileProvider provider,PanelLocation folder,IReadOnlyList<RenameProposal> plan)
    {
        var changed=plan.Where(p=>p.Item.Name!=p.Name).ToList();
        if(changed.Count==0)return;
        var files=await Task.Run(()=>changed.Where(p=>provider.IsLocal&&!p.Item.IsDirectory)
            .Select(p=>(p,Destination:provider.CombinePath(folder.Path,p.Name)))
            .Select(p=>(p.p, p.Destination,Identity:LocalFileIdentity.Read(p.Destination)))
            .Where(p=>p.Identity is not null).Select(p=>new JournalFile(p.p.Item.Path,p.Destination,p.Identity!)).ToList());
        Journal.Add(new(DateTimeOffset.Now,"Batch rename",folder.Path,folder.Path,"Succeeded",files.Count==changed.Count?files:null));
    }
}
