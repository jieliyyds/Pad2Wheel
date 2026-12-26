using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace G7Pro;

internal sealed partial class MainWindow
{
    // Only the isolated verification constructor + VerifyPage can enable this.
    // Refresh in place: rebuilding for each sample could hide a one-frame lag
    // or a previous signal left illuminated after a disconnect.
    internal (Gauge Wheel, Segments Gas, Segments Brake, string Angle, string Caption,
        string GasText, string BrakeText, string Pit) VerifyCockpitFrame(Telemetry value)
    {
        if (!verifying || !showSample || page != "home" || gauge == null)
            throw new InvalidOperationException("Cockpit fixture requires a synthetic home page.");
        sample = value;
        Refresh();
        return (gauge, throttleBar, brakeBar, angle.Text, angleCaption.Text,
            throttle.Text, brake.Text, pitState.Text);
    }
}

internal static partial class Verification
{
    private static void TestCockpitPolish(string root, string folder)
    {
        var store = new Profiles(Path.Combine(root, "cockpit-visual-fixture"));
        // DeviceMap.Default explicitly assigns the two pedals; this writes ONLY the temp profile.
        store.SaveDevices(DeviceMap.Default);
        var win = new MainWindow(store, forVerification: true);
        try
        {
            var live = new Telemetry("已回中", Stage:4, Running:true, Live:true, Fresh:true,
                Angle:86.234375, Throttle:163, Brake:37, InputRate:61.2, OutputRate:61.2,
                Game:"fh4", Foreground:"forzahorizon4.exe", FrameAt:Stopwatch.GetTimestamp(),
                MotionReady:true, PadReady:true);
            var negative = live with {Angle=-219.875, Throttle=1, Brake=254};
            var centered = live with {Angle=0, Throttle=0, Brake=0};
            var stopped = new Telemetry("体感服务已停止。");
            void Shot(string name) => Render((FrameworkElement)win.Content, folder, "game-entry-cockpit-" + name + ".png");
            void Palette(PitPalette p) => store.Save(store.Settings with {Livery=p.Id, Light=p.Light});
            void State(string status, string pit) => Require(win.VerifyShell.OutputState.Text == "● " + status &&
                pit == status + (status == "方向盘输出中" ? "" : "   ·   未输出"), "status now: " + status);
            Gauge CheckLive(Telemetry input, string numeric)
            {
                var frame = win.VerifyCockpitFrame(input);
                Require(frame.Wheel.SignalAvailable && frame.Wheel.SignalLive &&
                    frame.Wheel.Angle == input.Angle && frame.Wheel.WheelPresented &&
                    frame.Wheel.EntityAngle == input.Angle && frame.Angle == numeric &&
                    frame.Caption == "当前角度", "exact live dial " + numeric);
                Require(Math.Sign(frame.Wheel.SignalArcStep) == Math.Sign(input.Angle) &&
                    frame.Gas.Value == input.Throttle && frame.Brake.Value == input.Brake &&
                    frame.GasText.EndsWith("  ·  " + input.Throttle) && frame.BrakeText.EndsWith("  ·  " + input.Brake),
                    "live directional arc and independent exact pedal bytes");
                State("方向盘输出中", frame.Pit);
                return frame.Wheel;
            }
            // Full application shell, all existing six palettes, no mockup renderer.
            foreach (var p in PitPalette.Choices)
            {
                Palette(p);
                var (sample, label, numeric) = !p.Light && p.Id == PitPalette.Mono ? (negative, "left", "-219.9°") :
                    !p.Light && p.Id == PitPalette.Classic ? (centered, "center", "0.0°") : (live, "right", "+86.2°");
                win.VerifyPage("home", sample);
                CheckLive(sample, numeric);
                Shot(p.Key + "-live-" + label);
            }
            Palette(PitPalette.Choices.Single(p => !p.Light && p.Id == PitPalette.Red));
            win.VerifyPage("home", live);
            var wheel = CheckLive(live, "+86.2°");
            int initialArcStep = wheel.SignalArcStep;
            // Less than half a decorative step apart, but a distinct exact angle, numerical text and pedal byte.
            var next = live with {Angle=86.28125, Throttle=164, Brake=36};
            Require(ReferenceEquals(wheel, CheckLive(next, "+86.3°")) && wheel.SignalArcStep == initialArcStep,
                "sub-step input updates synchronously without smoothing or rebuilding");
            CheckLive(negative, "-219.9°");
            CheckLive(centered, "0.0°");
            CheckLive(negative, "-219.9°");

            // Last wheel pose intentionally remains dim, but NOT an active arc or a zero reading.
            var stale = negative with {Live=false, Fresh=false, MotionReady=false, PadReady=false, ResumePending=true};
            var pause = win.VerifyCockpitFrame(stale);
            Require(ReferenceEquals(wheel,pause.Wheel) && !wheel.SignalAvailable && !wheel.SignalLive &&
                wheel.SignalArcStep == 0 && !wheel.WheelPresented && wheel.Angle == negative.Angle && wheel.Opacity < 1 &&
                pause.Angle == "—" && pause.Caption == "角度不可用 · 不输出" &&
                pause.Gas.Value == 0 && pause.Brake.Value == 0 && pause.GasText == "—" && pause.BrakeText == "—",
                "stale protection immediately clears arc, both pedals and numeric reading");
            State("保护暂停", pause.Pit);
            Shot("apex-dark-protected");
            // For example, steering can remain readable when assigned pedals disconnect.
            // Do not blank a valid input preview, but never imply a live/healthy output.
            var incomplete = win.VerifyCockpitFrame(stale with {MotionReady=true, Angle=107.25});
            State("保护暂停", incomplete.Pit);
            Require(wheel.Angle == 107.25 && !wheel.SignalAvailable && !wheel.SignalLive &&
                wheel.SignalArcStep == 0 && incomplete.Gas.Value == 0 && incomplete.Brake.Value == 0,
                "independent motion with a missing assigned input is still a protected, unsignalled preview");

            var preview = live with {Live=false, Stage=3, Angle=0, Preview=-18.5, Recenter=true, Game=""};
            var calibration = win.VerifyCockpitFrame(preview);
            Require(wheel.SignalAvailable && !wheel.SignalLive && wheel.SignalArcStep < 0 &&
                wheel.Angle == -18.5 && !wheel.WheelPresented && wheel.Opacity == 1 && calibration.Angle == "-18.5°" &&
                calibration.Caption == "输入预览  /  尚未回中", "fresh calibration preview is input, never output");
            State("等待手动回中", calibration.Pit);
            Shot("apex-dark-preview");
            var waiting = win.VerifyCockpitFrame(stale with {Recenter=true});
            State("等待设备 · 暂停输出", waiting.Pit);
            Require(!wheel.SignalAvailable && !wheel.SignalLive && wheel.SignalArcStep == 0, "stale recenter clears preview");
            CheckLive(live, "+86.2°");
            var idle = win.VerifyCockpitFrame(stopped);
            State("未启动", idle.Pit);
            Require(!wheel.SignalAvailable && !wheel.SignalLive && wheel.SignalArcStep == 0 &&
                idle.Angle == "—" && idle.Gas.Value == 0 && idle.Brake.Value == 0, "stopping leaves no live instruments");
            Shot("apex-dark-idle");
            foreach (string page in new[] {"devices","fh4","settings"})
            {
                win.VerifyPage(page, stopped);
                Require(win.VerifyCurrentPage == page, "actual navigation: " + page);
                Shot("apex-dark-" + page);
            }

            // Real WPF animation objects; cancel deterministically without sleeping
            // or claiming to measure frame rate or the physical input-to-output delay.
            var panel = new Border();
            Require(!CockpitPolish.MotionAllowed(false,false) && !CockpitPolish.MotionAllowed(true,true),
                "inactive and verification sessions do not animate");
            CockpitPolish.Enter(panel, false);
            Require(panel.Opacity == 1 && panel.RenderTransform.Value.IsIdentity, "motion-off entry leaves no visual change");
            CockpitPolish.Enter(panel, true, live:true);
            Require(panel.RenderTransform.Value.IsIdentity, "live entrance never moves controls");
            CockpitPolish.CancelEntrance(panel);
            CockpitPolish.Enter(panel, true);
            Require(panel.RenderTransform.Value.IsIdentity && panel.RenderTransform is not TranslateTransform,
                "idle page entrance never translates the controls either");
            CockpitPolish.CancelEntrance(panel);
            Require(panel.Opacity == 1 && panel.RenderTransform.Value.IsIdentity && panel.IsHitTestVisible,
                "cancel restores static control geometry and opacity without disabling input");
            var overlay = new Border {IsHitTestVisible=false, Opacity=0};
            CockpitPolish.Pulse(overlay,true);
            CockpitPolish.Pulse(overlay,false);
            Require(overlay.Opacity == 0 && !overlay.IsHitTestVisible, "cancel removes pulse without intercepting input");
            // Exercise the real button template after Loaded. This special MainWindow
            // does not register a hotkey or start a timer/service even when shown.
            var home = win.VerifyPage("home", live);
            win.ShowInTaskbar = false;
            win.ShowActivated = false;
            win.Show();
            win.UpdateLayout();
            win.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            static IEnumerable<DependencyObject> Walk(DependencyObject node)
            {
                yield return node;
                foreach (var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>())
                    foreach (var desc in Walk(child)) yield return desc;
            }
            var control = Walk(home).OfType<Button>().Single(b => Equals(b.Content, "一键回中"));
            control.ApplyTemplate();
            var sheen = (FrameworkElement)control.Template.FindName("MotionSheen", control);
            Require(control.IsLoaded && sheen != null && !sheen.IsHitTestVisible, "loaded production sheen is noninteractive");
            ((Canvas)home).Children.Add(overlay);
            CockpitPolish.SetSheen(control, true, .8, 250);
            // The compositor applies a clock on its next render pass, not necessarily synchronously.
            // Sample across a full real pulse duration before asserting visible motion.
            CockpitPolish.Pulse(overlay,true,800);
            // The UI animates normally. Wait for BOTH final values, not any
            // exact frame/time budget (CI and Remote Desktop can skip frames).
            var pump = new DispatcherFrame();
            var elapsed = Stopwatch.StartNew();
            var tick = new DispatcherTimer(DispatcherPriority.Background) {Interval=TimeSpan.FromMilliseconds(25)};
            bool finished = false, observedPulse = false;
            tick.Tick += (_,_) =>
            {
                observedPulse |= overlay.Opacity > .001 && DependencyPropertyHelper.GetValueSource(overlay, UIElement.OpacityProperty).IsAnimated;
                finished = observedPulse && Math.Abs(sheen.Opacity - .8) < .00001 && overlay.Opacity == 0 && elapsed.ElapsedMilliseconds >= 800;
                if (finished || elapsed.ElapsedMilliseconds > 3000) pump.Continue = false;
            };
            tick.Start();
            try { Dispatcher.PushFrame(pump); }
            finally { tick.Stop(); }
            Require(observedPulse, "WPF pulse visibly animates during a dispatcher render pass");
            Require(finished, "finite WPF sheen settles at its intended value and state pulse disappears");
            CockpitPolish.SetSheen(control, false, 1, 60);
            Require(sheen.Opacity == 0 && control.IsEnabled, "disabling decorative sheen is immediate; button remains enabled");
            File.WriteAllText(Path.Combine(folder, "cockpit-polish.txt"),
                "PASS: real WPF shell, six palettes; exact adjacent steering/pedal samples, left/right/center, preview, stale, protection, reconnect and stop; finite motion gate, completion and cancellation. Synthetic telemetry and temporary profiles only. No driver, physical controller, game or latency measurement.");
        }
        finally {win.Close();}
    }
}
