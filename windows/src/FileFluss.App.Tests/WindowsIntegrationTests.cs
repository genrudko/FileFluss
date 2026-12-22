using System.IO;
using Microsoft.Win32;
using FileFluss.WindowsIntegration.Picker;
using FileFluss.WindowsIntegration.Picker.Integration;
using FileFluss.WindowsIntegration.Services;
using FileFluss.WindowsIntegration.Models;

namespace FileFluss.App.Tests;

public sealed class WindowsIntegrationTests
{
    [Fact]
    public void UnchangedNativeOptionsDoNotRepublishPropertiesOrEdits()
    {
        var option=new NativeOptionSnapshot("filter",NativeOptionKind.ComboBox,"Format",true,Choices:["One","Two"],SelectedIndex:0);
        int writes=0,changes=0;
        var vm=new NativeOptionViewModel(option,_=>writes++);
        vm.PropertyChanged+=(_,_)=>changes++;
        vm.Synchronize(option with{Choices=["One","Two"]});
        Assert.Equal(0,changes);
        Assert.Equal(0,writes);
        vm.Synchronize(option with{SelectedIndex=1});
        Assert.Equal(1,changes);
        Assert.Equal(1,vm.SelectedIndex);
        Assert.Equal(0,writes);
        vm.SelectedIndex=0;
        Assert.Equal(1,writes);
    }

    [Fact]
    public void IntegrationIsOptInAndModesAreIndependent()
    {
        var settings=new DialogIntegrationSettings();
        Assert.False(settings.Enabled);
        Assert.False(settings.FolderReplacement);
        Assert.False(settings.ContextMenu);
        Assert.False(settings.WinEEnabled);
        Assert.False(settings.StartWithWindows);
        Assert.False(settings.Prewarm);
        Assert.All(Enum.GetValues<FileDialogMode>(),mode=>Assert.False(settings.ModeEnabled(mode)));
        settings=settings with{Enabled=true,SaveDialogs=false,FolderDialogs=false};
        Assert.True(settings.ModeEnabled(FileDialogMode.Open));
        Assert.False(settings.ModeEnabled(FileDialogMode.Save));
        Assert.False(settings.ModeEnabled(FileDialogMode.PickFolder));
    }

    [Fact]
    public void NativeContractLeavesOverwriteToCallingApplication()
    {
        var snapshot=new NativeDialogSnapshot(1,1,@"C:\fixture\app.exe",FileDialogMode.Save,
            "Export",@"C:\fixture","result","Save","File name",[new("Text (*.txt)","*.txt")],1,true,[]);
        var request=NativeDialogRules.RequestFor(snapshot);
        Assert.True(request.IsNativeProxy);
        Assert.True(request.Has(FileDialogOptions.NoTestFileCreate));
        Assert.True(request.Has(FileDialogOptions.ForceFileSystem));
        Assert.False(request.Has(FileDialogOptions.OverwritePrompt));
        Assert.False(request.AllowsMultipleSelection);
    }

    [Theory]
    [InlineData("*.txt;*.csv","Report.CSV",true)]
    [InlineData("*.txt;*.csv","Report.pdf",false)]
    [InlineData("*.?x?","a.txt",true)]
    [InlineData("*.*","README",true)]
    public void FileTypeFilterPreservesCallerPatterns(string pattern,string name,bool expected)
        =>Assert.Equal(expected,FileDialogFilter.Parse(pattern).Matches(name));

    [Fact]
    public void OnlyOneDirectoryCanBeReturnedForNativeMultipleSelection()
    {
        Assert.Null(NativeDialogRules.HandBackProblem([@"C:\Data\a.txt",@"C:\Data\b.txt"]));
        Assert.NotNull(NativeDialogRules.HandBackProblem([@"C:\Data\a.txt",@"D:\Data\b.txt"]));
        Assert.Throws<ArgumentException>(()=>NativeDialogRules.TypedResult(new(true,["relative.txt"],1)));
        Assert.Equal("\"C:\\Data\\a.txt\" \"C:\\Data\\b.txt\"",NativeDialogRules.TypedResult(new(true,[@"C:\Data\a.txt",@"C:\Data\b.txt"],1)));
    }

    [Fact]
    public void NativeSelectionRetainsTheExactPaths()
    {
        using var root=new TempRoot();
        string file=Path.Combine(root.Path,"report.txt");File.WriteAllText(file,"fixture");
        var request=new FileDialogRequest{InitialFolder=root.Path,Mode=FileDialogMode.Open,IsNativeProxy=true,Options=FileDialogOptions.ForceFileSystem};
        var session=new FileDialogSession(request);
        session.ReportSelection([new SelectionItem(file,false,7)]);
        Assert.Equal(new[]{file},session.PendingSelection);
        Assert.True(session.CanAccept);
        Assert.Equal(new[]{file},session.Accepted([file]).Paths);
    }

    [Fact]
    public void ShortcutOnlyClaimsExactWinEAndSuppressesItsRepeat()
    {
        var p=new WinExplorerShortcutPolicy();
        Assert.Equal(WinExplorerShortcutDecision.Pass,p.Process(0x41,true,false,WinExplorerShortcutModifiers.Windows));
        Assert.Equal(WinExplorerShortcutDecision.Pass,p.Process(0x45,true,true,WinExplorerShortcutModifiers.Windows));
        Assert.Equal(WinExplorerShortcutDecision.Pass,p.Process(0x45,true,false,WinExplorerShortcutModifiers.Windows|WinExplorerShortcutModifiers.Control));
        Assert.Equal(WinExplorerShortcutDecision.Pass,p.Process(0x45,false,false,WinExplorerShortcutModifiers.None));
        Assert.Equal(WinExplorerShortcutDecision.Launch,p.Process(0x45,true,false,WinExplorerShortcutModifiers.Windows));
        Assert.Equal(WinExplorerShortcutDecision.Suppress,p.Process(0x45,true,false,WinExplorerShortcutModifiers.Windows));
        Assert.Equal(WinExplorerShortcutDecision.Suppress,p.Process(0x45,false,false,WinExplorerShortcutModifiers.None));
        Assert.Equal(WinExplorerShortcutDecision.Pass,p.Process(0x45,true,false,WinExplorerShortcutModifiers.None));
    }

    [Fact]
    public void RestorePreservesOriginalValuesAndLaterExternalChanges()
    {
        using var temp=new TempRoot();
        using var registry=new TestRegistry();
        var root=registry.Root;
        const string keyPath=@"Software\Classes\Directory\shell\open\command";
        using(var old=root.CreateSubKey(keyPath))
        {
            old.SetValue("","previous %PATH%",RegistryValueKind.ExpandString);
            old.SetValue("DelegateExecute",new byte[]{1,2,3},RegistryValueKind.Binary);
        }
        var journal=Path.Combine(temp.Path,"shell.json");
        var context=Path.Combine(temp.Path,"context.json");
        var exe=Path.Combine(temp.Path,"FileFluss.exe");
        Assert.True(ShellRegistrationTransaction.Reconcile(root,journal,exe,true));
        Assert.True(ShellRegistrationTransaction.Reconcile(root,context,exe,true,contextOnly:true));
        using(var foreign=root.CreateSubKey(@"Software\Classes\Drive\shell\explore\command"))foreign.SetValue("","later manager");
        Assert.True(ShellRegistrationTransaction.Reconcile(root,journal,exe,false));
        using(var old=root.OpenSubKey(keyPath)!)
        {
            Assert.Equal(RegistryValueKind.ExpandString,old.GetValueKind(""));
            Assert.Equal("previous %PATH%",old.GetValue("",null,RegistryValueOptions.DoNotExpandEnvironmentNames));
            Assert.Equal(new byte[]{1,2,3},Assert.IsType<byte[]>(old.GetValue("DelegateExecute")));
        }
        using(var foreign=root.OpenSubKey(@"Software\Classes\Drive\shell\explore\command")!)Assert.Equal("later manager",foreign.GetValue(""));
        using(var verb=root.OpenSubKey(@"Software\Classes\Directory\shell\FileFluss.Open\command"))Assert.NotNull(verb);
        Assert.True(ShellRegistrationTransaction.Reconcile(root,context,exe,false,contextOnly:true));
        Assert.Null(root.OpenSubKey(@"Software\Classes\Directory\shell\FileFluss.Open"));
        Assert.False(File.Exists(journal));Assert.False(File.Exists(context));
    }

    [Fact]
    public void FailedRegistrationRollsBackPartiallyWrittenValues()
    {
        using var temp=new TempRoot();using var registry=new TestRegistry();
        using(var key=registry.Root.CreateSubKey(@"Software\Classes\Directory\shell"))key.SetValue("","previous");
        var journal=Path.Combine(temp.Path,"receipt.json");
        Assert.Throws<IOException>(()=>ShellRegistrationTransaction.Reconcile(registry.Root,journal,Path.Combine(temp.Path,"FileFluss.exe"),true,
            count=>{if(count==3)throw new IOException("test interruption");}));
        using(var key=registry.Root.OpenSubKey(@"Software\Classes\Directory\shell")!)Assert.Equal("previous",key.GetValue(""));
        Assert.Null(registry.Root.OpenSubKey(@"Software\Classes\Directory\shell\open"));
        Assert.False(File.Exists(journal));
    }

    private sealed class TempRoot:IDisposable
    {
        public string Path {get;}=Directory.CreateTempSubdirectory("ff-integration-test-").FullName;
        public void Dispose()=>Directory.Delete(Path,true);
    }
    private sealed class TestRegistry:IDisposable
    {
        private readonly string _name=@"Software\FileFlussTests\"+Guid.NewGuid().ToString("N");
        public RegistryKey Root{get;}
        public TestRegistry()=>Root=Registry.CurrentUser.CreateSubKey(_name);
        public void Dispose(){Root.Dispose();Registry.CurrentUser.DeleteSubKeyTree(_name,false);}
    }
}
