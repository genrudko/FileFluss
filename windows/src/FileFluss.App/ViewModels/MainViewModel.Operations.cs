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
    public static Task<Dictionary<string,LocalFileIdentity?>> CaptureRenameIdentityAsync(FileProvider provider,IReadOnlyList<RenameProposal> plan)
        =>Task.Run(()=>plan.Where(p=>provider.IsLocal&&!p.Item.IsDirectory&&p.Item.Name!=p.Name)
            .ToDictionary(p=>p.Item.Path,p=>LocalFileIdentity.Read(p.Item.Path),StringComparer.OrdinalIgnoreCase));
    public async Task RecordBatchRenameAsync(FileProvider provider,PanelLocation folder,IReadOnlyList<RenameProposal> plan,
        IReadOnlyDictionary<string,LocalFileIdentity?> before,string operation="Batch rename")
    {
        var changed=plan.Where(p=>p.Item.Name!=p.Name).ToList();
        if(changed.Count==0)return;
        var files=await Task.Run(()=>changed.Where(p=>provider.IsLocal&&!p.Item.IsDirectory)
            .Select(p=>(p,Destination:provider.CombinePath(folder.Path,p.Name)))
            .Select(p=>(p.p, p.Destination,Identity:LocalFileIdentity.Read(p.Destination)))
            .Where(p=>p.Identity is not null&&before.TryGetValue(p.p.Item.Path,out var original)&&original==p.Identity).Select(p=>new JournalFile(p.p.Item.Path,p.Destination,p.Identity!)).ToList());
        Journal.Add(new(DateTimeOffset.Now,operation,changed.Count==1?changed[0].Item.Path:folder.Path,changed.Count==1?provider.CombinePath(folder.Path,changed[0].Name):folder.Path,"Succeeded",files.Count==changed.Count?files:null));
    }
}
