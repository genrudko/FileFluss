using System.IO;
using FileFluss.App.Services;
using FileFluss.Native;
namespace FileFluss.App.Tests;
public sealed class OperationJournalTests
{
    [Fact]
    public async Task CopyUndoRetainsBytesAndRedoRestoresName()
    {
        var root=Directory.CreateTempSubdirectory("ff-journal-");
        try{
            var a=Path.Combine(root.FullName,"a.txt");var b=Path.Combine(root.FullName,"b.txt");
            File.WriteAllText(a,"content");File.Copy(a,b);
            var journal=new OperationJournal(root.FullName);
            journal.Add(new(DateTimeOffset.Now,"Copy",a,b,"Succeeded",[new(a,b,LocalFileIdentity.Read(b)!,true)]));
            await journal.ReverseAsync(false);
            Assert.True(File.Exists(a));Assert.False(File.Exists(b));Assert.True(journal.CanRedo);
            Assert.Equal("content",File.ReadAllText(Directory.GetFiles(root.FullName,".ff-undo-*").Single()));
            await journal.ReverseAsync(true);
            Assert.Equal("content",File.ReadAllText(b));Assert.True(journal.CanUndo);
            Assert.False(new OperationJournal(root.FullName).CanUndo);
        }finally{root.Delete(true);}
    }

    [Fact]
    public async Task RefusesChangedOrOccupiedUndoTargets()
    {
        var root=Directory.CreateTempSubdirectory("ff-journal-");
        try{
            var a=Path.Combine(root.FullName,"a.txt");var b=Path.Combine(root.FullName,"b.txt");
            File.WriteAllText(b,"moved");
            var journal=new OperationJournal(root.FullName);
            journal.Add(new(DateTimeOffset.Now,"Move",a,b,"Succeeded",[new(a,b,LocalFileIdentity.Read(b)!)]));
            File.WriteAllText(a,"unrelated");
            await Assert.ThrowsAsync<IOException>(()=>journal.ReverseAsync(false));
            Assert.Equal("unrelated",File.ReadAllText(a));Assert.Equal("moved",File.ReadAllText(b));
            journal.Add(new(DateTimeOffset.Now,"Move",a,b,"Succeeded",[new(a,b,LocalFileIdentity.Read(b)!)]));
            File.Delete(a);File.WriteAllText(b,"changed content");
            await Assert.ThrowsAsync<IOException>(()=>journal.ReverseAsync(false));
            Assert.False(File.Exists(a));Assert.Equal("changed content",File.ReadAllText(b));
        }finally{root.Delete(true);}
    }

    [Fact]
    public async Task ReversesSameVolumeMoveAndRefusesMissingParentBeforeStaging()
    {
        var root=Directory.CreateTempSubdirectory("ff-journal-volume-");
        try{
            var folder=Directory.CreateDirectory(Path.Combine(root.FullName,"source"));
            var a=Path.Combine(folder.FullName,"a.txt");var b=Path.Combine(root.FullName,"b.txt");
            File.WriteAllText(b,"moved");
            var journal=new OperationJournal(root.FullName);
            journal.Add(new(DateTimeOffset.Now,"Move",a,b,"Succeeded",[new(a,b,LocalFileIdentity.Read(b)!)]));
            await journal.ReverseAsync(false);
            Assert.Equal("moved",File.ReadAllText(a));Assert.False(File.Exists(b));
            await journal.ReverseAsync(true);
            Assert.Equal("moved",File.ReadAllText(b));Assert.False(File.Exists(a));
            folder.Delete();
            await Assert.ThrowsAsync<IOException>(()=>journal.ReverseAsync(false));
            Assert.Equal("moved",File.ReadAllText(b));
            Assert.Empty(Directory.GetFiles(root.FullName,".ff-undo-*"));
        }finally{root.Delete(true);}
    }
}
