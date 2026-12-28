using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace G7Pro;

// PIT LANE study. Decoration behind the actual instrument, never a sensor,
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

    // Quiet global atmosphere extends just outside the home panels. No layout,
    // controls, hit targets or phone/other page palette changes.
    internal static Brush Workspace(Colorset colors)
    {
        var canvas=ColorOf(colors.Canvas);var surface=ColorOf(colors.Panel);
        return Linear(new Point(0,0),new Point(1,1),
            (0,canvas),(.54,Mix(canvas,surface,colors.Light ? .28:.16)),
            (1,Mix(canvas,surface,colors.Light ? .14:.07)));
    }

    private void EnsureLayers(double w,double h)
    {
        var size=new Size(w,h);
        if(shell!=null&&cached==size)return;
        cached=size;
        double top=70,bottom=Math.Max(top+150,h-143),center=h*.5+8;
        double diameter=PitMetrics.Diameter(Math.Max(0,h-688));
        double vanish=center+diameter*.11;
        bool light=colors.Light;
        Point P(double x,double y)=>new(x*w,y);
        Color topColor=Mix(panel,light?Colors.White:ink,light ? .12:.045);
        Color middle=Mix(recess,panel,light ? .58:.14);
        Color floor=Mix(recess,light?muted:Colors.Black,light ? .08:.22);

        shell=new DrawingGroup();
        using(var d=shell.Open())
        {
            // Long, matte graphite field. Calm edges and neutral instrument
            // well replace the old uniformly flat background.
            d.DrawRectangle(Linear(new Point(.5,0),new Point(.5,1),
                (0,topColor),(.14,panel),(.42,middle),(.72,recess),(.91,floor),(1,panel)),null,new Rect(0,0,w,h));
            // One recessed white light rail, not another control or scale.
            var beam=Linear(new Point(0,.5),new Point(1,.5),
                (0,Alpha(ink,0)),(.18,Alpha(ink,light?(byte)22:(byte)14)),
                (.48,Alpha(ink,light?(byte)48:(byte)61)),(.82,Alpha(ink,light?(byte)24:(byte)18)),(1,Alpha(ink,0)));
            var beamSoft=Linear(new Point(0,.5),new Point(1,.5),
                (0,Alpha(ink,0)),(.5,Alpha(ink,light?(byte)10:(byte)12)),(1,Alpha(ink,0)));
            d.DrawLine(Stroke(beamSoft,LightRailSoftWidth),P(.08,LightRailY),P(.92,LightRailY));
            d.DrawLine(Stroke(beam,1.15),P(.08,LightRailY),P(.92,LightRailY));
            d.DrawEllipse(Radial(ink,light?(byte)13:(byte)17,.32),null,P(.5,top+22),w*.45,81);

            // Architectural side recesses and their thin trim. They stop
            // well short of the center instrument; dark/light themes share
            // the same geometry and true readouts stay entirely unobscured.
            for(int side=-1;side<=1;side+=2)
            {
                Point At(double x,double y)=>P(side<0?x:1-x,y);
                var shape=Polygon(At(.008,top+14),At(.20,top+27),At(.275,center-48),
                    At(.22,vanish+24),At(.13,bottom-8),At(.008,bottom-8));
                var material=Linear(new Point(side<0?0:1,.2),new Point(side<0?1:0,.7),
                    (0,Alpha(Mix(panel,light?muted:ink,.17),light?(byte)45:(byte)53)),
                    (.52,Alpha(panel,light?(byte)29:(byte)38)),(1,Alpha(panel,0)));
                d.DrawGeometry(material,null,shape);
                var trim=Linear(new Point(0,0),new Point(1,1),
                    (0,Alpha(muted,0)),(.2,Alpha(muted,light?(byte)38:(byte)34)),
                    (.67,Alpha(muted,light?(byte)28:(byte)24)),(1,Alpha(muted,0)));
                d.DrawGeometry(null,Stroke(trim,1.0),Line(At(.023,top+26),At(.198,top+42),At(.257,center-39),At(.207,vanish+26),At(.128,bottom-15)));
                // Low-density, deterministic etched details on the two
                // outboard surfaces only. No animated noise or fake data.
                var grain=Paint(Alpha(muted,light?(byte)13:(byte)16));
                for(int i=0;i<61;i++)
                {
                    double x=.03+((i*37%61)+.4)/61*.17;
                    double y=top+52+((i*23%61)+.2)/61*Math.Max(1,bottom-top-102);
                    var at=At(x,y);
                    d.DrawEllipse(grain,null,at,(i%5==0 ? .65:.34),(i%5==0 ? .65:.34));
                }

                // Fixed floor structure, not a second steering trail.
                // The original PitRoad still owns every real motion cue.
                var floorWedge=Polygon(At(.046,bottom-3),At(.18,bottom-3),At(.404,vanish+34),At(.35,vanish+35));
                d.DrawGeometry(Linear(new Point(.5,0),new Point(.5,1),
                    (0,Alpha(accent,0)),(.45,Alpha(accent,light?(byte)7:(byte)9)),
                    (1,Alpha(accent,light?(byte)14:(byte)18))),null,floorWedge);
                for(int j=0;j<3;j++)
                {
                    double outer=.042+j*.039,inner=.352+j*.018;
                    var stripe=Linear(new Point(.5,0),new Point(.5,1),
                        (0,Alpha(accent,0)),(.39,Alpha(accent,light?(byte)15:(byte)24)),
                        (.85,Alpha(accent,light?(byte)34:(byte)55)),(1,Alpha(accent,0)));
                    d.DrawLine(Stroke(stripe,j==1?1.25:.7),At(inner,vanish+35),At(outer,bottom-3));
                }
            }
            // Reserve a genuinely darker lower information bay behind the
            // original status and diagnostic controls. No new text or cards.
            d.DrawRectangle(Linear(new Point(.5,0),new Point(.5,1),
                (0,Alpha(floor,0)),(.44,Alpha(floor,145)),(1,Alpha(floor,235))),null,new Rect(0,bottom-18,w,h-bottom+18));
            var rule=Stroke(Linear(new Point(0,.5),new Point(1,.5),
                (0,Alpha(muted,0)),(.18,Alpha(muted,light?(byte)33:(byte)23)),
                (.82,Alpha(muted,light?(byte)33:(byte)23)),(1,Alpha(muted,0))),.8);
            d.DrawLine(rule,P(.06,bottom+1),P(.94,bottom+1));
        }
        shell.Freeze();

        scenes=new DrawingGroup[4];
        for(int level=0;level<scenes.Length;level++)
        {
            var scenery=new DrawingGroup();
            using(var d=scenery.Open())
            {
                // Soft neutral lift immediately behind the real dark rim.
                // The hue is only a slight livery tint; red stays a local
                // accent and the steering control remains the visual hero.
                Color focus=Mix(light?muted:ink,accent,.11+level*.017);
                byte intensity=(byte)(light?15+level*3:31+level*7);
                d.DrawEllipse(Radial(focus,intensity,.49),null,P(.5,center-7),
                    Math.Min(w*.36,diameter*.80),diameter*.62);
                for(int side=-1;side<=1;side+=2)
                {
                    Point At(double x,double y)=>P(side<0?x:1-x,y);
                    d.DrawEllipse(Radial(accent,(byte)(light?8+level*4:14+level*8),.36),null,
                        At(.177,bottom-80),w*.235,Math.Min(166,(bottom-top)*.40));
                    if(level==0)continue;
                    var sideEdge=Linear(new Point(.5,0),new Point(.5,1),
                        (0,Alpha(accent,0)),(.3,Alpha(accent,(byte)(10+level*10))),
                        (.78,Alpha(accent,(byte)(17+level*12))),(1,Alpha(accent,0)));
                    d.DrawGeometry(null,Stroke(sideEdge,1.5),Line(At(.257,center-39),At(.207,vanish+26),At(.128,bottom-15)));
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
            // One light pulse down the same architectural edges while the
            // background settles. Not a cursor/click effect, no false motion.
            double fade=Math.Sin(Math.PI*p)*.78;
            double center=h*.5+8,diameter=PitMetrics.Diameter(Math.Max(0,h-688));
            double fromY=center+diameter*.17,toY=h-146;
            for(int side=-1;side<=1;side+=2)
            {
                Point At(double f)=>new Point(w*(side<0?(.35-.225*f):(.65+.225*f)),
                    fromY+(toY-fromY)*f);
                Point a=At(Math.Max(0,ease-.16)),b=At(ease);
                dc.PushOpacity(fade);dc.DrawLine(glintHalo,a,b);dc.DrawLine(glint,a,b);dc.Pop();
            }
        }
        else dc.DrawDrawing(scenes[State]);
        dc.Pop();
    }
}
