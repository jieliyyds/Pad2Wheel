using System.Diagnostics;
using System.Windows;
using System.Windows.Media;

namespace G7Pro;

// A pair of quiet signal lanes, never another measurement or fake road speed.
// All moving light comes from the existing real input sample/event timestamps.
internal sealed class PitRoad : FrameworkElement
{
    private readonly RoadMotion pose = new();
    private readonly (Pen Lead,Pen Shoulder,Pen Rail) left,right;
    private readonly Pen glow,head,tail,cross;
    private readonly Brush spark;
    private bool linked,output;
    private MotionInk.Scene cue=MotionInk.Scene.None;
    private long cueAt,trailAt,lastPaint;
    private double cuePhase=1,trailFade,trailPhase;
    private int trailDirection;
    internal int CueStarts {get;private set;}
    internal bool CueActive=>cue!=MotionInk.Scene.None&&cuePhase<1;
    internal bool TrailActive=>trailFade>0;

    internal PitRoad(Colorset colors)
    {
        left=Rails(colors,-1);right=Rails(colors,1);cross=Stroke(colors.Muted,.12,1);
        var accent=((SolidColorBrush)colors.Accent).Color;
        var ink=((SolidColorBrush)colors.Ink).Color;
        var bright=new SolidColorBrush(CockpitPolish.Mix(accent,ink,.27));bright.Freeze();
        glow=Stroke(colors.Accent,.17,6.8);
        tail=Stroke(colors.Accent,.55,1.3);
        head=Stroke(bright,.94,2.0);
        spark=CockpitPolish.Tint(bright,214);
        Unloaded+=(_,_)=>ClearMotion();
    }

    private static Pen Stroke(Brush paint,double opacity,double thickness)
    {
        var brush=paint.Clone();brush.Opacity=opacity;brush.Freeze();
        var pen=new Pen(brush,thickness){StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round};
        pen.Freeze();return pen;
    }
    private static Pen Feather(Brush source,double width,byte peak,int side)
    {
        var c=((SolidColorBrush)source).Color;
        var b=new LinearGradientBrush
        {
            StartPoint=new Point(side<0?1:0,.5),EndPoint=new Point(side<0?0:1,.5)
        };
        Color Tint(double v)=>Color.FromArgb((byte)Math.Round(peak*v),c.R,c.G,c.B);
        b.GradientStops.Add(new GradientStop(Tint(.62),0));
        b.GradientStops.Add(new GradientStop(Tint(1),.26));
        b.GradientStops.Add(new GradientStop(Tint(.58),.71));
        b.GradientStops.Add(new GradientStop(Tint(0),1));b.Freeze();
        var pen=new Pen(b,width){StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round};
        pen.Freeze();return pen;
    }
    private static (Pen,Pen,Pen) Rails(Colorset c,int side)=>
        (Feather(c.Muted,1,65,side),Feather(c.Muted,1,54,side),Feather(c.Accent,1.4,150,side));

    internal void PlayCue(MotionInk.Scene scene,bool actualLink,long now)
    {
        if(!actualLink||scene is not (MotionInk.Scene.Link or MotionInk.Scene.Center or MotionInk.Scene.Live)||
            SystemParameters.HighContrast||(CueActive&&scene==cue))return;
        cue=scene;cueAt=now;cuePhase=0;CueStarts++;
        InvalidateVisual();
    }
    private bool ClearDecorations()
    {
        bool changed=CueActive||trailFade>0||pose.Intensity>0;
        cue=MotionInk.Scene.None;cueAt=trailAt=0;cuePhase=1;trailFade=0;trailDirection=0;
        pose.Sample(null,false,false,Stopwatch.GetTimestamp(),Stopwatch.Frequency);
        return changed;
    }
    internal void ClearMotion()
    {
        if(ClearDecorations())InvalidateVisual();
    }

    // Preview thumbnails supply an angle only because they are explicitly
    // marked simulated. The actual home supplies the shared link predicate.
    internal void Sample(double? angle,bool live,bool animate,bool? actualLink=null,long? fixedTime=null)
    {
        long now=fixedTime??Stopwatch.GetTimestamp();
        bool valid=actualLink??angle.HasValue;
        bool authorized=animate&&valid&&!SystemParameters.HighContrast;
        bool newOutput=valid&&live;
        bool stateChanged=linked!=valid||output!=newOutput;
        linked=valid;output=newOutput;
        if(!authorized)
        {
            if(ClearDecorations()||stateChanged)InvalidateVisual();return;
        }
        if(!angle.HasValue||!double.IsFinite(angle.Value))
        {
            // Link cues may run before a preview is available; stale numeric
            // motion must never trail a missing input.
            stateChanged|=trailFade>0;trailFade=0;trailAt=0;trailDirection=0;angle=null;
        }
        bool poseChanged=pose.Sample(angle,live,true,now,Stopwatch.Frequency);
        if(poseChanged&&pose.Trails&&pose.Direction!=0)
        {
            trailAt=now;trailDirection=pose.Direction;trailPhase=pose.Phase;trailFade=1;
        }
        double oldTrail=trailFade,oldCue=cuePhase;
        if(trailFade>0)
            trailFade=Math.Clamp(1-(now-trailAt)/(Stopwatch.Frequency*.158),0,1);
        if(CueActive)
        {
            double duration=cue==MotionInk.Scene.Live ? .68 : cue==MotionInk.Scene.Center ? .57 : .64;
            cuePhase=Math.Clamp((now-cueAt)/(Stopwatch.Frequency*duration),0,1);
            if(cuePhase>=1)cue=MotionInk.Scene.None;
        }
        // Existing presentation samples only; cap optional fading/propagation
        // at the same 30Hz cadence, with immediate state/loss cancellation.
        bool motionChanged=Math.Abs(oldTrail-trailFade)>.001||Math.Abs(oldCue-cuePhase)>.001;
        bool ended=(oldTrail>0&&trailFade==0)||(oldCue<1&&cuePhase==1);
        if(stateChanged||poseChanged||ended||(motionChanged&&now-lastPaint>=Stopwatch.Frequency/30))
        {lastPaint=now;InvalidateVisual();}
    }

    // Historical mechanical study's exact three perspective lanes. The
    // recent packet shader follows this very same curve, never a second road.
    private Point At(int side,double t,double lane=0)=>new(
        ActualWidth/2+side*(58+(379+lane*34)*Math.Pow(t,1.44))+pose.Bend*72*t*t,
        ActualHeight*(.36+.63*t)+lane*3);
    private Geometry Curve(int side,double from,double to,int lane)
    {
        var g=new StreamGeometry();
        using(var c=g.Open())
        {
            c.BeginFigure(At(side,from,lane),false,false);
            for(int i=1;i<=18;i++)c.LineTo(At(side,from+(to-from)*i/18,lane),true,true);
        }
        g.Freeze();return g;
    }
    private void Pulse(DrawingContext d,int side,double location,double intensity,bool inward)
    {
        if(intensity<.015)return;
        location=Math.Clamp(location,.18,1);
        // A curved, graduated optical packet, not a chopped straight line.
        double direction=inward?-1:1;
        double start=Math.Clamp(location-direction*.29,.18,1);
        double shoulder=Math.Clamp(location-direction*.12,.18,1);
        d.PushOpacity(intensity);
        d.DrawGeometry(null,glow,Curve(side,start,location,0));
        d.DrawGeometry(null,tail,Curve(side,start,shoulder,0));
        d.DrawGeometry(null,head,Curve(side,shoulder,location,0));
        d.DrawEllipse(spark,null,At(side,location,0),1.65,1.65);
        d.Pop();
    }

    protected override void OnRender(DrawingContext d)
    {
        if(ActualWidth<1||ActualHeight<1)return;
        d.PushClip(new RectangleGeometry(new Rect(RenderSize)));
        bool hc=SystemParameters.HighContrast;
        for(int side=-1;side<=1;side+=2)
        {
            var paint=side<0?left:right;
            for(int i=3;i<12;i++)
            {
                double t=i/12d;
                d.DrawLine(cross,At(side,t,-.94),At(side,t,1.1));
            }
            for(int lane=-1;lane<=1;lane++)
                d.DrawGeometry(null,lane==0?paint.Lead:paint.Shoulder,Curve(side,.18,1,lane));
            // Steady link looks deliberately calm in every effects mode. No
            // fabricated pulses, speed, progress or input if disconnected.
            if(linked&&!hc)
            {
                d.PushOpacity(output ? .62 : .38);
                d.DrawGeometry(null,paint.Rail,Curve(side,.18,1,0));d.Pop();
            }
            if(!hc&&trailFade>0)
            {
                double p=trailPhase%1;
                bool primary=side==trailDirection;
                bool inward=!primary;
                double location=.35+.65*(primary?p:1-p);
                double energy=trailFade*trailFade*(output ? .84 : .68)*(.36+.64*Math.Sin(Math.PI*p));
                Pulse(d,side,location,energy*(primary?1:.27),inward);
            }
            if(!hc&&CueActive)
            {
                double p=cuePhase,travel=p*p*(3-2*p);
                bool inward=cue!=MotionInk.Scene.Live;
                double location=.18+.82*(inward?1-travel:travel);
                double energy=Math.Sin(Math.PI*p)*.92;
                Pulse(d,side,location,energy,inward);
            }
        }
        d.Pop();
    }
}
