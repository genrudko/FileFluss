// FileFluss Windows fork — GPL-3.0-or-later.
using System.Windows;
using System.Windows.Controls;

namespace FileFluss.App.Views;

/// <summary>Natural content widths at every window size; no proportional stretching of command groups. Horizontal scrolling remains available, never squeeze labels.</summary>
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
        double left=0;
        foreach(UIElement child in InternalChildren)
        {
            double width=child.DesiredSize.Width;
            child.Arrange(new Rect(left,0,width,finalSize.Height));left+=width;
        }
        return finalSize;
    }
}
