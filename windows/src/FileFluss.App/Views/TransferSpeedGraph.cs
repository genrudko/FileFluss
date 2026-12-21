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
        Brush accent=TryFindResource("SystemAccentColorBrush") as Brush??Brushes.DodgerBlue;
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
        var start=end-TimeSpan.FromSeconds(60);
        var g=new StreamGeometry();
        using(var c=g.Open()){
            bool first=true;
            foreach(var s in samples){
                if(s.Time<start)continue;
                double x=Math.Clamp((s.Time-start).TotalSeconds/60,0,1)*width;
                double y=chart.Bottom-Math.Clamp(s.BytesPerSecond/top,0,1)*chart.Height;
                if(first){c.BeginFigure(new Point(x,y),false,false);first=false;}else c.LineTo(new Point(x,y),true,false);
            }
        }
        dc.DrawGeometry(null,new Pen(accent,2),g);
        Label(ByteFormatter.FormatSpeed(top),8,chart.Top+4);Label("−60 s",0,chart.Bottom+3);Label(L("Now"),Math.Max(0,width-42),chart.Bottom+3);
    }
}
