namespace G7Pro;

internal static partial class Verification
{
    private static void TestPalette()
    {
        static double Lum(string color)
        {
            double Channel(int j)
            {
                double n = Convert.ToByte(color.Substring(j, 2), 16) / 255d;
                return n <= .04045 ? n / 12.92 : Math.Pow((n + .055) / 1.055, 2.4);
            }
            return .05 + .2126 * Channel(1) + .7152 * Channel(3) + .0722 * Channel(5);
        }
        static double Contrast(string text, string surface)
        {
            double ratio = Lum(text) / Lum(surface);
            return Math.Max(ratio, 1 / ratio);
        }

        var temp = Path.Combine(Path.GetTempPath(), "p2w-color-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            var path = Path.Combine(temp, "settings.json");
            Require(PitPalette.Resolve(new Profiles(temp).Settings).Key == "apex-dark" && !File.Exists(path),
                "fresh setup: red and black without migration writes");
            const string old = """{"Schema":1,"Preferences":{"Light":true,"Hotkey":"R","Freeze":false,"AutoSwitch":false,"Selected":"ets2","GripFeedback":false}}""";
            foreach (string data in new[] { old, old.Replace("\"Light\":", "\"Livery\":\"orange\",\"Light\":"),
                    old.Replace("\"Light\":", "\"Livery\":null,\"Light\":") })
            {
                File.WriteAllText(path, data);
                var prefs = new Profiles(temp).Settings;
                Require(File.ReadAllText(path) == data && prefs == new Preferences(true, false, false, "R", "ets2", false) &&
                    PitPalette.Resolve(prefs).Key == "apex-light", "migration changed brightness or another preference");
            }
            var store = new Profiles(temp);
            var original = store.Settings;
            var keys = new HashSet<string>();
            foreach (var p in PitPalette.Choices)
            {
                Require(keys.Add(p.Key) && p.Accent != p.Bad && p.Bad != p.Warm && p.Warm != p.Good && p.Bad != p.Good, "danger and protection remain distinct");
                Require(p.Good == (p.Id == PitPalette.Classic ? p.Accent : p.Ready),
                    p.Key + " normal health/output/throttle follows the selected finish, not a fixed green");
                foreach (var surface in new[] { p.Canvas, p.Panel, p.Recess })
                    foreach (var text in new[] { p.Ink, p.Muted, p.Accent, p.Ready, p.Warm, p.Good, p.Bad })
                        Require(Contrast(text, surface) >= 4.5, p.Key + " text/background contrast: " + text);
                Require(Contrast(p.SelectedInk, p.Solid) >= 4.5 && Contrast(p.Inlay, "#202A34") >= 4.5,
                    p.Key + " action and hub contrast");
                store.Save(original with { Light = p.Light, Livery = p.Id });
                var after = new Profiles(temp).Settings;
                Require(PitPalette.Resolve(after) == p && after == store.Settings &&
                    (after with { Light = original.Light, Livery = original.Livery }) == original, "livery-only round trip");
            }
            foreach (string id in EffectLook.Choices)
            {
                store.Save(original with { Effect = id, Livery = PitPalette.Mono });
                var after = new Profiles(temp).Settings;
                Require(after.Effect == id && after.Livery == PitPalette.Mono &&
                    (after with { Effect = original.Effect, Livery = original.Livery }) == original, "effect theme isolation");
            }
            foreach(string mode in new[]{MotionLook.Full,MotionLook.Reduced,MotionLook.Off})
            {
                store.Save(original with {Motion=mode});
                var after=new Profiles(temp).Settings;
                Require(after.Motion==mode&&(after with{Motion=original.Motion})==original,"motion preference isolated round trip");
            }
            string invalid=old.Replace("\"Light\":","\"Motion\":\"unrecognized\",\"Light\":");
            File.WriteAllText(path,invalid);
            Require(new Profiles(temp).Settings==original&&File.ReadAllText(path)==invalid,"unknown motion mode falls back on read without rewriting");
            foreach (var retired in new[] { "pulse", "road", "wind", "rain" })
            {
                var data = old.Replace("\"Light\":", "\"Effect\":\"" + retired + "\",\"Light\":");
                File.WriteAllText(path, data);
                var fallback = new Profiles(temp).Settings;
                Require(fallback == original && File.ReadAllText(path) == data, "retired effect falls back without rewriting preferences");
            }
            Require(keys.Count == 6 && Directory.GetFiles(temp).All(f => (!Path.GetFileName(f).StartsWith("game-") || Path.GetFileName(f)=="game-defaults-v2") &&
                Path.GetFileName(f) != "devices.json"), "theme must not write games or device map");
            Console.WriteLine("PASS: six liveries, theme-coherent healthy telemetry, distinct warning/fault contrast, brightness migration and isolated settings.");
        }
        finally { Directory.Delete(temp, true); }
    }
}
