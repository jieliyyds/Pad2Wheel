using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace G7Pro;

// VECTOR D / original flat game-HUD geometry. No bitmap, leather, metal,
// bevel, 3D hub, screws or pretend telemetry. 608x608 fixed native coordinates.
internal static class WheelArtwork
{
    private const int Count=72;
    private static readonly Dictionary<string,DrawingGroup> Artwork=[],Orbit=[];
    private static readonly Dictionary<string,(Brush[] Points,Pen Lead,Pen Echo)> RevealPaint=[];
    private static Geometry Shape(string value)
    {
        var g=Geometry.Parse(value);g.Freeze();return g;
    }
    private static readonly Geometry Outer=Shape("M304,76 C406,76 479,120 514,205 C540,271 533,333 499,394 Q474,443 429,470 H179 Q134,443 109,394 C75,333 68,271 94,205 C129,120 202,76 304,76 Z");
    private static readonly Geometry Inner=Shape("M304,111 C392,111 453,151 481,218 C503,273 496,326 468,378 Q448,415 409,435 H199 Q160,415 140,378 C112,326 105,273 127,218 C155,151 216,111 304,111 Z");
    private static readonly Geometry LeftSpoke=Shape("M116,251 L207,276 Q231,282 252,294 L252,321 Q226,319 203,325 L119,344 Z");
    private static readonly Geometry RightSpoke=Shape("M492,240 L405,268 Q380,276 356,294 L356,321 Q380,316 407,322 L490,340 Z");
    private static readonly Geometry LowerSpoke=Shape("M254,343 L280,342 L277,373 L255,435 H218 L250,382 Z M328,342 L354,343 L358,382 L390,435 H353 L331,373 Z");
    private static readonly Geometry[] RevealTraces=BuildTraces();
    private static readonly Point[] Targets=Contour();
    private static Point[] Contour()
    {
        var path=Outer.GetFlattenedPathGeometry();
        var points=new Point[Count];
        for(int i=0;i<Count;i++)path.GetPointAtFractionLength(i/(double)Count,out points[i],out _);
        return points;
    }
    private static Geometry[] BuildTraces()
    {
        var points=Contour();var result=new Geometry[Count/2+1];
        result[0]=Geometry.Empty;
        for(int n=1;n<result.Length;n++)
        {
            var g=new StreamGeometry();
            using(var c=g.Open())
            {
                c.BeginFigure(points[0],false,false);
                for(int j=1;j<=n;j++)c.LineTo(points[j],true,false);
                c.BeginFigure(points[0],false,false);
                for(int j=1;j<=n;j++)c.LineTo(points[Count-j],true,false);
            }
            g.Freeze();result[n]=g;
        }
        return result;
    }
    private static Pen Stroke(Brush color,double width,byte alpha=255)
    {
        var p=new Pen(alpha==255?color:CockpitPolish.Tint(color,alpha),width)
        {StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round,LineJoin=PenLineJoin.Round};
        p.Freeze();return p;
    }
    internal static DrawingGroup OrbitFor(PitPalette theme)
    {
        if(Orbit.TryGetValue(theme.Key,out var old))return old;
        var drawing=new DrawingGroup();
        using(var d=drawing.Open())
        {
            var ink=Colorset.Brush(theme.Ready);
            var p=Stroke(ink,2,theme.Light?(byte)57:(byte)42);
            d.DrawGeometry(null,p,Gauge.Arc(225,-18,18));
            d.DrawGeometry(null,p,Gauge.Arc(225,162,198));
        }
        drawing.Freeze();Orbit.Add(theme.Key,drawing);return drawing;
    }
    internal static DrawingGroup For(PitPalette theme)
    {
        if(Artwork.TryGetValue(theme.Key,out var old))return old;
        var drawing=new DrawingGroup();
        var ready=Colorset.Brush(theme.Ready);var ink=Colorset.Brush(theme.Ink);
        var accent=Colorset.Brush(theme.Accent);var recess=Colorset.Brush(theme.Recess);
        var edge=Stroke(ready,theme.Light?2.8:2.6,213);
        var body=new CombinedGeometry(GeometryCombineMode.Exclude,Outer,Inner);body.Freeze();
        // Flat translucent color plane communicates the D silhouette, not a
        // simulated physical grip. No rendered light direction or depth.
        var from=((SolidColorBrush)ready).Color;var ac=((SolidColorBrush)accent).Color;
        var plane=new LinearGradientBrush(Color.FromArgb(theme.Light?(byte)46:(byte)52,from.R,from.G,from.B),
            Color.FromArgb(theme.Light?(byte)26:(byte)35,ac.R,ac.G,ac.B),0);plane.Freeze();
        using(var d=drawing.Open())
        {
            d.DrawGeometry(plane,null,body);
            d.DrawGeometry(null,edge,Outer);
            d.DrawGeometry(null,Stroke(ready,1.45,146),Inner);
            // Long horizontal shoulders and a lower open Y-fork form a clearly
            // recognisable non-symmetric wheel even at a quarter rotation.
            var spoke=CockpitPolish.Tint(ready,theme.Light?(byte)50:(byte)64);
            var spokeEdge=Stroke(ready,1.8,174);
            foreach(var g in new[]{LeftSpoke,RightSpoke,LowerSpoke})d.DrawGeometry(spoke,spokeEdge,g);
            // Minimal central aperture with flat status lettering. Its asymmetry
            // is orientation, never the fixed angle scale or the numeric readout.
            var hub=Shape("M257,268 H351 L374,292 V331 L350,355 H258 L234,331 V292 Z");
            d.DrawGeometry(CockpitPolish.Tint(recess,224),Stroke(ready,1.7,183),hub);
            var label=new FormattedText("P2W",CultureInfo.InvariantCulture,FlowDirection.LeftToRight,
                new Typeface("Segoe UI"),31,ink,1);
            d.DrawText(label,new Point(304-label.Width/2,311-label.Height/2));
            d.DrawLine(Stroke(ready,1.7,184),new Point(288,340),new Point(320,340));
            // Three distinctive orienting marks: a wide 12:00 accent bar,
            // asymmetric right twin lines and a left single line.
            d.DrawLine(Stroke(accent,6),new Point(268,80),new Point(340,80));
            d.DrawLine(Stroke(accent,2.5,186),new Point(281,98),new Point(327,98));
            d.DrawLine(Stroke(accent,3.2,230),new Point(112,288),new Point(123,307));
            d.DrawLine(Stroke(ready,2.7,220),new Point(491,270),new Point(505,285));
            d.DrawLine(Stroke(ready,2,185),new Point(486,277),new Point(500,292));
        }
        drawing.Freeze();Artwork.Add(theme.Key,drawing);return drawing;
    }
    // Finite, deterministic contour assembly. The drawing is already rotated
    // by the true entity transform; particles never drive that transform.
    internal static void Reveal(DrawingContext d,PitPalette theme,double p)
    {
        if(!RevealPaint.TryGetValue(theme.Key,out var paint))
        {
            var a=Colorset.Brush(theme.Accent);var ink=Colorset.Brush(theme.Ink);
            var points=new Brush[9];
            for(int i=0;i<points.Length;i++)points[i]=CockpitPolish.Tint(i>5?ink:a,(byte)(i*30));
            paint=(points,Stroke(a,3.8,231),Stroke(a,10,38));RevealPaint.Add(theme.Key,paint);
        }
        // Two guided fronts from the unique top position trace the real D edge,
        // then close at the bottom. Cache all partial geometries up front.
        double progress=Math.Clamp((p-.09)/.75,0,1);
        int index=Math.Clamp((int)Math.Round(progress*Count/2),0,Count/2);
        double light=Math.Sin(Math.PI*Math.Min(1,p))*.95;
        if(index>0&&light>.001)
        {
            d.PushOpacity(light);
            d.DrawGeometry(null,paint.Echo,RevealTraces[index]);
            d.DrawGeometry(null,paint.Lead,RevealTraces[index]);
            d.Pop();
        }
        var c=new Point(304,304);
        for(int i=0;i<Count;i++)
        {
            double delay=(i*13%11)*.019;
            double q=Math.Clamp((p-delay)/.59,0,1);
            double smooth=q*q*(3-2*q);
            var target=Targets[i];var v=target-c;
            if(v.Length<1)continue;
            // Sources start just outside the wheel edge but never outside the
            // dial; all points converge to actual cached contour positions.
            var normal=v;normal.Normalize();
            var start=c+normal*Math.Min(250,v.Length+17+(i%4)*8);
            var point=start+(target-start)*smooth;
            double intensity=Math.Sin(Math.PI*q)*.82+Math.Max(0,1-Math.Abs(q-.92)*7)*.90;
            intensity*=Math.Min(1,(1-p)*5);
            int level=Math.Clamp((int)Math.Round(intensity*8),0,8);
            if(level==0)continue;
            double radius=1.5+(i%4)*.55;
            d.DrawEllipse(paint.Points[level],null,point,radius,radius);
        }
    }
}
