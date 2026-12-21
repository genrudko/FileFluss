// FileFluss Windows fork — GPL-3.0-or-later.
using System.Windows;
using System.Windows.Media;
using FileFluss.Core.Formatting;
using FileFluss.Core.Transfers;
using static FileFluss.Core.Localization;
namespace FileFluss.App.Views;

internal sealed class TransferSpeedGraph(TransferProgress transfer):FrameworkElement
{
    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        double width=ActualWidth,height=ActualHeight;
        if(width<100||height<50)return;
        Brush accent=TryFindResource("StorageCapacityFillBrush") as Brush??Brushes.DodgerBlue;
        Brush text=TryFindResource("TextFillColorSecondaryBrush") as Brush??SystemColors.ControlTextBrush;
        Brush line=TryFindResource("DividerStrokeColorDefaultBrush") as Brush??SystemColors.ControlDarkBrush;
        var samples=transfer.SpeedHistory;
        double max=samples.Count==0?0:samples.Max(s=>s.BytesPerSecond);
        var chart=new Rect(0,20,width,height-39);
        dc.DrawRectangle(null,new Pen(line,1),chart);
        var dpi=VisualTreeHelper.GetDpi(this).PixelsPerDip;
        void Label(string value,double x,double y){dc.DrawText(new FormattedText(value,Culture,FlowDirection.LeftToRight,new Typeface("Segoe UI"),11,text,dpi),new Point(x,y));}
        Label(L("Measured transfer speed"),0,0);
        if(samples.Count<2||max<=0){Label(L("No measured speed yet"),10,chart.Y+10);return;}
        double top=Math.Max(1024,Math.Ceiling(max/1024)*1024);
        var end=samples[^1].Time;
        var seconds=Math.Clamp((end-samples[0].Time).TotalSeconds,5,60);
        var start=end-TimeSpan.FromSeconds(seconds);
        var points=samples.Where(s=>s.Time>=start).Select(s=>new Point(
            Math.Clamp((s.Time-start).TotalSeconds/seconds,0,1)*width,
            chart.Bottom-Math.Clamp(s.BytesPerSecond/top,0,1)*chart.Height)).ToList();
        if(points.Count<2)return;
        var grid=new Pen(line,.8);
        for(int i=1;i<4;i++){double y=chart.Top+chart.Height*i/4;dc.DrawLine(grid,new Point(0,y),new Point(width,y));}
        var area=new StreamGeometry();
        using(var c=area.Open()){
            c.BeginFigure(new Point(points[0].X,chart.Bottom),true,true);
            foreach(var point in points)c.LineTo(point,true,false);
            c.LineTo(new Point(points[^1].X,chart.Bottom),true,false);
        }
        var fill=accent.CloneCurrentValue();fill.Opacity=.16;
        dc.DrawGeometry(fill,null,area);
        var stroke=new StreamGeometry();
        using(var c=stroke.Open()){
            c.BeginFigure(points[0],false,false);
            foreach(var point in points.Skip(1))c.LineTo(point,true,false);
        }
        dc.DrawGeometry(null,new Pen(accent,1.8),stroke);
        Label(ByteFormatter.FormatSpeed(top),8,chart.Top+4);
        Label("−"+ByteFormatter.FormatDuration(TimeSpan.FromSeconds(seconds)),0,chart.Bottom+3);
        Label(L("Now"),Math.Max(0,width-42),chart.Bottom+3);
    }
}
