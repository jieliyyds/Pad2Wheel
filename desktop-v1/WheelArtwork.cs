using System.Windows;
using System.Windows.Media;

namespace G7Pro;

// CONTINUUM / original abstract 2D wheel. Connected Bezier silhouette with
// negative-space apertures, flat optical color fields and no outlined hub.
// No bitmap, texture, bevel, simulated material, or pretend telemetry. 608x608.
internal static class WheelArtwork
{
    private const int Count=72;
    private static readonly Dictionary<string,DrawingGroup> Artwork=[],Orbit=[];
    private static readonly Dictionary<string,(Brush[] Points,Pen Lead,Pen Echo)> RevealPaint=[];
    private static Geometry Shape(string value)
    {
        var g=Geometry.Parse(value);g.Freeze();return g;
    }
    private static readonly Geometry Outer=Shape("M304,82 C426,82 526,181 526,304 C526,427 425,526 304,526 C183,526 82,427 82,304 C82,181 182,82 304,82 Z");
    private static readonly Geometry UpperAperture=Shape("M304,119 C384,119 453,168 481,235 C493,263 493,286 470,301 C449,314 407,311 377,323 C351,333 332,350 304,350 C273,350 251,326 215,321 C181,316 143,313 126,296 C111,280 117,257 128,235 C159,169 225,119 304,119 Z");
    private static readonly Geometry LeftAperture=Shape("M145,345 C164,331 197,336 224,348 C257,363 279,390 285,423 C291,457 282,484 260,485 C229,486 189,461 163,433 C139,407 124,366 145,345 Z");
    private static readonly Geometry RightAperture=Shape("M469,345 C481,356 480,374 470,397 C447,445 401,478 361,485 C335,490 322,475 324,447 C327,409 350,374 387,352 C414,336 451,331 469,345 Z");
    private static readonly Geometry ApexMarker=Shape("M283,83 C297,81.5 311,81.5 325,83 L321,93 Q319.5,98 313,98 H295 Q288.5,98 287,93 Z");
    private static readonly Geometry Brand=Shape("M286,366 L294,354 H300 L292,366 Z M301,366 L309,354 H315 L307,366 Z M316,366 L324,354 H330 L322,366 Z");
    private static Geometry Apertures()
    {
        var g=new GeometryGroup {FillRule=FillRule.EvenOdd};
        g.Children.Add(Outer);g.Children.Add(UpperAperture);
        g.Children.Add(LeftAperture);g.Children.Add(RightAperture);
        g.Freeze();return g;
    }
    private static readonly Geometry Body=Apertures();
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
    // All layers are cached frozen WPF vector drawings. There is no blur,
    // raster effect, ticking material animation, or extra telemetry transform.
    private static Color Mix(Color a,Color b,double amount) => Color.FromRgb(
        (byte)Math.Round(a.R+(b.R-a.R)*amount),
        (byte)Math.Round(a.G+(b.G-a.G)*amount),
        (byte)Math.Round(a.B+(b.B-a.B)*amount));
    private static Color Alpha(Color a,double amount)=>Color.FromArgb(
        (byte)Math.Round(255*Math.Clamp(amount,0,1)),a.R,a.G,a.B);
    private static LinearGradientBrush Plane(Color panel,Color ready,bool light)
    {
        double[] positions=[0,.22,.40,.61,.83,1];
        double[] weights=light?[.84,.68,.48,.63,.39,.58]:[.81,.61,.28,.40,.33,.46];
        var brush=new LinearGradientBrush
        {
            MappingMode=BrushMappingMode.Absolute,StartPoint=new(110,92),EndPoint=new(492,533),
            ColorInterpolationMode=ColorInterpolationMode.SRgbLinearInterpolation
        };
        for(int i=0;i<positions.Length;i++)
            brush.GradientStops.Add(new GradientStop(Mix(panel,ready,weights[i]),positions[i]));
        brush.Freeze();return brush;
    }
    private static RadialGradientBrush Field(Point center,double rx,double ry,params (double offset,Color color)[] stops)
    {
        var brush=new RadialGradientBrush
        {
            MappingMode=BrushMappingMode.Absolute,Center=center,GradientOrigin=center,RadiusX=rx,RadiusY=ry,
            ColorInterpolationMode=ColorInterpolationMode.SRgbLinearInterpolation
        };
        foreach(var stop in stops)brush.GradientStops.Add(new GradientStop(stop.color,stop.offset));
        brush.Freeze();return brush;
    }
    internal static DrawingGroup For(PitPalette theme)
    {
        if(Artwork.TryGetValue(theme.Key,out var old))return old;
        var drawing=new DrawingGroup();
        var ready=Colorset.Brush(theme.Ready).Color;var ink=Colorset.Brush(theme.Ink).Color;
        var accent=Colorset.Brush(theme.Accent);var a=accent.Color;
        var panel=Colorset.Brush(theme.Panel).Color;
        double radiance=theme.Light ? .49 : .77;
        // One unbroken pigmented silhouette with three true transparent cutouts.
        // These broad optical fields are 2D color, not metallic edge lighting.
        var basePlane=Plane(panel,ready,theme.Light);
        // The color is localized to the flowing right-hand spoke; broad neutral
        // tones build contrast without a white outline or a metal reflection.
        var spectral=Field(new(435,324),176,91,(0,Alpha(a,radiance)),
            (.38,Alpha(a,radiance*.68)),(.74,Alpha(a,radiance*.20)),(1,Alpha(a,0)));
        var sweep=Field(new(345,337),204,50,(0,Alpha(Mix(ink,a,.45),.36)),
            (.42,Alpha(ink,.15)),(1,Alpha(ink,0)));
        var crest=Field(new(150,155),181,185,(0,Alpha(ink,theme.Light ? .12 : .31)),
            (.43,Alpha(ink,theme.Light ? .045 : .14)),(1,Alpha(ink,0)));
        var lower=Field(new(262,482),166,84,(0,Alpha(ready,theme.Light ? .065 : .19)),
            (1,Alpha(ready,0)));
        using(var d=drawing.Open())
        {
            d.DrawGeometry(basePlane,null,Body);
            d.DrawGeometry(spectral,null,Body);
            d.DrawGeometry(sweep,null,Body);
            d.DrawGeometry(crest,null,Body);
            d.DrawGeometry(lower,null,Body);
            // The sole strong direction mark and discreet original triple-bar
            // brand are part of the rotating wheel, never a fixed readout.
            d.PushClip(Body);d.DrawGeometry(accent,null,ApexMarker);
            d.DrawGeometry(CockpitPolish.Tint(Colorset.Brush(theme.Light?theme.Panel:theme.Ink),theme.Light?(byte)174:(byte)132),null,Brand);
            d.Pop();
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
        // Two guided fronts from the unique top position trace the real Bezier edge,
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
