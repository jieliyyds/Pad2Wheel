using System.Diagnostics;
using System.Windows;
using System.Windows.Media;

namespace G7Pro;

internal sealed class EffectBackdrop : FrameworkElement
{
    private readonly bool light;
    private readonly EffectMotion motion = new();
    private EffectInput input;
    private long previous;
    private readonly Pen bright, heat, sleeve;
    private readonly Brush dot, warmDot, coldDot;
    private readonly (double x, double y, double z, double size)[] stars = new (double, double, double, double)[27];
    private const int PaintRate = 30;

    internal EffectBackdrop(Colorset colors)
    {
        light = colors.Light;
        ClipToBounds = true;
        var ice = Colorset.Brush(light ? "#225A7D" : "#93D6F4");
        var ultraviolet = Colorset.Brush(light ? "#575390" : "#A8A6FA");
        bright = Pen(ice, .95, .9);
        sleeve = Pen(ultraviolet, .17, 6.4);
        heat = Pen(colors.Warm, .71, 2.7);
        dot = Dot(colors.Muted, .45);
        warmDot = Dot(colors.Warm, .54);
        coldDot = Dot(ice, .65);
        uint seed = 2319;
        double Rand() { seed = unchecked(seed * 1664525 + 1013904223); return (seed >> 8) / 16777216d; }
        for (int i = 0; i < stars.Length; i++)
        {
            double theta = Math.Tau * Rand(), d = .35 + .95 * Rand();
            stars[i] = (Math.Cos(theta) * d, Math.Sin(theta) * d, Rand(), .5 + 1.25 * Rand());
        }
    }
    private static Brush Dot(Brush color, double opacity)
    {
        var b = color.Clone();
        b.Opacity = opacity;
        b.Freeze();
        return b;
    }
    private static Pen Pen(Brush color, double opacity, double width)
    {
        var p = new Pen(Dot(color, opacity), width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        p.Freeze();
        return p;
    }

    internal void Clear()
    {
        if (input != default || motion.Moving || motion.Energy > 0) Show(default);
        previous = 0;
    }
    internal void Show(EffectInput next, long? fixedTime = null)
    {
        long now = fixedTime ?? Stopwatch.GetTimestamp();
        bool changed = next != input;
        // Loss/sync is drawn immediately; do not throttle safety/display clearing.
        if (next.Mode == 0)
        {
            motion.Clear(); previous = 0; input = next;
            if (changed) InvalidateVisual();
            return;
        }
        if (!changed && !motion.Moving) return;
        if (previous != 0 && now - previous < Stopwatch.Frequency / PaintRate && next.Mode == input.Mode) return;
        if (next.Mode != input.Mode) motion.Clear();
        motion.Step(next, previous == 0 ? 1d / PaintRate : (now - previous) / (double)Stopwatch.Frequency);
        input = next;
        previous = now;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (RenderSize.Width < 2 || RenderSize.Height < 2) return;
        double w = RenderSize.Width, h = RenderSize.Height;
        double turn = input.Turn.GetValueOrDefault(), brake = input.Brake.GetValueOrDefault(), energy = motion.Energy;
        if (input.Mode != 0) dc.PushOpacity(input.Mode == 1 ? .55 : input.Mode == 2 ? .73 : 1);
        Warp(dc, w, h, turn, brake, energy);
        if (input.Mode != 0) dc.Pop();
    }

    private void Warp(DrawingContext dc, double w, double h, double turn, double brake, double energy)
    {
        // One sparse field: the exact same distant lights become trails.
        // No rings, galaxy, horizon, floating map or extra animation at idle.
        for (int i = 0; i < stars.Length; i++)
        {
            var star = stars[i];
            double z = (star.z + motion.Phase * 2) % 1;
            double az = Math.Atan2(star.y, star.x);
            double ridge = Math.Sqrt(star.x * star.x + star.y * star.y);
            double fade = Math.Clamp((z - .15) * 4, 0, 1) * Math.Clamp((1 - z) * 6, 0, 1);
            Point At(double depth)
            {
                var p = EffectSpace.Front(az, depth, turn, brake);
                return new(w * (.5 + (p.X-.5) * (ridge*.48+.48)), h * (.51 + (p.Y-.51) * (ridge*.58+.51)));
            }
            var head = At(z);
            fade *= Math.Clamp(Math.Min(Math.Min(head.X/w, 1-head.X/w), Math.Min(head.Y/h, 1-head.Y/h)) * 8, 0, 1);
            if (fade < .018) continue;
            double tailLength = energy * (.14 + star.size * .142) * (1 - .86 * brake);
            if (tailLength > .018)
            {
                var tail = At(Math.Max(.04, z - tailLength));
                dc.PushOpacity(fade * (.43 + .57 * energy));
                if (!light && i % 9 == 0) dc.DrawLine(sleeve, tail, head);
                dc.DrawLine(brake > .12 ? heat : bright, tail, head);
                dc.Pop();
            }
            dc.PushOpacity(fade * (input.Mode == 0 ? .52 : .73));
            double size = .65 + .65 * star.size * z;
            dc.DrawEllipse(brake > .12 ? warmDot : i % 3 == 0 ? coldDot : dot, null, head, size, size);
            dc.Pop();
        }
    }

}
