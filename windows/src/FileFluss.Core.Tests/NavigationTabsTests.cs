// FileFluss Windows fork — GPL-3.0-or-later.
using FileFluss.Core.Commands;
using FileFluss.Core.Models;
using FileFluss.Core.Settings;

namespace FileFluss.Core.Tests;

public sealed class NavigationTabsTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("ff-tabs-").FullName;
    public void Dispose()
    {
        try { Directory.Delete(_root,true); } catch (IOException) { }
    }
    private NavigationTabState Home => NavigationTabState.At(PanelLocation.Local(_root),SortField.Name,true,FileListViewMode.List,false);
    private static NavigationTabState State(PanelLocation location) => NavigationTabState.At(location,SortField.Date,false,FileListViewMode.Gallery,true);

    [Fact]
    public void LegacySettingsDoNotAcquireTabsUntilUserCreatesThem()
    {
        string path = Path.Combine(_root,"settings.json");
        File.WriteAllText(path,"{\"SinglePaneMode\":true,\"PanelStartupMode\":\"Specific\",\"sidebarWidth.left\":310}");
        var settings = new SettingsStore(path).Settings;
        Assert.True(settings.SinglePaneMode);
        Assert.Equal(PanelStartupMode.Specific,settings.PanelStartupMode);
        Assert.Equal(310,settings.LeftSidebarWidth);
        Assert.True(settings.RestoreOpenTabs);
        Assert.Null(settings.LeftTabs);
        Assert.Null(settings.RightTabs);
    }

    [Fact]
    public void BothTabGroupsRoundTripWithIndependentHistoryViewAndProviderIdentity()
    {
        var account = Guid.NewGuid();
        var cloud = PanelLocation.Cloud(account,"/folder");
        var cloudRoot = PanelLocation.Cloud(account,"/");
        var right = PanelLocation.OfflineDrive("vol:fixture","/saved");
        var state = State(cloud) with { History = [cloudRoot,cloud], HistoryIndex=1,
            TitleHint="Remote", FilterText="private filter", FilterVisible=true, SelectedNames=["private.txt"] };
        string path = Path.Combine(_root,"settings.json");
        var store = new SettingsStore(path);
        store.Batch(s => {
            s.LeftTabs = new NavigationTabLayout { Tabs=[Home,state], ActiveIndex=1 };
            s.RightTabs = new NavigationTabLayout { Tabs=[State(right),Home], ActiveIndex=0 };
            s.LeftSidebarWidth=333;
            s.SinglePaneMode=true;
        });
        store.Flush();
        var saved = new SettingsStore(path).Settings;
        Assert.Equal(333,saved.LeftSidebarWidth);
        Assert.True(saved.SinglePaneMode);
        Assert.Equal(1,saved.LeftTabs!.ActiveIndex);
        Assert.Equal(0,saved.RightTabs!.ActiveIndex);
        Assert.Equal(2,saved.LeftTabs.Tabs.Count);
        Assert.Equal(2,saved.RightTabs.Tabs.Count);
        var restored = saved.LeftTabs.Tabs[1];
        Assert.Equal(cloud,restored.Location);
        Assert.Equal(new[]{cloudRoot,cloud},restored.History);
        Assert.Equal(1,restored.HistoryIndex);
        Assert.Equal(SortField.Date,restored.SortField);
        Assert.False(restored.SortAscending);
        Assert.Equal(FileListViewMode.Gallery,restored.ViewMode);
        Assert.True(restored.ShowHiddenFiles);
        Assert.Equal("Remote",restored.TitleHint);
        Assert.Empty(restored.FilterText);
        Assert.Empty(restored.SelectedNames);
        Assert.Equal(FileListViewMode.List,saved.LeftTabs.Tabs[0].ViewMode);
        Assert.Equal(right,saved.RightTabs.Tabs[0].Location);
        Assert.DoesNotContain("private filter",File.ReadAllText(path));
    }

    [Fact]
    public void DamagedOptionalTabLayoutDoesNotDiscardOtherSettings()
    {
        string path = Path.Combine(_root,"settings.json");
        File.WriteAllText(path,"{\"LeftTabs\":{\"Tabs\":\"not a list\"},\"sidebarWidth.left\":345,\"SinglePaneMode\":true}");
        var settings = new SettingsStore(path).Settings;
        Assert.Null(settings.LeftTabs);
        Assert.Equal(345,settings.LeftSidebarWidth);
        Assert.True(settings.SinglePaneMode);
    }

    [Fact]
    public void MissingAccountIsRemovedFromHistoryWithoutProbingOtherSources()
    {
        var deleted = PanelLocation.Cloud(Guid.NewGuid(),"/");
        var other = PanelLocation.Cloud(Guid.NewGuid(),"/data");
        var state = Home with { History=[deleted,Home.Location,other], HistoryIndex=1 };
        var cleaned = state.Normalize(Home.Location,l=>l!=deleted);
        Assert.Equal(new[]{Home.Location,other},cleaned.History);
        Assert.Equal(0,cleaned.HistoryIndex);
        var fallback=State(deleted).Normalize(Home.Location,l=>l!=deleted);
        Assert.Equal(Home.Location,fallback.Location);
        Assert.Single(fallback.History);
    }

    [Fact]
    public void HistoryLimitKeepsCurrentPositionAndForwardEntries()
    {
        var locations=Enumerable.Range(0,700).Select(i=>PanelLocation.Local(Path.Combine(_root,i.ToString()))).ToList();
        var state=State(locations[350]) with { History=locations,HistoryIndex=350 };
        var cleaned=state.Normalize(Home.Location,_=>true);
        Assert.Equal(NavigationTabState.MaxHistory,cleaned.History.Count);
        Assert.Equal(locations[350],cleaned.History[cleaned.HistoryIndex]);
        Assert.Equal(locations[351],cleaned.History[cleaned.HistoryIndex+1]);
        Assert.Equal(locations[349],cleaned.History[cleaned.HistoryIndex-1]);
    }

    [Fact]
    public void InvalidEmptyAndOversizedLayoutsAreBounded()
    {
        var empty=new NavigationTabLayout{ActiveIndex=900}.Normalize(Home,_=>true);
        Assert.Single(empty.Tabs); Assert.Equal(0,empty.ActiveIndex);
        var layout=new NavigationTabLayout { Tabs=Enumerable.Repeat(Home,100).ToList(), ActiveIndex=99 }.Normalize(Home,_=>true);
        Assert.Equal(NavigationTabLayout.MaxTabs,layout.Tabs.Count);
        Assert.Equal(layout.Tabs.Count-1,layout.ActiveIndex);
        var invalid=State(new PanelLocation{Kind="unknown",Path="x"}) with {HistoryIndex=-1,SortField=(SortField)999,ViewMode=(FileListViewMode)999};
        var normalized=invalid.Normalize(Home.Location,_=>true);
        Assert.Equal(Home.Location,normalized.Location);
        Assert.Equal(SortField.Name,normalized.SortField);
        Assert.Equal(FileListViewMode.List,normalized.ViewMode);
    }

    [Fact]
    public void ArchiveSnapshotKeepsRuntimeLocationButPersistsContainer()
    {
        var archive=PanelLocation.Archive(Path.Combine(_root,"archive.zip"),null,"/inside");
        var state=State(archive) with {History=[Home.Location,archive],HistoryIndex=1};
        var persisted=state.ForPersistence();
        Assert.Equal(archive,state.Location);
        Assert.Equal(Home.Location,persisted.Location);
        Assert.Equal(Home.Location,persisted.History[persisted.HistoryIndex]);
    }

    [Theory]
    [InlineData(0,3,-1,2)]
    [InlineData(2,3,1,0)]
    [InlineData(1,3,1,2)]
    [InlineData(0,1,1,0)]
    public void CyclingWrapsWithinGroup(int index,int count,int direction,int expected)
        => Assert.Equal(expected,NavigationTabLayout.Cycle(index,count,direction));

    [Theory]
    [InlineData(0,2,4,1)]
    [InlineData(1,1,4,1)]
    [InlineData(3,3,4,2)]
    [InlineData(3,0,4,0)]
    public void CloseChoosesAdjacentTabOrKeepsActive(int removed,int active,int count,int expected)
        => Assert.Equal(expected,NavigationTabLayout.AfterRemoval(removed,active,count));

    [Theory]
    [InlineData(2,0,false,0)]
    [InlineData(0,2,true,2)]
    [InlineData(1,2,false,1)]
    [InlineData(2,0,true,1)]
    public void DragInsertionAccountsForRemovedSource(int source,int target,bool after,int expected)
        => Assert.Equal(expected,NavigationTabLayout.DropIndex(source,target,after));

    [Theory]
    [InlineData(KeyboardPreset.Explorer)]
    [InlineData(KeyboardPreset.Commander)]
    public void NewTabShortcutsAreCustomizableAndDoNotCollide(KeyboardPreset preset)
    {
        var settings = new AppSettings{KeyboardPreset=preset};
        var map=new KeyboardMap(settings);
        Assert.Equal(KeyboardCommand.NewTab,map.CommandFor(ShortcutBinding.Ctrl("t")));
        Assert.Equal(KeyboardCommand.CloseTab,map.CommandFor(ShortcutBinding.Ctrl("w")));
        Assert.Equal(KeyboardCommand.NextTab,map.CommandFor(ShortcutBinding.Ctrl("tab")));
        Assert.Equal(KeyboardCommand.PreviousTab,map.CommandFor(ShortcutBinding.CtrlShift("tab")));
        map.SetBinding(KeyboardCommand.NewTab,ShortcutBinding.CtrlAlt("n"));
        Assert.Null(map.CommandFor(ShortcutBinding.Ctrl("t")));
        Assert.Equal(KeyboardCommand.NewTab,map.CommandFor(ShortcutBinding.CtrlAlt("n")));
    }
}
