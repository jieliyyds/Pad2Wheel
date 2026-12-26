namespace G7Pro;

internal static partial class Verification
{
    private static void TestPit()
    {
        // Same calculations consumed by the live WPF viewport and pointer code.
        int passes = 0;
        foreach (double scale in new[] { 1d, 1.25, 1.5, 1.75, 2d })
            foreach (var (width, height) in new[] { (900, 570), (1366, 768), (1440, 900), (1600, 900), (1600, 1000), (1920, 1080), (2560, 1440), (3440, 1440), (1080, 1220) })
            {
                double w = width / scale, h = height / scale - 64;
                double extension = PitMetrics.Extra(w, h);
                double zoom = Math.Min(w / 1600, h / (824 + extension));
                double size = PitMetrics.Diameter(extension);
                double center=PitMetrics.DialCenter(extension);
                double outer=size*PitMetrics.DialOuterRadius/PitMetrics.DialNative;
                double wheel=PitMetrics.WheelInkRadius(size);
                Require(zoom>0&&outer-wheel>=18.88&&
                    center-outer-(PitMetrics.DialReadoutTop(extension)+PitMetrics.DialReadoutHeight)>=5&&
                    PitMetrics.DialReadoutTop(extension)-PitMetrics.DialCaptionHeight>=63&&
                    PitMetrics.DialStatusTop+extension-center-wheel>=30,
                    "actual wheel ink, fixed scale, angle and status clear with all-angle margin");
                if(scale==1&&height==900&&width is 1440 or 1600)
                {
                    double scaleDiameter=2*size*PitMetrics.DialScaleRadius/PitMetrics.DialNative*zoom;
                    // Known exact adaptive geometry of the selected 4250d55
                    // source, with the newer measured numeric-line guard.
                    double expectedScale=width==1600?385.1842105:425.5907895;
                    double expectedWheel=width==1600?342.21:378.1085;
                    Require(Math.Abs(scaleDiameter-expectedScale)<.05&&
                        Math.Abs(PitMetrics.WheelInkWidth(size)*zoom-expectedWheel)<.05&&
                        (PitMetrics.DialStatusTop+extension-center-wheel)*zoom>=30&&
                        (center-outer-PitMetrics.DialReadoutTop(extension)-PitMetrics.DialReadoutHeight)*zoom>=8,
                        "original mechanical proportions with real numeric/status clearance");
                }
                if(scale==1&&width==900&&height==570)
                    Require((center-outer-PitMetrics.DialReadoutTop(extension)-PitMetrics.DialReadoutHeight)*zoom>=5,
                        "minimum window keeps the numeric line visibly clear");
                Require(230 + extension * .4 + 184 <= 450 + 5.25 / 6 * extension, "output branch clear of display");
                Require(77 + 5 * 69 + 60 + 5.25 / 6 * extension < 514 + extension, "last socket before instructions");
                Require(730 + 72 + extension <= 824 + extension && (Math.Abs(h - (824 + extension) * zoom) < .01 || extension == 480), "footer remains visible");
                if (width == 1440 && height == 900 && scale == 1)
                    Require(Math.Abs((824 + extension) * zoom - h) < .001 && Math.Abs(w - 1600 * zoom) < .001, "16:10 no bottom band");
                for (int n = 0; n < 6; n++)
                {
                    double offset = (w - 1600 * zoom) / 2;
                    double x = 42 + 539, y = 112 + 77 + n * 69 + (n + .25) / 6 * extension;
                    var samples = new[] { (-12d, 30d, true), (146d, 30d, true), (291d, 59d, true), (-17d, 30d, false), (146d, 61d, false) };
                    foreach (var (dx, dy, hit) in samples)
                    {
                        double physicalX = (offset + (x + dx) * zoom) * scale;
                        double physicalY = (64 + (y + dy) * zoom) * scale;
                        double localX = (physicalX / scale - offset) / zoom - x;
                        double localY = (physicalY / scale - 64) / zoom - y;
                        Require(PitMetrics.Target(localX, localY, 292, 60) == hit, "DIP target mismatch");
                    }
                }
                if (w >= 1320) Require(PitMetrics.BrandWidth(w) + 39 == 368, "wide display header not balanced");
                if (w >= 640) Require(w - PitMetrics.BrandWidth(w) - 39 - 368 > 100, "navigation hit area");
                foreach (var (dw, dh) in new[] { (750, 182), (748, 624), (760, 536), (628, 520) })
                {
                    double ds = PitMetrics.DialogScale(w, h + 64, dw, dh);
                    Require(ds > 0 && ds <= 1 && dw * ds <= w - 15.9 && dh * ds <= h + 48.1,
                        "DPI dialog must fit monitor work area");
                }
                passes++;
            }
        Require(!PitMetrics.Drag(100, 100, 103, 101, 4, 4) && PitMetrics.Drag(100, 100, 104, 100, 4, 4) &&
            PitMetrics.Drag(100, 100, 101, 91, 4, 7), "drag threshold");
        var motion = new RoadMotion();
        Require(motion.Sample(0, false, true, 0, 1000) && !motion.Trails && motion.Intensity < .5, "dim initial preview");
        Require(!motion.Sample(11, false, true, 10, 1000), "no fast background rerender");
        Require(motion.Sample(24, false, true, 34, 1000) && motion.Trails && motion.Bend > 0 && motion.Direction==1, "measured sweep direction");
        var phase = motion.Phase;
        Require(!motion.Sample(24, false, true, 42, 1000) && motion.Trails && motion.Phase==phase,"duplicate presentation must not flicker");
        Require(motion.Sample(24, false, true, 90, 1000) && !motion.Trails && motion.Phase == phase && motion.Bend == .5 && motion.Direction==0, "static arc");
        Require(!motion.Sample(24, false, true, 99000, 1000), "no idle pulse");
        Require(motion.Sample(-360, true, true, 99010, 1000) && motion.Bend == -1 && motion.Intensity == 1, "live left clamp");
        Require(motion.Sample(null, false, true, 99011, 1000) && motion.Bend == 0 && motion.Intensity == 0 && !motion.Trails, "loss cancels now");
        Require(!motion.Sample(65, true, false, 99012, 1000), "reduced motion");
        Console.WriteLine($"PASS: {passes} layout/scale projections, transformed port boundaries, gesture threshold and motion states (math, not WPF)");
    }
}
