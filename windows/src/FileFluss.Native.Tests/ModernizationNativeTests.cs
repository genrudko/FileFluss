using FileFluss.Native;
namespace FileFluss.Native.Tests;
public sealed class ModernizationNativeTests
{
    [Fact]
    public void ShellTemplatesAndShortcutsNeverOverwrite()
    {
        var root=Directory.CreateTempSubdirectory("ff-native-");
        try{
            var template=ShellNew.ReadTemplates().First(t=>t.Extension==".txt");
            ShellNew.Create(root.FullName,"file.txt",template);
            var file=Path.Combine(root.FullName,"file.txt");
            File.WriteAllText(file,"original");
            Assert.Throws<IOException>(()=>ShellNew.Create(root.FullName,"file.txt",template));
            Assert.Equal("original",File.ReadAllText(file));
            ShellNew.CreateShortcut(root.FullName,"link.lnk",file);
            Assert.True(new FileInfo(Path.Combine(root.FullName,"link.lnk")).Length>0);
            Assert.Throws<IOException>(()=>ShellNew.CreateShortcut(root.FullName,"link.lnk",file));
            Assert.Throws<IOException>(()=>ShellNew.Create(root.FullName,"../escape.txt",template));
        }finally{root.Delete(true);}
    }

    [Fact]
    public void IdentitySurvivesRenameButRejectsReplacement()
    {
        var root=Directory.CreateTempSubdirectory("ff-identity-");
        try{
            var a=Path.Combine(root.FullName,"a.txt");var b=Path.Combine(root.FullName,"b.txt");
            File.WriteAllText(a,"one");
            var id=LocalFileIdentity.Read(a);
            Assert.NotNull(id);
            File.Move(a,b);
            Assert.Equal(id,LocalFileIdentity.Read(b));
            File.WriteAllText(a,"one");
            Assert.NotEqual(id,LocalFileIdentity.Read(a));
            Assert.Null(LocalFileIdentity.Read(root.FullName));
        }finally{root.Delete(true);}
    }

    [Fact]
    public void ReversibleRenamePreservesIdentityAndNeverOverwrites()
    {
        var root=Directory.CreateTempSubdirectory("ff-rename-volume-");
        try{
            var a=Path.Combine(root.FullName,"a.txt");var b=Path.Combine(root.FullName,"b.txt");
            File.WriteAllText(a,"one");File.WriteAllText(b,"two");
            var id=LocalFileIdentity.Read(a)!;
            Assert.NotNull(id);
            Assert.True(LocalFileIdentity.CanRenameTo(b,id));
            Assert.False(LocalFileIdentity.CanRenameTo(b,id with{Volume=id.Volume^1u}));
            Assert.False(LocalFileIdentity.CanRenameTo(Path.Combine(root.FullName,"missing","a.txt"),id));
            Assert.Throws<IOException>(()=>LocalFileIdentity.RenameWithinVolume(a,b));
            Assert.Equal("one",File.ReadAllText(a));Assert.Equal("two",File.ReadAllText(b));
            File.Delete(b);
            LocalFileIdentity.RenameWithinVolume(a,b);
            Assert.Equal(id,LocalFileIdentity.Read(b));
            Assert.False(File.Exists(a));
        }finally{root.Delete(true);}
    }
}
