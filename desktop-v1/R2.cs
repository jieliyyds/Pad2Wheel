using System.Globalization;
using System.Diagnostics;
using System.Windows.Media.Animation;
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
            Brush contour=Line==null?null:SystemParameters.HighContrast?Line:CockpitPolish.Tint(Line,167);
            dc.DrawRoundedRectangle(CockpitPolish.Finish(Fill), contour==null?null:new Pen(contour,1),surface,17,17);
            if(Highlight is not null && w>70)
                dc.DrawLine(new Pen(Highlight,2.0){StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round},
                    new Point(24,1.7),new Point(Math.Min(w-24,77),1.7));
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

// Original 15:42 mechanical instrument with the independent current wheel gate.
// The fixed 240-degree scale represents the configured real range, never a
// second angle source. The original Angle, arc step, and availability contract
// remain unchanged for all telemetry consumers and regression tests.
internal sealed class Gauge : FrameworkElement
{
    private readonly Colorset colors;
    private readonly RotateTransform entityPose=new(0,304,304);
    private readonly TransformGroup entityTransform=new();
    private readonly DrawingGroup entityDrawing=new();
    private bool observedWheel,previousStage4,readyInStage,wheelPresented;
    private int previousCenterEpoch,revealStarts,clockGeneration;
    private int? pendingRevealEpoch;
    private long pendingRevealAt;
    private static readonly DependencyProperty RevealPhaseProperty=DependencyProperty.Register(
        "RevealPhase",typeof(double),typeof(Gauge),
        new FrameworkPropertyMetadata(1d,FrameworkPropertyMetadataOptions.AffectsRender));
    internal double RevealPhase=>Math.Clamp((double)GetValue(RevealPhaseProperty),0,1);
    internal bool WheelPresented=>wheelPresented;
    internal bool WheelRevealInFlight=>wheelPresented&&RevealPhase<1;
    internal int WheelRevealStarts=>revealStarts;
    internal double EntityAngle=>entityPose.Angle;
    internal Point EntityPoint(Point point)=>entityTransform.Transform(point);
    private readonly RotateTransform markerPose=new(0,304,304);
    private readonly DrawingGroup telemetryArc=new(),movementDetail=new();
    private readonly GeometryDrawing arcBroad,arcCore,motionTrail,motionGlow,motionEcho,motionDiffusion,motionEdge;
    private DrawingGroup dial,standbyMark;
    private readonly DrawingGroup contactShadow=new();
    private double standbyMarkDpi;
    private bool dialHighContrast,arcAvailable,arcLive,mappedScale;
    private int arcStep;
    private double degrees;
    private int range=900;
    private double lastPose,anchor,motionLevel;
    private int direction,lastHead=int.MinValue,lastTail=int.MinValue;
    private long motionAt;
    private bool hasAnchor;
    internal bool SignalAvailable=>arcAvailable;
    internal bool SignalLive=>arcLive;
    internal int SignalArcStep=>arcStep;
    internal bool MotionDetailVisible=>movementDetail.Opacity>0;
    internal double MotionDetailExtent=>lastHead==int.MinValue||lastTail==int.MinValue?0:Math.Abs(lastHead-lastTail)/4d;
    internal double Angle
    {
        get=>degrees;
        set
        {
            degrees=value;
            markerPose.Angle=Math.Clamp(value/(range/2.0),-1,1)*120;
            UpdateArc();
        }
    }
    internal int Range
    {
        get=>range;
        set{if(range==value)return;range=value;ClearMotionDetail();Angle=degrees;InvalidateVisual();}
    }
    private static Pen Stroke(Brush brush,double width,byte alpha=255)
    {
        var p=new Pen(alpha==255?brush:CockpitPolish.Tint(brush,alpha),width)
        {StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round};
        p.Freeze();return p;
    }
    internal Gauge(Colorset palette)
    {
        colors=palette;
        // Uniform visual size only; the raw angle still drives the same
        // unmodified centered rotation. Reveal and body share this one transform.
        var bodySize=new ScaleTransform(PitMetrics.WheelVisualScale,PitMetrics.WheelVisualScale,304,304);
        bodySize.Freeze();
        entityTransform.Children.Add(bodySize);entityTransform.Children.Add(entityPose);
        entityDrawing.Transform=entityTransform;
        entityDrawing.Children.Add(WheelArtwork.For(colors.Palette));
        // The contact shadow is a separate, fixed drawing only presented with
        // an accepted physical wheel. No empty-state silhouette remains.
        using(var shadowDrawing=contactShadow.Open())
        {
            var shadow=new RadialGradientBrush(Color.FromArgb(colors.Light?(byte)73:(byte)111,0,0,0),Colors.Transparent);
            shadowDrawing.DrawEllipse(shadow,null,new Point(304,511),207*PitMetrics.WheelVisualScale,19);
        }
        contactShadow.Freeze();
        Unloaded+=(_,_)=>{pendingRevealEpoch=null;FinishWheelReveal();};
        var accent=((SolidColorBrush)colors.Accent).Color;
        var ink=((SolidColorBrush)colors.Ink).Color;
        var gradient=new LinearGradientBrush(CockpitPolish.Mix(accent,ink,.36),accent,36);
        gradient.GradientStops.Insert(1,new GradientStop(CockpitPolish.Mix(accent,ink,.18),.56));
        gradient.Freeze();
        arcBroad=new GeometryDrawing(null,Stroke(colors.Accent,9,32),Geometry.Empty);
        arcCore=new GeometryDrawing(null,Stroke(colors.Accent,3.4,220),Geometry.Empty);
        motionGlow=new GeometryDrawing(null,Stroke(colors.Accent,12,45),Geometry.Empty);
        motionTrail=new GeometryDrawing(null,Stroke(gradient,4.0),Geometry.Empty);
        motionEcho=new GeometryDrawing(null,Stroke(colors.Ready,1.8,96),Geometry.Empty);
        motionDiffusion=new GeometryDrawing(null,Stroke(colors.Accent,9,22),Geometry.Empty);
        // A tiny directional edge highlight shares the already-measured tail.
        // It is not a second heading marker and has no independent clock.
        motionEdge=new GeometryDrawing(null,Stroke(colors.Accent,2.1,210),Geometry.Empty);
        telemetryArc.Children.Add(arcBroad);telemetryArc.Children.Add(arcCore);telemetryArc.Opacity=0;
        // Fixed-size optical bloom follows the EXACT existing cursor transform,
        // not another animated or extrapolated marker. All materials are cached.
        var optical=new RadialGradientBrush(Color.FromArgb(158,accent.R,accent.G,accent.B),
            Color.FromArgb(0,accent.R,accent.G,accent.B));
        optical.GradientStops.Insert(1,new GradientStop(Color.FromArgb(80,accent.R,accent.G,accent.B),.38));
        optical.Freeze();
        var cursorGlow=new DrawingGroup{Transform=markerPose};
        var disc=new EllipseGeometry(PointAt(273,0),13,13);disc.Freeze();
        cursorGlow.Children.Add(new GeometryDrawing(optical,null,disc));
        movementDetail.Children.Add(motionDiffusion);movementDetail.Children.Add(motionEcho);
        movementDetail.Children.Add(motionGlow);movementDetail.Children.Add(motionTrail);movementDetail.Children.Add(motionEdge);movementDetail.Children.Add(cursorGlow);
        movementDetail.Opacity=0;
    }
    // Pure view gate. The caller supplies the existing real calibration
    // predicate. Stage/epoch are only used to detect one genuine entry edge;
    // neither may independently authorize the wheel.
    internal void ShowWheel(Telemetry input,bool confirmed,bool canAnimate,bool mayQueue,long now)
    {
        bool stage4=input.Running&&input.Stage==4;
        bool rising=observedWheel&&!previousStage4&&stage4&&input.CenterEpoch!=previousCenterEpoch;
        observedWheel=true;previousStage4=stage4;previousCenterEpoch=input.CenterEpoch;
        bool valid=stage4&&confirmed&&input.Preview is null&&double.IsFinite(input.Angle);
        if(!valid)
        {
            if(!stage4)readyInStage=false;
            pendingRevealEpoch=null;
            FinishWheelReveal();
            if(wheelPresented){wheelPresented=false;InvalidateVisual();}
            return;
        }
        // Always assign the raw true angle, not DisplayAngle/preview, not the
        // fixed-scale marker, not a smoothed or single-turn compressed number.
        if(entityPose.Angle!=input.Angle)entityPose.Angle=input.Angle;
        if(!wheelPresented){wheelPresented=true;InvalidateVisual();}
        if(!readyInStage)
        {
            readyInStage=true;
            if(rising&&mayQueue){pendingRevealEpoch=input.CenterEpoch;pendingRevealAt=now;}
        }
        if(!mayQueue)
        {
            pendingRevealEpoch=null;FinishWheelReveal();
            return;
        }
        if(pendingRevealEpoch is int epoch)
        {
            if(epoch!=input.CenterEpoch||now-pendingRevealAt>Stopwatch.Frequency*2)
                pendingRevealEpoch=null;
            else if(canAnimate)
            {
                pendingRevealEpoch=null;
                PlayWheelReveal();
            }
        }
        // An inactive/minimized pane cannot keep an active rendering clock.
        if(!canAnimate)FinishWheelReveal();
    }
    internal void FinishWheelReveal()
    {
        if(!DependencyPropertyHelper.GetValueSource(this,RevealPhaseProperty).IsAnimated&&RevealPhase>=1)return;
        clockGeneration++;
        BeginAnimation(RevealPhaseProperty,null);
        SetValue(RevealPhaseProperty,1d);
    }
    private void PlayWheelReveal()
    {
        FinishWheelReveal();int generation=++clockGeneration;revealStarts++;
        var clock=new DoubleAnimation(0,1,TimeSpan.FromMilliseconds(880)){FillBehavior=FillBehavior.Stop};
        clock.Completed+=(_,_)=>{if(generation==clockGeneration)FinishWheelReveal();};
        BeginAnimation(RevealPhaseProperty,clock,HandoffBehavior.SnapshotAndReplace);
    }
    // Explicit synthetic-frame sampling by the isolated WPF verifier only.
    internal void VerificationWheelPhase(double p)
    {
        FinishWheelReveal();
        if(wheelPresented)SetValue(RevealPhaseProperty,Math.Clamp(p,0,1));
    }
    // Official mapped steering is a unitless proportion. It has a separate
    // fixed percent scale and never supplies entityPose or a physical degree.
    internal void ShowMapped(double? ratio,bool live)
    {
        if(!mappedScale){mappedScale=true;InvalidateVisual();}
        pendingRevealEpoch=null;FinishWheelReveal();if(wheelPresented){wheelPresented=false;InvalidateVisual();}
        double? value=ratio is double p&&double.IsFinite(p)&&Math.Abs(p)<=1?p:null;
        markerPose.Angle=value.GetValueOrDefault()*120;
        Signal(value.HasValue,live);UpdateArc();
    }
    internal bool MappedScale=>mappedScale;
    internal void ClearMappedScale(){if(mappedScale){mappedScale=false;Signal(false,false);Angle=degrees;InvalidateVisual();}}
    internal void Signal(bool available,bool live)
    {
        bool actual=available&&live;
        if(!available)ClearMotionDetail();
        if(arcAvailable==available&&arcLive==actual)return;
        arcAvailable=available;arcLive=actual;
        telemetryArc.Opacity=available&&!SystemParameters.HighContrast?(actual?1:.46):0;
        UpdateArc();InvalidateVisual();
    }
    private void UpdateArc()
    {
        int step=arcAvailable&&double.IsFinite(markerPose.Angle)?(int)Math.Round(markerPose.Angle*2):0;
        if(step==arcStep)return;
        arcStep=step;arcBroad.Geometry=arcCore.Geometry=step==0?Geometry.Empty:Arc(281.5,0,step/2d);
    }
    internal void ClearMotionDetail()
    {
        if(movementDetail.Opacity!=0)movementDetail.Opacity=0;
        hasAnchor=false;direction=0;motionAt=0;motionLevel=0;lastHead=lastTail=int.MinValue;
    }
    // Pure presentation derived from consecutive actual measurements. At most
    // 10° on the fixed scale, not 10° of invented wheel angle or inertia.
    internal void ShowMotionDetail(bool enabled,double measured,long now)
    {
        if(!enabled||!arcAvailable||!double.IsFinite(measured)||SystemParameters.HighContrast)
        {ClearMotionDetail();return;}
        double next=Math.Clamp(measured/(range/2.0),-1,1)*120;
        if(!hasAnchor){anchor=lastPose=next;hasAnchor=true;motionAt=now;return;}
        double delta=next-lastPose;
        if(Math.Abs(delta)<.125)
        {
            // Real repeated poses fade the existing optical layer, never
            // advance it. No timer or animation clock survives a quiet pose.
            double age=Math.Max(0,(now-motionAt)/(Stopwatch.Frequency/9.0));
            if(age>=1)
            {movementDetail.Opacity=0;motionLevel=0;anchor=lastPose=next;direction=0;}
            else if(movementDetail.Opacity>0)
                movementDetail.Opacity=motionLevel*(1-age)*(1-age);
            return;
        }
        // Compare two actual observed poses against their presentation time.
        // Only light intensity changes; no displayed speed or angle is invented.
        double elapsed=Math.Max(1d/120,(now-motionAt)/(double)Stopwatch.Frequency);
        double energy=Math.Clamp(Math.Abs(delta)/(elapsed*105),0,1);
        motionLevel=.60+.40*energy;
        int sign=Math.Sign(delta);
        if(sign!=direction||now-motionAt>=Stopwatch.Frequency/9)anchor=lastPose;
        anchor=sign>0?Math.Max(anchor,next-10):Math.Min(anchor,next+10);
        direction=sign;lastPose=next;motionAt=now;
        int h=sign>0?(int)Math.Floor(next*4):(int)Math.Ceiling(next*4);
        int t=sign>0?(int)Math.Ceiling(anchor*4):(int)Math.Floor(anchor*4);
        if(sign*(h-t)<=0){movementDetail.Opacity=0;lastHead=lastTail=int.MinValue;return;}
        if(h!=lastHead||t!=lastTail)
        {
            lastHead=h;lastTail=t;
            motionTrail.Geometry=motionGlow.Geometry=Arc(278.5,t/4d,h/4d);
            // Both optical layers span that same proven measured interval.
            motionEcho.Geometry=Arc(253,t/4d,h/4d);
            motionDiffusion.Geometry=Arc(264,t/4d,h/4d);
            double edgeStart=sign>0?Math.Max(t/4d,h/4d-3.0):Math.Min(t/4d,h/4d+3.0);
            motionEdge.Geometry=Arc(285,edgeStart,h/4d);
        }
        movementDetail.Opacity=motionLevel;
    }
    internal static Point PointAt(double radius,double angle)
    {
        double rad=angle*Math.PI/180;
        return new Point(304+Math.Sin(rad)*radius,304-Math.Cos(rad)*radius);
    }
    internal static Geometry Arc(double radius,double from,double to)
    {
        if(from==to)return Geometry.Empty;
        var g=new StreamGeometry();
        using(var p=g.Open())
        {
            p.BeginFigure(PointAt(radius,from),false,false);
            double extent=to-from;
            int count=Math.Max(1,(int)Math.Ceiling(Math.Abs(extent)/170));
            for(int i=1;i<=count;i++)
                p.ArcTo(PointAt(radius,from+extent*i/count),new Size(radius,radius),0,false,
                    extent>0?SweepDirection.Clockwise:SweepDirection.Counterclockwise,true,false);
        }
        g.Freeze();return g;
    }
    private static readonly Geometry PointerBlade = CreatePointerBlade();
    private static Geometry CreatePointerBlade()
    {
        var blade = Geometry.Parse("M304,18 L311,28 L307,41 L304,48 L301,41 L297,28 Z");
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

    private DrawingGroup DialFace(bool highContrast)
    {
        if (dial != null && highContrast == dialHighContrast) return dial;
        dialHighContrast = highContrast;
        var face = new DrawingGroup();
        using (var d = face.Open())
        {
            if (!highContrast)
            {
                // Machined recess carries the scale; the thin outer groove stays
                // neutral so the crimson (or selected livery) only tracks steering.
                // Two fine machined faces inside the existing 608x608 dial.
                // Discrete bevels and engraved index marks remain cached.
                d.DrawGeometry(null, new Pen(CockpitPolish.Tint(colors.Recess, 242), 27), ScaleArc(272.5));
                d.DrawGeometry(null, new Pen(CockpitPolish.Finish(colors.Edge), 2.8), ScaleArc(284));
                d.DrawGeometry(null, new Pen(CockpitPolish.Tint(colors.Ink, 65), 1), ScaleArc(285.5));
                d.DrawGeometry(null, new Pen(CockpitPolish.Tint(colors.Muted, 54), 1.6), ScaleArc(257.5));
                foreach(int index in new[]{-100,-60,-20,20,60,100})
                    d.DrawLine(new Pen(CockpitPolish.Tint(colors.Ready,77),1.4),
                        PointAt(282.5,index),PointAt(285,index));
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

    protected override void OnRender(DrawingContext d)
    {
        if(ActualWidth<=0||ActualHeight<=0)return;
        d.PushTransform(new ScaleTransform(ActualWidth/608,ActualHeight/608));
        bool hc=SystemParameters.HighContrast;
        d.DrawDrawing(DialFace(hc));
        d.DrawDrawing(telemetryArc);
        if(!hc)
        {
            // Latest short actual-angle sheen, toned to the old fine machined
            // scale. It has neither separate motion nor fabricated angle.
            d.PushOpacity(.48);d.DrawDrawing(movementDetail);d.Pop();
        }
        if(wheelPresented)
        {
            double phase=RevealPhase;
            // Only a successful calibration authorizes this one entity. Its
            // existing 880ms finite assembly starts with the actual wheel's
            // alpha-mask particles. Keep the opaque wheel exactly as shipped
            // after a short late crossfade, never interpolate its raw pose.
            double alpha=phase>=1?1:Math.Clamp((phase-.32)/.48,0,1);
            alpha=alpha*alpha*(3-2*alpha);
            if(alpha>0)
            {
                d.PushOpacity(alpha);
                if(!hc)d.DrawDrawing(contactShadow);
                d.DrawDrawing(entityDrawing);d.Pop();
            }
            if(phase<1&&!hc)
            {
                d.PushTransform(entityTransform);WheelArtwork.Reveal(d,colors.Palette,phase);d.Pop();
            }
        }
        else if(mappedScale)TextAt(d,"P2W   /   MAPPED INPUT",15,colors.Muted,new Point(304,200),"Segoe UI");
        else d.DrawDrawing(StandbyMark()); // No bitmap, ghost rim, or shadow.
        if(arcAvailable)
        {
            d.PushTransform(markerPose);
            d.DrawGeometry(colors.Accent,null,PointerBlade);
            if(!hc)d.DrawLine(new Pen(colors.Ink,1.6),new Point(304,27),new Point(304,42));
            d.Pop();
        }
        // On loss the fixed engraved zero datum remains but there is no
        // moving red cursor, stale pose, or fabricated measured value.
        foreach(int factor in new[]{-5,-3,3,5})
            TextAt(d,mappedScale?(factor*20).ToString("+0;-0")+"%":(Range*factor/10).ToString("+0;-0")+"°",15,colors.Muted,PointAt(301,factor*24),"Bahnschrift");
        d.Pop();
    }
    private DrawingGroup StandbyMark()
    {
        // The existing centered real numeric readout and caption are WPF
        // TextBlocks, not replicated here. This fixed instrument wordmark is
        // independent of angle, connectivity, animation mode and output.
        double dpi=VisualTreeHelper.GetDpi(this).PixelsPerDip;
        if(standbyMark!=null&&standbyMarkDpi==dpi)return standbyMark;
        var mark=new DrawingGroup();
        using(var d=mark.Open())TextAt(d,"P2W   /   STEERING",15,colors.Muted,new Point(304,200),"Segoe UI");
        mark.Freeze();standbyMarkDpi=dpi;return standbyMark=mark;
    }
    private void TextAt(DrawingContext d,string value,double size,Brush ink,Point at,string family)
    {
        var t=new FormattedText(value,CultureInfo.InvariantCulture,FlowDirection.LeftToRight,
            new Typeface(family),size,ink,VisualTreeHelper.GetDpi(this).PixelsPerDip);
        d.DrawText(t,new Point(at.X-t.Width/2,at.Y-t.Height/2));
    }
}

// Continuous, two-dimensional force meter. The exact byte remains the model;
// it is never rounded into cells, and there is no fake rib or embossed pedal.
internal sealed class Segments(Colorset colors,bool brake):FrameworkElement
{
    internal byte Value {get;set;}
    private readonly Brush signal=brake?colors.Bad:colors.Good;
    private readonly Brush fill=CockpitPolish.PedalFill(brake?colors.Bad:colors.Good);
    private readonly Pen edge=new(colors.Edge,.8);
    private Geometry track;
    private Size trackSize;
    private Geometry Track(Size size)
    {
        if(track!=null&&trackSize==size)return track;
        var rect=new Rect(.5,.5,Math.Max(.1,size.Width-1),Math.Max(.1,size.Height-1));
        double radius=Math.Min(rect.Width,rect.Height)/2;
        var result=new RectangleGeometry(rect,radius,radius);result.Freeze();
        trackSize=size;return track=result;
    }
    protected override void OnRender(DrawingContext d)
    {
        if(ActualWidth<=2||ActualHeight<=1)return;
        var shape=Track(RenderSize);
        d.DrawGeometry(colors.Recess,edge,shape);
        if(Value==0)return;
        var paint=SystemParameters.HighContrast?signal:fill;
        if(Value==255){d.DrawGeometry(paint,null,shape);return;}
        var clip=new RectangleGeometry(new Rect(0,0,.5+(ActualWidth-1)*(Value/255d),ActualHeight));clip.Freeze();
        d.PushClip(clip);d.DrawGeometry(paint,null,shape);d.Pop();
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
    internal bool MappedCurve {get;set;}
    internal double MappedDeadzone {get;set;}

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
            double mappedCenter=Math.Clamp(MappedDeadzone,0,.12);
            double width = area.Width * (MappedCurve?mappedCenter:2 * Profile.Deadzone / Profile.Range);
            dc.PushOpacity(0.18);
            dc.DrawRectangle(colors.Accent, null, new Rect((area.Width - width) / 2, 0, width, area.Height));
            dc.Pop();
            if(MappedCurve)Curve(dc,100,i=>
            {
                double raw=i/99.0*2-1;
                double mapped=Math.CopySign(Math.Clamp((Math.Abs(raw)-mappedCenter)/(1-mappedCenter),0,1),raw);
                return area.Height*(1-Profile.OutputMapped(mapped))/2;
            },colors.Accent);
            else Curve(dc, 100, i => area.Height * (1 - Profile.Output((i / 99.0 - 0.5) * Profile.Range)) / 2, colors.Accent);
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
