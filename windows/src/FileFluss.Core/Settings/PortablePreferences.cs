using System.Text.Json;
using System.Text.Json.Serialization;
using FileFluss.Core.Commands;
using FileFluss.Core.Models;
namespace FileFluss.Core.Settings;

/// <summary>Versioned allowlist. No credentials, account descriptors, local paths, command
/// strings, search history, vault keys or DPAPI data can enter this document.</summary>
public sealed record PortablePreferences
{
    public int Version {get;init;}=1;
    public bool UseRibbon {get;init;}=true;
    public bool RibbonCollapsed {get;init;}
    public bool ShowFolderTree {get;init;}
    public bool ShowTreeCapacity {get;init;}=true;
    public bool ShowPreviewPane {get;init;}
    public bool ShowDetailsPane {get;init;}
    public bool SinglePaneMode {get;init;}
    public bool ShowHiddenFiles {get;init;}
    public bool HideFileExtensions {get;init;}
    public bool ShowStatusBar {get;init;}=true;
    public bool NameAutoResize {get;init;}=true;
    public double PreviewPaneWidth {get;init;}=340;
    public double LeftPaneRatio {get;init;}=.5;
    public double LeftSidebarWidth {get;init;}=220;
    public double RightSidebarWidth {get;init;}=220;
    public AppLanguage Language {get;init;}
    public FileListRowSize RowSize {get;init;}=FileListRowSize.Medium;
    public FileListViewMode LeftViewMode {get;init;}
    public FileListViewMode RightViewMode {get;init;}
    public List<FileListColumn> LocalColumns {get;init;}=[];
    public List<FileListColumn> CloudColumns {get;init;}=[];
    public Dictionary<string,double> ColumnWidths {get;init;}=[];
    public List<KeyboardCommand> QuickAccessCommands {get;init;}=[];
    public List<string>? NavigationQuickCommands {get;init;}
    public bool NavigationQuickLabels {get;init;}
    public List<FileTag> CustomTags {get;init;}=[];
    public static PortablePreferences Capture(AppSettings s)=>new(){
        UseRibbon=s.UseRibbon,RibbonCollapsed=s.RibbonCollapsed,ShowFolderTree=s.ShowFolderTree,ShowTreeCapacity=s.ShowTreeCapacity,ShowPreviewPane=s.ShowPreviewPane,
        ShowDetailsPane=s.ShowDetailsPane,SinglePaneMode=s.SinglePaneMode,ShowHiddenFiles=s.ShowHiddenFiles,HideFileExtensions=s.HideFileExtensions,ShowStatusBar=s.ShowStatusBar,
        NameAutoResize=s.NameAutoResize,PreviewPaneWidth=s.PreviewPaneWidth,LeftPaneRatio=s.LeftPaneRatio,LeftSidebarWidth=s.LeftSidebarWidth,RightSidebarWidth=s.RightSidebarWidth,Language=s.Language,
        RowSize=s.RowSize,LeftViewMode=s.LeftViewMode,RightViewMode=s.RightViewMode,LocalColumns=[..s.LocalColumns],CloudColumns=[..s.CloudColumns],
        ColumnWidths=new(s.ColumnWidths),QuickAccessCommands=[..s.QuickAccessCommands],NavigationQuickCommands=NavigationQuickToolbar.Normalize(s.NavigationQuickCommands),NavigationQuickLabels=s.NavigationQuickLabels,CustomTags=[..s.CustomTags]
    };
    public static IReadOnlyList<FileTag> NormalizeTags(IEnumerable<FileTag>? tags)
        =>(tags??[]).Where(t=>t is not null&&!string.IsNullOrWhiteSpace(t.Name)&&t.Name.Length<=64&&!t.Name.Any(char.IsControl)&&Enum.IsDefined(t.Color))
        .Select(t=>new FileTag(t.Name.Trim(),t.Color)).Where(t=>!FileTags.Standard.Any(s=>s.Name.Equals(t.Name,StringComparison.OrdinalIgnoreCase)))
        .DistinctBy(t=>t.Name,StringComparer.OrdinalIgnoreCase).Take(100).ToList();
    private static double Width(double n,double fallback,double min,double max)=>double.IsFinite(n)?Math.Clamp(n,min,max):fallback;
    public void Apply(AppSettings s)
    {
        if(Version!=1)throw new FormatException("Unsupported preferences version.");
        s.UseRibbon=UseRibbon;s.RibbonCollapsed=RibbonCollapsed;s.ShowFolderTree=ShowFolderTree;s.ShowTreeCapacity=ShowTreeCapacity;s.ShowPreviewPane=ShowPreviewPane;s.ShowDetailsPane=ShowDetailsPane;
        s.SinglePaneMode=SinglePaneMode;s.ShowHiddenFiles=ShowHiddenFiles;s.HideFileExtensions=HideFileExtensions;s.ShowStatusBar=ShowStatusBar;s.NameAutoResize=NameAutoResize;
        s.PreviewPaneWidth=Width(PreviewPaneWidth,340,220,800);s.LeftPaneRatio=Width(LeftPaneRatio,.5,.15,.85);s.LeftSidebarWidth=Width(LeftSidebarWidth,220,44,480);s.RightSidebarWidth=Width(RightSidebarWidth,220,44,480);
        if(Enum.IsDefined(Language))s.Language=Language;if(Enum.IsDefined(RowSize))s.RowSize=RowSize;
        if(Enum.IsDefined(LeftViewMode))s.LeftViewMode=LeftViewMode;if(Enum.IsDefined(RightViewMode))s.RightViewMode=RightViewMode;
        s.LocalColumns=NormalizeColumns(LocalColumns);s.CloudColumns=NormalizeColumns(CloudColumns);
        s.ColumnWidths=(ColumnWidths??[]).Where(x=>x.Key.Length<=100&&double.IsFinite(x.Value)).Take(128).ToDictionary(x=>x.Key,x=>Width(x.Value,120,40,1200));
        s.NavigationQuickCommands=NavigationQuickCommands;s.NavigationQuickLabels=NavigationQuickLabels;
        s.QuickAccessCommands=(QuickAccessCommands??[]).Where(Enum.IsDefined).Distinct().Take(8).ToList();s.CustomTags=NormalizeTags(CustomTags).ToList();
    }
    private static List<FileListColumn> NormalizeColumns(IEnumerable<FileListColumn>? columns)
    {
        var list=(columns??[]).Where(Enum.IsDefined).Distinct().ToList();
        return list.Count==0?[..FileListColumns.Defaults]:list;
    }
    private static JsonSerializerOptions Options()=>new(){WriteIndented=true,MaxDepth=20,Converters={new JsonStringEnumConverter()}};
    public string Export()=>JsonSerializer.Serialize(this,Options());
    public static PortablePreferences Import(string json)
    {
        if(json.Length>1024*1024)throw new FormatException("Preferences exceed 1 MiB.");
        var doc=JsonSerializer.Deserialize<PortablePreferences>(json,Options())??throw new FormatException("Invalid preferences.");
        if(doc.Version!=1)throw new FormatException("Unsupported preferences version.");
        return doc;
    }
}
