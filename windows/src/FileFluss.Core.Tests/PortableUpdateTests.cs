using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FileFluss.Core.Updates;

namespace FileFluss.Core.Tests;

public sealed class PortableUpdateTests
{
    private static readonly string[] Required=[PortableUpdatePackage.AppName,PortableUpdatePackage.HelperName,
        "FileFluss.dll","FileFluss.Core.dll","FileFluss.Native.dll","FileFluss.runtimeconfig.json","Assets/example.txt"];

    [Fact]
    public void ManifestAuthenticatesExactPayloadAndChannel()
    {
        using var key=RSA.Create(2048);
        var bytes=Signed(key,Payload("1.0.0-rc.8"));
        var release=PortableUpdateManifest.VerifyWithKey(bytes,"rc","x64",key.ExportSubjectPublicKeyInfo());
        Assert.NotNull(release);
        Assert.Equal("1.0.0-rc.8",release.Version);
        Assert.Equal(PortableUpdateManifest.ArchiveName(release.Version,"x64"),release.FileName);
        using var wrong=RSA.Create(2048);
        Assert.Throws<UpdateVerificationException>(()=>PortableUpdateManifest.VerifyWithKey(bytes,"rc","x64",wrong.ExportSubjectPublicKeyInfo()));
        Assert.Throws<UpdateVerificationException>(()=>PortableUpdateManifest.VerifyWithKey(bytes,"stable","x64",key.ExportSubjectPublicKeyInfo()));
        Assert.Throws<UpdateVerificationException>(()=>PortableUpdateManifest.VerifyWithKey(bytes,"rc","arm64",key.ExportSubjectPublicKeyInfo()));
        using var doc=JsonDocument.Parse(bytes);
        var altered=JsonSerializer.SerializeToUtf8Bytes(new{payload=Convert.ToBase64String(Encoding.UTF8.GetBytes(Payload("1.0.0-rc.9"))),signature=doc.RootElement.GetProperty("signature").GetString()});
        Assert.Throws<UpdateVerificationException>(()=>PortableUpdateManifest.VerifyWithKey(altered,"rc","x64",key.ExportSubjectPublicKeyInfo()));
    }

    [Fact]
    public void EmptyChannelMustAlsoBeSigned()
    {
        using var key=RSA.Create(2048);
        var payload=JsonSerializer.Serialize(new{format=1,product=PortableUpdateManifest.Product,channel="rc",architecture="x64",version=(string?)null});
        Assert.Null(PortableUpdateManifest.VerifyWithKey(Signed(key,payload),"rc","x64",key.ExportSubjectPublicKeyInfo()));
    }

    [Theory]
    [InlineData("1.0.0-rc.10","1.0.0-rc.9",true)]
    [InlineData("1.0.0","1.0.0-rc.99",true)]
    [InlineData("1.0.0-beta.5","1.0.0-rc.1",false)]
    [InlineData("1.0.0-rc.8","1.0.0-rc.8",false)]
    [InlineData("1.0.0-rc.7","1.0.0-rc.8",false)]
    [InlineData("1.0.0\n","1.0.0-rc.8",false)]
    [InlineData("1.0.0-rc.999999","1.0.0-rc.8",false)]
    [InlineData("../bad","1.0.0-rc.8",false)]
    public void VersionsDoNotDowngradeOrAcceptMalformedInput(string next,string current,bool expected)
        =>Assert.Equal(expected,PortableUpdateManifest.IsNewer(next,current));

    [Theory]
    [InlineData("../outside")]
    [InlineData("C:/Windows/a.dll")]
    [InlineData("Assets\\evil")]
    [InlineData("Assets//a")]
    [InlineData("Assets/../evil")]
    [InlineData("file.dll:stream")]
    [InlineData("CON.txt")]
    [InlineData("Assets/COM1")]
    [InlineData("Assets/trailing. ")]
    public void UnsafeArchivePathsRefused(string path)
        =>Assert.Throws<UpdateVerificationException>(()=>PortableUpdatePackage.RequireRelativeName(path));

    [Fact]
    public void SignedMetadataCannotRedirectDownloadsOrPutRcInStable()
    {
        using var key=RSA.Create(2048);
        var publicKey=key.ExportSubjectPublicKeyInfo();
        Assert.Throws<UpdateVerificationException>(()=>PortableUpdateManifest.VerifyWithKey(
            Signed(key,Payload("1.0.0-rc.8",file:"https://another.example/file.zip")),"rc","x64",publicKey));
        Assert.Throws<UpdateVerificationException>(()=>PortableUpdateManifest.VerifyWithKey(
            Signed(key,Payload("1.0.0-rc.8","stable")),"stable","x64",publicKey));
        var release=PortableUpdateManifest.VerifyWithKey(Signed(key,Payload("1.0.0-rc.8")),"rc","x64",publicKey)!;
        Assert.Equal("github.com",PortableUpdateSource.AssetUri("win-v"+release.Version,release.Version,release.FileName).Host);
        Assert.Throws<UpdateVerificationException>(()=>PortableUpdateSource.AssetUri("win-v"+release.Version,release.Version,"../other.zip"));
        Assert.Throws<UpdateVerificationException>(()=>PortableUpdateSource.AssetUri("v1.0.0",release.Version,release.FileName));
    }

    [Fact]
    public void WholePackageStagingAndRollbackRetainEveryOldByte()
    {
        using var temp=new Temp();
        var root=Path.Combine(temp.Path,"installed");
        MakeDirectory(root,"1.0.0-rc.7");
        var source=Path.Combine(temp.Path,"source");
        MakeDirectory(source,"1.0.0-rc.8");
        var archive=Path.Combine(temp.Path,"archive.zip");
        Zip(source,archive);
        var release=Release(archive,"1.0.0-rc.8");
        var transaction=PortableUpdateTransaction.Create(root);
        var stage=Path.Combine(transaction,PortableUpdateTransaction.StageName);
        PortableUpdatePackage.Stage(archive,release,stage);
        PortableUpdatePackage.VerifyStage(archive,release,stage);
        var previous=Path.Combine(transaction,PortableUpdateTransaction.PreviousName);
        PortableUpdateTransaction.Swap(root,stage,previous);
        PortableUpdatePackage.ValidateDirectory(root,"1.0.0-rc.8","x64");
        PortableUpdatePackage.ValidateDirectory(previous,"1.0.0-rc.7","x64");
        PortableUpdateTransaction.Restore(root,previous,Path.Combine(transaction,"failed"));
        PortableUpdatePackage.ValidateDirectory(root,"1.0.0-rc.7","x64");
        PortableUpdatePackage.ValidateDirectory(Path.Combine(transaction,"failed"),"1.0.0-rc.8","x64");
    }

    [Fact]
    public void FailureAfterMovingOldDirectoryRestoresIt()
    {
        using var temp=new Temp();
        var root=Path.Combine(temp.Path,"installed");MakeDirectory(root,"1.0.0-rc.7");
        var next=Path.Combine(temp.Path,"next");MakeDirectory(next,"1.0.0-rc.8");
        var previous=Path.Combine(temp.Path,"previous");
        Assert.Throws<IOException>(()=>PortableUpdateTransaction.Swap(root,next,previous,()=>throw new IOException("injected activation failure")));
        PortableUpdatePackage.ValidateDirectory(root,"1.0.0-rc.7","x64");
        PortableUpdatePackage.ValidateDirectory(next,"1.0.0-rc.8","x64");
        Assert.False(Directory.Exists(previous));
    }

    [Fact]
    public void ExtraOrChangedFilesRefuseAutomaticReplacement()
    {
        using var temp=new Temp();
        var root=Path.Combine(temp.Path,"installed");MakeDirectory(root,"1.0.0-rc.7");
        var extra=Path.Combine(root,"owner-document.txt");File.WriteAllText(extra,"keep this");
        Assert.Throws<UpdateVerificationException>(()=>PortableUpdatePackage.ValidateDirectory(root,"1.0.0-rc.7","x64"));
        Assert.Equal("keep this",File.ReadAllText(extra));
        File.Delete(extra);
        File.AppendAllText(Path.Combine(root,"FileFluss.dll"),"tampered");
        Assert.Throws<UpdateVerificationException>(()=>PortableUpdatePackage.ValidateDirectory(root,"1.0.0-rc.7","x64"));
    }

    [Fact]
    public void WrongArchiveOrTamperedStageNeverActivates()
    {
        using var temp=new Temp();
        var source=Path.Combine(temp.Path,"source");MakeDirectory(source,"1.0.0-rc.8");
        var archive=Path.Combine(temp.Path,"archive.zip");Zip(source,archive);
        var release=Release(archive,"1.0.0-rc.8");
        var stage=Path.Combine(temp.Path,"stage");
        Assert.Throws<UpdateVerificationException>(()=>PortableUpdatePackage.Stage(archive,release with{Sha256=new string('0',64)},stage));
        Assert.False(Directory.Exists(stage));
        PortableUpdatePackage.Stage(archive,release,stage);
        File.AppendAllText(Path.Combine(stage,"FileFluss.dll"),"modified after extraction");
        Assert.Throws<UpdateVerificationException>(()=>PortableUpdatePackage.VerifyStage(archive,release,stage));
    }

    [Fact]
    public void ArchiveTraversalAndCaseCollisionAreRefusedBeforeExtraction()
    {
        using var temp=new Temp();
        var source=Path.Combine(temp.Path,"source");MakeDirectory(source,"1.0.0-rc.8");
        var archive=Path.Combine(temp.Path,"archive.zip");Zip(source,archive);
        using(var zip=ZipFile.Open(archive,ZipArchiveMode.Update)){using var w=new StreamWriter(zip.CreateEntry("../escaped.txt").Open());w.Write("never");}
        var stage=Path.Combine(temp.Path,"stage");
        Assert.Throws<UpdateVerificationException>(()=>PortableUpdatePackage.Stage(archive,Release(archive,"1.0.0-rc.8"),stage));
        Assert.False(File.Exists(Path.Combine(temp.Path,"escaped.txt")));
        Assert.False(Directory.Exists(stage));
        File.Delete(archive);Zip(source,archive);
        using(var zip=ZipFile.Open(archive,ZipArchiveMode.Update)){using var w=new StreamWriter(zip.CreateEntry("filefluss.DLL").Open());w.Write("duplicate");}
        Assert.Throws<UpdateVerificationException>(()=>PortableUpdatePackage.Stage(archive,Release(archive,"1.0.0-rc.8"),stage));
        Assert.False(Directory.Exists(stage));
    }

    [Fact]
    public void TransactionCannotTargetAnUnrelatedDirectory()
    {
        using var temp=new Temp();
        var root=Path.Combine(temp.Path,"installed");MakeDirectory(root,"1.0.0-rc.7");
        var transaction=PortableUpdateTransaction.Create(root);
        var other=Path.Combine(temp.Path,"unrelated","folder");Directory.CreateDirectory(other);
        Assert.Throws<UpdateVerificationException>(()=>PortableUpdateTransaction.ValidateLocation(transaction,other));
    }

    private static string Payload(string version,string channel="rc",string? file=null)
        =>JsonSerializer.Serialize(new{format=1,product=PortableUpdateManifest.Product,channel,architecture="x64",version,
            file=file??PortableUpdateManifest.ArchiveName(version,"x64"),bytes=123,sha256=new string('a',64),commit=new string('b',40),qualifiedRun=42,notes="Fixture"});
    private static byte[] Signed(RSA key,string payload)
    {
        byte[] bytes=Encoding.UTF8.GetBytes(payload);
        return JsonSerializer.SerializeToUtf8Bytes(new{payload=Convert.ToBase64String(bytes),signature=Convert.ToBase64String(key.SignData(bytes,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1))});
    }
    private static void MakeDirectory(string path,string version)
    {
        Directory.CreateDirectory(path);
        foreach(var name in Required)
        {
            string target=Path.Combine(path,name.Replace('/',Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.WriteAllText(target,version+" "+name);
        }
        var entries=Required.Select(name=>{
            byte[] data=File.ReadAllBytes(Path.Combine(path,name.Replace('/',Path.DirectorySeparatorChar)));
            return new{path=name,bytes=data.LongLength,sha256=Convert.ToHexStringLower(SHA256.HashData(data))};
        }).ToArray();
        File.WriteAllBytes(Path.Combine(path,PortableUpdatePackage.MarkerName),JsonSerializer.SerializeToUtf8Bytes(new{format=1,product=PortableUpdateManifest.Product,version,architecture="x64",files=entries}));
    }
    private static void Zip(string root,string archive)
    {
        using var zip=ZipFile.Open(archive,ZipArchiveMode.Create);
        foreach(var file in Directory.EnumerateFiles(root,"*",SearchOption.AllDirectories))
            zip.CreateEntryFromFile(file,Path.GetRelativePath(root,file).Replace('\\','/'));
    }
    private static PortableRelease Release(string archive,string version)
    {
        using var s=File.OpenRead(archive);
        return new("rc","x64",version,PortableUpdateManifest.ArchiveName(version,"x64"),s.Length,
            Convert.ToHexStringLower(SHA256.HashData(s)),new string('b',40),42,"fixture");
    }
    private sealed class Temp:IDisposable
    {
        public string Path{get;}=Directory.CreateTempSubdirectory("filefluss-update-test-").FullName;
        public void Dispose()=>Directory.Delete(Path,true);
    }
}
