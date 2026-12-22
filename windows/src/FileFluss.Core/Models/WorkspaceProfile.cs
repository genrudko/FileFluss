// FileFluss Windows fork — GPL-3.0-or-later.
using System.Text.Json;
using System.Text.Json.Serialization;
using FileFluss.Core.Settings;

namespace FileFluss.Core.Models;

/// <summary>Explicit export allowlist. No credentials, connection definitions, cache paths or
/// account tokens are serialized. Account IDs and paths are references, not sign-in material.</summary>
public sealed record WorkspaceProfile
{
    public const int FormatVersion=1;
    public const int MaxProfiles=64;
    public Guid Id {get;init;}=Guid.NewGuid();
    public string Name {get;init;}=string.Empty;
    public NavigationTabLayout Left {get;init;}=new();
    public NavigationTabLayout Right {get;init;}=new();
    public PanelSide ActiveSide {get;init;}
    public bool SinglePane {get;init;}
    public double LeftSidebarWidth {get;init;}=220;
    public double RightSidebarWidth {get;init;}=220;
    public bool UseRibbon {get;init;}=true;
    public bool RibbonCollapsed {get;init;}
    public bool ShowTree {get;init;}
    public bool ShowTreeCapacity {get;init;}=true;
    public bool ShowPreview {get;init;}
    public bool ShowDetails {get;init;}
    public double PreviewWidth {get;init;}=340;
    public double LeftPaneRatio {get;init;}=.5;
    public WindowPlacement? Placement {get;init;}

    private static double Bound(double value,double fallback,double min,double max)
        => double.IsFinite(value)?Math.Clamp(value,min,max):fallback;

    public WorkspaceProfile Normalize()
    {
        var fallback=NavigationTabState.At(PanelLocation.Local(string.Empty),SortField.Name,true,FileListViewMode.List,false);
        static NavigationTabLayout Clean(NavigationTabLayout? layout,NavigationTabState fallback)
        {
            var clean=(layout??new()).Normalize(fallback,_=>true);
            return clean with {Tabs=clean.Tabs.Select(t=>t.ForPersistence()).ToList()};
        }
        var placement=Placement is {} p && new[]{p.Left,p.Top,p.Width,p.Height}.All(double.IsFinite)
            ? p with {Width=Math.Clamp(p.Width,760,10000),Height=Math.Clamp(p.Height,420,10000)} : null;
        return this with {
            Id=Id==Guid.Empty?Guid.NewGuid():Id,Name=(Name??string.Empty).Trim()[..Math.Min((Name??string.Empty).Trim().Length,100)],
            Left=Clean(Left,fallback),Right=Clean(Right,fallback),
            ActiveSide=Enum.IsDefined(ActiveSide)?ActiveSide:PanelSide.Left,
            LeftSidebarWidth=Bound(LeftSidebarWidth,220,44,420),RightSidebarWidth=Bound(RightSidebarWidth,220,44,420),
            PreviewWidth=Bound(PreviewWidth,340,220,800),LeftPaneRatio=Bound(LeftPaneRatio,.5,.15,.85),Placement=placement
        };
    }

    private sealed record Envelope(int Version,WorkspaceProfile Workspace);
    private static readonly JsonSerializerOptions JsonOptions=new(){WriteIndented=true,MaxDepth=32,Converters={new JsonStringEnumConverter()}};
    public static string Export(WorkspaceProfile profile)=>JsonSerializer.Serialize(new Envelope(FormatVersion,profile.Normalize()),JsonOptions);
    public static WorkspaceProfile Import(string json)
    {
        if(json.Length>4*1024*1024)throw new InvalidDataException("Workspace exceeds 4 MiB.");
        var data=JsonSerializer.Deserialize<Envelope>(json,JsonOptions);
        if(data?.Version!=FormatVersion || data.Workspace is null || string.IsNullOrWhiteSpace(data.Workspace.Name))
            throw new InvalidDataException("Invalid workspace format.");
        return data.Workspace.Normalize() with {Id=Guid.NewGuid()};
    }
}
