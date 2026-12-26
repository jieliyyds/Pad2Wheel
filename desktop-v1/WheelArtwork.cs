using System.Windows.Media;
namespace G7Pro;

// Only two flat, low-contrast arcs show the exact orientation modulo one turn.
// This is an abstract brand accent, not a simulated wheel or a second input.
internal static class WheelArtwork
{
    private static readonly Dictionary<string,DrawingGroup> Artwork=[];
    internal static DrawingGroup For(PitPalette theme)
    {
        string key=theme.Key;
        if(Artwork.TryGetValue(key,out var existing))return existing;
        var drawing=new DrawingGroup();
        using(var d=drawing.Open())
        {
            var ink=Colorset.Brush(theme.Ready);
            var p=new Pen(CockpitPolish.Tint(ink,theme.Light?(byte)57:(byte)42),2)
            {StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round};
            p.Freeze();
            d.DrawGeometry(null,p,Gauge.Arc(225,-18,18));
            d.DrawGeometry(null,p,Gauge.Arc(225,162,198));
        }
        drawing.Freeze();Artwork.Add(key,drawing);return drawing;
    }
}
