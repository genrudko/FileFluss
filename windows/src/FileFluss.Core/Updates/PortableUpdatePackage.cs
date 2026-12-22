// FileFluss Windows fork - GPL-3.0-or-later.
// A portable update owns only its dedicated package directory. The old
// directory is retained intact; files are never overlaid on a live runtime.
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace FileFluss.Core.Updates;

public sealed record PortableFile(string Path,long Bytes,string Sha256);
public sealed record PortableInventory(string Version,string Architecture,IReadOnlyDictionary<string,PortableFile> Files,string MarkerHash);

public static class PortableUpdatePackage
{
    public const string MarkerName="FileFluss.portable.json";
    public const string HelperName="FileFluss.Updater.exe";
    public const string AppName="FileFluss.exe";
    internal const int MaximumFiles=5000;
    internal const int MaximumMarkerBytes=2*1024*1024;
    internal const long MaximumExpandedBytes=2L*1024*1024*1024;

    public static bool IsManaged(string root)=>File.Exists(Path.Combine(root,MarkerName))&&File.Exists(Path.Combine(root,HelperName));

    // The marker is generated from every shipping file, not just the EXE.
    // Unknown files or local modifications are never silently moved/deleted.
    public static PortableInventory ValidateDirectory(string root,string version,string architecture,PortableInventory? expected=null)
    {
        root=ValidateRoot(root);
        var marker=ReadBounded(Path.Combine(root,MarkerName),MaximumMarkerBytes);
        var inventory=ParseMarker(marker,version,architecture);
        if(expected is not null&&inventory.MarkerHash!=expected.MarkerHash)
            throw new UpdateVerificationException("The staged package marker changed.");
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var dirs=new Stack<string>();
        dirs.Push(root);
        int directoryCount=0;
        while(dirs.Count>0)
        {
            if(++directoryCount>MaximumFiles)throw new UpdateVerificationException("Too many directories in the portable folder.");
            var folder=dirs.Pop();
            foreach(var path in Directory.EnumerateFileSystemEntries(folder))
            {
                var attr=File.GetAttributes(path);
                if((attr&FileAttributes.ReparsePoint)!=0)throw new UpdateVerificationException("The portable folder contains a link or junction.");
                if((attr&FileAttributes.Directory)!=0){dirs.Push(path);continue;}
                var name=Path.GetRelativePath(root,path).Replace('\\','/');
                RequireRelativeName(name);
                if(!seen.Add(name))throw new UpdateVerificationException("Duplicate portable package path.");
                if(name==MarkerName)continue;
                if(!inventory.Files.TryGetValue(name,out var expectedFile))
                    throw new UpdateVerificationException("The portable folder contains an extra file: "+name);
                using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
                VerifyFile(stream,expectedFile.Bytes,expectedFile.Sha256);
            }
        }
        if(seen.Count!=inventory.Files.Count+1||!seen.Contains(MarkerName))
            throw new UpdateVerificationException("The portable folder is incomplete.");
        return inventory;
    }

    public static string ValidateRoot(string root)
    {
        root=Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var parent=Path.GetDirectoryName(root);
        if(string.IsNullOrEmpty(parent)||!Directory.Exists(root))throw new UpdateVerificationException("A dedicated existing portable directory is required.");
        if(OperatingSystem.IsWindows())
        {
            var drive=new DriveInfo(Path.GetPathRoot(root)!);
            if(drive.DriveType!=DriveType.Fixed||drive.DriveFormat is not ("NTFS" or "ReFS"))
                throw new UpdateVerificationException("Automatic replacement requires a local NTFS or ReFS directory.");
        }
        for(var d=new DirectoryInfo(root);d is not null;d=d.Parent)
            if((d.Attributes&FileAttributes.ReparsePoint)!=0)
                throw new UpdateVerificationException("Portable updates do not follow linked installation paths.");
        return root;
    }

    internal static void RequireRelativeName(string name)
    {
        if(string.IsNullOrWhiteSpace(name)||name.Length>450||name.StartsWith('/')||name.Contains('\\')||
           name.Any(c=>c<32||c is ':' or '<' or '>' or '"' or '|' or '?' or '*'))
            throw new UpdateVerificationException("Unsafe portable package path.");
        foreach(var part in name.Split('/'))
        {
            if(part.Length==0||part is "." or ".."||part.EndsWith('.')||part.EndsWith(' '))
                throw new UpdateVerificationException("Unsafe portable package path component.");
            var stem=part.Split('.')[0].ToUpperInvariant();
            if(stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$"||
               (stem.Length==4&&(stem.StartsWith("COM",StringComparison.Ordinal)||stem.StartsWith("LPT",StringComparison.Ordinal))&&
               ("0123456789\u00b9\u00b2\u00b3".Contains(stem[3]))))
                throw new UpdateVerificationException("Reserved portable package filename.");
        }
    }

    internal static PortableInventory ParseMarker(byte[] marker,string version,string architecture)
    {
        if(marker.Length is 0 or >MaximumMarkerBytes)throw new UpdateVerificationException("Invalid package inventory size.");
        try
        {
            using var doc=JsonDocument.Parse(marker,new JsonDocumentOptions{MaxDepth=12});
            var p=doc.RootElement;
            PortableUpdateManifest.RequireUnique(p);
            if(p.GetProperty("format").GetInt32()!=1||p.GetProperty("product").GetString()!=PortableUpdateManifest.Product||
               p.GetProperty("version").GetString()!=version||p.GetProperty("architecture").GetString()!=architecture||
               !PortableUpdateManifest.IsVersion(version)||architecture is not ("x64" or "arm64"))
                throw new UpdateVerificationException("Portable package inventory is for another version or architecture.");
            var files=new Dictionary<string,PortableFile>(StringComparer.OrdinalIgnoreCase);
            long total=0;
            foreach(var item in p.GetProperty("files").EnumerateArray())
            {
                var name=item.GetProperty("path").GetString()??"";
                RequireRelativeName(name);
                var bytes=item.GetProperty("bytes").GetInt64();
                var hash=item.GetProperty("sha256").GetString()??"";
                if(name.Equals(MarkerName,StringComparison.OrdinalIgnoreCase)||bytes is <0 or >MaximumExpandedBytes||
                   !PortableUpdateManifest.IsHash(hash)||files.Count>=MaximumFiles||!files.TryAdd(name,new(name,bytes,hash)))
                    throw new UpdateVerificationException("Invalid or repeated package inventory entry.");
                total=checked(total+bytes);
                if(total>MaximumExpandedBytes)throw new UpdateVerificationException("Expanded package is too large.");
            }
            foreach(string required in new[]{AppName,HelperName,"FileFluss.dll","FileFluss.Core.dll","FileFluss.Native.dll","FileFluss.runtimeconfig.json"})
                if(!files.ContainsKey(required))throw new UpdateVerificationException("Portable package misses "+required);
            return new(version,architecture,files,Convert.ToHexStringLower(SHA256.HashData(marker)));
        }
        catch(Exception ex) when(ex is JsonException or InvalidOperationException or FormatException or KeyNotFoundException or OverflowException)
        {throw new UpdateVerificationException("Invalid package inventory: "+ex.GetType().Name);}
    }

    internal static byte[] ReadBounded(string path,int max)
    {
        using var s=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(s.Length is <=0||s.Length>max)throw new UpdateVerificationException("Invalid metadata length.");
        byte[] bytes=new byte[(int)s.Length];
        s.ReadExactly(bytes);
        return bytes;
    }

    private static void VerifyFile(Stream s,long bytes,string sha)
    {
        if(s.Length!=bytes||Convert.ToHexStringLower(SHA256.HashData(s))!=sha)
            throw new UpdateVerificationException("Portable package file or archive checksum mismatch.");
    }

    public static PortableInventory Stage(string archive,PortableRelease release,string stage)
        =>InspectArchive(archive,release,stage);

    public static PortableInventory VerifyStage(string archive,PortableRelease release,string stage)
    {
        var inventory=InspectArchive(archive,release,null);
        return ValidateDirectory(stage,release.Version,release.Architecture,inventory);
    }

    private static PortableInventory InspectArchive(string archive,PortableRelease release,string? stage)
    {
        using var hold=new FileStream(archive,FileMode.Open,FileAccess.Read,FileShare.Read,128*1024,FileOptions.SequentialScan);
        VerifyFile(hold,release.Bytes,release.Sha256);
        hold.Position=0;
        using var zip=new ZipArchive(hold,ZipArchiveMode.Read);
        if(zip.Entries.Count is <2 or >MaximumFiles+1)throw new UpdateVerificationException("Unexpected package entry count.");
        var entries=new Dictionary<string,ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        foreach(var entry in zip.Entries)
        {
            RequireRelativeName(entry.FullName);
            // Reject Unix symlinks, Windows reparse points, and directory
            // entries: the packaging script emits regular files only.
            if(((entry.ExternalAttributes>>16)&0xf000)==0xa000||
                (entry.ExternalAttributes&0x410)!=0||entry.Name.Length==0||!entries.TryAdd(entry.FullName,entry))
                throw new UpdateVerificationException("Unsafe or duplicate archive entry.");
        }
        if(!entries.TryGetValue(MarkerName,out var markerEntry)||markerEntry.FullName!=MarkerName||
            markerEntry.Length is <=0 or >MaximumMarkerBytes)
            throw new UpdateVerificationException("Archive lacks its portable inventory.");
        byte[] marker=new byte[(int)markerEntry.Length];
        using(var input=markerEntry.Open()){input.ReadExactly(marker);if(input.ReadByte()!=-1)throw new UpdateVerificationException("Invalid inventory size.");}
        var inventory=ParseMarker(marker,release.Version,release.Architecture);
        if(entries.Count!=inventory.Files.Count+1)throw new UpdateVerificationException("Archive and inventory differ.");
        foreach(var item in inventory.Files.Values)
            if(!entries.TryGetValue(item.Path,out var entry)||entry.FullName!=item.Path||entry.Length!=item.Bytes)
                throw new UpdateVerificationException("Archive entry does not match inventory.");
        if(stage is null)return inventory;

        stage=Path.GetFullPath(stage);
        if(Directory.Exists(stage)||File.Exists(stage))throw new UpdateVerificationException("Staging directory already exists.");
        ValidateRoot(Path.GetDirectoryName(stage)!);
        Directory.CreateDirectory(stage);
        File.WriteAllBytes(Path.Combine(stage,MarkerName),marker);
        foreach(var item in inventory.Files.Values)
        {
            var target=Path.Combine(stage,item.Path.Replace('/',Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using var source=entries[item.Path].Open();
            using var output=new FileStream(target,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None);
            var buffer=new byte[128*1024];long total=0;
            for(int n;(n=source.Read(buffer,0,buffer.Length))!=0;)
            {
                total+=n;
                if(total>item.Bytes)throw new UpdateVerificationException("Expanded entry exceeds its signed inventory.");
                output.Write(buffer,0,n);
            }
            output.Flush(true);
            output.Position=0;
            VerifyFile(output,item.Bytes,item.Sha256);
        }
        return inventory;
    }
}

public sealed record PortableUpdateRequest(string Installation,string OldVersion,string NewVersion,string Channel,string Architecture,
    int ParentPid,long ParentStarted,string Nonce);

public static class PortableUpdateTransaction
{
    private const string Prefix=".FileFluss-update-";
    public const string RequestName="request.json";
    public const string ArchiveName="package.zip";
    public const string ManifestName="manifest.json";
    public const string StageName="next";
    public const string PreviousName="previous";
    public const string FailedName="failed";
    public const string StatusName="status.json";
    public const string ReadyName="started.json";

    public static string Create(string root)
    {
        root=PortableUpdatePackage.ValidateRoot(root);
        var folder=Path.Combine(Path.GetDirectoryName(root)!,Prefix+Guid.NewGuid().ToString("N"));
        if(Directory.Exists(folder))throw new IOException("Update transaction already exists.");
        Directory.CreateDirectory(folder);
        return folder;
    }

    public static string GateName(string root)
    {
        var normalized=Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)).ToUpperInvariant();
        return @"Local\FileFluss.PortableUpdate."+Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(normalized)))[..32];
    }

    public static bool IsGateHeld(string root)
    {
        if(!Mutex.TryOpenExisting(GateName(root),out var gate))return false;
        using(gate)
        {
            bool acquired;
            try{acquired=gate.WaitOne(0);}catch(AbandonedMutexException){acquired=true;}
            if(acquired)gate.ReleaseMutex();
            return !acquired;
        }
    }

    public static void ValidateLocation(string transaction,string root)
    {
        transaction=PortableUpdatePackage.ValidateRoot(transaction);
        root=Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        string name=Path.GetFileName(transaction);
        if(!name.StartsWith(Prefix,StringComparison.Ordinal)||!Guid.TryParseExact(name[Prefix.Length..],"N",out _)||
            !string.Equals(Path.GetDirectoryName(transaction),Path.GetDirectoryName(root),StringComparison.OrdinalIgnoreCase)||
            string.Equals(transaction,root,StringComparison.OrdinalIgnoreCase))
            throw new UpdateVerificationException("Update transaction is not next to its installation.");
    }

    public static void WriteJson<T>(string transaction,string name,T value)
    {
        if(name is not (RequestName or StatusName or ReadyName))throw new ArgumentException("Unknown update receipt.");
        var target=Path.Combine(transaction,name);
        var temp=target+"."+Guid.NewGuid().ToString("N")+".tmp";
        using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None,4096,FileOptions.WriteThrough))
        {JsonSerializer.Serialize(stream,value);stream.Flush(true);}
        try
        {
            for(int attempt=0;;attempt++)
            {
                try{File.Move(temp,target,true);break;}
                catch(IOException)when(attempt<20){Thread.Sleep(50);}
            }
        }
        finally{try{File.Delete(temp);}catch(IOException){}}

    }
    public static PortableUpdateRequest ReadRequest(string transaction)
    {
        var request=JsonSerializer.Deserialize<PortableUpdateRequest>(PortableUpdatePackage.ReadBounded(Path.Combine(transaction,RequestName),32*1024))
            ??throw new UpdateVerificationException("Empty update request.");
        ValidateLocation(transaction,request.Installation);
        if(!Path.IsPathFullyQualified(request.Installation)||
           !string.Equals(request.Installation,Path.TrimEndingDirectorySeparator(Path.GetFullPath(request.Installation)),StringComparison.OrdinalIgnoreCase)||
           !Guid.TryParseExact(request.Nonce,"N",out _)||request.ParentPid<=0||request.ParentStarted<=0||
            !PortableUpdateManifest.IsNewer(request.NewVersion,request.OldVersion)||
            request.Architecture is not ("x64" or "arm64")||request.Channel is not ("stable" or "rc"))
            throw new UpdateVerificationException("Invalid portable update request.");
        return request;
    }
    public static PortableRelease ReadRelease(string transaction,PortableUpdateRequest request)
    {
        var signed=PortableUpdatePackage.ReadBounded(Path.Combine(transaction,ManifestName),PortableUpdateManifest.MaxManifestBytes);
        var release=PortableUpdateManifest.Verify(signed,request.Channel,request.Architecture);
        if(release is null||release.Version!=request.NewVersion)throw new UpdateVerificationException("Signed update differs from requested version.");
        return release;
    }

    public static void Status(string transaction,string state,string message="")
        =>WriteJson(transaction,StatusName,new{state,message,utc=DateTimeOffset.UtcNow});

    /// <summary>Two same-volume renames. No overwrite or deletion. A
    /// failed activation restores the prior directory immediately.</summary>
    internal static void Swap(string root,string next,string previous,Action? beforeActivation=null)
    {
        if(Directory.Exists(previous)||File.Exists(previous)||!Directory.Exists(next))throw new IOException("Invalid update transaction paths.");
        Directory.Move(root,previous);
        try{beforeActivation?.Invoke();Directory.Move(next,root);}
        catch
        {
            if(!Directory.Exists(root))Directory.Move(previous,root);
            throw;
        }
    }

    internal static void Restore(string root,string previous,string failed)
    {
        if(!Directory.Exists(previous)||Directory.Exists(failed)||File.Exists(failed))
            throw new IOException("Previous package is unavailable or rollback already attempted.");
        bool moved=false;
        try
        {
            if(Directory.Exists(root)){Directory.Move(root,failed);moved=true;}
            Directory.Move(previous,root);
        }
        catch
        {
            if(moved&&!Directory.Exists(root)&&Directory.Exists(failed))Directory.Move(failed,root);
            throw;
        }
    }

    public static void Activate(string transaction,PortableUpdateRequest request,PortableRelease release)
    {
        ValidateLocation(transaction,request.Installation);
        PortableUpdatePackage.ValidateDirectory(request.Installation,request.OldVersion,request.Architecture);
        PortableUpdatePackage.VerifyStage(Path.Combine(transaction,ArchiveName),release,Path.Combine(transaction,StageName));
        Status(transaction,"activating");
        Swap(request.Installation,Path.Combine(transaction,StageName),Path.Combine(transaction,PreviousName));
        Status(transaction,"activated");
    }

    public static void Rollback(string transaction,PortableUpdateRequest request)
    {
        ValidateLocation(transaction,request.Installation);
        string previous=Path.Combine(transaction,PreviousName);
        PortableUpdatePackage.ValidateDirectory(previous,request.OldVersion,request.Architecture);
        if(Directory.Exists(request.Installation))
            PortableUpdatePackage.ValidateDirectory(request.Installation,request.NewVersion,request.Architecture);
        Restore(request.Installation,previous,Path.Combine(transaction,FailedName));
        Status(transaction,"rolled-back");
    }
}
