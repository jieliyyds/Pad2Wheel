using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace G7Pro;

// RACE CONTROL study. Decoration behind the actual instrument, never a sensor,
// output state source, input filter or foreground hit target. All materials
// are cached per layout/theme; one finite WPF clock exists only on a real
// rising presentation milestone. Downward/loss/disable paths are immediate.
internal sealed class PitLaneAtmosphere : FrameworkElement
{
    internal const double LightRailY=57,LightRailSoftWidth=4;
    private readonly Colorset colors;
    private readonly Color panel, recess, ink, muted, accent;
    private readonly Pen glint,glintHalo;
    private DrawingGroup shell;
    private DrawingGroup[] scenes;
    private Size cached;
    private int previous,state=-1,generation;
    private static readonly DependencyProperty ScenePhaseProperty=DependencyProperty.Register(
        "ScenePhase",typeof(double),typeof(PitLaneAtmosphere),
        new FrameworkPropertyMetadata(1d,FrameworkPropertyMetadataOptions.AffectsRender));
    internal int State=>Math.Max(state,0);
    internal int Starts{get;private set;}
    internal double Phase=>Math.Clamp((double)GetValue(ScenePhaseProperty),0,1);
    internal bool InFlight=>previous!=State&&Phase<1;

    internal PitLaneAtmosphere(Colorset palette)
    {
        colors=palette;
        panel=ColorOf(colors.Panel);recess=ColorOf(colors.Recess);ink=ColorOf(colors.Ink);
        muted=ColorOf(colors.Muted);accent=ColorOf(colors.Accent);
        glint=Stroke(Mix(ink,accent,.22),colors.Light?(byte)120:(byte)178,1.2);
        glintHalo=Stroke(accent,colors.Light?(byte)24:(byte)38,7);
        IsHitTestVisible=false;Focusable=false;ClipToBounds=true;
        Unloaded+=(_,_)=>FinishTransition();
    }
    private static Color ColorOf(Brush brush)=>((SolidColorBrush)brush).Color;
    private static Color Mix(Color a,Color b,double q)=>CockpitPolish.Mix(a,b,q);
    private static Color Alpha(Color color,byte opacity)=>Color.FromArgb(opacity,color.R,color.G,color.B);
    private static SolidColorBrush Paint(Color c)
    {
        var b=new SolidColorBrush(c);b.Freeze();return b;
    }
    private static LinearGradientBrush Linear(Point start,Point end,params (double At,Color Color)[] stops)
    {
        var brush=new LinearGradientBrush{StartPoint=start,EndPoint=end};
        foreach(var (at,c) in stops)brush.GradientStops.Add(new GradientStop(c,at));
        brush.Freeze();return brush;
    }
    private static RadialGradientBrush Radial(Color c,byte alpha,double shoulder=.43)
    {
        var brush=new RadialGradientBrush
        {
            Center=new Point(.5,.5),GradientOrigin=new Point(.5,.5),RadiusX=.5,RadiusY=.5
        };
        brush.GradientStops.Add(new GradientStop(Alpha(c,alpha),0));
        brush.GradientStops.Add(new GradientStop(Alpha(c,(byte)Math.Round(alpha*shoulder)),.50));
        brush.GradientStops.Add(new GradientStop(Alpha(c,0),1));
        brush.Freeze();return brush;
    }
    private static Pen Stroke(Color c,byte alpha,double thickness)=>Stroke(Paint(Alpha(c,alpha)),thickness);
    private static Pen Stroke(Brush b,double thickness)
    {
        var p=new Pen(b,thickness){StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round,LineJoin=PenLineJoin.Round};
        p.Freeze();return p;
    }
    private static Geometry Polygon(params Point[] shape)
    {
        var g=new StreamGeometry();
        using(var d=g.Open())
        {
            d.BeginFigure(shape[0],true,true);
            for(int i=1;i<shape.Length;i++)d.LineTo(shape[i],true,false);
        }
        g.Freeze();return g;
    }
    private static Geometry Line(params Point[] shape)
    {
        var g=new StreamGeometry();
        using(var d=g.Open())
        {
            d.BeginFigure(shape[0],false,false);
            for(int i=1;i<shape.Length;i++)d.LineTo(shape[i],true,false);
        }
        g.Freeze();return g;
    }

    // This accepts *only* the existing Home progress result. A new element
    // paints present reality instead of replaying a connected/output effect.
    internal void Show(int next,bool allow)
    {
        next=Math.Clamp(next,0,3);
        allow=allow&&!SystemParameters.HighContrast;
        if(next==state)
        {
            if(!allow)FinishTransition();
            return;
        }
        int from=state;
        FinishTransition();
        state=next;previous=next;
        if(from<0||next<from||!allow){InvalidateVisual();return;}
        previous=from;
        int token=++generation;Starts++;
        var clock=new DoubleAnimation(0,1,TimeSpan.FromMilliseconds(next==3?620:520))
        { FillBehavior=FillBehavior.Stop };
        clock.Completed+=(_,_)=>{if(token==generation)FinishTransition();};
        BeginAnimation(ScenePhaseProperty,clock,HandoffBehavior.SnapshotAndReplace);
    }

    internal void FinishTransition()
    {
        if(previous==State&&Phase>=1&&!DependencyPropertyHelper.GetValueSource(this,ScenePhaseProperty).IsAnimated)return;
        generation++;
        BeginAnimation(ScenePhaseProperty,null);
        SetValue(ScenePhaseProperty,1d);
        previous=State;InvalidateVisual();
    }

    // Explicit only for the isolated WPF study of actual production geometry.
    // It cannot read engine state or dispatch any application command.
    internal void VerificationPhase(int from,double p)
    {
        generation++;
        BeginAnimation(ScenePhaseProperty,null);
        previous=Math.Clamp(from,0,3);
        SetValue(ScenePhaseProperty,Math.Clamp(p,0,1));
        InvalidateVisual();
    }

    // RACE CONTROL is an independent whole-cockpit study. Static global
    // materials belong to this Home only; other pages/phone keep their theme.
    internal static Brush Workspace(Colorset colors)
    {
        var baseColor=ColorOf(colors.Canvas);var panel=ColorOf(colors.Panel);
        return Linear(new Point(.20,0),new Point(.8,1),
            (0,Mix(baseColor,panel,colors.Light ? .08:.16)),(.28,baseColor),
            (.72,Mix(baseColor,colors.Light?Colors.White:Colors.Black,colors.Light ? .08:.13)),(1,baseColor));
    }
    internal static Brush Header(Colorset colors)
    {
        var canvas=ColorOf(colors.Canvas);var panel=ColorOf(colors.Panel);var accent=ColorOf(colors.Accent);
        return Linear(new Point(0,.5),new Point(1,.5),
            (0,Mix(canvas,accent,colors.Light ? .018:.037)),(.22,Mix(canvas,panel,.16)),
            (.66,Mix(canvas,panel,.07)),(1,canvas));
    }
    internal static Brush PanelFill(Colorset colors,bool hero)=>Paint(Mix(ColorOf(colors.Panel),
        ColorOf(colors.Canvas),hero ? .12:.42));
    internal static Brush PanelLine(Colorset colors,bool hero)=>Paint(Alpha(ColorOf(colors.Edge),
        hero?(byte)151:(byte)103));
    internal static Brush RackPlate(Colorset colors)
    {
        var c=ColorOf(colors.Recess);
        return Linear(new Point(0,0),new Point(1,0),(0,Alpha(c,0)),(.17,Alpha(c,158)),
            (.84,Alpha(c,158)),(1,Alpha(c,0)));
    }

    private static Point OrbitPoint(double cx,double cy,double rx,double ry,int side,double radians)
        => new(cx+side*rx*Math.Cos(radians),cy+ry*Math.Sin(radians));
    private static Geometry OrbitArc(double cx,double cy,double rx,double ry,int side,double from,double to)
    {
        var g=new StreamGeometry();
        using(var d=g.Open())
        {
            d.BeginFigure(OrbitPoint(cx,cy,rx,ry,side,from),false,false);
            for(int i=1;i<=20;i++)d.LineTo(OrbitPoint(cx,cy,rx,ry,side,from+(to-from)*i/20),true,true);
        }
        g.Freeze();return g;
    }

    private void EnsureLayers(double w,double h)
    {
        var size=new Size(w,h);
        if(shell!=null&&cached==size)return;
        cached=size;
        double top=70,bottom=Math.Max(top+150,h-143),center=h*.5+8;
        double diameter=PitMetrics.Diameter(Math.Max(0,h-688));
        bool light=colors.Light;
        Point P(double x,double y)=>new(x*w,y);
        Color upper=Mix(panel,light?Colors.White:ink,light ? .08:.028);
        Color lower=Mix(recess,light?panel:Colors.Black,light ? .34:.20);
        Color middle=Mix(recess,light?panel:Colors.Black,light ? .64:.13);
        double rx=Math.Min(w*.357,diameter*.79),ry=Math.Min((bottom-top)*.57,diameter*.56);

        shell=new DrawingGroup();
        using(var d=shell.Open())
        {
            // Continuous, low-reflection instrumentation surface, not a
            // picture of a garage or additional simulated dashboard.
            d.DrawRectangle(Linear(new Point(.5,0),new Point(.5,1),
                (0,upper),(.085,panel),(.30,middle),(.69,recess),(.91,lower),(1,panel)),null,new Rect(0,0,w,h));
            // A deliberate sharp index at the real active panel, and one
            // quiet header separator. Keep measured caption clear.
            d.DrawLine(Stroke(accent,light?(byte)204:(byte)235,1.8),P(.026,2),P(.102,2));
            var hairline=Linear(new Point(0,.5),new Point(1,.5),(0,Alpha(muted,0)),
                (.1,Alpha(muted,light?(byte)33:(byte)27)),(.50,Alpha(muted,light?(byte)22:(byte)21)),
                (.9,Alpha(muted,light?(byte)33:(byte)27)),(1,Alpha(muted,0)));
            d.DrawLine(Stroke(hairline,1),P(.03,LightRailY),P(.97,LightRailY));
            // Deliberate central matte island, almost black at the outside.
            // There is no second full circular instrument or artificial scale.
            d.DrawEllipse(Radial(light?muted:ink,light?(byte)13:(byte)24,.44),null,P(.5,center-7),
                Math.Min(w*.43,diameter*.91),diameter*.64);
            // Four discontinuous precision half-wings sit *outside* the
            // preserved real dial. They carry no tick, value, or motion data.
            for(int side=-1;side<=1;side+=2)
            {
                Point At(double x,double y)=>P(side<0?x:1-x,y);
                var arcPaint=Stroke(muted,light?(byte)50:(byte)45,1.1);
                var ghost=Stroke(muted,light?(byte)18:(byte)20,.75);
                d.DrawGeometry(null,ghost,OrbitArc(w*.5,center,rx+12,ry+9,side,-.53,-.095));
                d.DrawGeometry(null,ghost,OrbitArc(w*.5,center,rx+12,ry+9,side,.095,.53));
                d.DrawGeometry(null,arcPaint,OrbitArc(w*.5,center,rx,ry,side,-.54,-.175));
                d.DrawGeometry(null,arcPaint,OrbitArc(w*.5,center,rx,ry,side,.175,.54));
                // Very short neutral tangent rails on the far walls;
                // no numbered scale or HUD-like decorative text.
                var rail=Stroke(Linear(new Point(0,.5),new Point(1,.5),
                    (0,Alpha(muted,0)),(.35,Alpha(muted,light?(byte)27:(byte)32)),
                    (.74,Alpha(muted,light?(byte)24:(byte)26)),(1,Alpha(muted,0))),.8);
                d.DrawLine(rail,At(.045,center-50),At(.116,center-50));
                d.DrawLine(rail,At(.045,center+50),At(.116,center+50));
            }
            // A horizontal service rail grounds the existing real status
            // card, without changing its strong error/success semantics.
            d.DrawRectangle(Linear(new Point(.5,0),new Point(.5,1),
                (0,Alpha(lower,0)),(.52,Alpha(lower,172)),(1,Alpha(lower,229))),null,new Rect(0,bottom-12,w,h-bottom+12));
            d.DrawLine(Stroke(Linear(new Point(0,.5),new Point(1,.5),(0,Alpha(muted,0)),
                (.12,Alpha(muted,light?(byte)31:(byte)25)),(.88,Alpha(muted,light?(byte)31:(byte)25)),(1,Alpha(muted,0))),.8),
                P(.042,bottom+1),P(.958,bottom+1));
        }
        shell.Freeze();

        scenes=new DrawingGroup[4];
        for(int level=0;level<scenes.Length;level++)
        {
            var scenery=new DrawingGroup();
            using(var d=scenery.Open())
            {
                // Neutral soft-light separation gives the true black wheel
                // a crisp silhouette. It is not a simulated speed meter.
                Color focus=Mix(light?muted:ink,accent,.075+level*.018);
                byte intensity=(byte)(light?12+level*3:20+level*8);
                d.DrawEllipse(Radial(focus,intensity,.45),null,P(.5,center-3),
                    Math.Min(w*.33,diameter*.76),diameter*.57);
                for(int side=-1;side<=1;side+=2)
                {
                    // Small side luminance localized to the precision wings,
                    // instead of a broad red room background. The real
                    // steering segment remains the only direction indicator.
                    d.DrawEllipse(Radial(accent,(byte)(light?3+level*4:5+level*7),.30),null,
                        new Point(w*.5+side*rx,center),Math.Min(w*.13,143),ry*.67);
                    if(level==0)continue;
                    var edge=Stroke(accent,(byte)(11+level*14),1.3);
                    d.DrawGeometry(null,edge,OrbitArc(w*.5,center,rx,ry,side,-.43,-.235));
                    d.DrawGeometry(null,edge,OrbitArc(w*.5,center,rx,ry,side,.235,.43));
                }
            }
            scenery.Freeze();scenes[level]=scenery;
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        if(SystemParameters.HighContrast||ActualWidth<20||ActualHeight<50)return;
        double w=ActualWidth,h=ActualHeight;
        EnsureLayers(w,h);
        var clip=new RectangleGeometry(new Rect(0,0,w,h),15,15);clip.Freeze();
        dc.PushClip(clip);
        dc.DrawDrawing(shell);
        double p=Phase,ease=p*p*(3-2*p);
        if(InFlight)
        {
            dc.PushOpacity(1-ease);dc.DrawDrawing(scenes[previous]);dc.Pop();
            dc.PushOpacity(ease);dc.DrawDrawing(scenes[State]);dc.Pop();
            // Brief optical registration at an observed state edge, not
            // driving animation or a second angle. No pointer response.
            double fade=Math.Sin(Math.PI*p)*.75;
            double center=h*.5+8,top=70,bottom=Math.Max(top+150,h-143);
            double diameter=PitMetrics.Diameter(Math.Max(0,h-688));
            double rx=Math.Min(w*.357,diameter*.79),ry=Math.Min((bottom-top)*.57,diameter*.56);
            for(int side=-1;side<=1;side+=2)
            {
                double t=-.53+1.06*ease;
                var arc=OrbitArc(w*.5,center,rx,ry,side,Math.Max(-.53,t-.16),t);
                dc.PushOpacity(fade);dc.DrawGeometry(null,glintHalo,arc);dc.DrawGeometry(null,glint,arc);dc.Pop();
            }
        }
        else dc.DrawDrawing(scenes[State]);
        dc.Pop();
    }

}
