using Microsoft.Win32;
namespace FileFluss.Native;

/// <summary>Opt-in per-user Explorer verb. Never changes default Explorer or another app's
/// registration. Ownership is checked before modifying or removing a key.</summary>
public static class ExplorerIntegration
{
    private const string Marker="FileFlussOwnedVerb";
    private static readonly string[] Roots=[@"Software\Classes\Directory\shell\FileFluss",@"Software\Classes\Directory\Background\shell\FileFluss"];
    public static bool Enabled=>Roots.All(path=>{using var key=Registry.CurrentUser.OpenSubKey(path);return key?.GetValue(Marker) is int n&&n==1;});
    public static void SetEnabled(bool enable,string executable,string caption)
    {
        executable=Path.GetFullPath(executable);
        if(!File.Exists(executable)||executable.Contains('"'))throw new IOException("Invalid executable path.");
        // Preflight both keys before writing either.
        foreach(var path in Roots){using var old=Registry.CurrentUser.OpenSubKey(path);if(old is not null&&!(old.GetValue(Marker) is int n&&n==1))throw new IOException("Existing unowned Explorer registration.");}
        for(int i=0;i<Roots.Length;i++)
        {
            if(enable)
            {
                using var key=Registry.CurrentUser.CreateSubKey(Roots[i]);
                key.SetValue(Marker,1,RegistryValueKind.DWord);
                key.SetValue("",caption);key.SetValue("Icon",executable);
                using var command=key.CreateSubKey("command");command.SetValue("",$"\"{executable}\" \"{(i==0?"%1":"%V")}\"");
            }
            else
            {
                using(var key=Registry.CurrentUser.OpenSubKey(Roots[i])){if(key?.GetValue(Marker) is not int n||n!=1)continue;}
                Registry.CurrentUser.DeleteSubKeyTree(Roots[i],false);
            }
        }
    }
}
