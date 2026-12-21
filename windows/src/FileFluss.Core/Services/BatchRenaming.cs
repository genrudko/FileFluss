// FileFluss Windows fork — GPL-3.0-or-later.
using System.Globalization;
using System.Text.RegularExpressions;
using FileFluss.Core.IO;
using FileFluss.Core.Models;
using FileFluss.Core.Providers;

namespace FileFluss.Core.Services;

public enum RenameLetterCase { Unchanged, Lower, Upper, Title }
public sealed record BatchRenameOptions(string Find,string Replace,bool Regex=false,bool IgnoreCase=false,
    string Template="{name}",string? Extension=null,RenameLetterCase LetterCase=RenameLetterCase.Unchanged,int Start=1,int Digits=3);
public sealed record RenameProposal(CloudFileItem Item,string Name,string? Problem=null);
public sealed record RenameOutcome(string OriginalName,string CurrentName,bool Succeeded,string? Error=null);
public sealed record BatchRenameResult(IReadOnlyList<RenameOutcome> Outcomes,bool Complete);

public static class BatchRenaming
{
    public static bool ValidName(string name,bool local)
        => !string.IsNullOrWhiteSpace(name)&&name.Length<=255&&name is not ("." or "..")&&
            !name.Any(c=>c=='/'||c=='\\'||char.IsControl(c))&&
            (!local||SafeLocalPath.FileName(name)==name);

    public static IReadOnlyList<RenameProposal> Preview(IReadOnlyList<CloudFileItem> items,
        IEnumerable<string> allNames,FileProvider provider,BatchRenameOptions options,CancellationToken ct=default)
    {
        if(items.Count>10000||options.Find.Length>4096||options.Replace.Length>4096||options.Template.Length>4096)throw new ArgumentException(Localization.L("Too many items."));
        Regex? search=null;
        if(!string.IsNullOrEmpty(options.Find))
            search=new Regex(options.Regex?options.Find:Regex.Escape(options.Find),
                RegexOptions.CultureInvariant|(options.IgnoreCase?RegexOptions.IgnoreCase:RegexOptions.None),TimeSpan.FromMilliseconds(100));
        var selected=items.Select(i=>i.Name).ToHashSet(provider.NameComparer);
        var occupied=allNames.Where(n=>!selected.Contains(n)).ToHashSet(provider.NameComparer);
        var proposals=new List<RenameProposal>();
        var deadline=System.Diagnostics.Stopwatch.StartNew();
        int number=options.Start;
        foreach(var item in items)
        {
            ct.ThrowIfCancellationRequested();
            if(deadline.Elapsed>TimeSpan.FromSeconds(5))throw new TimeoutException(Localization.L("Rename preview limit exceeded."));
            var ext=item.Extension.Length==0?string.Empty:item.Name[(item.Name.Length-item.Extension.Length)..];
            var stem=ext.Length==0?item.Name:item.Name[..^(ext.Length+1)];
            if(search is not null)stem=options.Regex?search.Replace(stem,options.Replace):search.Replace(stem,_=>options.Replace);
            var ordinal=(number++).ToString("D"+Math.Clamp(options.Digits,1,9),CultureInfo.InvariantCulture);
            string originalStem=stem;
            stem=Regex.Replace(options.Template??"{name}",@"\{(name|n|date|owner|size)\}",m=>m.Groups[1].Value switch {
                "name"=>originalStem,"n"=>ordinal,"date"=>item.HasKnownModificationDate?item.ModificationDate.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture):"",
                "owner"=>item.Owner??string.Empty,"size"=>item.IsDirectory?"":item.Size.ToString(CultureInfo.InvariantCulture),_=>m.Value
            },RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
            stem=options.LetterCase switch {
                RenameLetterCase.Lower=>stem.ToLowerInvariant(),RenameLetterCase.Upper=>stem.ToUpperInvariant(),
                RenameLetterCase.Title=>CultureInfo.CurrentCulture.TextInfo.ToTitleCase(stem.ToLower(CultureInfo.CurrentCulture)),_=>stem
            };
            var extension=item.IsDirectory?"":(options.Extension??ext).TrimStart('.');
            var name=stem+(extension.Length==0?"":"."+extension);
            string? problem=!item.IsModifiable||item.IsSymlink?Localization.L("This item cannot be renamed."):
                !ValidName(name,provider.IsLocal)?Localization.L("Invalid file name."):
                occupied.Contains(name)?Localization.L("A file or folder with that name already exists."):null;
            proposals.Add(new(item,name,problem));
        }
        var duplicates=proposals.GroupBy(p=>p.Name,provider.NameComparer).Where(g=>g.Count()>1).Select(g=>g.Key).ToHashSet(provider.NameComparer);
        return proposals.Select(p=>duplicates.Contains(p.Name)?p with {Problem=Localization.L("Duplicate destination name.")}:p).ToList();
    }

    private sealed class State(RenameProposal proposal,string temporary)
    {
        public RenameProposal Proposal{get;}=proposal;
        public string Temporary{get;}=temporary;
        public string Current{get;set;}=proposal.Item.Name;
        public string? Error{get;set;}
    }

    // Only providers whose rename operation fails on a destination clash are eligible.
    public static async Task<BatchRenameResult> ExecuteAsync(FileProvider provider,string folder,
        IReadOnlyList<RenameProposal> proposals,Action<int,int>? progress=null,CancellationToken ct=default)
    {
        if(!provider.CanRenameWithoutOverwrite)throw new NotSupportedException(Localization.L("Safe batch rename is not supported by this provider."));
        if(proposals.Any(p=>p.Problem is not null||!ValidName(p.Name,provider.IsLocal)||!p.Item.IsModifiable||p.Item.IsSymlink))
            throw new InvalidOperationException(Localization.L("Resolve invalid names before applying."));
        var listing=await provider.ListDirectoryAsync(folder,ct).ConfigureAwait(false);
        var selected=proposals.Select(p=>p.Item.Name).ToHashSet(provider.NameComparer);
        if(selected.Count!=proposals.Count||proposals.Select(p=>p.Name).Distinct(provider.NameComparer).Count()!=proposals.Count||
            listing.Any(i=>!selected.Contains(i.Name)&&proposals.Any(p=>provider.NameComparer.Equals(p.Name,i.Name))))
            throw new IOException(Localization.L("A file or folder with that name already exists."));
        foreach(var p in proposals)
        {
            var actual=listing.FirstOrDefault(i=>provider.NameComparer.Equals(i.Name,p.Item.Name));
            if(actual is null||actual.Id!=p.Item.Id||actual.Size!=p.Item.Size||actual.ModificationDate!=p.Item.ModificationDate||
                actual.IsDirectory!=p.Item.IsDirectory||actual.IsSymlink)
                throw new IOException(Localization.L("File changed during inspection."));
            if(!provider.NameComparer.Equals(provider.GetParentPath(p.Item.Path),folder))
                throw new IOException(Localization.L("Invalid path."));
        }
        var work=proposals.Where(p=>p.Name!=p.Item.Name).Select(p=>new State(p,".ff-rename-"+Guid.NewGuid().ToString("N"))).ToList();
        string? failure=null;
        int completed=0;
        try
        {
            // Moving all participants to unique names first makes swaps and case changes safe.
            foreach(var state in work)
            {
                ct.ThrowIfCancellationRequested();
                await provider.RenameItemAsync(provider.CombinePath(folder,state.Current),state.Temporary,ct).ConfigureAwait(false);
                state.Current=state.Temporary;
            }
            foreach(var state in work)
            {
                ct.ThrowIfCancellationRequested();
                await provider.RenameItemAsync(provider.CombinePath(folder,state.Current),state.Proposal.Name,ct).ConfigureAwait(false);
                state.Current=state.Proposal.Name;
                progress?.Invoke(++completed,work.Count);
            }
            return new(proposals.Select(p=>new RenameOutcome(p.Item.Name,p.Name,true)).ToList(),true);
        }
        catch(Exception e)
        {
            failure=e is OperationCanceledException?Localization.L("Canceled"):e.Message;
        }
        // A failure is not a successful batch. First evacuate completed destinations, then
        // restore originals. Never overwrite another writer's object; report stranded names.
        using var recovery=new CancellationTokenSource(TimeSpan.FromMinutes(2));
        foreach(var state in work.Where(s=>s.Current==s.Proposal.Name&&s.Current!=s.Temporary))
        {
            try
            {
                await provider.RenameItemAsync(provider.CombinePath(folder,state.Current),state.Temporary,recovery.Token).ConfigureAwait(false);
                state.Current=state.Temporary;
            }
            catch(Exception e){state.Error=e.Message;}
        }
        foreach(var state in work.Where(s=>s.Current==s.Temporary))
        {
            try
            {
                await provider.RenameItemAsync(provider.CombinePath(folder,state.Current),state.Proposal.Item.Name,recovery.Token).ConfigureAwait(false);
                state.Current=state.Proposal.Item.Name;
            }
            catch(Exception e){state.Error=e.Message;}
        }
        return new(proposals.Select(p=>{
            var state=work.FirstOrDefault(s=>ReferenceEquals(s.Proposal,p));
            return new RenameOutcome(p.Item.Name,state?.Current??p.Item.Name,false,state?.Error??failure);
        }).ToList(),false);
    }
}
