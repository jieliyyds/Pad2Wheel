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
    private readonly Brush airCold, airWarm, airMist, glassCold, glassWarm, glassBrake;
    private readonly Pen airThreads, lensIce, lensRose;
    private readonly (double x, double y, double z, double size)[] stars = new (double, double, double, double)[102];
    private const int PaintRate = 30;

    internal EffectBackdrop(Colorset colors, string look)
    {
        this.look = look;
        light = colors.Light;
        ClipToBounds = true;
        rim = Pen(colors.Muted, .16, 1);
        airCold = AirSheet(light ? "#3B5B80" : "#587DA8", light ? "#225589" : "#B5D9F4");
        airMist = AirSheet(light ? "#617499" : "#365377", light ? "#668BA9" : "#86B9D7");
        airWarm = AirSheet(light ? "#693E36" : "#CD766A", light ? "#85463D" : "#FFE0B9");
        glassCold = Halo(light ? "#6388C0" : "#437ECF");
        glassWarm = Halo(light ? "#D27777" : "#DD4C60");
        glassBrake = Halo(light ? "#DA7D61" : "#FE634B");
        lensIce = Pen(Colorset.Brush(light ? "#2B5499" : "#A8D7FF"), .66, 1.25);
        lensRose = Pen(Colorset.Brush(light ? "#9C485D" : "#FFAFBC"), .66, 1.25);
        airThreads = Pen(Colorset.Brush(light ? "#364765" : "#C2DFFF"), .82, .86);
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
    private static Brush Halo(string baseColor)
    {
        var hue = (Color)ColorConverter.ConvertFromString(baseColor);
        Color Shade(byte a) => Color.FromArgb(a, hue.R, hue.G, hue.B);
        var halo = new RadialGradientBrush();
        halo.GradientStops.Add(new(Shade(190), 0));
        halo.GradientStops.Add(new(Shade(83), .47));
        halo.GradientStops.Add(new(Shade(28), .75));
        halo.GradientStops.Add(new(Shade(0), 1));
        halo.Freeze();
        return halo;
    }
    private static Brush AirSheet(string shade, string lip)
    {
        var material = new LinearGradientBrush { StartPoint = new Point(0, .85), EndPoint = new Point(.9, .15) };
        var cold = (Color)ColorConverter.ConvertFromString(shade);
        var edge = (Color)ColorConverter.ConvertFromString(lip);
        Color At(Color source, byte alpha) => Color.FromArgb(alpha, source.R, source.G, source.B);
        material.GradientStops.Add(new(At(cold, 0), 0));
        material.GradientStops.Add(new(At(cold, 84), .29));
        material.GradientStops.Add(new(At(edge, 206), .62));
        material.GradientStops.Add(new(At(cold, 0), 1));
        material.Freeze();
        return material;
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
        motion.Step(next, previous == 0 ? 1d / PaintRate : (now - previous) / (double)Stopwatch.Frequency, EffectLook.Forward(look));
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
            Warp(dc, w, h, turn, brake, energy);
        else if (look == EffectLook.Road)
            Prism(dc, w, h, turn, brake, energy);
        else if (look == EffectLook.Wind)
            Wind(dc, w, h, turn, brake, energy);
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

    private void Warp(DrawingContext dc, double w, double h, double turn, double brake, double energy)
    {
        // One sparse field: the exact same distant lights become trails.
        // No rings, galaxy, horizon, floating map or extra animation at idle.
        for (int i = 0; i < 27; i++)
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

    private void Prism(DrawingContext dc, double w, double h, double turn, double brake, double energy)
    {
        // A continuous intangible field: chromatic spill at opposite angles,
        // without a horizon, road, image plate, or stationary "world".
        var c = new Point(w * (.5 + turn * .066), h * (.50 + brake * .035));
        double weight = input.Mode == 0 ? 0 : Math.Max(energy, Math.Abs(turn) * .31);
        double sheen = .21 + .49 * weight;
        for (int side = -1; side <= 1; side += 2)
        {
            Brush color = side < 0 ? glassWarm : glassCold;
            dc.PushOpacity(Math.Clamp(sheen + turn * side * .15, .12, .79));
            var pc = new Point(c.X + side * w * (.37 + energy * .093), c.Y + h * (side * .17 - side * turn * .095));
            dc.DrawEllipse(color, null, pc, w * (.55 + energy * .16), h * (.67 - brake * .25));
            dc.Pop();
            if (brake > .035)
            {
                dc.PushOpacity(brake * .37);
                dc.DrawEllipse(glassBrake, null, new(c.X + side * w * .38, c.Y + h * .43), w * .29, h * .36);
                dc.Pop();
            }
            if (weight < .025) continue;
            for (int i = 0; i < 3; i++)
            {
                double t = (motion.Phase * 2 + i / 3d + (side > 0 ? .23 : 0)) % 1;
                double d = t * t;
                double fade = Math.Min(t * 4, (1-t) * 4) * weight * (1-.72*brake);
                var o = new Point(c.X + w * (side * (.1 + d * .61) - turn * .17 * d), c.Y - h * .095 * side);
                var path = new StreamGeometry();
                using (var v = path.Open())
                {
                    v.BeginFigure(new(o.X + side * w * .11, o.Y - h * (.31 + d * .31)), false, false);
                    v.BezierTo(new(o.X - side * w * .11, o.Y - h * .16), new(o.X - side * w * .053, o.Y + h * .13),
                        new(o.X + side * w * .16, o.Y + h * (.33 + d*.28)), true, false);
                }
                path.Freeze();
                dc.PushOpacity(fade);
                dc.DrawGeometry(null, side < 0 ? lensRose : lensIce, path);
                dc.Pop();
            }
        }
    }

    private void Wind(DrawingContext dc, double w, double h, double turn, double brake, double energy)
    {
        static double Cl(double value) => Math.Clamp(value, 0, 1);
        double intensity = Math.Max(Math.Max(energy, Math.Abs(turn) * .42), brake * .38);
        if (input.Mode == 0 || (intensity < .012 && brake < .03)) return;
        Point At(double azimuth, double depth)
        {
            var p = EffectSpace.Front(azimuth, depth, turn, brake);
            return new(p.X * w, p.Y * h);
        }
        // Broad refractive sheets; each has a feathered envelope and a thin lip.
        // Render these before the instrument, never above the foreground/status.
        double az0 = Math.PI * .15;
        for (int i = 0; i < 14; i++)
        {
            double az = az0 + i * 2.3999632;
            double q = (i * .61803399 + motion.Phase * 2) % 1;
            double tail = Math.Max(.04, q - (.13 + .39 * energy + .18 * brake) * (1 - brake * .57));
            double opacity = Cl((q - .08) * 5) * Cl((.99 - q) * 6) * (.35 + .65 * intensity);
            if (opacity < .016 || q - tail < .024) continue;
            double spread = (.019 + .062 * energy) * (1 - brake * .49);
            var path = new StreamGeometry();
            var lip = new StreamGeometry();
            var veil = new StreamGeometry();
            Point Edge(int n, double side)
            {
                double t = n * .125, depth = tail + (q - tail) * t;
                double bend = Math.Sin(t * Math.PI) * (turn * .10 + (i % 2 == 0 ? .055 : -.055));
                double width = spread * Math.Sin(Math.PI * t) * (.68 + .47 * depth);
                return At(az + bend + width * side, depth);
            }
            using (var shape = path.Open())
            using (var haze = veil.Open())
            using (var shine = lip.Open())
            {
                shape.BeginFigure(Edge(0, 1), true, true);
                haze.BeginFigure(Edge(0, 2.2), true, true);
                shine.BeginFigure(Edge(0, 1), false, false);
                for (int n = 1; n <= 8; n++)
                {
                    var p = Edge(n, 1);
                    shape.LineTo(p, true, false);
                    haze.LineTo(Edge(n, 2.2), true, false);
                    shine.LineTo(p, true, false);
                }
                for (int n = 7; n > 0; n--) { shape.LineTo(Edge(n, -1), true, false); haze.LineTo(Edge(n, -1.8), true, false); }
            }
            path.Freeze();
            lip.Freeze();
            veil.Freeze();
            dc.PushOpacity(opacity);
            dc.PushOpacity(.40);
            dc.DrawGeometry(brake > .16 ? airWarm : airMist, null, veil);
            dc.Pop();
            dc.DrawGeometry(brake > .16 ? airWarm : airCold, null, path);
            if (i % 3 == 0)
            {
                dc.PushOpacity(.35 + energy * .31);
                dc.DrawGeometry(null, airThreads, lip);
                dc.Pop();
            }
            dc.Pop();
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
