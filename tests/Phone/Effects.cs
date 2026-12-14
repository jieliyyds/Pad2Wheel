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
