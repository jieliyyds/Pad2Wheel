using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace G7Pro;

// Native WPF decoration only. One finite clock per accent, no frame subscriptions,
// background threads, extra hit targets, duplicate content or geometry changes.
// The template instantiates this type; all effect orchestration is internal.
public sealed class MotionInk : FrameworkElement
{
    internal enum Scene { None, Hint, Scan, Link, Center, Live, Receipt }
    private static readonly DependencyProperty PhaseProperty = DependencyProperty.Register(
        "Phase", typeof(double), typeof(MotionInk),
        new FrameworkPropertyMetadata(1d, FrameworkPropertyMetadataOptions.AffectsRender));
    private Scene scene;
    private Color hue;
    private string hintMode = MotionLook.Off;
    private int generation;
    internal double Phase => Math.Clamp((double)GetValue(PhaseProperty),0,1);
    internal Scene CurrentScene => scene;
    internal int Starts { get; private set; }
    internal bool InFlight => scene != Scene.None && Phase < 1;
    // Actual fixed guide diameter; only the home ceremony & explicit preview
    // set this. No state or input geometry is inferred from visual overlays.
    internal double DialDiameter { get; set; }

    public MotionInk()
    {
        IsHitTestVisible = false;
        Focusable = false;
        ClipToBounds = true;
        Unloaded += (_,_) => Clear();
    }

    internal void Clear()
    {
        generation++;
        BeginAnimation(PhaseProperty,null);
        SetValue(PhaseProperty,1d);
        scene=Scene.None; hintMode=MotionLook.Off;
        InvalidateVisual();
    }

    // Idempotent on every normal 33ms telemetry refresh. An active hint breathes
    // twice, then settles into a quiet solid rim; it never loops forever.
    internal void Hint(string mode, Brush brush)
    {
        mode = MotionLook.Key(mode);
        if (mode == MotionLook.Off || brush is not SolidColorBrush solid)
        {
            if (scene != Scene.None) Clear();
            return;
        }
        if (scene == Scene.Hint && hue == solid.Color && hintMode == mode) return;
        Clear();
        scene=Scene.Hint; hintMode=mode; hue=solid.Color;
        if (mode==MotionLook.Full) Start(2200);
        else InvalidateVisual();
    }

    internal void Play(Scene effect, Brush brush)
    {
        if (effect is Scene.None or Scene.Hint || brush is not SolidColorBrush solid) return;
        Clear();
        scene=effect; hue=solid.Color;
        Start(effect switch { Scene.Scan => 900, Scene.Link => 620, Scene.Center => 560, Scene.Live => 680, Scene.Receipt => 620, _ => 600 });
    }

    // Only the isolated WPF verification host uses sampled phases to generate
    // labelled design-study frames. Production still runs finite native clocks.
    internal void VerificationFrame(Scene effect,Brush brush,double phase)
    {
        if(brush is not SolidColorBrush solid)throw new ArgumentException(nameof(brush));
        Clear();scene=effect;hue=solid.Color;SetValue(PhaseProperty,Math.Clamp(phase,0,1));InvalidateVisual();
    }

    private void Start(int ms)
    {
        Starts++;
        int token=++generation;
        // FillBehavior.Stop returns to the base value (1). Removing the completed
        // clock also guarantees no retained animation when the surface is idle.
        var clock = new DoubleAnimation(0,1,TimeSpan.FromMilliseconds(ms)) { FillBehavior=FillBehavior.Stop };
        clock.Completed += (_,_) =>
        {
            if (token != generation) return;
            BeginAnimation(PhaseProperty,null);
            if (scene!=Scene.Hint) scene=Scene.None;
            InvalidateVisual();
        };
        BeginAnimation(PhaseProperty,clock,HandoffBehavior.SnapshotAndReplace);
    }

    private SolidColorBrush Brush(double opacity, bool light=false)
    {
        var c = light ? CockpitPolish.Mix(hue,Colors.White,.5) : hue;
        var brush = new SolidColorBrush(Color.FromArgb(
            (byte)Math.Clamp(Math.Round(opacity*255),0,255),c.R,c.G,c.B));
        brush.Freeze();
        return brush;
    }

    private Pen Pen(double width, double opacity, bool light=false)
    {
        var pen=new Pen(Brush(opacity,light),width)
        { StartLineCap=PenLineCap.Round, EndLineCap=PenLineCap.Round, LineJoin=PenLineJoin.Round };
        pen.Freeze();
        return pen;
    }

    private static double Out(double p) => 1-Math.Pow(1-p,3);
    private static Point Polar(Point p,double r,double a) => new(p.X+r*Math.Cos(a),p.Y+r*Math.Sin(a));

    private void Arc(DrawingContext dc, Point center,double radius,double start,double length, Pen stroke)
    {
        if(radius<1||length<=0)return;
        var path=new StreamGeometry();
        using(var context=path.Open())
        {
            context.BeginFigure(Polar(center,radius,start),false,false);
            // Each segment stays below 180 degrees, so the path never chooses
            // an unintended reverse arc or collapses at a full revolution.
            int segments=Math.Max(1,(int)Math.Ceiling(length/(Math.PI*.95)));
            for(int i=1;i<=segments;i++)
                context.ArcTo(Polar(center,radius,start+length*i/segments),new Size(radius,radius),0,
                    false,SweepDirection.Clockwise,true,false);
        }
        path.Freeze(); dc.DrawGeometry(null,stroke,path);
    }

    // A single continuous directional sweep along the fixed dial graduation.
    // Reverse chooses a different start point, not fake reverse wheel motion.
    private void Charge(DrawingContext d,Point c,double r,double start,double extent,double progress,double alpha,double unit,bool reverse)
    {
        double position=Math.Clamp(progress,0,1)*extent;
        double tail=Math.Min(position,Math.PI*.2);
        if(tail<.002||alpha<=0)return;
        for(int j=0;j<7;j++)
        {
            double a=position-tail+tail*j/7,b=position-tail+tail*(j+1)/7;
            double gain=(j+1)/7d;
            double at=reverse?start-a-(b-a):start+a;
            double length=b-a;
            Arc(d,c,r,at,length,Pen(9*unit,alpha*.14*gain));
            Arc(d,c,r,at,length,Pen(2.8*unit,alpha*.97*gain));
        }
        double tip=reverse?start-position:start+position;
        d.DrawLine(Pen(1.9*unit,.92*alpha),Polar(c,r-7*unit,tip),Polar(c,r+4*unit,tip));
        d.DrawEllipse(Brush(.75*alpha),null,Polar(c,r,tip),1.35*unit,1.35*unit);
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        double w=ActualWidth,h=ActualHeight,p=Phase;
        if(scene==Scene.None||w<12||h<12)return;
        if(scene==Scene.Hint)
        {
            var frame=new Rect(2,2,w-4,h-4);
            if(p>=1 || hintMode==MotionLook.Reduced)
            {
                // Quiet nonanimated focus cue, distinct from keyboard focus.
                dc.DrawRoundedRectangle(null,Pen(1.6,.65),frame,5,5);
                return;
            }
            double breathe=.32+.52*Math.Pow(Math.Sin(p*Math.PI*2),2);
            dc.DrawRoundedRectangle(Brush(.037+.035*breathe),Pen(2,breathe),frame,5,5);
            // The traveling accent follows all four sides. Layered strokes
            // suggest light without a heavy blur, effect bitmap or shader.
            double total=2*(w+h-16), travel=(p*total*1.55)%total;
            Point At(double s)
            {
                s=(s%total+total)%total;
                double x=w-8,y=h-8;
                if(s<x)return new Point(4+s,3);
                s-=x;if(s<y)return new Point(w-3,4+s);
                s-=y;if(s<x)return new Point(w-4-s,h-3);
                return new Point(3,h-4-(s-x));
            }
            double tail=Math.Min(85,total*.26);
            for(int i=1;i<=12;i++)
            {
                double f=i/12d;
                Point a=At(travel-tail+tail*(i-1)/12d),b=At(travel-tail+tail*f);
                if((b-a).Length>tail/12+9)continue;
                dc.DrawLine(Pen(5,.14*f),a,b);
                dc.DrawLine(Pen(2.3,.85*f,true),a,b);
            }
            return;
        }
        if(p>=1)return;
        if(scene==Scene.Receipt)
        {
            var frame=new Rect(1,1,w-2,h-2);
            double fade=Math.Sin(Math.PI*Math.Min(1,p));
            dc.DrawRoundedRectangle(Brush(.085*fade),Pen(1.7,.8*fade),frame,5,5);
            var sweep=new LinearGradientBrush(Colors.Transparent,Colors.Transparent,0);
            sweep.GradientStops.Clear();
            sweep.GradientStops.Add(new GradientStop(Colors.Transparent,0));
            sweep.GradientStops.Add(new GradientStop(Brush(.16*fade).Color,.31));
            sweep.GradientStops.Add(new GradientStop(Brush(.36*fade,true).Color,.54));
            sweep.GradientStops.Add(new GradientStop(Brush(.16*fade).Color,.63));
            sweep.GradientStops.Add(new GradientStop(Colors.Transparent,1));
            sweep.Freeze();
            double band=w*.26,x=Out(p)*(w+band)-band;
            dc.PushClip(new RectangleGeometry(frame,5,5));
            dc.DrawRectangle(sweep,null,new Rect(x,2,band,h-4));dc.Pop();
            return;
        }
        // Machined engagement collar. The live wheel pose and its scale are
        // independent retained drawings, never interpolated by this ceremony.
        var center=new Point(w/2,h/2);
        double radius=Math.Min(w,h)/2-11;
        double ease=Out(p), alpha=Math.Min(1,p*9)*Math.Min(1,(1-p)*5);
        double unit=Math.Clamp(radius/206, .46, 1.6);
        // Match the dial drawing's native 608 coordinates. That scale occupies
        // only ±120°, not a generic circle crossing text or controls.
        double dialR=(DialDiameter>0?DialDiameter:Math.Min(w,h)*.86)*286/608;
        double progress=p*p*(3-2*p);
        const double top=-Math.PI/2, swing=2*Math.PI/3;
        if(scene==Scene.Scan)
        {
            // Two finite opposing search fingers, no radar/progress fiction.
            double extent=.44+ease*.96;
            foreach(double side in new[]{-1.0,1.0})
            {
                double a=side>0 ? .18 + extent : Math.PI-.18-extent;
                Arc(dc,center,radius-5*unit,a,.29,Pen(2.7*unit,.77*alpha));
                dc.DrawLine(Pen(1.4*unit,.48*alpha),Polar(center,radius-15*unit,a),
                    Polar(center,radius-1*unit,a));
            }
            return;
        }
        if(scene==Scene.Link)
        {
            // The finite receiver charge marks this exact input-ready edge;
            // a single moving band follows the actual fixed dial, not a new
            // full-circle colored celebration or a fake angle pointer.
            Charge(dc,center,dialR,top-swing,2*swing,progress,alpha,unit,false);
            // Tangentially aligned spring fingers slide inward and seat.
            double slide=(1-ease)*22*unit, r=radius-22*unit+slide;
            foreach(double sign in new[]{-1.0,1.0})
            {
                double x=center.X+sign*r, y=center.Y, depth=17*unit;
                var g=new StreamGeometry();
                using(var c=g.Open())
                {
                    c.BeginFigure(new Point(x-sign*depth,y-39*unit),true,true);
                    c.PolyLineTo([new Point(x,y-30*unit),new Point(x,y-14*unit),
                        new Point(x-sign*8*unit,y-8*unit),new Point(x-sign*8*unit,y+8*unit),
                        new Point(x,y+14*unit),new Point(x,y+30*unit),new Point(x-sign*depth,y+39*unit),
                        new Point(x+sign*12*unit,y+27*unit),new Point(x+sign*15*unit,y+21*unit),
                        new Point(x+sign*15*unit,y-21*unit),new Point(x+sign*12*unit,y-27*unit)],true,false);
                }
                g.Freeze();
                var milled=new LinearGradientBrush(Brush(.13*alpha).Color,Brush(.06*alpha).Color,0);
                milled.GradientStops.Insert(1,new GradientStop(Brush(.32*alpha).Color,.5));
                milled.GradientStops.Insert(2,new GradientStop(Brush(.11*alpha).Color,.61));
                milled.Freeze();
                dc.DrawGeometry(milled,Pen(7*unit,.09*alpha),g);
                dc.DrawGeometry(null,Pen(2.4*unit,.87*alpha),g);
                for(int i=0;i<4;i++)
                {
                    double yy=y+(i-1.5)*13*unit;
                    dc.DrawLine(Pen(1.4*unit,.65*alpha),new Point(x+sign*5*unit,yy),
                        new Point(x+sign*10*unit,yy));
                }
            }
            return;
        }
        if(scene==Scene.Center)
        {
            // Axial alignment, rather than another ring. These are lock-state
            // marks and never denote an interpolated angle or a fake correction.
            // Illuminate only the measured alignment datum and its adjacent
            // graduation. Metal highlights travel outward a short distance.
            double span=(18+20*ease)*Math.PI/180;
            double shimmer=Math.Sin(Math.PI*p)*alpha;
            Arc(dc,center,dialR,top-span,span*2,Pen(9*unit,.13*shimmer));
            Arc(dc,center,dialR,top-span,span*2,Pen(2.4*unit,.66*shimmer));
            for(int i=-8;i<=8;i++)
            {
                double a=i*4*Math.PI/180;
                if(Math.Abs(a)>span)continue;
                double weight=Math.Max(0,1-Math.Abs(i)/9d);
                dc.DrawLine(Pen((1.1+weight)*unit,shimmer*(.47+.5*weight)),
                    Polar(center,dialR-(6+5*weight)*unit,top+a),Polar(center,dialR-2*unit,top+a));
            }
            // Two short opposing glints reflect the two closing datum marks.
            Charge(dc,center,dialR,top,.63,progress,alpha,unit,true);
            Charge(dc,center,dialR,top,.63,progress,alpha,unit,false);
            double y=center.Y-radius+46*unit;
            double offset=5*unit+20*(1-ease)*unit;
            foreach(double sign in new[]{-1.0,1.0})
            {
                double x=center.X+sign*offset;
                dc.DrawLine(Pen(2.3*unit,.96*alpha),new Point(x,y-12*unit),new Point(x,y+14*unit));
                dc.DrawLine(Pen(1.9*unit,.83*alpha),new Point(x,y+14*unit),new Point(x-sign*5*unit,y+18*unit));
                dc.DrawLine(Pen(1.1*unit,.6*alpha),new Point(x,y-12*unit),new Point(x+sign*11*unit,y-12*unit));
            }
            if(p>.58)dc.DrawLine(Pen(2.2*unit,.9*alpha),new Point(center.X,y-9*unit),new Point(center.X,y+10*unit));
            return;
        }
        if(scene==Scene.Live)
        {
            // Output is a different event: the center datum sends two
            // optical signals along the fixed scale, one toward each limit.
            // The sweep stops at the ends of the calibrated scale.
            Charge(dc,center,dialR,top,swing,progress,alpha,unit,true);
            Charge(dc,center,dialR,top,swing,progress,alpha,unit,false);
            // Retain the original lower paired optical route, with a longer
            // continuous streak around the cockpit's output position.
            foreach(double sign in new[]{-1.0,1.0})
            {
                var points=new[]{new Point(center.X+sign*(radius-28*unit),center.Y+radius*.43),
                    new Point(center.X+sign*radius*.5,center.Y+radius*.79),
                    new Point(center.X+sign*23*unit,center.Y+radius*.79)};
                Point At(double f)
                {
                    double clamped=Math.Clamp(f,0,1)*2;
                    int index=Math.Min(1,(int)clamped);
                    return points[index]+(points[index+1]-points[index])*(clamped-index);
                }
                for(int i=0;i<8;i++)
                {
                    double f=i/8d, a=progress-.40*(1-f), b=a+.05;
                    dc.DrawLine(Pen(5*unit,alpha*.14*f),At(a),At(b));
                    dc.DrawLine(Pen((1.2+1.7*f)*unit,alpha*(.18+.80*f)),At(a),At(b));
                }
            }
        }
    }
}
