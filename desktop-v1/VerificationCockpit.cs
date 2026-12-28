using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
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
            // Same real production shell as the user's supplied 1600×900
            // and 1440×900 images, and minimum supported window. The synthetic
            // input is calibrated preview, not an asserted real driver/game.
            Palette(PitPalette.Choices.Single(p => !p.Light && p.Id == PitPalette.Red));
            var ready=live with {Live=false,Game="",Foreground="",Throttle=0,Brake=0};
            var layoutPage=(Canvas)win.VerifyPage("home",ready);
            var layoutStage=layoutPage.Children.OfType<CutPanel>().Select(p=>(Canvas)p.Child)
                .Single(p=>p.Children.OfType<Gauge>().Any());
            var view=(FrameworkElement)win.Content;
            var leftPilot=(CutPanel)layoutStage.Parent;
            var rightRack=layoutPage.Children.OfType<CutPanel>().Single(p=>!ReferenceEquals(p,leftPilot));
            Require(Canvas.GetLeft(leftPilot)==42&&leftPilot.Width==1045&&Canvas.GetLeft(rightRack)==1105&&rightRack.Width==453,
                "RACE CONTROL: single dominant instrument left, original full input/control rack right");
            var layoutStatus=layoutStage.Children.OfType<Border>().First(b=>b.Width==869&&b.Height==83);
            foreach(var (width,height) in new[]{(1600,900),(1440,900),(900,570)})
            {
                view.Measure(new Size(width,height));view.Arrange(new Rect(0,0,width,height));view.UpdateLayout();
                Require(Math.Abs(view.ActualWidth-width)<.1&&Math.Abs(view.ActualHeight-height)<.1,"exact WPF client viewport");
                foreach(double raw in new[]{0d,13.8,45,90})
                {
                    var frame=win.VerifyCockpitFrame(ready with{Angle=raw});
                    view.UpdateLayout();
                    var g=frame.Wheel;
                    Require(g.WheelPresented&&g.EntityAngle==raw&&g.Angle==raw,"exact true raw angle at size "+width+"/"+raw);
                    var number=layoutStage.Children.OfType<TextBlock>().Single(t=>t.Text==frame.Angle);
                    var caption=layoutStage.Children.OfType<TextBlock>().Single(t=>t.Text==frame.Caption);
                    var pivot=g.EntityPoint(new Point(304,304));
                    var marker=g.EntityPoint(new Point(304,104));
                    double radians=raw*Math.PI/180;
                    Require((pivot-new Point(304,304)).Length<.001&&
                        (marker-new Point(304+200*PitMetrics.WheelVisualScale*Math.Sin(radians),304-200*PitMetrics.WheelVisualScale*Math.Cos(radians))).Length<.001,
                        "actual composed WPF transform retains centered 1:1 angle, only uniform size");
                    // Save the actual frame first, even if the geometry guard
                    // later fails. Measure rendered bounds in the same actual
                    // stage coordinates, not the Canvas.Top request.
                    var bitmap=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);bitmap.Render(view);
                    var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
                    string label=raw.ToString("0.0",System.Globalization.CultureInfo.InvariantCulture);
                    using(var img=File.Create(Path.Combine(folder,$"game-entry-cockpit-room-{width}x{height}-{label}.png")))encoder.Save(img);
                    Rect Bounds(FrameworkElement element,FrameworkElement ancestor)=>
                        element.TransformToAncestor(ancestor).TransformBounds(new Rect(element.RenderSize));
                    Rect pilotBounds=Bounds(leftPilot,view),rackBounds=Bounds(rightRack,view);
                    Require(pilotBounds.Right<rackBounds.Left&&pilotBounds.Left>=0&&rackBounds.Right<=width+.1&&
                        pilotBounds.Width/rackBounds.Width>2.29,
                        "true client viewport preserves both whole cockpit columns without clipping or overlap");
                    Rect dial=Bounds(g,layoutStage), digits=Bounds(number,layoutStage),
                        hint=Bounds(caption,layoutStage), card=Bounds(layoutStatus,layoutStage);
                    var atmosphere=layoutStage.Children.OfType<PitLaneAtmosphere>().Single();
                    var header=layoutStage.Children.OfType<TextBlock>().Single(t=>t.Text=="转向检查");
                    Rect field=Bounds(atmosphere,layoutStage),heading=Bounds(header,layoutStage);
                    double railCoreTop=field.Top+PitLaneAtmosphere.LightRailY-.575;
                    double railSoftBottom=field.Top+PitLaneAtmosphere.LightRailY+PitLaneAtmosphere.LightRailSoftWidth/2;
                    Require(railCoreTop>=heading.Bottom-.01&&railSoftBottom<hint.Top,
                        "fixed optical rail is below section header and clear of actual numeric caption");
                    double center=dial.Top+dial.Height/2;
                    double outer=dial.Height*PitMetrics.DialOuterRadius/PitMetrics.DialNative;
                    double wheelRadius=PitMetrics.WheelInkRadius(dial.Height);
                    double numberGap=center-outer-digits.Bottom, captionGap=digits.Top-hint.Bottom,
                        statusGap=card.Top-center-wheelRadius, rimGap=outer-wheelRadius;
                    string geometry=$"{width}x{height} @{label}: dial {dial}, digits {digits}, caption {hint}, status {card}; " +
                        $"numberGap={numberGap:F3}, captionGap={captionGap:F3}, statusGap={statusGap:F3}, rimGap={rimGap:F3}";
                    File.AppendAllText(Path.Combine(folder,"cockpit-room-layout.txt"),geometry+Environment.NewLine);
                    Require(numberGap>=4.99&&captionGap>=-.01&&hint.Top>=62.99&&statusGap>=10.99&&rimGap>=27.99,
                        "visible scale, wheel, fixed readout and status have measured clearances: "+geometry);
                    var realBounds=Bounds(g,view);
                    if(width>900)
                    {
                        double scaleDiameter=realBounds.Width*2*PitMetrics.DialOuterRadius/PitMetrics.DialNative;
                        Require(scaleDiameter>=420&&scaleDiameter<=440&&
                            PitMetrics.WheelInkWidth(realBounds.Width) is >=358 and <=365&&
                            statusGap*realBounds.Width/dial.Width>=14&&numberGap*realBounds.Width/dial.Width>=8,
                            "same-height client windows preserve the approx. 360px wheel, 430px scale and clear status: "+geometry+ $" actual dial {realBounds}");
                    }
                    else Require(numberGap*realBounds.Width/dial.Width>=5,"minimum actual client window keeps the readout clear: "+geometry);
                }
            }
            // Actual native WPF stage proof at both user comparison sizes.
            // Every frame is explicitly synthetic telemetry, not a game or
            // driver test. The current wheel gate remains authoritative.
            static Canvas MechanicalStage(Canvas page)=>page.Children.OfType<CutPanel>().Select(p=>(Canvas)p.Child)
                .Single(p=>p.Children.OfType<Gauge>().Any());
            static IEnumerable<double> BitmapOpacities(Drawing drawing,double opacity=1)
            {
                if(drawing is ImageDrawing)yield return opacity;
                if(drawing is DrawingGroup group)
                    foreach(var child in group.Children)
                        foreach(double alpha in BitmapOpacities(child,opacity*group.Opacity))yield return alpha;
            }
            Gauge stageGauge=null;
            void MechanicalShot(string key,int width,int height)
            {
                var v=(FrameworkElement)win.Content;
                v.Measure(new Size(width,height));v.Arrange(new Rect(0,0,width,height));v.UpdateLayout();
                Require(Math.Abs(v.ActualWidth-width)<.1&&Math.Abs(v.ActualHeight-height)<.1,"exact real mechanical viewport");
                var bitmap=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);bitmap.Render(v);
                var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using var f=File.Create(Path.Combine(folder,$"game-entry-cockpit-mechanical-{width}x{height}-{key}-synthetic.png"));encoder.Save(f);
                // Inspect the actual generated WPF drawing after rendering, not
                // just the logical WheelPresented flag. A translucent bitmap is
                // forbidden before centering or after loss, even if a flag says hidden.
                var g=stageGauge ?? throw new InvalidOperationException("missing mechanical fixture gauge");
                var drawing=VisualTreeHelper.GetDrawing(g);
                Require(drawing!=null,"actual gauge drawing generated");
                var opacities=BitmapOpacities(drawing).ToArray();
                if(!g.WheelPresented)Require(opacities.Length==0,"no bitmap whatsoever in uncalibrated/lost WPF frame "+key);
                else if(g.RevealPhase>=1)Require(opacities.Length==1&&Math.Abs(opacities[0]-1)<.001,"exactly one opaque actual wheel after assembly "+key);
                else if(g.RevealPhase>.17)Require(opacities.Length==1&&opacities[0]>0&&opacities[0]<=1,"one accepted-center forming native bitmap "+key);
                else Require(opacities.Length==0,"zero wheel bitmap at the start of formation "+key);
            }
            foreach(var (width,height) in new[]{(1600,900),(1440,900)})
            {
                var stage=MechanicalStage((Canvas)win.VerifyPage("home",stopped));
                stageGauge=stage.Children.OfType<Gauge>().Single();
                var idleMechanical=win.VerifyCockpitFrame(stopped);
                Require(!idleMechanical.Wheel.WheelPresented&&!idleMechanical.Wheel.SignalAvailable&&
                    idleMechanical.Angle=="—"&&idleMechanical.Caption=="等待连接","unpowered state has no measured wheel");
                MechanicalShot("00-standby",width,height);
                var link=ready with{Stage=0,Angle=0,CenterEpoch=0};
                var linked=win.VerifyCockpitFrame(link);
                Require(!linked.Wheel.WheelPresented&&!linked.Wheel.SignalAvailable&&
                    linked.Angle=="—","actual link shows no wheel before calibration");
                var wings=stage.Children.OfType<PitRoad>().Single();
                var ceremony=stage.Children.OfType<MotionInk>().Single();
                Brush steel=new Colorset(store.Settings).Ready;
                long stamp=Stopwatch.GetTimestamp(),hz=Stopwatch.Frequency;
                var waitingLink=win.VerifyCockpitFrame(link with{Fresh=false,MotionReady=false,PadReady=false});
                Require(!waitingLink.Wheel.WheelPresented&&!waitingLink.Wheel.SignalAvailable,"waiting scan is not a measured pose");
                ceremony.VerificationFrame(MotionInk.Scene.Scan,steel,.54);
                MechanicalShot("00a-waiting-scan",width,height);
                var scan=VisualTreeHelper.GetDrawing(ceremony);
                Require(scan!=null&&!scan.Bounds.IsEmpty&&scan.Bounds.Width>0&&scan.Bounds.Height>0&&
                    scan.Bounds.Bottom<=ceremony.ActualHeight*.5+1,
                    "actual waiting fingers occupy the visible upper instrument, never below the status card");
                ceremony.Clear();win.VerifyCockpitFrame(link);
                wings.PlayCue(MotionInk.Scene.Link,false,stamp);
                Require(!wings.CueActive&&wings.CueStarts==0,"no unverified link flow");
                wings.PlayCue(MotionInk.Scene.Link,true,stamp);
                wings.PlayCue(MotionInk.Scene.Link,true,stamp);
                wings.Sample(null,false,true,true,stamp+(long)(hz*.32));
                Require(wings.CueActive&&wings.CueStarts==1&&!wings.TrailActive,"one real link pulse, no fabricated motion");
                ceremony.VerificationFrame(MotionInk.Scene.Link,steel,.56);
                MechanicalShot("01-radial-latch",width,height);
                wings.ClearMotion();ceremony.Clear();
                var turn=ready with{Stage=3,Preview=18.5,Recenter=true,CenterEpoch=0};
                var uncentered=win.VerifyCockpitFrame(turn);
                Require(!uncentered.Wheel.WheelPresented&&
                    uncentered.Wheel.SignalAvailable&&uncentered.Wheel.EntityAngle==0&&uncentered.Angle=="+18.5°",
                    "true preview readout without any wheel before accepted center");
                MechanicalShot("02-preview",width,height);
                var accepted=ready with{Angle=0,CenterEpoch=1};
                var recentered=win.VerifyCockpitFrame(accepted).Wheel;
                Require(recentered.WheelPresented&&recentered.EntityAngle==0,
                    "accepted center authorizes real rotation");
                // The old steel alignment fingers remain the actual ceremony;
                // the 880ms particle sequence starts with no bitmap.
                recentered.VerificationWheelPhase(.02);
                MechanicalShot("03-formation-start-no-bitmap",width,height);
                recentered.VerificationWheelPhase(.55);
                ceremony.VerificationFrame(MotionInk.Scene.Center,steel,.56);
                MechanicalShot("03a-center-formation",width,height);
                recentered.FinishWheelReveal();
                ceremony.VerificationFrame(MotionInk.Scene.Center,steel,.56);
                MechanicalShot("03b-dual-datum-lock",width,height);
                ceremony.Clear();
                var actual=live with{Angle=-83.25,CenterEpoch=1,FrameAt=Stopwatch.GetTimestamp()};
                var driven=CheckLive(actual,"-83.3°");
                Require(ReferenceEquals(recentered,driven)&&driven.EntityAngle==-83.25,"real negative rotation is not interpolated");
                wings.ClearMotion();
                wings.Sample(0,true,true,true,stamp+hz);
                wings.Sample(actual.Angle,true,true,true,stamp+hz+(long)(hz*.04));
                Require(wings.TrailActive&&!wings.CueActive,"latest true directional flow on the exact old tracks");
                wings.PlayCue(MotionInk.Scene.Live,true,stamp+hz+(long)(hz*.04));
                wings.Sample(actual.Angle,true,true,true,stamp+hz+(long)(hz*.12));
                ceremony.VerificationFrame(MotionInk.Scene.Live,steel,.56);
                MechanicalShot("04-dual-output-signal",width,height);
                wings.Sample(actual.Angle,true,true,true,stamp+2*hz);
                Require(!wings.CueActive&&!wings.TrailActive,"finite event and measured stationary flow settle");
                var staleMechanical=actual with{Fresh=false,Live=false,MotionReady=false,PadReady=false,ResumePending=true};
                var lost=win.VerifyCockpitFrame(staleMechanical);
                Require(!lost.Wheel.WheelPresented&&!lost.Wheel.SignalAvailable&&
                    lost.Wheel.EntityAngle==-83.25&&lost.Angle=="—"&&lost.Caption=="角度不可用 · 不输出"&&
                    !wings.CueActive&&!wings.TrailActive,"loss removes the entire wheel rather than showing a stale pose");
                ceremony.Clear();MechanicalShot("05-protection",width,height);
                wings.PlayCue(MotionInk.Scene.Link,true,stamp+3*hz);
                wings.Sample(null,false,false,true,stamp+3*hz+(long)(hz*.1));
                Require(!wings.CueActive&&!wings.TrailActive,"reduced/off suppress extra flow even with valid link");
            }
            // Reproduce the user's actual mobile full-control range instead of
            // merely showing the 900-degree hand-controller fixture. Only the
            // isolated temporary profile is changed; all phone code is untouched.
            store.SaveDevices(ConnectionPlan.Layout(ConnectPlan.PhoneFull,DeviceMap.Default,true));
            foreach(var (width,height) in new[]{(1600,900),(1440,900),(900,570)})
            {
                var stage=MechanicalStage((Canvas)win.VerifyPage("home",stopped));
                stageGauge=stage.Children.OfType<Gauge>().Single();
                Require(stageGauge.Range==GameProfile.PhoneHandheldRange&&stageGauge.Range==180,
                    "actual full phone map displays handheld 180-degree fixed scale");
                MechanicalShot("06-phone-standby",width,height);
                foreach(double raw in new[]{0d,15.7})
                {
                    var exact=ready with{Angle=raw,CenterEpoch=1};
                    var frame=win.VerifyCockpitFrame(exact);
                    Require(frame.Wheel.WheelPresented&&frame.Wheel.EntityAngle==raw&&frame.Wheel.Angle==raw&&
                        frame.Angle==raw.ToString("+0.0;-0.0;0.0",System.Globalization.CultureInfo.InvariantCulture)+"°"&&
                        frame.Wheel.SignalArcStep==(int)Math.Round(raw/90*120*2),
                        "actual phone 180-degree scale follows exact raw pose");
                    frame.Wheel.FinishWheelReveal();
                    MechanicalShot("07-phone-"+raw.ToString("0.0",System.Globalization.CultureInfo.InvariantCulture),width,height);
                    var v=(FrameworkElement)win.Content;
                    var bounds=frame.Wheel.TransformToAncestor(v).TransformBounds(new Rect(frame.Wheel.RenderSize));
                    double scale=2*bounds.Width*PitMetrics.DialOuterRadius/PitMetrics.DialNative;
                    if(width>900)Require(scale>=420&&scale<=440&&PitMetrics.WheelInkWidth(bounds.Width) is >=358 and <=365,
                        "phone full-control has the same exact measured generous instrument size");
                }
            }
            store.SaveDevices(DeviceMap.Default);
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

            // Last raw transform is retained internally; no wheel drawing or active arc remains.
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
