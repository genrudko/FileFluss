// FileFluss Windows fork — GPL-3.0-or-later.
using System.IO;
using System.Text.Json;
using System.Collections.ObjectModel;
using FileFluss.Core.IO;
using FileFluss.Native;

namespace FileFluss.App.Services;

public sealed record JournalFile(string Source,string Destination,LocalFileIdentity Identity,bool Copy=false,string? Recovery=null);
public sealed record JournalEntry(DateTimeOffset Date,string Operation,string Source,string Destination,string Status,
    IReadOnlyList<JournalFile>? Files=null,bool Undone=false);

/// <summary>History is persistent, undo/redo only for evidence captured this session. Undo
/// never overwrites an existing object; a copy is moved to a recovery name, never destroyed.</summary>
public sealed class OperationJournal
{
    private readonly string _path;
    private readonly Stack<JournalEntry> _undo=[],_redo=[];
    private bool _busy;
    public ObservableCollection<JournalEntry> Entries {get;}=[];
    public bool CanUndo=>!_busy&&_undo.Count>0;
    public bool CanRedo=>!_busy&&_redo.Count>0;
    public event EventHandler? Changed;
    public OperationJournal(string directory)
    {
        _path=Path.Combine(directory,"operation-history.json");
        try
        {
            if(File.Exists(_path)&&new FileInfo(_path).Length<=8*1024*1024)
                foreach(var entry in (JsonSerializer.Deserialize<List<JournalEntry>>(File.ReadAllText(_path))??[]).Take(1000))Entries.Add(entry with {Files=null});
        }
        catch(Exception e) when(e is IOException or JsonException or UnauthorizedAccessException){}
    }
    public void Add(JournalEntry entry)=>AddRange([entry]);
    public void AddRange(IEnumerable<JournalEntry> entries)
    {
        foreach(var entry in entries.TakeLast(1000))
        {
            Entries.Insert(0,entry);
            while(Entries.Count>1000)Entries.RemoveAt(Entries.Count-1);
            if(!_busy&&entry.Files is {Count:>0}){_undo.Push(entry);_redo.Clear();}
        }
        // Keep a bounded session undo stack, without serializing recovery identities.
        if(_undo.Count>100)
        {
            var recent=_undo.Take(100).Reverse().ToArray();_undo.Clear();
            foreach(var item in recent)_undo.Push(item);
        }
        Persist();Changed?.Invoke(this,EventArgs.Empty);
    }
    private void Persist()
    {
        try{AtomicFile.WriteAllText(_path,JsonSerializer.Serialize(Entries.Select(e=>e with {Files=null})));}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException){}
    }
    public async Task ReverseAsync(bool redo,Core.Services.TagStore? tags=null)
    {
        if(_busy)return;
        var stack=redo?_redo:_undo;
        if(!stack.TryPeek(out var entry)||entry.Files is not {Count:>0} files)return;
        _busy=true;Changed?.Invoke(this,EventArgs.Empty);
        try
        {
            var reversed=await Task.Run(()=>ReverseFiles(files,redo));
            stack.Pop();(redo?_undo:_redo).Push(entry with {Files=reversed,Undone=!redo});
            // Move local tag records through temporary keys, including rename cycles.
            if(tags is not null)
            {
                var moves=reversed.Select(f=>(From:redo?(f.Copy?f.Recovery!:f.Source):f.Destination,
                    To:redo?f.Destination:(f.Copy?f.Recovery!:f.Source),
                    Temp:Path.Combine(Path.GetDirectoryName(f.Destination)!,".ff-undo-tags-"+Guid.NewGuid().ToString("N")))).ToList();
                try{
                    foreach(var move in moves)tags.MoveSubtree(Core.Services.TagScope.Local,move.From,move.Temp);
                    foreach(var move in moves)tags.MoveSubtree(Core.Services.TagScope.Local,move.Temp,move.To);
                }catch(Exception e)when(e is IOException or UnauthorizedAccessException){}
            }

            Entries.Insert(0,new(DateTimeOffset.Now,redo?"Redo":"Undo",entry.Source,entry.Destination,"Succeeded"));
            while(Entries.Count>1000)Entries.RemoveAt(Entries.Count-1);
            Persist();
        }
        catch
        {
            // A partial/uncertain reversal must not be blindly repeated.
            stack.Pop();
            Entries.Insert(0,new(DateTimeOffset.Now,redo?"Redo":"Undo",entry.Source,entry.Destination,"Failed"));
            Persist();throw;
        }
        finally{_busy=false;Changed?.Invoke(this,EventArgs.Empty);}
    }

    private static IReadOnlyList<JournalFile> ReverseFiles(IReadOnlyList<JournalFile> files,bool redo)
    {
        var moves=files.Select(f=>{
            var recovery=f.Recovery??Path.Combine(Path.GetDirectoryName(f.Destination)!,".ff-undo-"+Guid.NewGuid().ToString("N"));
            string from=redo?(f.Copy?recovery:f.Source):f.Destination;
            string to=redo?f.Destination:(f.Copy?recovery:f.Source);
            return (File:f with {Recovery=recovery},From:from,To:to);
        }).ToList();
        var comparer=StringComparer.OrdinalIgnoreCase;
        var sources=moves.Select(m=>m.From).ToHashSet(comparer);
        foreach(var m in moves)
        {
            if(LocalFileIdentity.Read(m.From)!=m.File.Identity)throw new IOException(Core.Localization.L("File changed since the operation."));
            if(!sources.Contains(m.To)&&(File.Exists(m.To)||Directory.Exists(m.To)))throw new IOException(Core.Localization.L("A file or folder with that name already exists."));
            if(!LocalFileIdentity.CanRenameTo(m.To,m.File.Identity))throw new IOException(Core.Localization.L("Undo and redo can only rename files within the same volume."));
        }
        // Two-phase moves permit cyclic renames. No overwrite, including rollback.
        var states=moves.Select(m=>(Move:m,Temp:Path.Combine(Path.GetDirectoryName(m.From)!,".ff-undo-stage-"+Guid.NewGuid().ToString("N")))).ToList();
        var current=states.Select(s=>s.Move.From).ToArray();
        try
        {
            for(int i=0;i<states.Count;i++){LocalFileIdentity.RenameWithinVolume(current[i],states[i].Temp);current[i]=states[i].Temp;}
            for(int i=0;i<states.Count;i++)
            {
                var state=states[i];
                if(LocalFileIdentity.Read(current[i])!=state.Move.File.Identity)throw new IOException(Core.Localization.L("File changed since the operation."));
                LocalFileIdentity.RenameWithinVolume(current[i],state.Move.To);current[i]=state.Move.To;
            }
        }
        catch
        {
            for(int i=0;i<states.Count;i++)
            {
                if(current[i]==states[i].Move.To&&current[i]!=states[i].Temp)
                    try{LocalFileIdentity.RenameWithinVolume(current[i],states[i].Temp);current[i]=states[i].Temp;}catch(IOException){}
            }
            for(int i=0;i<states.Count;i++)
            {
                if(current[i]==states[i].Temp)
                    try{LocalFileIdentity.RenameWithinVolume(current[i],states[i].Move.From);current[i]=states[i].Move.From;}catch(IOException){}
            }
            throw new IOException(Core.Localization.L("Undo was interrupted. Check these file paths:")+"\n"+string.Join("\n",current));
        }
        return moves.Select(m=>m.File).ToList();
    }
}
