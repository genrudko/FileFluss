using System.Windows.Controls;
using System.Windows.Media;
using FileFluss.App.Services;
using FileFluss.App.Tests.Support;
using FileFluss.App.Views;

namespace FileFluss.App.Tests;

public sealed class ShellMenuReconciliationTests
{
    private static NativeContextMenu.InlineItem Entry(uint id,string title,string? verb=null,nint submenu=0,nint parent=1,bool enabled=true,bool check=false)
        =>new(id,title,verb,enabled,check,false,submenu,(int)id,parent,null);

    [Fact]
    public void OwnerRussianMenuReconcilesTheSameOperationAcrossBothSources()
    {
        NativeContextMenu.InlineItem[] entries=[
            Entry(1,"Открыть с помощью",submenu:11),
            Entry(2,"Копировать как путь","copyaspath"),
            Entry(3,"Поделиться"),
            Entry(4,"Быстрая отправка"),
            Entry(5,"WinRAR",submenu:15),Entry(6,"WinRAR",submenu:16),
            Entry(7,"Переименовать с помощью PowerRename","rename"),
            Entry(8,"Переименовать с помощью PowerRename","PowerRename"),
            Entry(9,"7-Zip",submenu:19),
            Entry(10,"Редактировать в Notepad++"),
            Entry(11,"Добавить в избранное"),
            Entry(12,"Предоставить доступ к",submenu:22),
            Entry(13,"Извлечь все..."),
            Entry(14,"Создать ярлык","link"),
            Entry(15,"Extract Here with AeroFTP"),
            Entry(16,"Extract to Folder with AeroFTP...")];
        HashSet<ShellOperation> covered=[ShellOperation.OpenWith,ShellOperation.CopyPath,ShellOperation.Share,ShellOperation.QuickShare,ShellOperation.Rename];
        var nodes=ShellMenuPolicy.Reconcile(entries,covered,true);
        Assert.Equal(10,nodes.Count);
        Assert.DoesNotContain(nodes,n=>covered.Contains(ShellMenuPolicy.Operation(n.Preferred)));
        var rar=Assert.Single(nodes,n=>n.Title=="WinRAR");
        Assert.True(rar.IsGroup);Assert.Equal(2,rar.Entries.Length);
        Assert.Single(nodes,n=>ShellMenuPolicy.Operation(n.Preferred)==ShellOperation.PowerRename);
        Assert.Contains(nodes,n=>n.Title=="7-Zip");
        Assert.Contains(nodes,n=>n.Title=="Редактировать в Notepad++");
        Assert.Contains(nodes,n=>ShellMenuPolicy.Operation(n.Preferred)==ShellOperation.CreateLink);
        Assert.Equal(3,nodes.Count(n=>ShellMenuPolicy.IsArchiveAction(n.Preferred)));
    }

    [Fact]
    public void CoverageIsBasedOnActualEnabledOperationsNotTranslatedCaption()
    {
        Bench.OnSta(()=>{
            var share=new MenuItem{Header="Group"};
            share.Items.Add(ShellMenuPolicy.Mark(new MenuItem{Header="Something"},ShellOperation.Share));
            share.Items.Add(ShellMenuPolicy.Mark(new MenuItem{Header="Disabled",IsEnabled=false},ShellOperation.QuickShare));
            var coverage=ShellMenuPolicy.Coverage([share]);
            Assert.Contains(ShellOperation.Share,coverage);
            Assert.DoesNotContain(ShellOperation.QuickShare,coverage);
            var menu=ShellMenuPolicy.Reconcile([Entry(1,"Share"),Entry(2,"Quick Share"),Entry(3,"Open with",submenu:20)],coverage,true);
            Assert.Equal(2,menu.Count);
            Assert.Contains(menu,n=>n.Title=="Quick Share");
            Assert.Contains(menu,n=>n.Title=="Open with");
        });
    }

    [Fact]
    public void MergedArchiveBranchesPreserveUniqueActionsAndTargets()
    {
        var nodes=ShellMenuPolicy.Reconcile([
            Entry(1,"Extract Here","classicExtract",parent:10),
            Entry(2,"Extract Here","modernExtract",parent:11),
            Entry(3,"Extract to \"first\\\"",parent:10),
            Entry(4,"Extract to \"second\\\"",parent:11),
            Entry(5,"Test archive",parent:10),
            Entry(6,"Test archive",parent:11)],new HashSet<ShellOperation>(),false,"WinRAR");
        Assert.Equal(4,nodes.Count);
        Assert.Single(nodes,n=>n.Title=="Extract Here");
        Assert.False(nodes.Single(n=>n.Title=="Extract Here").IsGroup);
        Assert.Contains(nodes,n=>n.Title=="Extract to \"first\\\"");
        Assert.Contains(nodes,n=>n.Title=="Extract to \"second\\\"");
    }

    [Fact]
    public void AmbiguousEqualCaptionsNeverDiscardDistinctRegisteredCommands()
    {
        var nodes=ShellMenuPolicy.Reconcile([
            Entry(1,"Vendor utility","first",parent:10),
            Entry(2,"Vendor utility","second",parent:11),
            Entry(3,"Vendor utility","first",parent:12),
            Entry(4,"Vendor utility",parent:13),
            Entry(5,"Vendor utility",parent:14)],new HashSet<ShellOperation>(),true);
        var group=Assert.Single(nodes);
        Assert.True(group.IsGroup);
        Assert.Equal(4,group.Entries.Length);
        Assert.Equal(new uint[]{1,2,4,5},group.Entries.Select(x=>x.Id).ToArray());
    }

    [Theory]
    [InlineData("Open with","openwith",ShellOperation.OpenWith)]
    [InlineData("Открыть с помощью",null,ShellOperation.OpenWith)]
    [InlineData("Copier en tant que chemin",null,ShellOperation.CopyPath)]
    [InlineData("复制为路径",null,ShellOperation.CopyPath)]
    [InlineData("Быстрая отправка",null,ShellOperation.QuickShare)]
    [InlineData("Переименовать с помощью PowerRename","rename",ShellOperation.PowerRename)]
    [InlineData("Copy","copyToVault",ShellOperation.None)]
    [InlineData("Create shortcut","link",ShellOperation.CreateLink)]
    [InlineData("Uninstall Quick Share",null,ShellOperation.None)]
    [InlineData("Restore previous versions",null,ShellOperation.RestorePrevious)]
    public void SemanticAliasesRetainDistinctActions(string title,string? verb,ShellOperation expected)
        =>Assert.Equal(expected,ShellMenuPolicy.Operation(Entry(1,title,verb)));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SelectedRowsAndTabsHaveOpaqueReadableIndependentColors(bool dark)
    {
        var colors=ThemeBrushes.SelectionColors(dark);
        Assert.Equal((byte)255,colors.Active.A);
        Assert.Equal((byte)255,colors.Inactive.A);
        Assert.NotEqual(colors.Active,colors.Inactive);
        Assert.True(Contrast(colors.Active,colors.Text)>=4.5);
        Assert.True(Contrast(colors.Inactive,colors.Text)>=4.5);
        Assert.True(Contrast(colors.Active,colors.ActiveBorder)>=2.0);
    }

    private static double Contrast(Color a,Color b)
    {
        static double Linear(byte v){double c=v/255.0;return c<=.04045?c/12.92:Math.Pow((c+.055)/1.055,2.4);}
        static double Luminance(Color c)=>.2126*Linear(c.R)+.7152*Linear(c.G)+.0722*Linear(c.B);
        double x=Luminance(a),y=Luminance(b);
        return (Math.Max(x,y)+.05)/(Math.Min(x,y)+.05);
    }
}
