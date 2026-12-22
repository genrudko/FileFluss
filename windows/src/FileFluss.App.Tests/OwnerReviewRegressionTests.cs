// FileFluss Windows fork - GPL-3.0-or-later.
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using FileFluss.App.Services;
using FileFluss.App.Views;
using FileFluss.App.Tests.Support;
using FileFluss.Core.Models;

namespace FileFluss.App.Tests;

public sealed class OwnerReviewRegressionTests
{
    [Fact]
    public void NavigationIdentityUsesPathBoundariesAndAccountIdentity()
    {
        Assert.True(SidebarView.SameLocation(PanelLocation.Local(@"C:\Data\"),PanelLocation.Local(@"c:\data")));
        Assert.True(SidebarView.IsTreeAncestor(PanelLocation.Local(@"C:\Data"),PanelLocation.Local(@"c:\data\sub")));
        Assert.False(SidebarView.IsTreeAncestor(PanelLocation.Local(@"C:\Data"),PanelLocation.Local(@"C:\Database")));
        Assert.False(SidebarView.IsTreeAncestor(PanelLocation.Local(@"C:\Data"),PanelLocation.Local(@"D:\Data")));
    }

    [Theory]
    [InlineData("Send with Quick Share",true)]
    [InlineData("Отправить через Quick Share",true)]
    [InlineData("Uninstall Quick Share",false)]
    [InlineData("Quick Share settings",false)]
    [InlineData("Share",false)]
    public void ShellCommandMatchesOnlyKnownShareVerb(string label,bool expected)
        =>Assert.Equal(expected,NativeContextMenu.IsQuickShareVerb(label));

    [Theory]
    [InlineData("Quick Share",true)]
    [InlineData("Nearby Share from Google",true)]
    [InlineData("Quick Share Updater",false)]
    [InlineData("Another Quick Share",false)]
    public void ClientLookupMatchesRegisteredNames(string label,bool expected)
        =>Assert.Equal(expected,QuickShareHandoff.IsClientName(label));

    [Fact]
    public void HandoffCarriesExactlyTheSelectedPaths()
    {
        Bench.OnSta(()=>{
            string[] paths=[@"C:\fixture\one.txt",@"C:\fixture\two.txt"];
            var data=QuickShareHandoff.FileDrop(paths);
            Assert.True(data.GetDataPresent(DataFormats.FileDrop));
            Assert.Equal(paths,Assert.IsType<string[]>(data.GetData(DataFormats.FileDrop)));
        });
    }

    [Fact]
    public void AllFluentRibbonIconsHaveRealArtworkInBothSizes()
    {
        Bench.OnSta(()=>{
            Assert.True(RibbonIconCatalog.Keys.Count>=60);
            foreach(var key in RibbonIconCatalog.Keys)
                foreach(bool large in new[]{false,true})
                {
                    var icon=RibbonIconCatalog.Get(key,large);
                    Assert.True(icon.Shape.IsFrozen);
                    Assert.False(icon.Shape.IsEmpty());
                    var bounds=icon.Shape.Bounds;
                    Assert.InRange(bounds.Left,-.5,icon.Size);
                    Assert.InRange(bounds.Top,-.5,icon.Size);
                    Assert.InRange(bounds.Right,0,icon.Size+.5);
                    Assert.InRange(bounds.Bottom,0,icon.Size+.5);
                    Assert.True(bounds.Width>5&&bounds.Height>5,key);
                }
            Assert.NotEqual(RibbonIconCatalog.Get("CopyToOtherPanel",true).Shape.ToString(),
                RibbonIconCatalog.Get("MoveToOtherPanel",true).Shape.ToString());
            Assert.NotEqual(RibbonIconCatalog.Get("Quick Share",false).Shape.ToString(),
                RibbonIconCatalog.Get("Windows sharing",false).Shape.ToString());
        });
    }

    [Theory]
    [InlineData("CopyFiles",32)]
    [InlineData("New",32)]
    [InlineData("CutFiles",20)]
    [InlineData("Quick Share",20)]
    [InlineData("DeleteToTrash",20)]
    public void RibbonIconRendererDrawsVisibleFilledShapes(string key,int size)
    {
        Bench.OnSta(()=>{
            var icon=Assert.IsType<Viewbox>(MainWindow.RibbonIcon(key,size));
            icon.Resources["TextFillColorPrimaryBrush"]=Brushes.White;
            icon.Resources["StorageCapacityFillBrush"]=Brushes.DeepSkyBlue;
            icon.Resources["DangerBrush"]=Brushes.IndianRed;
            icon.Measure(new Size(size,size));icon.Arrange(new Rect(0,0,size,size));icon.UpdateLayout();
            var bmp=new RenderTargetBitmap(size,size,96,96,PixelFormats.Pbgra32);
            bmp.Render(icon);var pixels=new byte[size*size*4];bmp.CopyPixels(pixels,size*4,0);
            int visible=Enumerable.Range(0,size*size).Count(i=>pixels[i*4+3]>64);
            Assert.InRange(visible,size*size/12,size*size*3/4);
        });
    }

    [Fact]
    public void ModernQuickShareAcceptsOnlyTheKnownPackageAndEnabledLeafCommand()
    {
        Assert.True(QuickShareIntegration.IsGooglePackage("NearbyShare",QuickShareIntegration.GooglePublisher));
        Assert.False(QuickShareIntegration.IsGooglePackage("NearbyShare","CN=Unrelated"));
        Assert.False(QuickShareIntegration.IsGooglePackage("FakeNearbyShare",QuickShareIntegration.GooglePublisher));
        Assert.Equal(Guid.Parse("AD54D7CA-052D-4730-B0F2-2BA34D3438DC"),QuickShareIntegration.CommandClass);
        Assert.True(NativeContextMenu.CanInvokeExplorerCommand(0,0,0,0));
        Assert.False(NativeContextMenu.CanInvokeExplorerCommand(0,1,0,0));
        Assert.False(NativeContextMenu.CanInvokeExplorerCommand(0,2,0,0));
        Assert.False(NativeContextMenu.CanInvokeExplorerCommand(unchecked((int)0x8000000a),0,0,0));
        Assert.False(NativeContextMenu.CanInvokeExplorerCommand(0,0,0,0x10));
        Assert.False(NativeContextMenu.CanInvokeExplorerCommand(0,0,0,0x1));
    }

    [Fact]
    public void ModernQuickShareUsesRealShellItemArrayWithExactSelection()
    {
        var dir=Directory.CreateTempSubdirectory("ff-shell-selection-");
        try{
            var first=Path.Combine(dir.FullName,"one space.txt");
            var second=Path.Combine(dir.FullName,"файл.txt");
            File.WriteAllText(first,"fixture");
            File.WriteAllText(second,"fixture");
            Bench.OnSta(()=>Assert.Equal(new[]{first,second},NativeContextMenu.SelectionPaths([first,second])));
        }finally{dir.Delete(true);}
    }

    // Explicit isolated vendor lab only; never install software or access the
    // real user's Quick Share configuration during ordinary unit tests.
    [QuickShareVendorFact]
    public void RegisteredGoogleVendorCommandAcceptsDisposableSelection()
    {
        var diagnostics=new HashSet<string>();
        var deadline=DateTime.UtcNow.AddSeconds(25);
        QuickShareIntegration.Installation? install=null;
        do
        {
            install=QuickShareIntegration.Discover();
            if(install?.RegisteredCommand==true)break;
            diagnostics.Add($"Discovery: {(install is null?"none":"classic only")}");
            try
            {
                var manager=new Windows.Management.Deployment.PackageManager();
                var filtered=manager.FindPackagesForUser("",QuickShareIntegration.PackageName,QuickShareIntegration.GooglePublisher).ToList();
                diagnostics.Add($"Exact identity query count: {filtered.Count}");
                foreach(var package in manager.FindPackagesForUser("").Where(p=>p.Id.Name==QuickShareIntegration.PackageName))
                {
                    var directory=package.EffectiveExternalPath;
                    diagnostics.Add($"Package {package.Id.FullName}; publisher={package.Id.Publisher}; exact={QuickShareIntegration.IsGooglePackage(package.Id.Name,package.Id.Publisher)}; status={package.Status.VerifyIsOK()}; signature={package.SignatureKind}; path={directory}");
                    foreach(var name in new[]{"nearby_share.exe","nearby_share_context_menu.dll"})
                    {
                        var file=Path.Combine(directory,name);
                        if(!File.Exists(file)){diagnostics.Add(name+": absent");continue;}
                        try{
                            using var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read);
                            var failure=FileFluss.Native.AuthenticodeVerifier.Verify(file,stream.SafeFileHandle,out var signer);
                            using(signer)diagnostics.Add($"{name}: {failure??"valid"}; signer={signer?.GetNameInfo(System.Security.Cryptography.X509Certificates.X509NameType.SimpleName,false)}");
                        }catch(Exception e){diagnostics.Add(name+": "+e.GetType().Name+" "+e.Message);}
                    }
                }
            }catch(Exception e){diagnostics.Add(e.GetType().Name+": "+e.Message);}
            foreach(var entry in FileFluss.Core.Diagnostics.SupportLogger.Shared.Snapshot(DateTimeOffset.UtcNow.AddSeconds(-3)))diagnostics.Add(entry.Category+": "+entry.Message);
            Thread.Sleep(1500);
        }while(DateTime.UtcNow<deadline);
        Assert.True(install?.RegisteredCommand==true,"Registered vendor discovery failed: "+string.Join("; ",diagnostics));
        var dir=Directory.CreateTempSubdirectory("ff-quickshare-vendor-");
        var path=Path.Combine(dir.FullName,"filefluss-qualification.txt");
        File.WriteAllText(path,"Synthetic FileFluss qualification fixture. No personal data.");
        Bench.OnSta(()=>Assert.True(NativeContextMenu.InvokePackagedQuickShare([path]),
            "The installed modern Explorer command did not accept the file selection."));
        // The isolated CI machine is disposed after this probe; the vendor may
        // still be consuming the fixture. No pairing, sign-in or recipient selection.
    }

    private sealed class QuickShareVendorFactAttribute:FactAttribute
    {
        public QuickShareVendorFactAttribute([System.Runtime.CompilerServices.CallerFilePath] string? sourceFilePath=null,
            [System.Runtime.CompilerServices.CallerLineNumber] int sourceLineNumber=-1):base(sourceFilePath,sourceLineNumber)
        {
            if(Environment.GetEnvironmentVariable("FILEFLUSS_QUICKSHARE_VENDOR_PROBE")!="1")
                Skip="Isolated Google Quick Share vendor-package probe only.";
        }
    }

    [Fact]
    public void RibbonUsesNaturalWidthsAndLeavesUnusedSpace()
    {
        Bench.OnSta(()=>{
            var panel=new RibbonGroupStrip();
            var a=new Border{Width=120,Height=50};var b=new Border{Width=180,Height=50};
            panel.Children.Add(a);panel.Children.Add(b);
            panel.Measure(new Size(500,100));
            Assert.Equal(300,panel.DesiredSize.Width);
            panel.Arrange(new Rect(0,0,500,100));
            Assert.Equal(120,LayoutInformation.GetLayoutSlot(a).Width);
            Assert.Equal(180,LayoutInformation.GetLayoutSlot(b).Width);
            Assert.Equal(120,LayoutInformation.GetLayoutSlot(b).X);
            panel.Measure(new Size(double.PositiveInfinity,100));
            panel.Arrange(new Rect(0,0,260,100));
            Assert.Equal(300,panel.DesiredSize.Width);
        });
    }
}
