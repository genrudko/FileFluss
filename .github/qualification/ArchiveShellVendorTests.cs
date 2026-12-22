using System.IO;
using System.IO.Compression;
using FileFluss.App.Services;
using FileFluss.App.Tests.Support;
namespace FileFluss.App.Tests;
public sealed class ArchiveShellVendorTests
{
    [Fact]
    public void ActualArchiveVendorShellMenuExtractsTheDisposableSelection()
    {
        string vendor=Environment.GetEnvironmentVariable("FILEFLUSS_VENDOR_SHELL")??throw new InvalidOperationException("Vendor lab only.");
        Assert.Contains(vendor,new[]{"7-Zip","WinRAR"});
        var root=Directory.CreateTempSubdirectory("ff-vendor-menu-").FullName;
        try{
            string archive=Path.Combine(root,"selection.zip"),output=Path.Combine(root,"ff-vendor-marker.txt");
            using(var zip=ZipFile.Open(archive,ZipArchiveMode.Create))
            using(var stream=new StreamWriter(zip.CreateEntry("ff-vendor-marker.txt").Open()))
                stream.Write("FileFluss native Shell vendor qualification");
            Bench.OnSta(()=>{
                using var menu=new NativeContextMenu.InlineSession(0,[archive]);
                var covered=new HashSet<ShellOperation>{ShellOperation.Open,ShellOperation.OpenWith,ShellOperation.Copy,
                    ShellOperation.Cut,ShellOperation.Paste,ShellOperation.Delete,ShellOperation.Rename,ShellOperation.WindowsProperties,
                    ShellOperation.CopyPath,ShellOperation.Share,ShellOperation.QuickShare};
                var roots=ShellMenuPolicy.Reconcile(menu.RootItems(),covered,true);
                var rootLabels=string.Join(" | ",roots.Select(x=>x.Title));
                var branches=roots.Where(x=>x.Entries.Any(e=>e.Submenu!=0)&&x.Title.Contains(vendor,StringComparison.OrdinalIgnoreCase)).ToArray();
                Assert.True(branches.Length==1||(vendor=="WinRAR"&&branches.Length==0&&roots.Any(x=>x.Title=="Open with WinRAR")),"Reconciled root menu: "+rootLabels);
                var children=branches.Length==1?ShellMenuPolicy.Reconcile(branches[0].Entries.Where(e=>e.Submenu!=0)
                    .SelectMany(menu.Children),covered,false,branches[0].Title):roots;
                var commands=children.Where(x=>!x.IsGroup&&x.Preferred.Enabled&&x.Preferred.Submenu==0
                    &&x.Title.TrimEnd('.','…').Equals("Extract Here",StringComparison.OrdinalIgnoreCase)).ToArray();
                Assert.True(commands.Length==1,"Reconciled vendor menu: "+string.Join(" | ",children.Select(x=>x.Title)));
                menu.InvokeItem(commands[0].Preferred);
            });
            Assert.True(SpinWait.SpinUntil(()=>{
                try{return File.Exists(output)&&File.ReadAllText(output)=="FileFluss native Shell vendor qualification";}
                catch(IOException){return false;}
            },TimeSpan.FromSeconds(20)),vendor+" did not finish extracting the exact synthetic bytes.");
        }finally{try{Directory.Delete(root,true);}catch(IOException){}}
    }
}
