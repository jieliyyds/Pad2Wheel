using System.Windows;
using System.Windows.Media;

namespace G7Pro;

internal sealed class PitRoad(Colorset colors) : FrameworkElement
{
    private readonly RoadMotion pose = new();
    private readonly Pen line = Stroke(colors.Muted, .19, 1);
    private readonly Pen cross = Stroke(colors.Muted, .12, 1);
    private readonly Pen rail = Stroke(colors.Accent, .67, 1.4);
    private readonly Pen trail = Stroke(colors.Accent, .95, 2.8);

    private static Pen Stroke(Brush paint, double opacity, double thickness)
    {
        var brush = paint.Clone();
        brush.Opacity = opacity;
        var pen = new Pen(brush, thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        pen.Freeze();
        return pen;
    }

    internal void Sample(double? angle, bool live, bool animate)
    {
        if (pose.Sample(angle, live, animate, System.Diagnostics.Stopwatch.GetTimestamp(), System.Diagnostics.Stopwatch.Frequency))
            InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (ActualWidth < 1 || ActualHeight < 1) return;
        dc.PushClip(new RectangleGeometry(new Rect(RenderSize)));
        double middle=ActualWidth/2;
        // A quiet negative-space horizontal wing, rather than a perspective
        // road or imitation of a physical cockpit. The angle only bends the
        // peripheral guides by a small amount outside the central readout.
        Point At(int side,double t,int lane)=>new(
            middle+side*(ActualWidth*(.245+.24*t)),
            ActualHeight*(.54+.24*t*t)+lane*14+pose.Bend*24*t*side);
        for(int side=-1;side<=1;side+=2)
        {
            for(int lane=-1;lane<=1;lane++)
            {
                var shape=new StreamGeometry();
                using(var c=shape.Open())
                {
                    c.BeginFigure(At(side,0,lane),false,false);
                    for(int i=1;i<=16;i++)c.LineTo(At(side,i/16d,lane),true,true);
                }
                shape.Freeze();dc.DrawGeometry(null,lane==0?line:cross,shape);
                if(lane==0&&pose.Intensity>0)
                {
                    dc.PushOpacity(pose.Intensity*.5);
                    dc.DrawGeometry(null,rail,shape);
                    if(pose.Trails)
                    {
                        double end=.15+.85*(pose.Phase%1);
                        dc.DrawLine(trail,At(side,Math.Max(0,end-.18),0),At(side,end,0));
                    }
                    dc.Pop();
                }
            }
        }
        dc.Pop();
    }
}
