using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace G7Pro;

internal sealed class Colorset(bool light)
{
    internal Brush Canvas => Gradient(light ? "#F3F5F7" : "#121923", light ? "#E9EEF2" : "#0C1117");
    internal Brush Panel => Gradient(light ? "#FFFFFF" : "#1E2833", light ? "#F0F3F6" : "#141C25");
    internal Brush Recess => Brush(light ? "#E1E8EE" : "#111921");
    internal Brush Edge => Brush(light ? "#A9B8C5" : "#303D48");
    internal Brush Ink => Brush(light ? "#141A21" : "#E9EFF3");
    internal Brush Muted => Brush(light ? "#455563" : "#A8B3BF");
    internal Brush Accent => Brush(light ? "#315C00" : "#D7F874");
    internal Brush SelectedInk => Brush(light ? "#FFFFFF" : "#101713");
    internal Brush Ready => Brush(light ? "#16616B" : "#83CCDA");
    internal Brush Good => Brush(light ? "#12634C" : "#6EE5AA");
    internal Brush Bad => Brush(light ? "#A12623" : "#FF756E");
    internal Brush Warm => Brush(light ? "#824700" : "#FFCE7C");
    internal bool Light => light;
    internal static SolidColorBrush Brush(string hex) => new((Color)ColorConverter.ConvertFromString(hex));
    private static Brush Gradient(string a, string b) => new LinearGradientBrush(
        (Color)ColorConverter.ConvertFromString(a), (Color)ColorConverter.ConvertFromString(b), new Point(0, 0), new Point(0, 1));
}

internal sealed class CutPanel : System.Windows.Controls.Decorator
{
    internal Brush Fill { get; init; }
    internal Brush Line { get; init; }
    internal Brush Highlight { get; init; }
    internal double Cut { get; init; } = 15;
    internal Thickness Inset { get; init; }

    protected override Size MeasureOverride(Size size)
    {
        if (Child is null) return default;
        Child.Measure(new Size(Math.Max(0, size.Width - Inset.Left - Inset.Right),
            Math.Max(0, size.Height - Inset.Top - Inset.Bottom)));
        return new Size(Child.DesiredSize.Width + Inset.Left + Inset.Right,
            Child.DesiredSize.Height + Inset.Top + Inset.Bottom);
    }

    protected override Size ArrangeOverride(Size size)
    {
        Child?.Arrange(new Rect(Inset.Left, Inset.Top, Math.Max(0, size.Width - Inset.Left - Inset.Right),
            Math.Max(0, size.Height - Inset.Top - Inset.Bottom)));
        return size;
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth - 0.5, h = ActualHeight - 0.5;
        if (w < 1 || h < 1) return;
        double cut = Math.Min(Cut, Math.Min(w, h) / 2);
        var geometry = new StreamGeometry();
        using (var path = geometry.Open())
        {
            path.BeginFigure(new Point(0.5, 0.5), true, true);
            path.PolyLineTo([new Point(w - cut, 0.5), new Point(w, 0.5 + cut), new Point(w, h), new Point(0.5, h)], true, false);
        }
        dc.DrawGeometry(Fill, Line is null ? null : new Pen(Line, 1), geometry);
        if (Highlight is not null)
            dc.DrawLine(new Pen(Highlight, 2), new Point(0.5, 1), new Point(Math.Min(w - cut, 82), 1));
    }
}

internal sealed class Gauge : FrameworkElement
{
    private static readonly BitmapImage Wheel = new(new Uri("pack://application:,,,/Assets/Wheel.png"));
    private readonly Colorset colors;
    internal double Angle { get; set; }
    internal int Range { get; set; } = 900;
    internal Gauge(Colorset palette) => colors = palette;
    private static Point PointAt(double radius, double angle)
    {
        double rad = angle * Math.PI / 180;
        return new Point(304 + Math.Sin(rad) * radius, 304 - Math.Cos(rad) * radius);
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.PushTransform(new ScaleTransform(ActualWidth / 608, ActualHeight / 608));
        dc.DrawEllipse(new RadialGradientBrush(Color.FromArgb(135, 80, 103, 118), Color.FromArgb(0, 80, 103, 118)),
            null, new Point(304, 300), 284, 269);
        for (int value = -120; value <= 120; value += 4)
        {
            bool large = value % 20 == 0;
            dc.DrawLine(new Pen(value == 0 ? colors.Accent : large ? colors.Muted : colors.Edge, large ? 1.65 : 1),
                PointAt(large ? 264 : 272, value), PointAt(280, value));
        }
        var arc = new StreamGeometry();
        using (var geometry = arc.Open())
        {
            geometry.BeginFigure(PointAt(280, -120), false, false);
            geometry.ArcTo(PointAt(280, 120), new Size(280, 280), 0, true, SweepDirection.Clockwise, true, false);
        }
        dc.DrawGeometry(null, new Pen(colors.Edge, 1), arc);
        dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(85, 0, 0, 0)), null, new Point(304, 510), 216, 19);
        dc.PushTransform(new RotateTransform(Angle % 360, 304, 304));
        dc.DrawImage(Wheel, new Rect(0, 0, 608, 608));
        dc.Pop();
        double arcAngle = Math.Clamp(Angle / (Range / 2.0), -1, 1) * 120;
        dc.DrawLine(new Pen(colors.Accent, 2.8), PointAt(257, arcAngle), PointAt(284, arcAngle));
        Digits(dc, "0°", 0, colors.Accent);
        foreach (int factor in new[] { -5, -3, 3, 5 })
        {
            int value = Range * factor / 10;
            Digits(dc, value.ToString("+0;-0") + "°", factor * 24, colors.Muted);
        }
        dc.Pop();
    }

    private void Digits(DrawingContext dc, string value, int angle, Brush color)
    {
        Point at = PointAt(angle == 0 ? 292 : 301, angle);
        var t = new FormattedText(value, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface("Bahnschrift"), 15, color, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        dc.DrawText(t, new Point(at.X - t.Width / 2, at.Y - t.Height / 2));
    }
}

internal sealed class Segments(Colorset colors, bool brake) : FrameworkElement
{
    internal byte Value { get; set; }

    protected override void OnRender(DrawingContext dc)
    {
        double cell = ActualWidth / 20;
        if (cell <= 3 || ActualHeight < 1) return;
        for (int index = 0; index < 20; index++)
        {
            double intensity = Math.Clamp(Value * 20.0 / 255 - index, 0, 1);
            var on = brake ? colors.Bad : colors.Good;
            var area = new Rect(index * cell, 0, cell - 3, ActualHeight);
            dc.DrawRectangle(colors.Edge, null, area);
            if (intensity <= 0) continue;
            dc.PushOpacity(0.45 + intensity * 0.55);
            dc.DrawRectangle(on, null, new Rect(area.X, 0, area.Width * intensity, area.Height));
            dc.Pop();
        }
    }
}

internal sealed class Plot(Colorset colors, bool curve) : FrameworkElement
{
    private readonly Queue<(double Angle, double Pulse)> samples = new();
    internal GameProfile Profile { get; set; } = Profiles.Forza;

    internal void Add(double angle, double pulse)
    {
        samples.Enqueue((angle, pulse));
        while (samples.Count > 150) samples.Dequeue();
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        var area = new Rect(0, 0, ActualWidth, ActualHeight);
        if (area.Width < 2 || area.Height < 2) return;
        dc.DrawRectangle(colors.Recess, new Pen(colors.Edge, 1), area);
        for (int x = 1; x < 10; x++) GridLine(dc, x * area.Width / 10, 0, x * area.Width / 10, area.Height);
        for (int y = 1; y < 4; y++) GridLine(dc, 0, y * area.Height / 4, area.Width, y * area.Height / 4);
        if (curve)
        {
            double width = area.Width * (2 * Profile.Deadzone / Profile.Range);
            dc.PushOpacity(0.18);
            dc.DrawRectangle(colors.Accent, null, new Rect((area.Width - width) / 2, 0, width, area.Height));
            dc.Pop();
            Curve(dc, 100, i => area.Height * (1 - Profile.Output((i / 99.0 - 0.5) * Profile.Range)) / 2, colors.Accent);
            return;
        }
        var values = samples.ToArray();
        Curve(dc, values.Length, i => area.Height * (0.25 - Math.Clamp(values[i].Angle / 900, -0.24, 0.24)), colors.Accent);
        Curve(dc, values.Length, i => area.Height * (0.88 - Math.Clamp(values[i].Pulse, 0, 1) * 0.33), colors.Good);
    }

    private void GridLine(DrawingContext dc, double x1, double y1, double x2, double y2) =>
        dc.DrawLine(new Pen(colors.Edge, 1), new Point(x1, y1), new Point(x2, y2));

    private void Curve(DrawingContext dc, int n, Func<int, double> y, Brush color)
    {
        if (n < 2) return;
        var line = new StreamGeometry();
        using (var path = line.Open())
        {
            path.BeginFigure(new Point(0, y(0)), false, false);
            for (int index = 1; index < n; index++) path.LineTo(new Point(index * ActualWidth / (n - 1), y(index)), true, false);
        }
        dc.DrawGeometry(null, new Pen(color, 1.6), line);
    }
}
