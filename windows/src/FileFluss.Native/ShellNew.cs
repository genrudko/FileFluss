// FileFluss Windows fork — GPL-3.0-or-later.
using Microsoft.Win32;
using System.Runtime.InteropServices;
using FileFluss.Core.IO;
namespace FileFluss.Native;

/// <summary>Read-only ShellNew templates. Command-based wizards are intentionally left to
/// Explorer's own menu; FileFluss does not parse or run arbitrary registry command strings.</summary>
public static class ShellNew
{
    public sealed record Template(string Extension,string Label,byte[]? Data,string? FileName);
    public static IReadOnlyList<Template> ReadTemplates()
    {
        var result=new List<Template>{new(".txt","Text document",[],null)};
        foreach(var ext in Registry.ClassesRoot.GetSubKeyNames().Where(n=>n.StartsWith('.')&&n.Length<=20).Take(12000)){
            if(ext.Equals(".txt",StringComparison.OrdinalIgnoreCase)||ext.Equals(".lnk",StringComparison.OrdinalIgnoreCase))continue;
            try{
                using var key=Registry.ClassesRoot.OpenSubKey(ext);
                if(key is null)continue;
                var prog=key.GetValue("") as string;
                using var shell=key.OpenSubKey("ShellNew")??(!string.IsNullOrEmpty(prog)?key.OpenSubKey(prog+"\\ShellNew"):null);
                if(shell is null)continue;
                using var type=string.IsNullOrEmpty(prog)?null:Registry.ClassesRoot.OpenSubKey(prog);
                var name=type?.GetValue("") as string;
                if(string.IsNullOrWhiteSpace(name)||name.StartsWith('@'))name=ext;
                byte[]? data=null;string? file=null;
                if(shell.GetValueNames().Contains("NullFile",StringComparer.OrdinalIgnoreCase))data=[];
                else if(shell.GetValue("FileName") is string filename)file=filename;
                else if(shell.GetValue("Data") is byte[] bytes&&bytes.Length<=8*1024*1024)data=bytes;
                if(data is not null||file is not null)result.Add(new(ext,name,data,file));
                if(result.Count>=128)break;
            }catch(Exception e)when(e is UnauthorizedAccessException or IOException or System.Security.SecurityException){}
        }
        return result;
    }
    public static void Create(string directory,string name,Template template){
        if(SafeLocalPath.FileName(name)!=name||!name.EndsWith(template.Extension,StringComparison.OrdinalIgnoreCase))throw new IOException("Invalid file name.");
        var path=SafeLocalPath.Destination(name,directory);
        byte[] bytes=template.Data??[];
        if(template.Data is null&&template.FileName is {} file){
            file=Environment.ExpandEnvironmentVariables(file);
            if(!Path.IsPathFullyQualified(file))file=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"ShellNew",Path.GetFileName(file));
            var info=new FileInfo(file);
            if(file.StartsWith(@"\\",StringComparison.Ordinal)||!info.Exists||info.Length>8*1024*1024||
               (info.Attributes&(FileAttributes.ReparsePoint|FileAttributes.Offline))!=0)throw new IOException("Template unavailable.");
            bytes=File.ReadAllBytes(file);if(bytes.Length>8*1024*1024)throw new IOException("Template too large.");
        }
        using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);output.Write(bytes);
    }
    public static void CreateShortcut(string directory,string name,string target){
        if(SafeLocalPath.FileName(name)!=name||!name.EndsWith(".lnk",StringComparison.OrdinalIgnoreCase)||!Path.IsPathFullyQualified(target)||!Path.Exists(target))throw new IOException("Invalid shortcut.");
        var path=SafeLocalPath.Destination(name,directory);
        var temporary=Path.Combine(directory,".filefluss-"+Guid.NewGuid().ToString("N")+".lnk");
        object? shell=null,link=null;
        try{
            shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
            link=((dynamic)shell).CreateShortcut(temporary);
            ((dynamic)link).TargetPath=target;((dynamic)link).Save();
            File.Move(temporary,path,false);
        }finally{
            if(link is not null)Marshal.ReleaseComObject(link);if(shell is not null)Marshal.ReleaseComObject(shell);
            if(File.Exists(temporary))File.Delete(temporary);
        }
    }
}
