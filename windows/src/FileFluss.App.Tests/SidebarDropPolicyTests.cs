// FileFluss Windows fork — GPL-3.0-or-later.
using System.Windows;
using System.Windows.Media;
using FileFluss.App.Services;
using FileFluss.App.Views;
using FileFluss.Core.Models;
using FileFluss.Core.Providers;

namespace FileFluss.App.Tests;

public sealed class SidebarDropPolicyTests
{
    private const DragDropEffects CopyMove = DragDropEffects.Copy | DragDropEffects.Move;

    [Theory]
    [InlineData(CopyMove, DragDropEffects.Copy)]
    [InlineData(CopyMove | DragDropEffects.Link, DragDropEffects.Link)]
    [InlineData(DragDropEffects.Copy, DragDropEffects.Copy)]
    [InlineData(DragDropEffects.Move, DragDropEffects.None)]
    [InlineData(DragDropEffects.None, DragDropEffects.None)]
    public void FavoriteEffectNeverRequestsMove(DragDropEffects allowed, DragDropEffects expected)
        => Assert.Equal(expected, SidebarView.FavoriteEffect(allowed));

    [Theory]
    [InlineData(true,true,true,DragDropKeyStates.LeftMouseButton,CopyMove,(int)SidebarView.DropAction.Insert,DragDropEffects.Copy)]
    [InlineData(true,false,true,DragDropKeyStates.LeftMouseButton,CopyMove,(int)SidebarView.DropAction.Insert,DragDropEffects.Copy)]
    [InlineData(true,true,true,DragDropKeyStates.ControlKey,CopyMove,(int)SidebarView.DropAction.Into,DragDropEffects.Copy)]
    [InlineData(true,true,true,DragDropKeyStates.ShiftKey,CopyMove,(int)SidebarView.DropAction.Into,DragDropEffects.Move)]
    [InlineData(true,true,false,DragDropKeyStates.LeftMouseButton,CopyMove,(int)SidebarView.DropAction.Into,DragDropEffects.Copy)]
    [InlineData(false,true,true,DragDropKeyStates.LeftMouseButton,CopyMove,(int)SidebarView.DropAction.Into,DragDropEffects.Copy)]
    [InlineData(true,true,true,DragDropKeyStates.LeftMouseButton,DragDropEffects.Move,(int)SidebarView.DropAction.None,DragDropEffects.None)]
    [InlineData(true,false,false,DragDropKeyStates.LeftMouseButton,CopyMove,(int)SidebarView.DropAction.None,DragDropEffects.None)]
    public void FolderDropsPinUnlessTransferExplicitlyRequested(
        bool favorites,bool canInto,bool folders,DragDropKeyStates keys,DragDropEffects allowed,
        int action,DragDropEffects effect)
        => Assert.Equal(((SidebarView.DropAction)action,effect), SidebarView.ChooseDrop(favorites,canInto,folders,keys,allowed));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PinPayloadPreservesLocalOrCloudIdentityAndSkipsFiles(bool cloud)
    {
        var id = Guid.NewGuid();
        var root = cloud ? PanelLocation.Cloud(id,"/root") : PanelLocation.Local(@"C:\root");
        var folder = cloud ? "/root/folder" : @"C:\root\folder";
        var file = cloud ? "/root/file" : @"C:\root\file";
        var payload = new DragPayload(null,LocalFileProvider.Shared,root,
            [new CloudFileItem("1","folder",folder,true,0,DateTimeOffset.UtcNow),
             new CloudFileItem("2","file",file,false,20,DateTimeOffset.UtcNow)]);
        var dropped = Assert.Single(SidebarView.PayloadFolders(payload));
        Assert.Equal(root with { Path = folder }, dropped.Location);
        Assert.Equal("folder",dropped.Name);
        Assert.Empty(SidebarView.PayloadFolders(payload with { SourceFolder = PanelLocation.Archive("x.zip",null) }));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CapacityPalettesHaveAtLeastThreeToOneContrast(bool dark)
    {
        var (fill,track,low) = ThemeBrushes.StorageCapacityColors(dark);
        Assert.True(Contrast(fill,track) >= 3);
        Assert.True(Contrast(low,track) >= 3);
        Assert.Equal(255,fill.A);
        Assert.Equal(255,track.A);
    }

    private static double Contrast(Color a,Color b)
    {
        static double Channel(byte c)
        {
            double x = c/255d;
            return x <= .04045 ? x/12.92 : Math.Pow((x+.055)/1.055,2.4);
        }
        static double Luminance(Color c) => .2126*Channel(c.R)+.7152*Channel(c.G)+.0722*Channel(c.B);
        var l = Luminance(a); var r = Luminance(b);
        return (Math.Max(l,r)+.05)/(Math.Min(l,r)+.05);
    }
}
