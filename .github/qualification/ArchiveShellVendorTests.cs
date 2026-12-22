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
                var entries=menu.RootItems();
                var rootLabels=string.Join(" | ",entries.Where(x=>!x.Separator).Select(x=>x.Title));
                var branches=entries.Where(x=>x.Submenu!=0&&x.Title.Contains(vendor,StringComparison.OrdinalIgnoreCase)).ToArray();
                Assert.True(branches.Length==1,"Actual root menu: "+rootLabels);
                var children=menu.Children(branches[0]);
                var commands=children.Where(x=>x.Enabled&&x.Submenu==0&&x.Title.TrimEnd('.','…').Equals("Extract Here",StringComparison.OrdinalIgnoreCase)).ToArray();
                Assert.True(commands.Length==1,"Actual vendor menu: "+string.Join(" | ",children.Where(x=>!x.Separator).Select(x=>x.Title)));
                menu.InvokeItem(commands[0]);
            });
            Assert.True(SpinWait.SpinUntil(()=>File.Exists(output),TimeSpan.FromSeconds(20)),vendor+" did not extract the synthetic selection.");
            Assert.Equal("FileFluss native Shell vendor qualification",File.ReadAllText(output));
        }finally{try{Directory.Delete(root,true);}catch(IOException){}}
    }
}
