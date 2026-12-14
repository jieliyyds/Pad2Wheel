namespace G7Pro;

// Display-only. The shared sequence fixtures also run against the browser adapter.
internal static class EffectLook
{
    internal const string Classic = "classic", Pulse = "pulse", Warp = "warp", Road = "road", Wind = "wind", Rain = "rain", Off = "off";
    internal static readonly IReadOnlyList<string> Choices = Array.AsReadOnly(new[] { Classic, Pulse, Warp, Road, Wind, Rain, Off });
    internal static string Key(string key) => key is Pulse or Warp or Road or Wind or Rain or Off ? key : Classic;
    internal static bool Forward(string key) => key is Wind or Warp or Road;
    internal static string Name(string key) => Key(key) switch
    {
        Pulse => "能量脉冲环", Warp => "曲速星海", Road => "红蓝折光",
        Wind => "迎面风洞", Rain => "雨痕玻璃", Off => "关闭", _ => "原版"
    };
}

internal readonly record struct EffectInput(int Mode, double? Turn, double? Gas, double? Brake)
{
    // 0: stopped/unavailable, 1: preview only, 2: ready (no output), 3: active.
    // All values are input fractions, not vehicle speed, G-force or output. Null is unknown.
    internal static EffectInput From(Telemetry view, bool pedals)
    {
        double? steer(double value) => double.IsFinite(value) ? Math.Clamp(value / 90, -1, 1) : null;
        double? turn = view.Fresh && view.Stage == 4 ? steer(view.Angle) : null;
        int mode = turn.HasValue ? view.Live ? 3 : 2 : 0;
        if (mode == 0 && view.Preview is double preview && steer(preview) is double normalized)
            return new(1, normalized, null, null);
        return new(mode, turn, mode >= 2 && pedals ? view.Throttle / 255d : null,
            mode >= 2 && pedals ? view.Brake / 255d : null);
    }
}

internal sealed class EffectMotion
{
    internal double Phase { get; private set; }
    internal double Energy { get; private set; }
    internal bool Moving { get; private set; }
    // Kept out of the physical input path. Long gaps are capped, never catch up.
    internal void Step(EffectInput input, double seconds, bool forwardOnly = false)
    {
        if (input.Mode < 2)
        {
            Clear();
            return;
        }
        double gas = input.Gas.GetValueOrDefault(), brake = input.Brake.GetValueOrDefault();
        gas = gas <= .016 ? 0 : gas;
        brake = brake <= .016 ? 0 : brake;
        double dt = Math.Clamp(seconds, 0, .075);
        double target = gas * (1 - brake);
        Energy += Math.Clamp(target - Energy, -dt * (1.9 + brake * 4), dt * 3.8);
        if (Energy < .002) Energy = 0;
        double flow = Energy * (forwardOnly ? 1 - brake * .92 : 1 - brake * 2);
        Moving = Math.Abs(flow) >= .009 || Energy != target;
        Phase = (Phase + flow * dt * .92 + 1) % 1;
    }
    internal void Clear() { Energy = Phase = 0; Moving = false; }
}

// Deterministic chooser-only demonstration, never fed to the engine or a socket.
internal static class EffectDemo
{
    internal const int Milliseconds = 4000;
    internal static EffectInput At(double milliseconds)
    {
        static double Ramp(double value, double from, double to) => Math.Clamp((value - from) / (to - from), 0, 1);
        return new(3,
            -.72 * Ramp(milliseconds, 1050, 1730) + .72 * Ramp(milliseconds, 2050, 2960),
            .84 * Ramp(milliseconds, 320, 1050) * (1 - Ramp(milliseconds, 2050, 2500)),
            .8 * Ramp(milliseconds, 2050, 2580) * (1 - Ramp(milliseconds, 2960, 3590)));
    }
}

// Shared normalized projection (benchmarked against its Canvas sibling). Trips
// originate near the screen center and increase in apparent size toward the viewer.
internal static class EffectSpace
{
    internal static (double X, double Y) Front(double a, double depth, double turn, double brake)
    {
        double inward = 1 - depth, span = .067 + .82 * depth * depth;
        double yaw = turn * (.109 * inward * inward - .118 * depth * depth);
        double twist = a + turn * .175 * depth;
        return (.5 + yaw + Math.Cos(twist) * span,
            .51 + Math.Sin(twist) * span * (1 - .36 * brake) + .029 * brake * depth);
    }
}
