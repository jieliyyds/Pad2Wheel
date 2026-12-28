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
    // The actual artwork's solid alpha mask supplies a second, interior cloud.
    // Build once, while loading the pre-existing artwork, not during telemetry.
    private static Point[] SolidTargets;
    internal static int AssemblyTargetCount => SolidTargets?.Length??0;
    private static Point[] SampleSolid(BitmapSource image)
    {
        var bgra=new FormatConvertedBitmap(image,PixelFormats.Bgra32,null,0);
        int width=bgra.PixelWidth,height=bgra.PixelHeight,stride=width*4;
        var pixels=new byte[stride*height];bgra.CopyPixels(pixels,stride,0);
        var result=new List<Point>();
        // Stratified, deterministic jitter: no rectangular lattice or noise
        // flashing in a new position at each frame. Reject transparent cut-outs.
        for(int row=0;row<24;row++)
        for(int col=0;col<24;col++)
        {
            int i=row*24+col;
            if((i*37+row*13)%5==0)continue;
            int x=Math.Clamp((int)((col+.19+(i*19%17)/26d)*width/24),0,width-1);
            int y=Math.Clamp((int)((row+.19+(i*11%17)/26d)*height/24),0,height-1);
            if(pixels[y*stride+x*4+3]<205)continue;
            var target=new Point(x*608d/width,y*608d/height);
            if((target-new Point(304,304)).Length>263)continue;
            result.Add(target);
        }
        // The production asset is 800x800; keep a bounded cost even if the
        // bitmap is unexpectedly all-opaque in future.
        return result.Count<=184?result.ToArray():result.Where((_,i)=>i*184/result.Count!=(i+1)*184/result.Count).ToArray();
    }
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
        SolidTargets??=SampleSolid(original);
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
            paint=(points,Stroke(a,2.0,184),Stroke(a,6,28));RevealPaint.Add(theme.Key,paint);
        }
        // Send a fine paired edge trace around the original silhouette. It
        // joins the particle cloud only during the finite assembly.
        double progress=Math.Clamp((p-.24)/.49,0,1);
        int trace=Math.Clamp((int)Math.Round(progress*Count/2),0,Count/2);
        double light=Math.Sin(Math.PI*progress)*Math.Clamp((.90-p)*6,0,1);
        if(trace>0&&light>.001)
        {
            d.PushOpacity(light);
            d.DrawGeometry(null,paint.Echo,RevealTraces[trace]);
            d.DrawGeometry(null,paint.Lead,RevealTraces[trace]);
            d.Pop();
        }
        var center=new Point(304,304);
        var cloud=SolidTargets??Array.Empty<Point>();
        // A short inward spiral lands on the real wheel material, including
        // spokes and hub; holes remain empty at convergence. Particles are
        // always inside the old scale. No particle creates any input signal.
        for(int i=0;i<cloud.Length+Targets.Length;i++)
        {
            bool contour=i>=cloud.Length;
            var target=contour?Targets[i-cloud.Length]:cloud[i];
            Vector radial=target-center;
            double distance=radial.Length;
            if(distance<1)radial=new Vector(0,-1);else radial.Normalize();
            Vector tangent=new(-radial.Y,radial.X);
            double delay=(i*17%19)*.009+(contour ? .045 : 0);
            double q=Math.Clamp((p-delay)/.57,0,1);
            if(q<=0)continue;
            double settle=1-Math.Pow(1-q,2.7);
            // The two directions curl toward the same target, never orbit
            // independently of the entity or extend out over the readouts.
            double source= Math.Min(264,Math.Max(distance+22,228+(i%7)*5));
            Point point=center+radial*(source+(distance-source)*settle)
                +tangent*((i%2==0?-1:1)*34*Math.Sin(Math.PI*q)*(1-q));
            Vector bounded=point-center;
            if(bounded.Length>267){bounded.Normalize();point=center+bounded*267;}
            double fade=Math.Clamp((.91-p)*7,0,1);
            double intensity=Math.Clamp(q*9,0,1)*(.45+.55*Math.Sin(Math.PI*q*.85))*fade;
            int level=Math.Clamp((int)Math.Round(intensity*8),0,8);
            if(level==0)continue;
            double radius=(contour?1.35:1.05)+(i%4)*.32;
            d.DrawEllipse(paint.Points[level],null,point,radius,radius);
            // Short directional white-hot filament on a sparse subset only.
            // No glow bitmap/shader or screen-wide bloom layer.
            if(contour&&i%4==0&&q<.83&&level>=3)
            {
                var tip=point+radial*4;
                d.DrawLine(paint.Lead,point,tip);
            }
        }
    }
}
