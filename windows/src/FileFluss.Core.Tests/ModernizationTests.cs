using FileFluss.Core.Models;
using FileFluss.Core.Providers;
using FileFluss.Core.Services;
using FileFluss.Core.Settings;
using FileFluss.Core.Search;
using FileFluss.Core.Transfers;
using FileFluss.Core.Tests.Support;
using System.Security.Cryptography;

namespace FileFluss.Core.Tests;

public sealed class ModernizationTests : IDisposable
{
    private readonly string _root=Directory.CreateTempSubdirectory("ff-modernization-").FullName;
    public void Dispose()=>Directory.Delete(_root,true);
    private static async Task<TransferProgress> Run(TransferRequest request)
    {
        var p=TransferEngine.CreateProgress(request,PanelSide.Right);
        await TransferEngine.RunAsync(request,p);
        return p;
    }
    [Fact]
    public void GroupedGalleryUsesIndependentRowsAndVisibleRanges()
    {
        var layout=new GalleryLayout(410,136,100,7,[new("A",3),new("B",4)]);
        Assert.Equal(3,layout.Columns);
        Assert.Equal(360,layout.ExtentHeight);
        Assert.Equal((0d,160d),layout.PositionOf(3));
        Assert.Equal((0d,260d),layout.PositionOf(6));
        Assert.Equal((3,5),layout.VisibleRange(160,100,0));
        Assert.Equal((6,6),layout.VisibleRange(260,100,0));
        Assert.Equal(260,layout.OffsetToShow(6,0,100));
    }
    [Fact]
    public void GroupedGalleryRealizesOnlyVisibleCellsEvenInLargeFolders()
    {
        var layout=new GalleryLayout(800,100,100,30000,Enumerable.Range(0,1000).Select(i=>new GalleryGroup(i.ToString(),30)).ToArray());
        var range=layout.VisibleRange(layout.PositionOf(20000).Y,500);
        Assert.InRange(range.Last-range.First+1,1,80);
        Assert.InRange(20000,range.First,range.Last);
    }
    [Fact]
    public void WorkspaceRoundTripUsesFreshIdentityAndClampedLayout()
    {
        var p=new WorkspaceProfile{Name="  Production  ",PreviewWidth=9999,LeftSidebarWidth=0,LeftPaneRatio=.72,ShowPreview=true,SinglePane=true,ShowTree=true,ShowTreeCapacity=true};
        var json=WorkspaceProfile.Export(p);
        var copy=WorkspaceProfile.Import(json);
        Assert.NotEqual(p.Id,copy.Id);
        Assert.Equal("Production",copy.Name);
        Assert.Equal(800,copy.PreviewWidth);
        Assert.Equal(44,copy.LeftSidebarWidth);
        Assert.Equal(.72,copy.LeftPaneRatio);
        Assert.True(copy.ShowPreview);
        Assert.True(copy.ShowTree);
        Assert.True(copy.ShowTreeCapacity);
        Assert.True(copy.SinglePane);
        Assert.NotEmpty(copy.Left.Tabs);
        Assert.Throws<InvalidDataException>(()=>WorkspaceProfile.Import(json.Replace("\"Version\": 1","\"Version\": 9")));
    }
    [Fact]
    public void PreferencesIgnoreUnlistedSecretsAndValidateValues()
    {
        var p=PortablePreferences.Import("""{"Version":1,"ShowFolderTree":true,"ShowTreeCapacity":true,"PreviewPaneWidth":9000,"Credentials":{"token":"SENSITIVE_TEST_SENTINEL"},"CustomTags":[]}""");
        Assert.DoesNotContain("SENSITIVE_TEST_SENTINEL",p.Export());
        var s=new AppSettings();
        p.Apply(s);
        Assert.True(s.ShowFolderTree);
        Assert.True(s.ShowTreeCapacity);
        Assert.True(new AppSettings().ShowFolderTree);
        Assert.True(new AppSettings().ShowTreeCapacity);
        Assert.Equal(800,s.PreviewPaneWidth);
        Assert.Throws<FormatException>(()=>PortablePreferences.Import("""{"Version":99}"""));
    }
    [Theory]
    [InlineData("{}")]
    [InlineData("{\"ShowTreeCapacity\":false}")]
    public void LegacyCapacityDefaultMigratesOnceButNewOptOutPersists(string legacy)
    {
        var path=Path.Combine(_root,"settings.json");
        File.WriteAllText(path,legacy);
        var store=new SettingsStore(path);
        Assert.True(store.Settings.ShowTreeCapacity);
        Assert.Equal(AppSettings.CurrentTreeCapacityPreferenceVersion,store.Settings.TreeCapacityPreferenceVersion);
        store.Settings.ShowTreeCapacity=false;
        store.Flush();
        Assert.False(new SettingsStore(path).Settings.ShowTreeCapacity);
        Assert.True(new AppSettings().ShowTreeCapacity);
    }

    [Fact]
    public void OldPortablePreferencesAndWorkspaceDefaultToCapacityButExplicitOffSurvives()
    {
        Assert.True(PortablePreferences.Import("""{"Version":1}""").ShowTreeCapacity);
        Assert.False(PortablePreferences.Import("""{"Version":1,"ShowTreeCapacity":false}""").ShowTreeCapacity);
        Assert.True(WorkspaceProfile.Import("""{"Version":1,"Workspace":{"Name":"Old"}}""").ShowTreeCapacity);
        Assert.False(WorkspaceProfile.Import("""{"Version":1,"Workspace":{"Name":"Off","ShowTreeCapacity":false}}""").ShowTreeCapacity);
    }

    [Fact]
    public async Task RenameSwapsNamesWithoutOverwritingContents()
    {
        var a=Path.Combine(_root,"a.JPG");var b=Path.Combine(_root,"b.JPG");
        await File.WriteAllTextAsync(a,"first");await File.WriteAllTextAsync(b,"second");
        var p=LocalFileProvider.Shared;
        var items=await p.ListDirectoryAsync(_root);
        var preview=BatchRenaming.Preview(items,items.Select(i=>i.Name),p,new("a","A",Template:"{name}-{n}"));
        Assert.All(preview,x=>Assert.EndsWith(".JPG",x.Name));
        var result=await BatchRenaming.ExecuteAsync(p,_root,items.Select(i=>new RenameProposal(i,i.Name=="a.JPG"?"b.JPG":"a.JPG")).ToList());
        Assert.True(result.Complete,string.Join(";",result.Outcomes.Select(o=>o.Error)));
        Assert.Equal("second",await File.ReadAllTextAsync(a));
        Assert.Equal("first",await File.ReadAllTextAsync(b));
    }
    [Fact]
    public async Task RenamePreviewRejectsOccupiedAndDuplicateNames()
    {
        var p=new MemoryCloudProvider();p.AddFile("/a.txt","1");p.AddFile("/b.txt","2");
        var a=await p.GetFileMetadataAsync("/a.txt");
        Assert.NotNull(BatchRenaming.Preview([a],["a.txt","b.txt"],p,new("a","b")).Single().Problem);
        var list=await p.ListDirectoryAsync("/");
        Assert.All(BatchRenaming.Preview(list,list.Select(x=>x.Name),p,new("","",Template:"same")),x=>Assert.NotNull(x.Problem));
    }
    [Fact]
    public async Task AdvancedSearchMatchesKnownPropertiesAndBoundsTraversal()
    {
        var p=new MemoryCloudProvider();p.AddFile("/A/report.txt","hello");p.AddFile("/A/skip.txt","hello");p.AddFile("/A/sub/report.txt","hi");
        var matcher=new AdvancedSearchMatcher(new(){Name="*.txt",Mode=SearchNameMode.Mask,MinBytes=3,Exclusions="skip*"});
        Assert.True(matcher.MatchesBasic(await p.GetFileMetadataAsync("/A/report.txt")));
        Assert.False(matcher.MatchesBasic(await p.GetFileMetadataAsync("/A/skip.txt")));
        Assert.False(matcher.MatchesBasic(await p.GetFileMetadataAsync("/A/sub/report.txt")));
        var found=new List<string>();
        var shallow=await BoundedDirectoryWalk.WalkAsync(p,"/A",false,100,matcher.Excluded,i=>{found.Add(i.Path);return Task.CompletedTask;},default);
        Assert.True(shallow.Complete);
        Assert.DoesNotContain("/A/sub/report.txt",found);
        var bounded=await BoundedDirectoryWalk.WalkAsync(p,"/A",true,1,_=>false,_=>Task.CompletedTask,default);
        Assert.False(bounded.Complete);
        Assert.Equal(1,bounded.Examined);
    }
    [Fact]
    public async Task HashAndInspectionAreMeasuredAndBounded()
    {
        var p=new MemoryCloudProvider();p.AddFile("/A/one.txt","hello");p.AddFile("/A/sub/two.txt","world");
        var hash=await FileInspection.Sha256Async(p,await p.GetFileMetadataAsync("/A/one.txt"),_root);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData("hello"u8)),hash);
        Assert.Empty(Directory.GetFiles(_root));
        var item=await p.GetFileMetadataAsync("/A/one.txt");
        await Assert.ThrowsAsync<IOException>(()=>FileInspection.DownloadBoundedAsync(p,item,_root,4,null,default));
        var scan=await FileInspection.InspectFolderAsync(p,await p.GetFileMetadataAsync("/A"));
        Assert.True(scan.Complete);Assert.Equal(2,scan.Files);Assert.Equal(1,scan.Folders);Assert.Equal(10,scan.Bytes);
        Assert.False((await FileInspection.InspectFolderAsync(p,await p.GetFileMetadataAsync("/A"),limit:1)).Complete);
    }
    [Fact]
    public async Task FilteredSameAccountCopyCannotBypassFiltersUsingServerCopy()
    {
        var p=new MemoryCloudProvider();p.AddFile("/Src/yes.txt","yes");p.AddFile("/Src/no.bin","no");p.AddFile("/Src/skip-folder/no.txt","skip");p.AddFolder("/Dst");
        var item=await p.GetFileMetadataAsync("/Src");
        var filter=new TransferFilter("*.txt","skip*");
        var estimate=await TransferPreparation.EstimateAsync(p,[item],p,"/Dst",filter,default);
        Assert.True(estimate.Complete);Assert.Equal(1,estimate.Files);Assert.Equal(3,estimate.Bytes);
        var result=await Run(new(p,[item],p,"/Dst",false){Options=new(filter)});
        Assert.False(result.HasErrors,result.CompletionSummary);
        Assert.True(p.Exists("/Dst/Src/yes.txt"));Assert.False(p.Exists("/Dst/Src/no.bin"));Assert.False(p.Exists("/Dst/Src/skip-folder"));
        Assert.True(p.Exists("/Src/no.bin"));Assert.True(p.Exists("/Src/skip-folder/no.txt"));
    }
    [Fact]
    public async Task FilteredMoveDoesNotWriteOrRemoveAnything()
    {
        var a=new MemoryCloudProvider();var b=new MemoryCloudProvider();a.AddFile("/a.txt","hello");
        var result=await Run(new(a,[await a.GetFileMetadataAsync("/a.txt")],b,"/",true){Options=new(new("*.txt"))});
        Assert.True(result.HasErrors);Assert.True(a.Exists("/a.txt"));Assert.False(b.Exists("/a.txt"));
    }
    [Fact]
    public async Task VerifiedMoveWithCorruptedEqualSizeArrivalKeepsSource()
    {
        var a=new MemoryCloudProvider();var b=new MemoryCloudProvider();a.AddFile("/a.txt","hello");
        b.BeforeDownload=(path,_)=>{b.AddFile(path,"bad!!",b.ModifiedAt(path));return Task.CompletedTask;};
        var result=await Run(new(a,[await a.GetFileMetadataAsync("/a.txt")],b,"/",true){Options=new(new(),VerifyIntegrity:true)});
        Assert.True(result.HasErrors);Assert.True(a.Exists("/a.txt"));
    }
    [Fact]
    public async Task PreparedVerifiedMoveSucceedsForUnchangedFile()
    {
        var a=new MemoryCloudProvider();var b=new MemoryCloudProvider();a.AddFile("/a.txt","hello");
        var result=await Run(new(a,[await a.GetFileMetadataAsync("/a.txt")],b,"/",true){Options=new(new(),VerifyIntegrity:true)});
        Assert.True(result.CompletedCleanly,result.CompletionSummary);
        Assert.False(a.Exists("/a.txt"));Assert.Equal("hello",b.Read("/a.txt"));Assert.Single(result.Arrivals);
    }
    [Fact]
    public async Task PreparedMoveKeepsChangedSource()
    {
        var a=new MemoryCloudProvider();var b=new MemoryCloudProvider();a.AddFile("/a.txt","hello",DateTimeOffset.UtcNow.AddDays(-1));
        b.OnUpload=_=>a.AddFile("/a.txt","world");
        var result=await Run(new(a,[await a.GetFileMetadataAsync("/a.txt")],b,"/",true){Options=new(new())});
        Assert.True(result.HasErrors);Assert.Equal("world",a.Read("/a.txt"));
    }
    [Fact]
    public async Task PreparedFolderMoveRefusesUnverifiableRecursiveDeletion()
    {
        var a=new MemoryCloudProvider();var b=new MemoryCloudProvider();a.AddFile("/F/a.txt","hello");
        var result=await Run(new(a,[await a.GetFileMetadataAsync("/F")],b,"/",true){Options=new(new())});
        Assert.True(result.HasErrors);Assert.True(a.Exists("/F/a.txt"));Assert.False(b.Exists("/F"));
    }
    [Fact]
    public void CreditedServerBytesAreNotFabricatedMeasuredSpeed()
    {
        var p=new TransferProgress(TransferOperation.Copying,1,PanelSide.Left);
        p.ConfigureControls(0);p.SetPlan(1,1000);p.TopUp(false,0,1000);
        Assert.Equal(0,p.ReportedBytes);Assert.Equal(1000,p.MovedBytes);
        p.AddDownloadBytes(50);
        Assert.Equal(50,p.ReportedBytes);
        p.Pause();Assert.True(p.IsPaused);p.Resume();Assert.False(p.IsPaused);
        p.Queue();Assert.True(p.IsQueued);p.Cancel();Assert.True(p.IsComplete);Assert.True(p.IsCancelled);
    }
    [Fact]
    public void FileDetailsKeepPerFileBytesAndFailureReasons()
    {
        var progress=new TransferProgress(TransferOperation.Copying,2,PanelSide.Left);
        var a=progress.StartFile("same.txt",10,"/one/same.txt");
        var b=progress.StartFile("same.txt",20,"/two/same.txt");
        progress.AddDownloadBytes(a,7);progress.AddDownloadBytes(b,2);
        Assert.Equal(2,progress.FileDetails().Active.Count);
        progress.FinishFile(b,false,"test error");
        var batch=progress.FileDetails();
        Assert.Equal(7,Assert.Single(batch.Active).Bytes);
        var failed=Assert.Single(batch.Finished);
        Assert.Equal("/two/same.txt",failed.SourcePath);Assert.Equal(2,failed.Bytes);
        Assert.Equal(FileTransferState.Failed,failed.State);Assert.Equal("test error",failed.Error);
        progress.AddDownloadBytes(a,3);progress.FinishFile(a,true);
        var next=progress.FileDetails(batch.Retained);
        Assert.Empty(next.Active);Assert.Equal(FileTransferState.Copied,Assert.Single(next.Finished).State);
        Assert.Equal(2,next.Retained);
    }
    [Fact]
    public void SearchUsesChosenDateAndNeverMatchesUnknownDate()
    {
        var old=DateTimeOffset.UtcNow.AddDays(-10);
        var recent=DateTimeOffset.UtcNow;
        var item=new CloudFileItem("id","report.txt","/report.txt",false,10,recent){CreationDate=old,AccessDate=recent};
        var c=new AdvancedSearchCriteria{ModifiedAfter=recent.AddDays(-1),DateField=FileListColumn.DateCreated};
        Assert.False(new AdvancedSearchMatcher(c).MatchesBasic(item));
        Assert.True(new AdvancedSearchMatcher(c with{DateField=FileListColumn.DateAccessed}).MatchesBasic(item));
        Assert.False(new AdvancedSearchMatcher(c with{DateField=FileListColumn.DateAccessed}).MatchesBasic(item with{AccessDate=CloudFileItem.UnknownDate}));
    }
    [Fact]
    public async Task PreparedReplacementKeepsOldFileWhenUploadIsTruncated()
    {
        var a=new MemoryCloudProvider(); var b=new MemoryCloudProvider();
        a.AddFile("/a.txt","new contents"); b.AddFile("/a.txt","old contents");
        b.OnUpload=path=>b.TruncatingUploads.Add(b.GetName(path));
        var result=await Run(new(a,[await a.GetFileMetadataAsync("/a.txt")],b,"/",true)
            {Options=new(new(),ConflictPolicy:TransferConflictPolicy.Replace)});
        Assert.True(result.HasErrors); Assert.Equal("new contents",a.Read("/a.txt"));
        Assert.Equal("old contents",b.Read("/a.txt"));
        Assert.Single(await b.ListDirectoryAsync("/"));
    }
    [Fact]
    public async Task PreparedReplacementRestoresOldFileWhenPublishRenameFails()
    {
        var a=new MemoryCloudProvider(); var b=new MemoryCloudProvider();
        a.AddFile("/a.txt","new contents"); b.AddFile("/a.txt","old contents");
        b.RejectRename=(path,name)=>path.Contains(".filefluss-part-")&&name=="a.txt";
        var result=await Run(new(a,[await a.GetFileMetadataAsync("/a.txt")],b,"/",true)
            {Options=new(new(),ConflictPolicy:TransferConflictPolicy.Replace)});
        Assert.True(result.HasErrors); Assert.Equal("new contents",a.Read("/a.txt"));
        Assert.Equal("old contents",b.Read("/a.txt"));
        Assert.Contains(await b.ListDirectoryAsync("/"),x=>x.Name.Contains(".filefluss-part-"));
    }
    [Fact]
    public async Task PreparedReplacementRejectsChangedDestination()
    {
        var a=new MemoryCloudProvider(); var b=new MemoryCloudProvider();
        a.AddFile("/a.txt","new contents"); b.AddFile("/a.txt","old contents",DateTimeOffset.UtcNow.AddDays(-1));
        b.OnUpload=_=>b.AddFile("/a.txt","concurrent edit");
        var result=await Run(new(a,[await a.GetFileMetadataAsync("/a.txt")],b,"/",true)
            {Options=new(new(),ConflictPolicy:TransferConflictPolicy.Replace)});
        Assert.True(result.HasErrors); Assert.Equal("concurrent edit",b.Read("/a.txt"));
        Assert.True(a.Exists("/a.txt"));
    }
    [Fact]
    public async Task PreparedReplacementPublishesVerifiedFileAndRetiresBackup()
    {
        var a=new MemoryCloudProvider(); var b=new MemoryCloudProvider();
        a.AddFile("/a.txt","new contents"); b.AddFile("/a.txt","old contents");
        var result=await Run(new(a,[await a.GetFileMetadataAsync("/a.txt")],b,"/",true)
            {Options=new(new(),ConflictPolicy:TransferConflictPolicy.Replace)});
        Assert.True(result.CompletedCleanly,result.CompletionSummary);
        Assert.False(a.Exists("/a.txt")); Assert.Equal("new contents",b.Read("/a.txt"));
        Assert.Single(await b.ListDirectoryAsync("/"));
    }
}