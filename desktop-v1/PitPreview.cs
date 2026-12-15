using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using G7Pro.Extensions;
using Pin = G7Pro.RoutingDraft.Pin;

namespace G7Pro;

// Synthetic desktop only. No session, service, host, ports, hotkeys, game files or driver probes.
internal static partial class Verification
{
    internal static int PitPreview(string parent)
    {
        string folder = Path.Combine(Path.GetFullPath(parent), "PIT-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(folder);
            var demo = new Profiles(Path.Combine(folder, "synthetic"));
            var device = new Port("pipe", "demo", new Descriptor(1, "Pedals", [new("gas", 0, 1023), new("brake", 0, 1023)], []));
            demo.SaveDevices(DeviceMap.Empty.Add(Source.Phone).Register([device]));
            var window = new MainWindow(demo, forVerification: true);
            window.ExerciseBoard((name, root) =>
            {
                var bitmap = new RenderTargetBitmap(1600, 900, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(root);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using var file = File.Open(Path.Combine(folder, name + ".png"), FileMode.CreateNew);
                encoder.Save(file);
            });
            File.WriteAllText(Path.Combine(folder, "PASS.txt"), "Synthetic WPF / no real devices. Click-to-connect, cancel and layout only; not a physical input or drag test.");
            return 0;
        }
        catch (Exception ex)
        {
            try { File.WriteAllText(Path.Combine(folder, "FAILED.txt"), ex.ToString()); } catch { }
            return 1;
        }
    }
}

internal sealed partial class MainWindow
{
    internal void ExerciseBoard(Action<string, FrameworkElement> capture)
    {
        if (!verifying) throw new InvalidOperationException();
        void Check(bool pass, string reason)
        {
            if (!pass) throw new InvalidOperationException(reason);
        }
        void Layout()
        {
            var root = (FrameworkElement)Content;
            root.Measure(new Size(1600, 900));
            root.Arrange(new Rect(0, 0, 1600, 900));
            root.UpdateLayout();
        }
        void Shot(string name)
        {
            Layout();
            capture(name, (FrameworkElement)Content);
        }
        void Press(string id)
        {
            Layout();
            if (FindById(canvas, id) is not Button b || !b.IsEnabled) throw new InvalidOperationException("Disabled or missing: " + id);
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        VerifyPage("devices", new Telemetry("未启动"));
        Press("graph");
        Shot("01-registered");
        Press("pin-@Phone");
        Press("target-Steering-0");
        Press("pin-@Phone");
        Press("target-Dashboard-0");
        Press("pin-Pedals");
        Press("target-Pedals-1");
        Check(draft.Error != null && !Work.Valid, "missing pedal must block commit");
        Shot("02-incomplete");
        PlaceSource(new Pin(Source.External, "Pedals", "brake", true));
        Press("target-Pedals-2");
        Check(Work.Valid && !Work.UsesPad && Work.Steering == Source.Phone && Work.Dashboard == Source.Phone, "wrong draft");
        Shot("03-wired");
        var configured = Work;
        Press("target-Pedals-1");
        Check(inspectorOpen, "edit in diagram");
        Shot("03b-details");
        Press("roles");
        Check(ReferenceEquals(configured, Work) && !Map.UsesPhone, "draft isolation");
        Shot("04-roles");
        Press("graph");
        Press("unlink-Steering-0");
        Check(Work.Steering == Source.None, "explicit disconnect");
        Press("undo");
        Check(ReferenceEquals(configured, Work), "undo disconnect");
        Press("roles");
        Press("redo");
        Check(Work.Steering == Source.None, "redo across view");
        Press("graph");
        Press("undo");
        Press("undo");
        Check(draft.Error != null, "undo missing");
        Press("reset");
        Check(!draft.Dirty && Work == Map, "cancel missing");
        store.SaveDevices(configured);
        var preview = new Telemetry("预览", 3, true, false, true, Recenter: true, MotionReady: true, Preview: 18.4);
        VerifyPage("home", preview);
        Check(gauge.Angle == 18.4 && homeCenter.IsEnabled && !preview.Live, "wrong preview");
        Shot("05-home");
        foreach (string id in EffectLook.Choices)
        {
            store.Save(store.Settings with { Effect = id });
            var demo = preview with { Angle = -52, Preview = null, Stage = 4, Live = true, Fresh = true, Throttle = 230 };
            VerifyPage("home", demo);
            Check(gauge.Angle == demo.Angle, "background modified pose");
            if (effects != null)
                for (int i = 1; i < 18; i++) effects.Show(EffectInput.From(demo, true), i * System.Diagnostics.Stopwatch.Frequency / 20);
            Shot("effect-" + id);
        }
        store.Save(store.Settings with { Effect = EffectLook.Classic });
        VerifyPage("home", preview);
        Press("diagnostics");
        Shot("06-diagnostics");
        Check(driveRates.Text.Contains("还没有") && outputRate.Text == "—", "no history or live output before driving");
        var recorded = new DrivingReport("地平线 4", "手机陀螺仪", DateTimeOffset.Now, DriveEnd.Phone, 18, 1080, 900, 41);
        VerifyPage("home", preview with { PreviousDrive = recorded });
        Press("diagnostics");
        Check(driveRates.Text.Contains($"{recorded.InputHz:F1} Hz") && driveRates.Text.Contains($"{recorded.WriteHz:F1} Hz"),
            "last drive input and output rates are shown separately");
        Check(driveNote.Text.Contains("手机转向数据中断") && driveNote.Text.Contains("非实时") && outputRate.Text == "—",
            "history must not masquerade as live output");
        Shot("06b-diagnostics-last-drive");
        VerifyPage("home", preview with { Preview = null, Fresh = false, MotionReady = false, ExternalIssue = "踏板中断" });
        Check(!homeCenter.IsEnabled && angle.Text == "—", "lost source not gated");
        Shot("07-paused");
        VerifyPage("fh4", new Telemetry("未启动"));
        Shot("08-game");
        VerifyPage("settings", new Telemetry("未启动"));
        Shot("09-settings");
        Check(colors.Palette.Key == "apex-dark", "default livery");
        hotkeyField.Text = "V";
        foreach (var livery in PitPalette.Choices)
        {
            Press("theme-" + livery.Key);
            Check(colors.Palette == livery && PitPalette.Resolve(new Profiles(store.Root).Settings) == livery &&
                hotkeyField.Text == "V" && store.Settings.Hotkey != "V", "theme selection altered hotkey or failed to persist");
            Check(Equals(titleBar.Tag, livery), "header palette stale");
            Shot("theme-" + livery.Key + "-settings");
            VerifyPage("home", preview);
            Check(gauge.Angle == 18.4 && preview.Live == false, "color change affected preview");
            Shot("theme-" + livery.Key + "-wheel");
            VerifyPage("settings", new Telemetry("未启动"));
            hotkeyField.Text = "V";
        }
        Press("theme-mono-light");
        VerifyPage("home", preview);
        Shot("10-day");
        VerifyPage("devices", new Telemetry("未启动"));
        Shot("11-day-links");
        // Explicitly measure the same root with several client sizes and content
        // densities. This is a layout assertion, not a native DPI-switch test.
        var outer = (FrameworkElement)Content;
        var nav = navigation;
        foreach (string name in new[] { "home", "devices", "fh4", "settings" })
        {
            VerifyPage(name, preview);
            Check(ReferenceEquals(outer, Content) && ReferenceEquals(nav, navigation), "window shell replaced");
            foreach (double scale in new[] { 1, 1.25, 1.5 })
                foreach (var (width, height) in new[] { (1440, 900), (1600, 900), (1920, 1080), (1366, 768), (1280, 1024) })
                {
                    var client = new Size(width / scale, height / scale);
                    outer.Measure(client);
                    outer.Arrange(new Rect(client));
                    outer.UpdateLayout();
                    var visible = canvas.TransformToAncestor(outer).TransformBounds(new Rect(canvas.RenderSize));
                    Check(visible.Left >= -.1 && visible.Right <= client.Width + .1 && visible.Top >= 63.9 &&
                        Math.Abs(visible.Bottom - client.Height) < .2, name + " viewport bounds: " + visible);
                    foreach (var child in canvas.Children.OfType<CutPanel>())
                    {
                        Check(Canvas.GetLeft(child) >= 42 && Canvas.GetLeft(child) + child.ActualWidth <= 1558.1 &&
                            Canvas.GetTop(child) + child.ActualHeight <= canvas.Height + .1, "card clipping: " + name);
                    }
                    if (name == "home")
                    {
                        var parent = (Canvas)gauge.Parent;
                        Check(Math.Abs(Canvas.GetLeft(gauge) + gauge.ActualWidth / 2 - parent.ActualWidth / 2) < .1 &&
                            Math.Abs(Canvas.GetTop(gauge) + gauge.ActualHeight / 2 - parent.ActualHeight / 2) < .1, "pivot");
                    }
                }
        }
    }
}
