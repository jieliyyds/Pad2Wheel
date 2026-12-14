using System.Diagnostics;
using System.Windows;
using System.Windows.Media;

namespace G7Pro;

internal sealed class EffectBackdrop : FrameworkElement
{
    private readonly string look;
    private readonly bool light;
    private readonly EffectMotion motion = new();
    private EffectInput input;
    private long previous;
    private readonly Pen rim, ink, pulse, bright, heat, sleeve;
    private readonly Brush dot, warmDot, coldDot;
    private readonly (double x, double y, double z, double size)[] stars = new (double, double, double, double)[102];
    private const int PaintRate = 30;

    internal EffectBackdrop(Colorset colors, string look)
    {
        this.look = look;
        light = colors.Light;
        ClipToBounds = true;
        rim = Pen(colors.Muted, .16, 1);
        ink = Pen(colors.Muted, .34, 1);
        var ice = Colorset.Brush(light ? "#225A7D" : "#93D6F4");
        var ultraviolet = Colorset.Brush(light ? "#575390" : "#A8A6FA");
        pulse = Pen(ice, .72, 2.7);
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
        var center = new Point(w * .5, h * .54);
        double turn = input.Turn.GetValueOrDefault(), brake = input.Brake.GetValueOrDefault(), energy = motion.Energy;
        if (input.Mode != 0) dc.PushOpacity(input.Mode == 1 ? .55 : input.Mode == 2 ? .73 : 1);
        if (look == EffectLook.Pulse)
            Ring(dc, center, w, h, turn, brake, energy);
        else if (look == EffectLook.Warp)
            Warp(dc, center, w, h, turn, brake, energy);
        else if (look == EffectLook.Road)
            Lane(dc, center, w, h, turn, brake, energy);
        else if (look == EffectLook.Wind)
            Wind(dc, center, w, h, turn, brake, energy);
        else if (look == EffectLook.Rain)
            Rain(dc, center, w, h, turn, brake, energy);
        if (input.Mode != 0) dc.Pop();
    }

    private static void Arc(DrawingContext dc, Point center, double rx, double ry, double from, double to, Pen p)
    {
        Point At(double a) => center + new Vector(Math.Cos(a) * rx, Math.Sin(a) * ry);
        var g = new StreamGeometry();
        using (var draw = g.Open())
        {
            draw.BeginFigure(At(from), false, false);
            draw.ArcTo(At(to), new Size(rx, ry), 0, to - from > Math.PI, SweepDirection.Clockwise, true, false);
        }
        g.Freeze();
        dc.DrawGeometry(null, p, g);
    }
    private void Ring(DrawingContext dc, Point c, double w, double h, double turn, double brake, double energy)
    {
        double ry = h * .415;
        c.X += turn * w * .035;
        c.Y += brake * h * .03;
        double skew = turn * .13;
        for (int side = 0; side < 2; side++)
        {
            double aim = side * Math.PI + skew;
            for (int k = 0; k < 3; k++)
                Arc(dc, c, w * (.312 + .036 * k), ry * (.86 + .09 * k), aim - .68, aim + .68, k == 2 ? ink : rim);
            for (int n = 0; n < 9; n++)
            {
                double a = aim + (n - 4) * .128;
                var direction = new Vector(Math.Cos(a), Math.Sin(a));
                var start = c + new Vector(direction.X * w * .418, direction.Y * ry * 1.12);
                dc.DrawLine(n == 4 ? ink : rim, start, start + direction * (n == 4 ? 14 : 6));
            }
            double force = Math.Max(energy, brake * .72);
            if (force > .01)
            {
                double spread = brake > .08 ? 1 - brake * .18 - motion.Phase * .12 : .80 + motion.Phase * .22;
                dc.PushOpacity(Math.Clamp(.24 + .75 * force, 0, 1));
                var metal = brake > .08 ? heat : pulse;
                double arc = .24 + .28 * force;
                if (!light) Arc(dc, c, w * .394 * spread, ry * spread, aim - arc, aim + arc, sleeve);
                Arc(dc, c, w * .394 * spread, ry * spread, aim - arc, aim + arc, metal);
                Arc(dc, c, w * .400 * spread, ry * spread, aim - arc * .83, aim + arc * .83, bright);
                dc.Pop();
            }
            else if (Math.Abs(turn) > .016 && (turn > 0) == (side == 0))
                Arc(dc, c, w * .394, ry, aim - .17, aim + .17, pulse);
        }
    }

    private void Warp(DrawingContext dc, Point c, double w, double h, double turn, double brake, double energy)
    {
        c.X += turn * w * .09;
        c.Y += brake * h * .07;
        double reach = .23 * energy * (1 - .78 * brake);
        foreach (var star in stars)
        {
            double z = (star.z + 1 - motion.Phase) % 1;
            double opacity = Math.Clamp((z - .025) * 9, 0, 1) * Math.Clamp((.99 - z) * 8, 0, 1);
            Point At(double d)
            {
                double g = .26 / (.12 + d);
                return c + new Vector((star.x * .55 * g - turn * .061 * g * g) * w,
                    (star.y * .59 * g * (1 - brake * .27) + turn * .13 * star.x * g) * h);
            }
            var p = At(z);
            opacity *= Math.Min(Math.Clamp(Math.Min(p.X / w, 1 - p.X / w) * 14, 0, 1),
                Math.Clamp(Math.Min(p.Y / h, 1 - p.Y / h) * 14, 0, 1));
            if (opacity < .036) continue;
            dc.PushOpacity(opacity);
            if (reach > .012)
            {
                var tail = At(z + reach * (star.size * .43 + .4));
                if (!light && star.size > 1.32) dc.DrawLine(sleeve, tail, p);
                dc.DrawLine(brake > .08 ? heat : bright, tail, p);
            }
            dc.DrawEllipse(brake > .08 ? warmDot : energy > .06 ? coldDot : dot, null, p, star.size, star.size);
            dc.Pop();
        }
    }
    private void Lane(DrawingContext dc, Point c, double w, double h, double turn, double brake, double energy)
    {
        // The world points share the same bend; lanes curve, rather than the panel tilting.
        c.X += turn * w * .071;
        c.Y -= h * (.125 + brake * .035);
        double Phase(double at, double lane)
        {
            double depth = Math.Clamp(at, 0, 1);
            return c.X + lane * w * (.105 + .54 * depth * depth)
                - turn * w * .22 * depth * depth * depth;
        }
        Point PointAt(double at, double lane) => new(Phase(at, lane), c.Y + h * (.06 + .47 * at * (1 - brake * .18)));
        for (int lane = -4; lane <= 4; lane++)
        {
            var path = new StreamGeometry();
            using (var b = path.Open())
            {
                double x = lane / 4d;
                b.BeginFigure(PointAt(0, x), false, false);
                for (int i = 1; i <= 14; i++) b.LineTo(PointAt(i / 14d, x), true, true);
            }
            path.Freeze();
            if (lane is -2 or 2 && energy > .04)
            {
                if (!light) dc.DrawGeometry(null, sleeve, path);
                dc.DrawGeometry(null, brake > .12 ? heat : bright, path);
            }
            else dc.DrawGeometry(null, lane is -4 or 4 ? ink : rim, path);
        }
        for (int i = 0; i < 13; i++)
        {
            double f = (i / 13d + motion.Phase) % 1, z = Math.Pow(f, 2);
            double fade = Math.Min(f * 6, (1 - f) * 9);
            dc.PushOpacity(Math.Clamp(fade, 0, 1) * (.40 + energy * .60));
            dc.DrawLine(i % 3 == 0 ? ink : rim, PointAt(z, -1), PointAt(z, 1));
            for (int side = -1; side <= 1; side += 2)
            {
                var start = PointAt(z, side * .92);
                double post = (3 + z * 15) * (1 + energy * .33);
                dc.DrawLine(brake > .08 ? heat : bright, start, start - new Vector(side * .14 * post, post));
            }
            dc.Pop();
        }
    }

    private void Wind(DrawingContext dc, Point c, double w, double h, double turn, double brake, double energy)
    {
        double bank = turn * .19;
        for (int side = -1; side <= 1; side += 2)
            for (int i = 0; i < 5; i++)
            {
                double plane = i / 4d;
                Point At(double z)
                {
                    double lift = Math.Exp(-Math.Pow((z - .51) * (5 + plane), 2));
                    return c + new Vector((z - .5) * w, h * (side * (.096 + plane * .067 + lift * (.14 - plane * .045) * (1 - brake * .45))
                        + bank * (z - .42)));
                }
                var p = new StreamGeometry();
                using (var v = p.Open())
                {
                    v.BeginFigure(At(0), false, false);
                    for (int n = 1; n <= 16; n++) v.LineTo(At(n / 16d), true, true);
                }
                p.Freeze();
                dc.DrawGeometry(null, i is 0 or 4 ? ink : rim, p);
                if (energy > .018)
                {
                    double head = .08 + .84 * ((motion.Phase + .173 * i + (side == 1 ? .27 : 0)) % 1);
                    double width = .04 + .13 * energy;
                    Point start = At(Math.Max(.01, head - width)), end = At(head);
                    dc.PushOpacity(.38 + .62 * energy);
                    if (!light) dc.DrawLine(sleeve, start, end);
                    dc.DrawLine(brake > .08 ? heat : pulse, start, end);
                    dc.Pop();
                }
            }
    }

    private void Rain(DrawingContext dc, Point c, double w, double h, double turn, double brake, double energy)
    {
        double flow = energy * (1 - brake * .68);
        for (int i = 0; i < 51; i++)
        {
            var bead = stars[i];
            // Wind carries droplets away from the glass center; brake makes drips vertical.
            double f = (bead.z + motion.Phase * (1 - brake * .59)) % 1;
            double spread = .28 + .72 * f;
            double y = (.11 + (bead.y * .32 + .5 + f * .16) % .85) * h;
            var p = new Point(c.X + (bead.x * spread - turn * .12 * f) * w * .47, y);
            if (p.Y < .038 * h || p.Y > .955 * h) continue;
            double vignette = Math.Clamp(Math.Min(p.X / w, 1 - p.X / w) * 12, 0, 1) *
                Math.Clamp(Math.Min(p.Y / h, 1 - p.Y / h) * 10, 0, 1);
            dc.PushOpacity(vignette);
            double r = bead.size * (i % 8 == 0 ? 2.3 : 1.1);
            if (flow > .025 || brake > .10)
            {
                double tail = flow * (13 + 45 * bead.size);
                var start = p - new Vector((bead.x - turn * .51) * tail * (1 - brake * .7), brake * 25 - bead.y * tail);
                if (!light) dc.DrawLine(sleeve, start, p);
                dc.DrawLine(brake > .12 ? heat : rim, start, p);
            }
            dc.DrawEllipse(null, ink, p, r, r * 1.36);
            dc.DrawEllipse(brake > .12 ? warmDot : coldDot, null, p - new Vector(r * .27, r * .44), r * .37, r * .54);
            dc.Pop();
        }
    }
}
