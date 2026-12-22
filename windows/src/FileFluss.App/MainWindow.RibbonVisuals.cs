// FileFluss Windows fork — GPL-3.0-or-later.
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Automation;
using System.Windows.Media;
using System.Windows.Shapes;
using static FileFluss.Core.Localization;

namespace FileFluss.App;

/// <summary>Resolution-independent ribbon icons; no dependency on an installed icon font.</summary>
public partial class MainWindow
{
    private sealed record RibbonVisual(string Label,string Key,bool Menu=false);
    private static string RibbonGeometry(string key)=>key switch{
        "CopyFiles" or "Duplicate" => "M8,3 H19 V16 H8 Z M5,8 H2 V21 H14 V19",
        "CutFiles" => "M5,17 A3,3 0 1 1 11,17 A3,3 0 1 1 5,17 M15,17 A3,3 0 1 1 21,17 A3,3 0 1 1 15,17 M8,14 L20,3 M16,14 L4,3",
        "PasteFiles" => "M8,4 H4 V21 H20 V4 H16 M8,2 H16 V7 H8 Z M8,12 H16 M8,16 H16",
        "CopyPath" => "M9,7 L12,4 A5,5 0 0 1 19,11 L16,14 M15,17 L12,20 A5,5 0 0 1 5,13 L8,10 M8,16 L16,8",
        "CopyToOtherPanel" or "MoveToOtherPanel" => "M2,5 H10 L13,8 H21 V20 H2 Z M8,12 H17 M13,9 L17,12 L13,16",
        "Rename" or "Batch rename" => "M3,5 H15 M3,5 V19 H15 M19,5 V19 M16,5 H22 M16,19 H22 M3,12 H15",
        "DeleteToTrash" => "M3,6 H21 M8,6 V3 H16 V6 M6,6 L7,21 H17 L18,6 M10,10 V17 M14,10 V17",
        "New" or "NewFolder" => "M2,5 H10 L13,8 H21 V20 H2 Z M12,11 V17 M9,14 H15",
        "NewTab" => "M2,5 H9 L12,9 H22 V21 H2 Z M13,12 V18 M10,15 H16",
        "SelectAll" => "M3,3 H21 V21 H3 Z M7,12 L10,15 L17,8",
        "DeselectAll" => "M3,3 H21 V21 H3 Z",
        "InvertSelection" => "M3,3 H21 V21 H3 Z M3,14 L14,3 M3,21 L21,3 M10,21 L21,10",
        "GetInfo" or "Read extended properties" or "Details pane" => "M12,2 A10,10 0 1 1 11.99,2 Z M12,10 V18 M11,6 H13",
        "QuickLook" => "M2,12 Q12,0 22,12 Q12,24 2,12 Z M12,8 A4,4 0 1 1 11.99,8 Z",
        "View" => "M3,3 H10 V10 H3 Z M14,3 H21 V10 H14 Z M3,14 H10 V21 H3 Z M14,14 H21 V21 H14 Z",
        "Choose columns…" => "M2,4 H22 V20 H2 Z M8,4 V20 M16,4 V20 M2,8 H22",
        "Sort By" => "M5,3 V21 M2,6 L5,3 L8,6 M11,5 H21 M11,10 H18 M11,15 H15",
        "Group by" => "M3,3 H11 V9 H3 Z M6,9 V18 H12 M12,14 H21 V21 H12 Z M14,3 H21 V9 H14",
        "ToggleHiddenFiles" or "File extensions" => "M2,12 Q12,0 22,12 Q12,24 2,12 Z M4,21 L20,3",
        "Preview pane" or "Single Pane" or "SwapPanels" => "M2,3 H22 V21 H2 Z M14,3 V21 M5,8 H11 M5,12 H11 M5,16 H11",
        "Folder tree" => "M3,3 H9 V7 H3 Z M5,7 V19 H11 M5,12 H11 M11,9 H21 V15 H11 Z M11,17 H21 V22 H11 Z",
        "Workspaces" => "M2,4 H16 V14 H2 Z M8,14 V20 H22 V10 H16",
        "RefreshActive" or "RefreshAll" or "SyncPanels" => "M20,9 A8,8 0 0 0 6,5 L3,9 M3,3 V9 H9 M4,15 A8,8 0 0 0 18,19 L21,15 M15,15 H21 V21",
        "Add Cloud Account…" or "Cloud Accounts" => "M5,18 A5,5 0 0 1 5,8 A7,7 0 0 1 19,8 A5,5 0 0 1 19,18 Z M12,9 V15 M9,12 H15",
        "CompareFolders" => "M3,4 H10 V20 H3 Z M14,4 H21 V20 H14 Z M7,12 H17 M14,9 L17,12 L14,15",
        "TargetToSource" or "OpenDirectory" => "M2,5 H10 L13,8 H22 V20 H2 Z M7,14 H17 M13,10 L17,14 L13,18",
        "IndexCurrentSource" => "M3,4 H21 V20 H3 Z M3,9 H21 M7,13 H17 M7,16 H15",
        "Share" or "Share Link…" or "Windows sharing" or "Quick Share" => "M5,12 A3,3 0 1 1 4.99,12 M18,4 A3,3 0 1 1 17.99,4 M18,20 A3,3 0 1 1 17.99,20 M8,13 L15,18 M8,11 L15,6",
        "Email" => "M2,5 H22 V19 H2 Z M2,5 L12,13 L22,5",
        "Windows commands" or "OpenSettings" or "Explorer integration" => "M12,3 V6 M12,18 V21 M3,12 H6 M18,12 H21 M5,5 L8,8 M16,16 L19,19 M19,5 L16,8 M8,16 L5,19 M12,6 A6,6 0 1 1 11.99,6 Z",
        "Transfer center" => "M3,7 H21 M17,3 L21,7 L17,11 M21,17 H3 M7,13 L3,17 L7,21",
        "OpenSearch" or "Advanced search" or "Find Duplicates…" => "M10,3 A7,7 0 1 1 9.99,3 Z M15,15 L21,21",
        "QuickFilter" => "M2,4 H22 L15,12 V20 L9,17 V12 Z",
        "Storage Analysis…" => "M12,3 A9,9 0 1 0 21,12 H12 Z M14,2 V10 H22 A8,8 0 0 0 14,2",
        "OpenInTerminal" => "M2,4 H22 V20 H2 Z M5,8 L10,12 L5,16 M12,16 H18",
        "Operation history" => "M12,3 A9,9 0 1 1 3,12 M3,5 V12 H10 M12,7 V12 L16,15",
        "Export preferences" => "M4,12 V21 H20 V12 M12,2 V16 M7,7 L12,2 L17,7",
        "Import preferences" => "M4,12 V21 H20 V12 M12,2 V16 M7,11 L12,16 L17,11",
        "Manage custom tags" => "M2,3 H13 L22,12 L12,22 L2,12 Z M7,7 A1,1 0 1 1 6.99,7 Z",
        _ => "M4,4 H20 V20 H4 Z M8,8 H16 M8,12 H16 M8,16 H14"
    };
    private static UIElement RibbonIcon(string key,double size)
    {
        var path=new System.Windows.Shapes.Path{
            Data=Geometry.Parse(RibbonGeometry(key)),StrokeThickness=1.8,StrokeLineJoin=PenLineJoin.Round,
            StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round,
            Stretch=Stretch.Uniform,Width=size-4,Height=size-4,HorizontalAlignment=HorizontalAlignment.Center,
            VerticalAlignment=VerticalAlignment.Center,IsHitTestVisible=false
        };
        path.SetResourceReference(System.Windows.Shapes.Path.StrokeProperty,key=="DeleteToTrash"?"DangerBrush":size>=30?"AccentTextBrush":"TextFillColorPrimaryBrush");
        return new Grid{Width=size,Height=size,Children={path},IsHitTestVisible=false};
    }
    private void DecorateRibbonAction(ButtonBase button,bool large)
    {
        if(button.Tag is not RibbonVisual visual)return;
        var panel=new StackPanel{Orientation=large?Orientation.Vertical:Orientation.Horizontal,
            VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=large?HorizontalAlignment.Center:HorizontalAlignment.Left};
        var icon=RibbonIcon(visual.Key,large?32:20);
        panel.Children.Add(icon);
        var label=new TextBlock{Text=visual.Label+(large&&visual.Menu?" ▾":""),FontSize=large?12.5:13,TextWrapping=large?TextWrapping.Wrap:TextWrapping.NoWrap,
            TextAlignment=large?TextAlignment.Center:TextAlignment.Left,VerticalAlignment=VerticalAlignment.Center,
            Margin=large?new Thickness(0,2,0,0):new Thickness(6,0,0,0)};
        if(large)label.MaxWidth=128;
        panel.Children.Add(label);
        if(visual.Menu&&!large)panel.Children.Add(new TextBlock{Text="⌄",FontSize=11,Opacity=.8,
            HorizontalAlignment=HorizontalAlignment.Center,Margin=large?new Thickness(0,-2,0,0):new Thickness(4,0,0,0)});
        button.Content=panel;
        button.Height=large?68:32;button.MinWidth=large?104:0;button.Padding=large?new Thickness(5,1,5,1):new Thickness(6,1,6,1);button.Margin=new Thickness(1,0,1,0);
        button.HorizontalContentAlignment=large?HorizontalAlignment.Center:HorizontalAlignment.Left;
        AutomationProperties.SetName(button,visual.Label);
    }
}
