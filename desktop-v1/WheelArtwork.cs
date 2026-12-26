using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace G7Pro;

// Keep the original textured wheel, applying the existing live rotation to one cached drawing.
internal static class WheelArtwork
{
    private static readonly Dictionary<string, DrawingGroup> Artwork = [];
    internal static DrawingGroup For(PitPalette theme)
    {
        // Light and dark share the same leather substrate and badge.
        if (!Artwork.TryGetValue(theme.Inlay, out var drawing))
            Artwork.Add(theme.Inlay, drawing = Create(theme.Inlay));
        return drawing;
    }

    private static DrawingGroup Create(string inlay)
    {
        var wheel = new DrawingGroup();
        var original = new BitmapImage(new Uri("pack://application:,,,/Assets/Wheel.png"));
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
}
