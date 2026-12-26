namespace G7Pro;

internal static class PitMetrics
{
    // A common 1600 DIP grid. Spend extra height on the angle, lists and curves,
    // never by stretching text or the wheel. Pillarbox only outside the design range.
    internal static double Extra(double width, double height) =>
        Math.Clamp(height * 1600 / Math.Max(1, width) - 824, 0, 480);
    internal static bool Drag(double x, double y, double nextX, double nextY, double dx, double dy) =>
        Math.Abs(nextX - x) >= Math.Max(4, dx) || Math.Abs(nextY - y) >= Math.Max(4, dy);
    internal static bool Target(double x, double y, double width, double height) =>
        width > 0 && height > 0 && x >= -16 && x < width && y >= 0 && y < height;
    internal static double DialogScale(double screenWidth, double screenHeight, double designWidth, double designHeight) =>
        Math.Min(1, Math.Min(Math.Max(1, screenWidth - 16) / designWidth, Math.Max(1, screenHeight - 16) / designHeight));
    // Restore the accepted mechanical study (4250d55) proportions, including
    // the original full 608-unit bitmap. Its alpha extends no more than 263
    // units from center at any angle; the old cursor reaches radius 291.
    internal const double DialNative=608, DialScaleRadius=287, DialOuterRadius=292, WheelAlphaRadius=263, WheelVisualScale=1;
    internal const double DialReadoutHeight=52, DialCaptionHeight=21, DialStatusTop=547;
    internal static double Diameter(double extra) => Math.Min(700,396+extra);
    internal static double DialCenter(double extra) => (690+extra)*.5;
    internal static double DialTop(double extra) => DialCenter(extra) - Diameter(extra) * .5;
    // WPF's actual Segoe UI Variable 39 DIP line is 51.873 DIP (measured
    // from the real 1600x900 client fixture). Reserve that full line plus
    // the same scale gap rather than pretending its measured height is 45.
    internal static double DialReadoutTop(double extra) => Math.Max(84,DialCenter(extra)-Diameter(extra)*DialOuterRadius/DialNative-62);
    internal static double WheelInkRadius(double diameter) => diameter * WheelAlphaRadius * WheelVisualScale / DialNative;
    internal static double WheelInkWidth(double diameter) => diameter * (671d/800) * WheelVisualScale;
    internal static double BrandWidth(double width) =>
        Math.Clamp(width - 368 - 39 - (width < 1110 ? 496 : 584), width < 1110 ? 98 : 191, 329);
}

// Purely visual; consumes the existing sampled telemetry, never a source of angular data.
// Distance travelled, not clock time, advances the tail. No extra frame timer.
internal sealed class RoadMotion
{
    internal double Bend { get; private set; }
    internal double Phase { get; private set; }
    internal double Intensity { get; private set; }
    internal bool Trails { get; private set; }
    internal int Direction { get; private set; }
    private double? previous;
    private long lastDraw;
    internal bool Sample(double? angle, bool live, bool animate, long now, long frequency)
    {
        double strength = angle == null || !animate ? 0 : live ? 1 : .37;
        if (strength == 0)
        {
            bool changed = Intensity != 0;
            previous = null;
            Trails = false;Direction=0;
            Phase = Bend = Intensity = 0;
            return changed;
        }
        double current = angle.Value;
        double distance = previous.HasValue ? Math.Abs(current - previous.Value) : 0;
        bool motion = distance >= .18;
        // Settle immediately on mode changes, even if no new angle arrived.
        bool mode = Intensity != strength;
        // A 120 Hz display can present the same 60 Hz sample twice. Keep the
        // stationary tail in place briefly rather than flashing it on alternate frames.
        if (!mode && !motion && (!Trails || now - lastDraw < frequency / 20)) return false;
        if (!mode && motion && now - lastDraw < frequency / 30) return false;
        if (motion && !mode)
        {
            Direction=Math.Sign(current-previous.GetValueOrDefault());
            Phase = (Phase + Math.Min(8, distance) / 34) % 1;
        }
        else Direction=0;
        lastDraw = now;
        Intensity = strength;
        Trails = motion && !mode;
        Bend = Math.Clamp(current / 48, -1, 1);
        previous = current;
        return true;
    }
}
