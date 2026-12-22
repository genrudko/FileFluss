// FileFluss Windows fork — GPL-3.0-or-later.
using System.Windows;
using System.Windows.Controls;

namespace FileFluss.App.Views;

/// <summary>Natural minimum widths at small sizes, useful space distributed across command
/// groups on wider displays. Horizontal scrolling remains available, never squeeze labels.</summary>
internal sealed class RibbonGroupStrip : Panel
{
    protected override Size MeasureOverride(Size availableSize)
    {
        double width=0,height=0;
        foreach(UIElement child in InternalChildren)
        {
            child.Measure(new Size(double.PositiveInfinity,availableSize.Height));
            width+=child.DesiredSize.Width;height=Math.Max(height,child.DesiredSize.Height);
        }
        return new Size(width,height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double desired=InternalChildren.Cast<UIElement>().Sum(c=>c.DesiredSize.Width);
        double scale=desired<=0?1:Math.Clamp(finalSize.Width/desired,1,1.8);
        double left=0;
        foreach(UIElement child in InternalChildren)
        {
            double width=child.DesiredSize.Width*scale;
            child.Arrange(new Rect(left,0,width,finalSize.Height));left+=width;
        }
        return finalSize;
    }
}
