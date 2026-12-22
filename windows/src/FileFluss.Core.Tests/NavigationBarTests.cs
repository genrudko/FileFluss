// FileFluss Windows fork - GPL-3.0-or-later.
using FileFluss.Core.Commands;
using FileFluss.Core.Search;
using FileFluss.Core.Settings;
using FileFluss.Core.Tests.Support;
namespace FileFluss.Core.Tests;

public sealed class NavigationBarTests
{
    [Fact]
    public void ToolbarPreservesDefaultsEmptyAndExplicitOrderThroughSettingsAndExport()
    {
        var dir=Directory.CreateTempSubdirectory("ff-toolbar-");
        try{
            var path=Path.Combine(dir.FullName,"settings.json");
            var store=new SettingsStore(path);
            Assert.Null(store.Settings.NavigationQuickCommands);
            Assert.Contains(NavigationQuickToolbar.SinglePane,NavigationQuickToolbar.Defaults(false));
            Assert.Contains(NavigationQuickToolbar.Cloud,NavigationQuickToolbar.Defaults(true));
            store.Settings.NavigationQuickCommands=["RefreshAll","NewFolder","RefreshAll","UnknownCommand","Transfers"];
            store.Settings.NavigationQuickLabels=true;store.Flush();
            var loaded=new SettingsStore(path).Settings;
            Assert.Equal(new[]{"RefreshAll","NewFolder","Transfers"},loaded.NavigationQuickCommands);
            Assert.True(loaded.NavigationQuickLabels);
            var imported=PortablePreferences.Import(PortablePreferences.Capture(loaded).Export());
            var target=new AppSettings();
            imported.Apply(target);
            Assert.Equal(loaded.NavigationQuickCommands,target.NavigationQuickCommands);
            Assert.True(target.NavigationQuickLabels);
            store.Settings.NavigationQuickCommands=[];store.Flush();
            Assert.Empty(new SettingsStore(path).Settings.NavigationQuickCommands!);
            Assert.Null(PortablePreferences.Import("""{"Version":1}""").NavigationQuickCommands);
        }finally{dir.Delete(true);}
    }

    [Fact]
    public async Task ScopedSearchFindsNestedMatchesButNeverAnotherFolder()
    {
        var provider=new MemoryCloudProvider();
        provider.AddFile("/scope/one.txt","1");
        provider.AddFile("/scope/sub/two.TXT","2");
        provider.AddFile("/scope/sub/ignore.bin","3");
        provider.AddFile("/elsewhere/three.txt","4");
        var result=await ScopedFolderSearch.RunAsync(provider,"/scope","*.txt",false,default);
        Assert.True(result.Complete);
        Assert.Equal(new[]{"/scope/one.txt","/scope/sub/two.TXT"},result.Items.Select(i=>i.Path).Order().ToArray());
        var limited=await ScopedFolderSearch.RunAsync(provider,"/scope","*.txt",false,default,hitLimit:1);
        Assert.False(limited.Complete);Assert.Single(limited.Items);
        var capped=await ScopedFolderSearch.RunAsync(provider,"/scope","*.txt",false,default,entryLimit:1);
        Assert.False(capped.Complete);Assert.Equal(1,capped.Examined);
    }
    [Fact]
    public async Task ScopedSearchHonorsCancellation()
    {
        var provider=new MemoryCloudProvider();provider.AddFile("/scope/test.txt","1");
        using var cts=new CancellationTokenSource();cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>ScopedFolderSearch.RunAsync(provider,"/scope","test",false,cts.Token));
    }
}
