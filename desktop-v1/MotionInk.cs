using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace G7Pro;

// Native WPF decoration only. One finite clock per accent, no frame subscriptions,
// background threads, extra hit targets, duplicate content or geometry changes.
// The template instantiates this type; all effect orchestration is internal.
public sealed class MotionInk : FrameworkElement
{
    internal enum Scene { None, Hint, Tap, Scan, Link, Center, Live, Receipt }
    private static readonly DependencyProperty PhaseProperty = DependencyProperty.Register(
        "Phase", typeof(double), typeof(MotionInk),
        new FrameworkPropertyMetadata(1d, FrameworkPropertyMetadataOptions.AffectsRender));
    private Scene scene;
    private Color hue;
    private string hintMode = MotionLook.Off;
    private Point origin = new(.5,.5);
    private int generation;
    internal double Phase => Math.Clamp((double)GetValue(PhaseProperty),0,1);
    internal Scene CurrentScene => scene;
    internal int Starts { get; private set; }
    internal bool InFlight => scene != Scene.None && Phase < 1;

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

    internal void Play(Scene effect, Brush brush, Point? normalizedOrigin = null)
    {
        if (effect is Scene.None or Scene.Hint || brush is not SolidColorBrush solid) return;
        Clear();
        scene=effect; hue=solid.Color; origin=normalizedOrigin??new(.5,.5);
        Start(effect switch { Scene.Tap => 460, Scene.Scan => 1680, Scene.Receipt => 960, _ => 1160 });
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
        if(scene==Scene.Tap)
        {
            var c=new Point(Math.Clamp(origin.X,0,1)*w,Math.Clamp(origin.Y,0,1)*h);
            double r=6+Out(p)*Math.Sqrt(w*w+h*h)*.72, fade=(1-p)*(1-p);
            dc.DrawEllipse(Brush(.085*fade,true),Pen(2.0,.54*fade,true),c,r,r);
            for(int i=0;i<6;i++)
            {
                double angle=i*Math.PI/3-.3;
                double distance=4+Out(p)*Math.Min(26,h*.8);
                dc.DrawLine(Pen(1.5,.8*fade,true),Polar(c,distance,angle),
                    Polar(c,distance+4+4*(1-p),angle));
            }
            return;
        }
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
        // A short "system online" / centered / output burst outside the gauge.
        // It is independent of the exact dial/marker and never simulates a turn.
        var center=new Point(w/2,h/2);
        double radius=Math.Min(w,h)/2-7, ease=Out(p);
        if(scene==Scene.Scan)
        {
            // Original projected particle orbit, visual inspiration from a
            // rotating dotted sphere. It only means "waiting for real input"
            // (not progress, not data sampling, never a fake connection).
            double fade=Math.Min(1,p*7)*Math.Pow(1-p,.65);
            double t=p*Math.PI*1.35;
            for(int lane=0;lane<3;lane++)
            {
                for(int i=0;i<18;i++)
                {
                    double a=i*Math.PI*2/18+t*(lane==1?-1:1)+lane*.19;
                    double z=Math.Sin(a),x=Math.Cos(a);
                    double rr=radius*(.81+lane*.068);
                    double depth=.5+.5*z;
                    Point point=new(center.X+x*rr,center.Y+Math.Sin(a+lane*.32)*rr*(.75+lane*.095));
                    dc.DrawEllipse(Brush((.24+.60*depth)*fade,lane==2),null,point,
                        1.2+2.0*depth,1.2+2.0*depth);
                }
            }
            Arc(dc,center,radius*.98,-Math.PI/2+t,.62,Pen(4,.8*fade,true));
            return;
        }
        double fadeIn=Math.Min(1,p*9), fadeOut=Math.Pow(1-p,.65);
        double alpha=fadeIn*fadeOut;
        double r1=radius*(.80+.16*ease),r2=radius*(.89+.10*ease);
        double phase=-Math.PI/2+ease*Math.PI*1.24;
        dc.DrawEllipse(null,Pen(2.3,.38*alpha),center,r2,r2);
        dc.DrawEllipse(null,Pen(7,.09*alpha,true),center,r1,r1);
        int lanes=scene==Scene.Link?4:scene==Scene.Center?2:3;
        for(int i=0;i<lanes;i++)
        {
            double a=phase+i*Math.PI*2/lanes;
            double length=(scene==Scene.Center?1.25:1.02)*Math.PI/lanes;
            Arc(dc,center,r2,a,length,Pen(10,.085*alpha));
            Arc(dc,center,r2,a,length,Pen(3.6,.94*alpha,true));
            Arc(dc,center,r1,a+.1,length*.76,Pen(1.6,.60*alpha));
        }
        if(scene==Scene.Center)
        {
            // Four precision-lock brackets converge on the existing rim, not
            // the pointer or any interactive element.
            double q=radius*(.88+.1*(1-ease)),length=14+10*(1-ease);
            foreach(double sx in new[]{-1.0,1.0})
                foreach(double sy in new[]{-1.0,1.0})
                {
                    Point corner=new(center.X+sx*q*.73,center.Y+sy*q*.73);
                    var mark=Pen(2.5,.9*alpha,true);
                    dc.DrawLine(mark,corner,new Point(corner.X-sx*length,corner.Y));
                    dc.DrawLine(mark,corner,new Point(corner.X,corner.Y-sy*length));
                }
        }
        for(int i=0;i<16;i++)
        {
            double a=i*Math.PI/8+phase*.13;
            double r=radius*(.87+.045*(i%3)+.075*ease);
            dc.DrawLine(Pen(1.8,.65*alpha,true),Polar(center,r-3,a),Polar(center,r+3+7*(i%3==0?1:0)*alpha,a));
        }
    }
}
