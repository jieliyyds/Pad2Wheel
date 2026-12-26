using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace G7Pro;

// Original shipped Wheel.png, exact 800x800 drawing/pivot and familiar P2W
// inlays preserved. Only the finite assembly contour follows the asset outline.
internal static class WheelArtwork
{
    private const int Count=72;
    private static readonly Dictionary<string,DrawingGroup> Artwork=[],Orbit=[];
    private static readonly Dictionary<string,(Brush[] Points,Pen Lead,Pen Echo)> RevealPaint=[];
    private static Geometry Shape(string value)
    {
        var g=Geometry.Parse(value);g.Freeze();return g;
    }
    // Fitted to the existing 800px bitmap's exterior alpha contour, projected
    // to the original 608px dial. This is only the assembly-particle target.
    private static readonly Geometry Outer=Shape("M304,116.3 C416.5,116.3 470.2,120.6 521.1,165.2 C557.9,206 558,248.7 558,304 C558,359.3 557.9,402 521.1,442.8 C470.2,487.4 416.5,491.7 304,491.7 C191.5,491.7 137.8,487.4 86.9,442.8 C50.1,402 50,359.3 50,304 C50,248.7 50.1,206 86.9,165.2 C137.8,120.6 191.5,116.3 304,116.3 Z");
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
        // Light and dark share the same leather substrate and badge.
        if (!Artwork.TryGetValue(theme.Inlay, out var drawing))
            Artwork.Add(theme.Inlay, drawing = Create(theme.Inlay));
        return drawing;
    }

    private static BitmapImage bitmap;
    private static BitmapImage Original()
    {
        if(bitmap is not null)return bitmap;
        var original=new BitmapImage();
        original.BeginInit();
        original.UriSource=new Uri("pack://application:,,,/Assets/Wheel.png");
        original.CacheOption=BitmapCacheOption.OnLoad;
        original.EndInit();
        original.Freeze();
        return bitmap=original;
    }
    private static DrawingGroup Create(string inlay)
    {
        var wheel = new DrawingGroup();
        var original = Original();
        using (var dc = wheel.Open())
        {
            // Author the badge in the asset's native 800 × 800 coordinates. All four
            // edges are solid #202A34, clear of the lower stripe, screws and frame.
            dc.PushTransform(new ScaleTransform(608.0 / 800, 608.0 / 800));
            dc.DrawImage(original, new Rect(0, 0, 800, 800));
            // Mask the two small contrast inlays only. The bitmap, leather texture,
            // screws, silhouette, spokes, lighting and pivot stay exactly as shipped.
            var accent = Colorset.Brush(inlay);
            dc.DrawGeometry(Colorset.Brush("#0C1015"), null, Geometry.Parse("M366 159H436L422 194H380Z"));
            dc.DrawGeometry(accent, null, Geometry.Parse("M376 160H426L417 182H385Z"));
            dc.DrawLine(new Pen(Colorset.Brush("#70FFFFFF"), 2), new Point(379, 163), new Point(423, 163));
            // Beveled hub fascia, deliberately bounded by the original badge.
            // Cache this gradient once; never animate a fresh raster per frame.
            var satin=new LinearGradientBrush(Color.FromRgb(45,58,69),Color.FromRgb(23,31,42),90);
            satin.GradientStops.Insert(1,new GradientStop(Color.FromRgb(31,41,51),.38));
            satin.Freeze();
            dc.DrawRectangle(satin, null, new Rect(345, 374, 110, 79));
            dc.DrawLine(new Pen(Colorset.Brush("#477F8B96"),1),new Point(347,375),new Point(453,375));
            dc.DrawLine(new Pen(Colorset.Brush("#93111720"),1),new Point(347,452),new Point(453,452));
            for(int i=0;i<4;i++)
            {
                double y=419+i*4;
                dc.DrawLine(new Pen(Colorset.Brush("#20FFFFFF"),.65),new Point(349,y),new Point(451,y));
            }
            dc.DrawGeometry(Colorset.Brush("#53606B"), null, Geometry.Parse("M360 442H445L439 448H354Z"));
            dc.DrawGeometry(accent, null, Geometry.Parse("M360 442H388L382 448H354Z"));
            var mark = new FormattedText("P2W", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface("Bahnschrift"), 46, accent, 1);
            dc.DrawText(mark, new Point(400 - mark.Width / 2, 404 - mark.Height / 2));
            dc.Pop();
        }
        if (wheel.CanFreeze) wheel.Freeze();
        return wheel;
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
        // Two guided fronts from the unique top position trace the original wheel edge,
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
            var start=c+normal*Math.Min(269,v.Length+17+(i%4)*8);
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
