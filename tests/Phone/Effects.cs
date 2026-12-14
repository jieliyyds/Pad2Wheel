using System.Text.Json;

namespace G7Pro;

internal static partial class Verification
{
    private static void TestEffects()
    {
        using var sequence = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "effect-sequence.json")));
        var motion = new EffectMotion();
        foreach (var e in sequence.RootElement.EnumerateArray())
        {
            var w = e.GetProperty("wire");
            double? Real(JsonElement j, string key) => j.TryGetProperty(key, out var v) && v.TryAsNumber(out double f) ? f : null;
            bool Flag(string key) => w.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.True;
            var frame = new Telemetry("test", (int)(Real(w, "stage") ?? 0), Live: Flag("live"), Fresh: Flag("fresh"),
                Angle: Real(w, "angle") ?? 0, Throttle: (byte)(Real(w, "gas") ?? 0), Brake: (byte)(Real(w, "brake") ?? 0),
                Preview: Real(w, "preview"));
            var check = EffectInput.From(frame, Flag("fxPedals"));
            var expected = new EffectInput(e.GetProperty("mode").GetInt32(), Real(e, "turn"), Real(e, "gas"), Real(e, "brake"));
            Require(check == expected, e.GetProperty("name").GetString());
            double old = motion.Energy;
            motion.Step(check, .040);
            Require(e.GetProperty("energy").GetString() switch
            {
                "zero" => motion.Energy == 0,
                "down" => motion.Energy < old,
                _ => motion.Energy > 0
            }, e.GetProperty("name").GetString() + " energy");
        }
        Require(!motion.Moving && motion.Phase == 0, "no residual after loss and reconnect");
        Require(EffectLook.Key(null) == EffectLook.Classic && EffectLook.Choices.Distinct().Count() == EffectLook.Choices.Count,
            "stable style tokens and old default");
        foreach (var (ms,turn,gas,brake) in new (int,double,double,double)[] {
            (0,0,0,0), (1050,0,.84,0), (1730,-.72,.84,0), (2700,-.20571428571428574,0,.8), (4000,0,0,0) })
        {
            var frame = EffectDemo.At(ms);
            Require(frame.Mode == 3 && Math.Abs(frame.Turn.Value-turn)<1e-8 &&
                Math.Abs(frame.Gas.Value-gas)<1e-8 && Math.Abs(frame.Brake.Value-brake)<1e-8, "preview step " + ms);
        }
        Require(EffectLook.Choices.SequenceEqual(new[] { "classic", "warp", "off" }) &&
            new[] { "pulse", "road", "wind", "rain", "unknown" }.All(key => EffectLook.Key(key) == EffectLook.Classic),
            "retired old effects fall back, while off is accessible");
        var far = EffectSpace.Front(.41,.15,0,0);
        var near = EffectSpace.Front(.41,.8,0,0);
        var left = EffectSpace.Front(.41,.8,-.6,0);
        var right = EffectSpace.Front(Math.PI-.41,.8,.6,0);
        Require(near.X-.5 > 3*(far.X-.5), "far-to-near expansion");
        Require(Math.Abs(left.X + right.X - 1)<1e-9 && Math.Abs(left.Y-right.Y)<1e-9, "steering mirror symmetry");
        Require(EffectSpace.Front(.75,.8,0,.8).Y < EffectSpace.Front(.75,.8,0,0).Y, "brake compresses visual field");
        var front = new EffectMotion();
        for (int i = 0; i < 5; i++) front.Step(new(3, 0, .93, 0), .03);
        double priorEnergy = front.Energy, priorPhase = front.Phase;
        front.Step(new(3, 0, 0, .94), .03);
        Require(front.Phase>priorPhase && front.Energy<priorEnergy,"brake slows without reversal");
        Console.WriteLine("PASS: shared effects signal sequence: unavailable, valid 0, preview, acceleration, steering, braking, loss, rejoin");
    }
}

internal static class EffectTestJson
{
    internal static bool TryAsNumber(this JsonElement node, out double value)
    {
        value = 0;
        return node.ValueKind == JsonValueKind.Number && node.TryGetDouble(out value);
    }
}
