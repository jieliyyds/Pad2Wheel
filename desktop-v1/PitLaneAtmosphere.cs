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
    private readonly Pen glint,glintHalo,railStrong,railSoft,whiteRail,ringCore,ringGlow;
    private readonly Brush ember;
    private RectangleGeometry stageClip;
    private double driveTurn,driveGas,driveBrake,driveTravel,lastAngle;
    private long lastSample;
    private bool anchored;
    internal bool DriveVisible=>Math.Abs(driveTurn)>0||driveGas>0||driveBrake>0;
    internal (double Turn,double Gas,double Brake) DriveValues=>(driveTurn,driveGas,driveBrake);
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
        railStrong=Stroke(accent,207,2.4);
        railSoft=Stroke(accent,48,14);
        whiteRail=Stroke(Mix(ink,accent,.22),231,1.3);
        ringCore=Stroke(Mix(accent,ink,.13),150,1.2);
        ringGlow=Stroke(accent,38,10);
        ember=Paint(Alpha(Mix(accent,ink,.21),200));
        IsHitTestVisible=false;Focusable=false;ClipToBounds=true;
        Unloaded+=(_,_)=>{FinishTransition();ClearDrive();};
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
            if(!allow){FinishTransition();ClearDrive();}
            return;
        }
        int from=state;
        FinishTransition();
        state=next;previous=next;
        if(from<0||next<from||!allow){ClearDrive();InvalidateVisual();return;}
        previous=from;
        int token=++generation;Starts++;
        var clock=new DoubleAnimation(0,1,TimeSpan.FromMilliseconds(next==2?1240:next==3?880:1020))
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
        cached=size; stageClip=new RectangleGeometry(new Rect(0,0,w,h),15,15);stageClip.Freeze();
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

    // Passive, input-sampled optical accents. No timers, no fake speed, no
    // output or calibration authority. A stale or disabled path clears at once.
    internal void ClearDrive()
    {
        bool dirty=DriveVisible;
        anchored=false;lastSample=0;driveTurn=driveGas=driveBrake=driveTravel=0;
        if(dirty)InvalidateVisual();
    }
    internal void SampleDrive(bool valid,double angle,byte gas,byte brake,long now)
    {
        if(!valid||!double.IsFinite(angle)||SystemParameters.HighContrast)
        {ClearDrive();return;}
        double dt=anchored?(now-lastSample)/(double)System.Diagnostics.Stopwatch.Frequency:0;
        bool wasVisible=DriveVisible;
        double turn=0;
        if(dt>0&&dt<=.25)
            turn=Math.Clamp((angle-lastAngle)/Math.Max(dt,.016)/400,-1,1);
        // Same timestamp may be observed from both UI paths, not a new sample.
        if(!anchored||dt>0)
        {
            lastAngle=angle;lastSample=now;anchored=true;
            if(dt>0)driveTurn=Math.Abs(turn)<.017?0:turn;
        }
        double newGas=gas/255d,newBrake=brake/255d;
        bool changed=driveGas!=newGas||driveBrake!=newBrake||DriveVisible||wasVisible;
        driveGas=newGas;driveBrake=newBrake;
        if(dt>0&&dt<=.25&&DriveVisible)driveTravel=(driveTravel+dt*(.4+Math.Abs(driveTurn)*1.7+driveGas*.8+driveBrake*.7))%1;
        if(changed||DriveVisible)InvalidateVisual();
    }
    private static Point Polar(Point c,double r,double a)=>new(c.X+Math.Cos(a)*r,c.Y+Math.Sin(a)*r);
    private void Optic(DrawingContext dc,Point a,Point b,double alpha,bool white=false)
    {
        if(alpha<=.005||(b-a).Length<.15)return;
        dc.PushOpacity(Math.Clamp(alpha,0,1));
        dc.DrawLine(railSoft,a,b);dc.DrawLine(railStrong,a,b);
        if(white)dc.DrawLine(whiteRail,a,b);
        dc.Pop();
    }
    private void DrawIgnition(DrawingContext dc,double w,double h,double p)
    {
        // The high-impact choreography occupies the existing peripheral
        // stage, behind the actual instrument. No extra dashboard marks.
        double a=Math.Min(1,p*8)*Math.Min(1,(1-p)*5);
        double ease=1-Math.Pow(1-p,3), cx=w*.5, cy=h*.5+8;
        double radius=Math.Min(w*.22,h*.36);
        var origin=new Point(cx,cy);
        double bottom=Math.Max(cy+30,h-150);
        for(int side=-1;side<=1;side+=2)
        {
            for(int j=0;j<6;j++)
            {
                double q=Math.Clamp((p-j*.045)*1.35,0,1);
                double f=State==2?1-q:q;
                double x0=cx+side*(radius*.83+j*5), y0=cy+radius*.16+j*8;
                double x1=cx+side*(w*.47-j*w*.039), y1=bottom-j*4;
                Point At(double v)=>new(x0+(x1-x0)*v,y0+(y1-y0)*v);
                Optic(dc,At(Math.Max(0,f-.29)),At(Math.Min(1,f+.15)),a*(.75-j*.078),j%3==0);
                // Architectural opposing upper rails respond in the same
                // direction rather than a flash over the text/UI.
                double g=Math.Clamp((p-j*.045)*1.45,0,1);
                var upper=new Point(cx+side*(w*.45-j*w*.035),94+j*11);
                var near=new Point(cx+side*(radius*.92+j*5),cy-42-j*7);
                Point Up(double v)=>upper+(near-upper)*v;
                Optic(dc,Up(Math.Max(0,g-.21)),Up(g),a*(.61-j*.058),j%3==0);
            }
        }
        if(State==2||State==3)
        {
            // One expanding ripple follows the genuine centering/output
            // event; three offset, dotted coronas dissolve into the room.
            for(int band=0;band<3;band++)
            {
                double q=Math.Clamp((p-band*.105)*1.28,0,1);
                double r=radius*(.78+.58*(1-Math.Pow(1-q,2)));
                double fade=Math.Sin(Math.PI*q)*a*(1-band*.22);
                if(fade<=.01)continue;
                dc.PushOpacity(fade);
                for(int tick=0;tick<34;tick++)
                {
                    // no bottom overlap with the existing status controls.
                    double t=(tick*2*Math.PI/34)+band*.13;
                    if(Math.Sin(t)>.72)continue;
                    var start=Polar(origin,r,t);
                    var end=Polar(origin,r+9+band*3,t+.02);
                    dc.DrawLine(ringGlow,start,end);dc.DrawLine(ringCore,start,end);
                    if(tick%4==0)dc.DrawEllipse(ember,null,end,1.7,1.7);
                }
                dc.Pop();
            }
        }
        // Twin top-mounted soft light wave, outward on confirmation.
        double span=w*.38,head=ease*span;
        for(int side=-1;side<=1;side+=2)
            Optic(dc,new Point(cx+side*Math.Max(0,head-90),LightRailY),
                new Point(cx+side*head,LightRailY),a*.72,true);
    }
    private void DrawDrive(DrawingContext dc,double w,double h)
    {
        double cx=w*.5, cy=h*.5+8, radius=Math.Min(w*.22,h*.36);
        for(int side=-1;side<=1;side+=2)
        {
            // Braking left, acceleration right. The only persistent
            // luminosity is proportional to the actual held pedal.
            double pedal=side<0?driveBrake:driveGas;
            double turn=Math.Sign(driveTurn)==side?Math.Abs(driveTurn):0;
            double strength=Math.Max(pedal,turn);
            if(strength<=.005)continue;
            for(int j=0;j<5;j++)
            {
                double q=(driveTravel+j*.17)%1;
                double nearX=cx+side*(radius*.88+j*5);
                double farX=cx+side*(w*.47-j*w*.037);
                double nearY=cy+radius*.12+j*5, farY=h-159-j*6;
                Point At(double v)=>new(nearX+(farX-nearX)*v,nearY+(farY-nearY)*v);
                // Direction derives from measured turning; no movement
                // when neutral and both pedals released.
                if(side<0&&pedal>turn)q=1-q;
                Optic(dc,At(Math.Max(0,q-.22)),At(Math.Min(1,q+.09)),strength*(.84-j*.10),j%2==0);
                if(pedal>.005)
                    Optic(dc,At(.02),At(.02+.88*pedal),pedal*.32,false);
            }
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        if(SystemParameters.HighContrast||ActualWidth<20||ActualHeight<50)return;
        double w=ActualWidth,h=ActualHeight;
        EnsureLayers(w,h);
        dc.PushClip(stageClip);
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
        if(InFlight) DrawIgnition(dc,w,h,p);
        if(DriveVisible) DrawDrive(dc,w,h);
        dc.Pop();
    }
}
