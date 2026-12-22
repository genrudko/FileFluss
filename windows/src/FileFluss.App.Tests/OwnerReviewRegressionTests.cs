// FileFluss Windows fork - GPL-3.0-or-later.
using System.Windows;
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
    public void RibbonExpandsGroupsButDoesNotSqueezeNaturalWidths()
    {
        Bench.OnSta(()=>{
            var panel=new RibbonGroupStrip();
            var a=new Border{Width=120,Height=50};var b=new Border{Width=180,Height=50};
            panel.Children.Add(a);panel.Children.Add(b);
            panel.Measure(new Size(500,100));
            Assert.Equal(300,panel.DesiredSize.Width);
            panel.Arrange(new Rect(0,0,500,100));
            Assert.True(LayoutInformation.GetLayoutSlot(a).Width>=120);
            Assert.True(LayoutInformation.GetLayoutSlot(b).Width>=180);
            Assert.True(LayoutInformation.GetLayoutSlot(b).X>120);
        });
    }
}
