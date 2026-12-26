using System.Globalization;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace G7Pro;

internal sealed class Colorset
{
    internal PitPalette Palette { get; }
    internal bool Light => Palette.Light;
    internal Brush Canvas { get; }
    internal Brush Panel { get; }
    internal Brush Recess { get; }
    internal Brush Edge { get; }
    internal Brush Ink { get; }
    internal Brush Muted { get; }
    internal Brush Accent { get; }
    internal Brush Solid { get; }
    internal Brush SelectedInk { get; }
    internal Brush Ready { get; }
    internal Brush Good { get; }
    internal Brush Bad { get; }
    internal Brush Warm { get; }

    internal Colorset(Preferences prefs)
    {
        Palette = PitPalette.Resolve(prefs);
        Canvas = Brush(Palette.Canvas);
        Panel = Brush(Palette.Panel);
        Recess = Brush(Palette.Recess);
        Edge = Brush(Palette.Edge);
        Ink = Brush(Palette.Ink);
        Muted = Brush(Palette.Muted);
        Accent = Brush(Palette.Accent);
        Solid = Brush(Palette.Solid);
        SelectedInk = Brush(Palette.SelectedInk);
        Ready = Brush(Palette.Ready);
        Good = Brush(Palette.Good);
        Bad = Brush(Palette.Bad);
        Warm = Brush(Palette.Warm);
    }

    internal static SolidColorBrush Brush(string hex)
    {
        var value = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        value.Freeze();
        return value;
    }
}

internal sealed class CutPanel : System.Windows.Controls.Decorator
{
    internal Brush Fill { get; init; }
    internal Brush Line { get; init; }
    internal Brush Highlight { get; init; }
    internal double Cut { get; init; } = 0;
    internal Thickness Inset { get; init; }

    protected override Size MeasureOverride(Size size)
    {
        if (Child is null) return default;
        Child.Measure(new Size(Math.Max(0, size.Width - Inset.Left - Inset.Right),
            Math.Max(0, size.Height - Inset.Top - Inset.Bottom)));
        return new Size(Child.DesiredSize.Width + Inset.Left + Inset.Right,
            Child.DesiredSize.Height + Inset.Top + Inset.Bottom);
    }

    protected override Size ArrangeOverride(Size size)
    {
        Child?.Arrange(new Rect(Inset.Left, Inset.Top, Math.Max(0, size.Width - Inset.Left - Inset.Right),
            Math.Max(0, size.Height - Inset.Top - Inset.Bottom)));
        return size;
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth - 0.5, h = ActualHeight - 0.5;
        if (w < 1 || h < 1) return;
        if (Cut <= 0)
        {
            var surface=new Rect(.5,.5,w-.5,h-.5);
            dc.DrawRoundedRectangle(CockpitPolish.Finish(Fill), Line==null ? null : new Pen(Line,1), surface,12,12);
            if (!SystemParameters.HighContrast && w>28 && h>8)
                dc.DrawLine(new Pen(CockpitPolish.Rim(Fill),1),new Point(13,2),new Point(w-12,2));
            if(Highlight is not null && w>35)
                dc.DrawLine(new Pen(Highlight,2){StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round},new Point(16,1.5),new Point(Math.Min(w-15,83),1.5));
            return;
        }
        double cut = Math.Min(Cut, Math.Min(w, h) / 2);
        var geometry = new StreamGeometry();
        using (var path = geometry.Open())
        {
            path.BeginFigure(new Point(0.5, 0.5), true, true);
            path.PolyLineTo([new Point(w - cut, 0.5), new Point(w, 0.5 + cut), new Point(w, h), new Point(0.5, h)], true, false);
        }
        dc.DrawGeometry(CockpitPolish.Finish(Fill), Line is null ? null : new Pen(Line, 1), geometry);
        if (Highlight is not null)
            dc.DrawLine(new Pen(Highlight, 2), new Point(0.5, 1), new Point(Math.Min(w - cut, 82), 1));
    }
}

internal sealed class Gauge : FrameworkElement
{
    private readonly Colorset colors;
    private readonly RotateTransform wheelPose = new(0, 304, 304);
    private readonly RotateTransform markerPose = new(0, 304, 304);
    private readonly DrawingGroup telemetryArc = new();
    // Optional measured-motion detail retained separately from the exact dial.
    private readonly DrawingGroup movementDetail = new();
    private readonly GeometryDrawing movementGlow,movementCore,steerSheen;
    private bool hasMotionAnchor;
    private double lastMotionAngle, motionAnchor;
    private int motionDirection;
    private long motionAt;
    private int motionHead=int.MinValue,motionTail=int.MinValue;
    internal bool MotionDetailVisible => movementDetail.Opacity>0;
    internal double MotionDetailExtent => motionHead==int.MinValue||motionTail==int.MinValue?0:Math.Abs(motionHead-motionTail)/4d;
    private DrawingGroup dial;
    private bool dialHighContrast;
    private readonly GeometryDrawing arcBroad, arcCore;
    private bool arcAvailable, arcLive;
    private int arcStep;
    internal bool SignalAvailable => arcAvailable;
    internal bool SignalLive => arcLive;
    internal int SignalArcStep => arcStep;
    private double degrees;
    private int range = 900;
    internal double Angle
    {
        get => degrees;
        set
        {
            degrees = value;
            wheelPose.Angle = value % 360;
            markerPose.Angle = Math.Clamp(value / (range / 2.0), -1, 1) * 120;
            UpdateArc();
        }
    }
    internal int Range
    {
        get => range;
        set { if (range == value) return; range = value; ClearMotionDetail(); Angle = degrees; InvalidateVisual(); }
    }
    internal Gauge(Colorset palette)
    {
        colors=palette;
        Pen pen(double thickness,byte alpha)
        {
            var p=new Pen(CockpitPolish.Tint(colors.Accent,alpha),thickness){StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round};
            p.Freeze();return p;
        }
        arcBroad=new GeometryDrawing(null,pen(9,32),Geometry.Empty);
        arcCore=new GeometryDrawing(null,pen(3.4,220),Geometry.Empty);
        telemetryArc.Children.Add(arcBroad);telemetryArc.Children.Add(arcCore);
        telemetryArc.Opacity=0;
        movementGlow=new GeometryDrawing(null,pen(8,58),Geometry.Empty);
        movementCore=new GeometryDrawing(null,pen(3.8,190),Geometry.Empty);
        var soft=new Pen(CockpitPolish.Tint(colors.Ready,54),11){StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round};
        soft.Freeze();
        steerSheen=new GeometryDrawing(null,soft,Geometry.Empty);
        movementDetail.Children.Add(steerSheen);movementDetail.Children.Add(movementGlow);movementDetail.Children.Add(movementCore);
        movementDetail.Opacity=0;
    }
    internal void Signal(bool available,bool live)
    {
        bool actualLive=available&&live;
        if(!available)ClearMotionDetail();
        if(arcAvailable==available&&arcLive==actualLive)return;
        arcAvailable=available;arcLive=actualLive;
        telemetryArc.Opacity=available&&!SystemParameters.HighContrast?(actualLive?1:.46):0;
        UpdateArc();
    }
    private void UpdateArc()
    {
        // The exact wheel and marker transforms remain untouched. Quantization is
        // for the decorative arc only, so it can reuse a retained drawing.
        int step=arcAvailable&&double.IsFinite(markerPose.Angle)?(int)Math.Round(markerPose.Angle*2):0;
        if(step==arcStep)return;
        arcStep=step;
        if(step==0){arcBroad.Geometry=arcCore.Geometry=Geometry.Empty;return;}
        var path=new StreamGeometry();
        double extent=step/2d;
        using(var g=path.Open())
        {
            g.BeginFigure(PointAt(286,0),false,false);
            g.ArcTo(PointAt(286,extent),new Size(286,286),0,false,
                extent>0?SweepDirection.Clockwise:SweepDirection.Counterclockwise,true,false);
        }
        path.Freeze();arcBroad.Geometry=arcCore.Geometry=path;
    }
    internal void ClearMotionDetail()
    {
        if(movementDetail.Opacity!=0)movementDetail.Opacity=0;
        hasMotionAnchor=false;motionDirection=0;motionAt=0;
        motionHead=motionTail=int.MinValue;
    }

    // Display-only. The trail endpoints lie between actual prior/current
    // measured poses, clipped to 10 degrees (2.5 scale ticks). Neither the
    // wheel, pointer, output nor numeric pose is delayed or interpolated.
    internal void ShowMotionDetail(bool enabled,double measured,long now)
    {
        if(!enabled||!double.IsFinite(measured)||!arcAvailable||SystemParameters.HighContrast)
        { ClearMotionDetail();return; }
        double next=Math.Clamp(measured/(range/2.0),-1,1)*120;
        if(!hasMotionAnchor)
        {
            lastMotionAngle=motionAnchor=next;hasMotionAnchor=true;motionAt=now;
            return;
        }
        double delta=next-lastMotionAngle;
        if(Math.Abs(delta)<.125)
        {
            // No free-running animation when pose stops changing. Any retained
            // decoration is extinguished on the next ordinary visual refresh.
            if(now-motionAt>=Stopwatch.Frequency/9)
            {
                movementDetail.Opacity=0;
                motionAnchor=lastMotionAngle=next;
                motionDirection=0;
            }
            return;
        }
        int direction=Math.Sign(delta);
        if(direction!=motionDirection||now-motionAt>=Stopwatch.Frequency/9)
            motionAnchor=lastMotionAngle;
        // The anchor never goes beyond the measured segment. Saturated or
        // reversed motion cannot send a fictitious sweep around the far side.
        motionAnchor=direction>0?Math.Max(motionAnchor,next-10):Math.Min(motionAnchor,next+10);
        motionDirection=direction;motionAt=now;lastMotionAngle=next;
        // Quantize the decoration only. Inward rounding ensures it is bounded
        // within the actual measured turn. The exact cursor remains untouched.
        int head=direction>0?(int)Math.Floor(next*4):(int)Math.Ceiling(next*4);
        int tail=direction>0?(int)Math.Ceiling(motionAnchor*4):(int)Math.Floor(motionAnchor*4);
        if(direction*(head-tail)<=0)
        {
            movementDetail.Opacity=0;
            motionHead=motionTail=int.MinValue;
            return;
        }
        if(head!=motionHead||tail!=motionTail)
        {
            motionHead=head;motionTail=tail;
            movementGlow.Geometry=movementCore.Geometry=MotionArc(286,tail/4d,head/4d);
            // Directional brushed-metal sheen at the groove just inside the
            // fixed scale, not a viewport/camera shift or a rotating light rig.
            steerSheen.Geometry=MotionArc(253,Math.Max(-120,head/4d-14),Math.Min(120,head/4d+14));
        }
        movementDetail.Opacity=1;
    }

    private static Geometry MotionArc(double radius,double from,double to)
    {
        if(from==to)return Geometry.Empty;
        var path=new StreamGeometry();
        using(var c=path.Open())
        {
            c.BeginFigure(PointAt(radius,from),false,false);
            c.ArcTo(PointAt(radius,to),new Size(radius,radius),0,false,
                to>from?SweepDirection.Clockwise:SweepDirection.Counterclockwise,true,false);
        }
        path.Freeze();return path;
    }

    private static Point PointAt(double radius, double angle)
    {
        double rad = angle * Math.PI / 180;
        return new Point(304 + Math.Sin(rad) * radius, 304 - Math.Cos(rad) * radius);
    }

    private static readonly Geometry PointerBlade = CreatePointerBlade();
    private static Geometry CreatePointerBlade()
    {
        var blade = Geometry.Parse("M304,13 L311,23 L307,36 L304,43 L301,36 L297,23 Z");
        blade.Freeze();
        return blade;
    }

    private static Geometry ScaleArc(double radius)
    {
        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            ctx.BeginFigure(PointAt(radius, -120), false, false);
            ctx.ArcTo(PointAt(radius, 120), new Size(radius, radius), 0, true,
                SweepDirection.Clockwise, true, false);
        }
        geometry.Freeze();
        return geometry;
    }

    // One retained, resolution-independent dial face. Input only moves the two
    // existing transforms and short live arc; none of these static marks repaint.
    private DrawingGroup DialFace(bool highContrast)
    {
        if (dial != null && highContrast == dialHighContrast) return dial;
        dialHighContrast = highContrast;
        var face = new DrawingGroup();
        using (var d = face.Open())
        {
            if (!highContrast)
            {
                // A soft contact shadow, not a solid black oval under the wheel.
                var shadow = new RadialGradientBrush(Color.FromArgb(colors.Light ? (byte)73 : (byte)111, 0, 0, 0),
                    Colors.Transparent);
                d.DrawEllipse(shadow, null, new Point(304, 511), 207, 19);

                // Machined recess carries the scale; the thin outer groove stays
                // neutral so the crimson (or selected livery) only tracks steering.
                // Two fine machined faces inside the existing 608x608 dial.
                // Discrete bevels and engraved index marks remain cached.
                d.DrawGeometry(null, new Pen(CockpitPolish.Tint(colors.Recess, 242), 27), ScaleArc(273));
                d.DrawGeometry(null, new Pen(CockpitPolish.Finish(colors.Edge), 2.8), ScaleArc(284.5));
                d.DrawGeometry(null, new Pen(CockpitPolish.Tint(colors.Ink, 65), 1), ScaleArc(287));
                d.DrawGeometry(null, new Pen(CockpitPolish.Tint(colors.Muted, 54), 1.6), ScaleArc(257.5));
                foreach(int index in new[]{-100,-60,-20,20,60,100})
                    d.DrawLine(new Pen(CockpitPolish.Tint(colors.Ready,77),1.4),
                        PointAt(286,index),PointAt(289,index));
            }
            var minor = new Pen(highContrast ? colors.Muted : CockpitPolish.Tint(colors.Muted, 138), 1.25);
            var major = new Pen(colors.Muted, 2.0);
            var datum = new Pen(highContrast ? colors.Ink : CockpitPolish.Tint(colors.Ink, 224), 2.5);
            for (int angle = -120; angle <= 120; angle += 4)
            {
                bool graduation = angle % 20 == 0;
                double inner = angle == 0 ? 260 : graduation ? 264 : 272;
                d.DrawLine(angle == 0 ? datum : graduation ? major : minor,
                    PointAt(inner, angle), PointAt(280, angle));
                if(angle==0&&!highContrast)
                {
                    d.DrawLine(new Pen(colors.Ready,2),PointAt(251,-1.3),PointAt(256,-1.3));
                    d.DrawLine(new Pen(colors.Ready,2),PointAt(251,1.3),PointAt(256,1.3));
                }
            }
            if (highContrast) d.DrawGeometry(null, new Pen(colors.Edge, 1), ScaleArc(280));
        }
        face.Freeze();
        return dial = face;
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (ActualWidth <= 0 || ActualHeight <= 0) return;
        dc.PushTransform(new ScaleTransform(ActualWidth / 608, ActualHeight / 608));
        dc.DrawDrawing(DialFace(SystemParameters.HighContrast));
        dc.DrawDrawing(telemetryArc);
        dc.PushTransform(wheelPose);
        dc.DrawDrawing(WheelArtwork.For(colors.Palette));
        dc.Pop();
        if(!SystemParameters.HighContrast)dc.DrawDrawing(movementDetail);
        dc.PushTransform(markerPose);
        // A tapered blade reads cleanly against the thin etched scale even at the
        // smallest dashboard size; its tip lands on the exact (unquantized) pose.
        dc.DrawGeometry(colors.Accent, null, PointerBlade);
        if(!SystemParameters.HighContrast)
            dc.DrawLine(new Pen(colors.Ink,1.6),new Point(304,22),new Point(304,37));
        dc.Pop();
        foreach (int factor in new[] { -5, -3, 3, 5 })
        {
            int value = Range * factor / 10;
            Digits(dc, value.ToString("+0;-0") + "°", factor * 24, colors.Muted);
        }
        dc.Pop();
    }

    private void Digits(DrawingContext dc, string value, int angle, Brush color)
    {
        Point at = PointAt(angle == 0 ? 292 : 301, angle);
        var t = new FormattedText(value, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface("Bahnschrift"), 15, color, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        dc.DrawText(t, new Point(at.X - t.Width / 2, at.Y - t.Height / 2));
    }
}

internal sealed class Segments(Colorset colors, bool brake) : FrameworkElement
{
    internal byte Value { get; set; }
    private readonly Brush signal = brake ? colors.Bad : colors.Good;
    private readonly Brush illuminated = CockpitPolish.PedalFill(brake ? colors.Bad : colors.Good);
    private readonly Brush unlit = CockpitPolish.Finish(colors.Recess);
    private readonly Pen segmentEdge = SegmentPen(colors.Edge);
    private Geometry track;
    private Size trackSize;
    private readonly Rect[] cells = new Rect[20];

    private static Pen SegmentPen(Brush edge)
    {
        var pen = new Pen(edge, .75);
        pen.Freeze();
        return pen;
    }

    private Geometry Track(Size size)
    {
        if (track != null && trackSize == size) return track;
        var result = new GeometryGroup();
        double cell = size.Width / cells.Length;
        for (int i = 0; i < cells.Length; i++)
        {
            // Fine quarter divisions make both pedals readable at a glance;
            // independent of pedal value, including zero and shortened windows.
            double x = i * cell + .5;
            double gap = Math.Min(cell * .42, (i + 1) % 5 == 0 && i < 19 ? 3.8 : 2.2);
            double width = Math.Max(.1, cell - gap);
            var box = cells[i] = new Rect(x, .5, width, size.Height - 1);
            double radius = Math.Min(1.5, Math.Min(box.Width, box.Height) / 2);
            result.Children.Add(new RectangleGeometry(box, radius, radius));
        }
        result.Freeze();
        trackSize = size;
        return track = result;
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (ActualWidth <= 60 || ActualHeight <= 1) return;
        bool highContrast = SystemParameters.HighContrast;
        var shape = Track(RenderSize);
        dc.DrawGeometry(highContrast ? colors.Recess : unlit, segmentEdge, shape);
        if (Value == 0) return;
        Brush active = highContrast ? signal : illuminated;
        if (Value == 255) { dc.DrawGeometry(active, null, shape); return; }

        // Clip the same frozen strip instead of painting up to 20 cells every
        // input update. End position is fractional, derived from the exact byte.
        double level = Value * cells.Length / 255.0;
        int index = (int)level;
        var fraction = cells[index];
        double end = fraction.X + fraction.Width * (level - index);
        var clip = new RectangleGeometry(new Rect(0, 0, end, ActualHeight));
        clip.Freeze();
        dc.PushClip(clip);
        dc.DrawGeometry(active, null, shape);
        dc.Pop();
    }
}

internal sealed class Plot(Colorset colors, bool curve) : FrameworkElement
{
    internal void Recolor(Colorset palette)
    {
        colors = palette;
        InvalidateVisual();
    }
    private readonly Queue<(double Angle, double Pulse)> samples = new();
    internal GameProfile Profile { get; set; } = Profiles.Forza;

    internal void Add(double angle, double pulse)
    {
        samples.Enqueue((angle, pulse));
        while (samples.Count > 150) samples.Dequeue();
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        var area = new Rect(0, 0, ActualWidth, ActualHeight);
        if (area.Width < 2 || area.Height < 2) return;
        dc.DrawRectangle(colors.Recess, new Pen(colors.Edge, 1), area);
        for (int x = 1; x < 10; x++) GridLine(dc, x * area.Width / 10, 0, x * area.Width / 10, area.Height);
        for (int y = 1; y < 4; y++) GridLine(dc, 0, y * area.Height / 4, area.Width, y * area.Height / 4);
        if (curve)
        {
            double width = area.Width * (2 * Profile.Deadzone / Profile.Range);
            dc.PushOpacity(0.18);
            dc.DrawRectangle(colors.Accent, null, new Rect((area.Width - width) / 2, 0, width, area.Height));
            dc.Pop();
            Curve(dc, 100, i => area.Height * (1 - Profile.Output((i / 99.0 - 0.5) * Profile.Range)) / 2, colors.Accent);
            return;
        }
        var values = samples.ToArray();
        Curve(dc, values.Length, i => area.Height * (0.25 - Math.Clamp(values[i].Angle / 900, -0.24, 0.24)), colors.Accent);
        Curve(dc, values.Length, i => area.Height * (0.88 - Math.Clamp(values[i].Pulse, 0, 1) * 0.33), colors.Good);
    }

    private void GridLine(DrawingContext dc, double x1, double y1, double x2, double y2) =>
        dc.DrawLine(new Pen(colors.Edge, 1), new Point(x1, y1), new Point(x2, y2));

    private void Curve(DrawingContext dc, int n, Func<int, double> y, Brush color)
    {
        if (n < 2) return;
        var line = new StreamGeometry();
        using (var path = line.Open())
        {
            path.BeginFigure(new Point(0, y(0)), false, false);
            for (int index = 1; index < n; index++) path.LineTo(new Point(index * ActualWidth / (n - 1), y(index)), true, false);
        }
        dc.DrawGeometry(null, new Pen(color, 1.6), line);
    }
}
