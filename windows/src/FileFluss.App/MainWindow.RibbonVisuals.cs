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
    internal static UIElement RibbonIcon(string key,double size)
    {
        var art=Services.RibbonIconCatalog.Get(key,size>=30);
        var path=new System.Windows.Shapes.Path{
            Data=art.Shape,Stretch=Stretch.None,IsHitTestVisible=false
        };
        // Same palette in every theme; restrained semantic accents instead of
        // a low-contrast Windows accent on all primary commands.
        path.SetResourceReference(System.Windows.Shapes.Path.FillProperty,art.Tone switch{
            "accent"=>"StorageCapacityFillBrush",
            "danger"=>"DangerBrush",
            _=>"TextFillColorPrimaryBrush"
        });
        return new Viewbox{Width=size,Height=size,Stretch=Stretch.Uniform,IsHitTestVisible=false,
            Child=new Canvas{Width=art.Size,Height=art.Size,Children={path},IsHitTestVisible=false}};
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
