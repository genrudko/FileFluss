// FileFluss Windows fork — GPL-3.0-or-later.
using System.Text.Json;
using FileFluss.Core.Models;
using FileFluss.Core.Settings;
using FileFluss.Core.Commands;

namespace FileFluss.Core.Tests;

public sealed class ExpandedFileViewTests
{
    [Fact]
    public void AllColumnsHaveUniquePropertiesAndSortKeys()
    {
        Assert.Equal(Enum.GetValues<FileListColumn>().Length,FileListColumns.Catalog.Count);
        Assert.Equal(FileListColumns.Catalog.Count,FileListColumns.Catalog.Select(c=>c.SortField).Distinct().Count());
        foreach(var c in FileListColumns.Catalog)
        {
            Assert.Equal(c,FileListColumns.Definition(c.Id));
            Assert.Equal(c,FileListColumns.Definition(c.SortField));
            Assert.InRange(c.DefaultWidth,24,1600);
        }
    }

    [Fact]
    public void TypedPropertiesSortNumericallyAndUnknownIsNotZero()
    {
        var unknown=FilePropertyValue.Missing;
        var zero=FilePropertyValue.ForNumber(0);
        Assert.False(unknown.IsKnown);
        Assert.True(zero.IsKnown);
        Assert.True(FilePropertyValue.Compare(unknown,zero)<0);
        Assert.True(FilePropertyValue.Compare(new("10 KB",10240),new("2 MB",2097152))<0);
        Assert.True(FilePropertyValue.Compare(new("file2"),new("file10"))<0);
        var directory=new CloudFileItem("a","folder","/folder",true,0,CloudFileItem.UnknownDate);
        Assert.False(FileProperties.FromItem(directory,FileListColumn.Size).IsKnown);
        Assert.Equal(17,FileProperties.FromItem(directory,FileListColumn.Size,17).Number);
        Assert.False(FileProperties.FromItem(directory,FileListColumn.Owner).IsKnown);
        var file=directory with {IsDirectory=false,NativeAttributes=FileAttributes.Hidden,UnixMode=0x1ED};
        Assert.Equal("0755",FileProperties.FromItem(file,FileListColumn.Permissions).Text);
        Assert.Equal("Hidden",FileProperties.FromItem(file,FileListColumn.Attributes).Text);
    }

    [Fact]
    public void SavedColumnProfilesAreBoundedAndPreserveUserOrder()
    {
        var profile=new FileColumnProfile{
            VisibleColumns=[FileListColumn.Size,FileListColumn.Name,FileListColumn.Size,(FileListColumn)999,FileListColumn.Artist],
            Widths=new(){["Size"]=double.NaN,["Name"]=-5,["Artist"]=9999,["UnknownColumn"]=100},
            AutoSizeName=false
        }.Normalize();
        Assert.Equal([FileListColumn.Size,FileListColumn.Name,FileListColumn.Artist],profile.VisibleColumns);
        Assert.Equal(24,profile.Width(FileListColumn.Name));
        Assert.Equal(1600,profile.Width(FileListColumn.Artist));
        Assert.Equal(FileListColumns.Definition(FileListColumn.Size).DefaultWidth,profile.Width(FileListColumn.Size));
        Assert.Equal(2,profile.Widths.Count);
        Assert.False(profile.AutoSizeName);
    }

    [Fact]
    public void EightModesRetainLegacyEnumValuesAndCorrectTileDimensions()
    {
        Assert.Equal(0,(int)FileListViewMode.List);
        Assert.Equal(1,(int)FileListViewMode.Gallery);
        Assert.Equal(8,FileViewLayouts.Modes.Distinct().Count());
        Assert.False(FileViewLayouts.IsGallery(FileListViewMode.Content));
        Assert.False(FileViewLayouts.IsGallery(FileListViewMode.CompactList));
        Assert.True(FileViewLayouts.IsGallery(FileListViewMode.Tiles));
        Assert.True(FileViewLayouts.TileMetrics(FileListViewMode.ExtraLargeIcons)!.Value.ImageSize>
            FileViewLayouts.TileMetrics(FileListViewMode.SmallIcons)!.Value.ImageSize);
    }

    [Fact]
    public void GroupingUsesStableBucketsAndCalendarMonth()
    {
        var file=new CloudFileItem("id","report2.txt","/report2.txt",false,4096,DateTimeOffset.UtcNow);
        var a=FileGrouping.Key(file,FileListColumn.Size,FilePropertyValue.ForNumber(4096));
        var b=FileGrouping.Key(file,FileListColumn.Size,FilePropertyValue.ForNumber(8192));
        Assert.Equal(a,b);
        Assert.NotEqual(a,FileGrouping.Key(file,FileListColumn.Size,FilePropertyValue.ForNumber(0)));
        Assert.NotEqual(a,FileGrouping.Key(file,FileListColumn.Size,FilePropertyValue.Missing));
        Assert.Equal("R",FileGrouping.Key(file,FileListColumn.Name,new(file.Name)).Label);
        var date=new DateTimeOffset(2026,1,1,0,0,0,TimeSpan.Zero);
        var group=FileGrouping.Key(file,FileListColumn.DateCreated,FilePropertyValue.ForDate(date));
        var local=date.ToLocalTime();
        Assert.Equal(local.ToString("yyyy-MM"),group.Label);
        Assert.Equal(local.Year*12+local.Month,group.Order.Number);
    }

    [Fact]
    public void TabProfilesAndRibbonPreferencesRoundTripWithoutChangingOtherSettings()
    {
        var temp=Directory.CreateTempSubdirectory("ff-view-tests-").FullName;
        try
        {
            var path=Path.Combine(temp,"settings.json");
            var store=new SettingsStore(path);
            store.Batch(s=>{
                s.UseRibbon=false;s.RibbonCollapsed=true;
                s.QuickAccessCommands=[KeyboardCommand.NewFolder,KeyboardCommand.OpenSearch,KeyboardCommand.NewFolder,(KeyboardCommand)999];
                s.LeftSidebarWidth=333;
                s.LeftTabs=new NavigationTabLayout{ActiveIndex=1,Tabs=[
                    NavigationTabState.At(PanelLocation.Local(temp),SortField.Name,true,FileListViewMode.Tiles,false),
                    NavigationTabState.At(PanelLocation.Local(temp),SortField.Artist,false,FileListViewMode.Content,true) with {
                        GroupField=SortField.Extension,GroupAscending=false,
                        LocalColumnProfile=new(){VisibleColumns=[FileListColumn.Name,FileListColumn.Artist],Widths=new(){["Artist"]=220}}
                    }
                ]};
            });
            store.Flush();
            var restored=new SettingsStore(path).Settings;
            Assert.False(restored.UseRibbon);
            Assert.True(restored.RibbonCollapsed);
            Assert.Equal([KeyboardCommand.NewFolder,KeyboardCommand.OpenSearch],restored.QuickAccessCommands);
            Assert.Equal(333,restored.LeftSidebarWidth);
            Assert.Equal(FileListViewMode.Tiles,restored.LeftTabs!.Tabs[0].ViewMode);
            Assert.Null(restored.LeftTabs.Tabs[0].LocalColumnProfile);
            var active=restored.LeftTabs.Tabs[1];
            Assert.Equal(FileListViewMode.Content,active.ViewMode);
            Assert.Equal(SortField.Artist,active.SortField);
            Assert.Equal(SortField.Extension,active.GroupField);
            Assert.False(active.GroupAscending);
            Assert.Equal(220,active.LocalColumnProfile!.Width(FileListColumn.Artist));
        }
        finally{Directory.Delete(temp,true);}
    }
}
