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
    internal double DialDiameter {get;set;}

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
        Start(effect switch { Scene.Scan => 1400, Scene.Link=>680,Scene.Center=>620,Scene.Live=>740,Scene.Receipt=>650,_=>620 });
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

    // A single smooth luminous band, bounded by the dial's actual fixed
    // scale. It is a presentation event (confirmed milestone), not a sensor.
    private void Wave(DrawingContext d,Point c,double radius,double a,double extent,double progress,double alpha,double unit,bool backwards=false)
    {
        double head=Math.Clamp(progress,0,1)*extent;
        double tail=Math.Min(head,1.02);
        if(tail<=.001||alpha<=0)return;
        for(int i=0;i<6;i++)
        {
            double u=head-tail+tail*i/6,v=head-tail+tail*(i+1)/6;
            double strength=(i+1)/6d,start=backwards?a-v:a+u;
            Arc(d,c,radius,start,v-u,Pen(16*unit,alpha*.15*strength));
            Arc(d,c,radius,start,v-u,Pen((1.6+3.2*strength)*unit,alpha*strength,true));
        }
        double point=backwards?a-head:a+head;
        d.DrawEllipse(Brush(alpha*.95,true),null,Polar(c,radius,point),2.4*unit,2.4*unit);
    }

    // Used only in the synthetic WPF specimen sequence; normal presentation
    // uses the native finite animation clocks and actual milestone gate.
    internal void VerificationFrame(Scene effect,Brush brush,double phase)
    {
        if(brush is not SolidColorBrush solid)throw new ArgumentException(nameof(brush));
        Clear();scene=effect;hue=solid.Color;SetValue(PhaseProperty,Math.Clamp(phase,0,1));InvalidateVisual();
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
        // APEX spectrum, no physical metal/rim/perspective, no full-screen
        // flashes or animated text, and no celebration of unavailable input.
        var center=new Point(w/2,h/2);
        double diameter=DialDiameter>0?DialDiameter:Math.Min(w,h)*.86;
        double r=diameter*273/608;
        double unit=Math.Clamp(diameter/396,.34,1.7);
        double fill=p*p*(3-2*p), alpha=Math.Min(1,p*9)*Math.Min(1,(1-p)*4.6);
        const double top=-Math.PI/2,swing=2*Math.PI/3;
        if(scene==Scene.Scan)
        {
            // Quiet, short search glints. They indicate waiting, not progress.
            Wave(dc,center,r,top-swing,1.42,fill,alpha,unit);
            Wave(dc,center,r,top+swing,1.42,fill,alpha,unit,true);
            // One opposing inner echo, no spinner, percentage or false angle.
            // It shares this bounded real waiting-edge clock.
            double echo=Math.Clamp((p-.13)/.78,0,1);
            Wave(dc,center,r-24*unit,top-swing,1.29,echo,alpha*.47,unit);
            Wave(dc,center,r-24*unit,top+swing,1.29,echo,alpha*.47,unit,true);
            return;
        }
        if(scene==Scene.Link)
        {
            // Confirmed source: a single arc of connected light sweeps across
            // the 240-degree fixed scale and dissipates, never moves the pose.
            Arc(dc,center,r,top-swing,2*swing*fill,Pen(1.8*unit,alpha*.24));
            Wave(dc,center,r,top-swing,2*swing,fill,alpha,unit);
            // Optical echo uses the same confirmed link event and scale, just
            // delayed within this one finite clock. Never a second sensor.
            if(p>.16)
            {
                double follow=(p-.16)/.84;
                Wave(dc,center,r-15*unit,top-swing,2*swing,follow,alpha*.58,unit);
            }
            // Two short peripheral lanes emphasize the input endpoint without
            // a physical latch, additional knob or clickable element.
            foreach(double side in new[]{-1.0,1.0})
            {
                double at=side>0?.30:Math.PI-.30;
                Point a=Polar(center,r+11*unit,at), b=Polar(center,r+27*unit,at);
                Point tip=a+(b-a)*(1-fill);
                dc.DrawLine(Pen(1.3*unit,alpha*.55,true),tip,b);
                dc.DrawEllipse(Brush(alpha*.72,true),null,tip,2.1*unit,2.1*unit);
            }
            return;
        }
        if(scene==Scene.Center)
        {
            // Same visual vocabulary, distinct meaning: light converges on the
            // real zero datum. The actual numeric angle is outside this layer.
            double spread=(44*(1-fill)+3)*Math.PI/180;
            foreach(double side in new[]{-1.0,1.0})
            {
                double a=top+side*spread;
                dc.DrawLine(Pen(3.1*unit,alpha*.93,true),Polar(center,r-10*unit,a),Polar(center,r+7*unit,a));
            }
            double bloom=(18+39*fill)*Math.PI/180;
            Arc(dc,center,r,top-bloom,2*bloom,Pen(16*unit,alpha*.12));
            Arc(dc,center,r,top-bloom,2*bloom,Pen(2.5*unit,alpha*.68,true));
            Arc(dc,center,r-17*unit,top-bloom,2*bloom,Pen(1.4*unit,alpha*.31,true));
            if(p>.44)
            {
                double reveal=(p-.44)/.56;
                Wave(dc,center,r-17*unit,top,.84,reveal,alpha*.72,unit,true);
                Wave(dc,center,r-17*unit,top,.84,reveal,alpha*.72,unit);
            }
            return;
        }
        if(scene==Scene.Live)
        {
            // Output authorisation: two directional traces leave the same datum,
            // then reveal the lower endpoints. Palette stays coherent; no green
            // success ring and no full-circle rainbow.
            double spread=fill*swing;
            Arc(dc,center,r,top-spread,2*spread,Pen(1.7*unit,alpha*.24));
            Wave(dc,center,r,top,swing,fill,alpha,unit,true);
            Wave(dc,center,r,top,swing,fill,alpha,unit);
            if(p>.23)
            {
                double echo=Math.Clamp((p-.23)/.77,0,1);
                Wave(dc,center,r-17*unit,top,swing,echo,alpha*.69,unit,false);
                Wave(dc,center,r-17*unit,top,swing,echo,alpha*.69,unit,true);
            }
        }
    }
}
