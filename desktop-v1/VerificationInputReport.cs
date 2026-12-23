using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using G7Probe;
using Frame = G7Probe.Frame;

namespace G7Pro;

internal static partial class Verification
{
    internal static int VerifyInputReport(string folder)
    {
        Directory.CreateDirectory(folder);
        var lines = new List<string>();
        void Check(bool predicate, string text)
        {
            if (!predicate) throw new InvalidOperationException(text);
            lines.Add("PASS " + text);
        }
        string results = Path.Combine(folder, "input-report-smoke.txt");
        try
        {
            var lab = new Profiles(Path.Combine(folder, "diag-"+Guid.NewGuid().ToString("N")));
            var recorder = new InputReport(lab);
            Check(InputDiagnosticInventory.VerifyFixtures(), "All relevant USB/HID IDs, unknown model, multi-controller, no device, privacy and anonymous topology fixtures pass");
            Check(recorder.Preview(InputRunRoute.G7, null).Contains("本次打开软件尚未启动"), "No stale telemetry invented before clicking start");
            recorder.CapturePreflight(new HomeInputScan(
                [new HomeReceiver(0x109C, @"USB\VID_3537&PID_109C\fixture-secret-serial")], [], true, null, false,
                "raw fixture message must not leak",
                new(2,2,0,[new(0x045E,0x02FF,0x40000,GameInputEndpointResult.UnprovenTopology),
                    new(0x3537,0x109C,2,GameInputEndpointResult.MissingGamepad)],0),InputFault.GameInputMissingGamepad));
            var blockedBeforeStart=recorder.Preview(InputRunRoute.G7,null);
            Check(blockedBeforeStart.Contains("本次首页检测") && blockedBeforeStart.Contains("045E:02FF") &&
                blockedBeforeStart.Contains("kinds=0x00040000") && blockedBeforeStart.Contains("GameInputMissingGamepad") &&
                !blockedBeforeStart.Contains("fixture-secret-serial") && !blockedBeforeStart.Contains("raw fixture message"),
                "Pre-start diagnostic records current candidate metadata without exporting raw paths/serials");
            recorder.CapturePreflight(new HomeInputScan(
                [new HomeReceiver(0x109C,"private-fixture")],[],true,null,false,"private-raw-detail",
                new(2,2,0,[new(0,0,0xF,GameInputEndpointResult.UnprovenTopology),
                    new(0x045E,0x02FF,0xF,GameInputEndpointResult.GenericMappingUnavailable,
                        new([16,-1],[7,8],[]))],0),InputFault.GameInputGenericMapping));
            string genericPreview=recorder.Preview(InputRunRoute.G7,null);
            Check(genericPreview.Contains("045E:02FF") && genericPreview.Contains("axes=[16,-1]") &&
                genericPreview.Contains("GameInputGenericMapping") && !genericPreview.Contains("private-fixture") &&
                !genericPreview.Contains("private-raw-detail"),"Generic input mapping failure reveals only static labels, not private device or live input data");
            recorder.Block(InputRunRoute.Phone, InputFault.WaitingForPair);
            Check(recorder.Current is { Result:InputResult.Blocked, Phase:InputPhase.StartGate, Fault:InputFault.WaitingForPair }
                && lab.ReadInputAttempt() == recorder.Current, "Blocked click has a real stage and can be reopened");
            string secret = @"C:\Users\TestPerson\private HID VID_1234&PID_5678 SERIAL_X user@example.test 192.168.1.12";
            const string H = "Safe test input only";
            bool touchedChannels=false;
            var vJoyFailed = new Engine(recorder,
                () => throw InputReport.Issue(InputFault.VJoyBusy, H+secret),
                (_,_) => { touchedChannels=true; throw new InvalidOperationException("vJoy preflight did not block"); }, diagnosticRoot:lab.Root);
            vJoyFailed.Start(true, DeviceMap.Default.Bind(null));
            Pump(vJoyFailed);
            Check(!touchedChannels && recorder.Current is { Result:InputResult.Failed, Phase:InputPhase.VJoyPreflight,
                Fault:InputFault.VJoyBusy, VJoyChecked:false }, "vJoy failure still blocks channel opening; recorded separately");
            var model = new RejectMotion(InputReport.Issue(InputFault.G7MotionUnavailable, H+secret));
            var receiverFailed = new Engine(recorder, () => { },
                (_,_) => (model,new InputMixer(new EmptyPedals(),new EmptyButtons())), diagnosticRoot:lab.Root);
            receiverFailed.Start(true,DeviceMap.Default.Bind(null));
            Pump(receiverFailed);
            Check(model.Disposed && recorder.Current is { Result:InputResult.Failed, Phase:InputPhase.MotionOpen,
                Fault:InputFault.G7MotionUnavailable, VJoyChecked:true, MotionOpened:false }, "Input failure after vJoy passes preserves both statuses and releases motion");
            string stopped = recorder.Preview(InputRunRoute.G7, receiverFailed.State);
            Check(stopped.Contains("G7MotionUnavailable") && !stopped.Contains(secret) && !stopped.Contains("TestPerson"),
                "Local/export text redacts raw paths, serials, usernames, network information");
            var reloaded = new InputReport(lab);
            string prior = reloaded.Preview(InputRunRoute.G7,null);
            Check(prior.Contains("上一次本地记录（不是本次）") && prior.Contains("G7MotionUnavailable")
                && prior.Contains("本次打开软件尚未启动"), "Reopening keeps past failure separate from this instance");
            recorder.Begin(InputRunRoute.G7);
            recorder.CheckedVJoy();
            recorder.OpenedMotion();
            recorder.Pause(InputFault.MotionPaused);
            string active = recorder.Preview(InputRunRoute.G7,new Telemetry("fake fixture",Running:true,Live:true,Fresh:true));
            recorder.MatchedGame("fm2023");
            recorder.WroteGameOutput();
            var afterSwitch = recorder.Preview(InputRunRoute.G7,new Telemetry("desktop",Fresh:true));
            Check(afterSwitch.Contains("最近一次白名单游戏匹配：Motorsport2023") &&
                afterSwitch.Contains("成功（仅驱动接口接受，不能证明游戏已读取）"), "game output evidence survives leaving foreground");
            recorder.Finish(InputPhase.Shutdown);
            Check(active.Contains("正在向 vJoy 写入") && active.Contains("MotionPaused") &&
                recorder.Preview(InputRunRoute.G7,new Telemetry("stopped")).Contains("已正常停止"), "Report can represent running and stopped without touching the driver");

            var win = new MainWindow(lab, forVerification:true);
            var home = win.VerifyPage("home",new Telemetry("未启动"));
            static IEnumerable<DependencyObject> Walk(DependencyObject root)
            {
                yield return root;
                foreach(var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
                    foreach(var desc in Walk(child)) yield return desc;
            }
            Check(Walk(home).OfType<Button>().Any(b=>Equals(b.Content,"查看并导出诊断")), "Home gives a visible input diagnosis entry");
            string path=Path.Combine(lab.Root,"saved-preview.txt");
            var evidence=InputDiagnosticInventory.Capture();
            Check(evidence.Any(x=>x.Contains("本次导出时")) && evidence.Any(x=>x.Contains("XInput 槽位 0")) &&
                evidence.Any(x=>x.StartsWith("GameInput v3")) && evidence.Any(x=>x.StartsWith("vJoy")) && evidence.Any(x=>x.StartsWith("HidHide")),
                "Actual live diagnostic capture reports independent backend outcomes even with no controller/runtime installed");
            var preview = win.VerifyInputReportWindow(text => InputReport.SavePreview(path,text),evidence);
            var visible=Walk( preview ).OfType<TextBox>().Single();
            Check(visible.IsReadOnly && visible.Text.Contains("上一次本地记录") && visible.Text.Contains("本次导出时") && !File.Exists(path),
                "Opening preview has not saved or shared any report");
            Walk( preview ).OfType<Button>().Single(b=>Equals(b.Content,"保存报告…")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(File.ReadAllText(path)==visible.Text && !File.ReadAllText(path).Contains(secret), "Save writes exactly what was previewed");
            preview.Close();
            // A null contact in a validation build cannot direct players to the fixture mailbox.
            var disabled=win.VerifyInputReportWindow(_=>{},[],_=>{},null);
            Check(!Walk(disabled).OfType<Button>().Single(b=>Equals(b.Content,"写邮件…")).IsEnabled,
                "Unconfigured contact is visibly disabled; no fallback to test recipient"); disabled.Close();
            string stored=null;bool consent=false;int saves=0,opens=0;Uri target=null;
            var mail=win.VerifyInputReportWindow(data=>{stored=data;saves++;},evidence,uri=>{target=uri;opens++;},"support@example.invalid",()=>consent);
            var draft=Walk(mail).OfType<Button>().Single(b=>Equals(b.Content,"写邮件…"));
            var shown=Walk(mail).OfType<TextBox>().Single().Text;
            Check(shown.Contains("本次未选择") && shown.Contains("未确认平台") && !shown.Contains("[fh4]") && opens==0 &&
                SupportMailbox.Compose("a@example.invalid?bcc=malicious") == null,"No implicit FH4/platform/default mail; reject recipient/header injection");
            draft.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(opens==0&&saves==0,"Canceling save does not launch any mail application");
            consent=true; draft.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(stored==shown&&saves==1&&opens==1&&target.OriginalString=="mailto:support@example.invalid?subject="+Uri.EscapeDataString("Pad2Wheel 反馈") &&
                !target.OriginalString.Contains("body")&&!target.OriginalString.Contains("attachment"),"Write email saves frozen preview first; actual launch intercepted; only fixed recipient and subject");
            draft.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(saves==1&&opens==2,"Reopen draft never resaves or attaches the diagnostic automatically");mail.Close();
            var noClient=win.VerifyInputReportWindow(_=>{},evidence,_=>throw new System.ComponentModel.Win32Exception(),"support@example.invalid");
            Walk(noClient).OfType<Button>().Single(b=>Equals(b.Content,"写邮件…")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(Walk(noClient).OfType<TextBlock>().Any(t=>t.Text.Contains("未能打开邮件应用")&&t.Text.Contains("support@example.invalid")),
                "No mail handler leaves saved report available; never treats compose as delivery");noClient.Close();
            var source=Profiles.Truck with{Platform=GamePlatform.Epic,Name=secret};
            var context=string.Join("\n",SupportDiagnostics.Context(source,true,true,"本次选择",SupportDiagnostics.VersionText(source)));
            Check(context.Contains("[ets2]")&&context.Contains("Epic Games")&&context.Contains("未知")&&!context.Contains(secret),
                "Only canonical titles and explicit platform; unavailable version is unknown");
            recorder.Begin(InputRunRoute.G7,new HomeInputTicket(HomeInputKind.G7,secret,0x109C));
            recorder.OpenedMotion();recorder.MatchedGame("ets2",GamePlatform.Epic);recorder.WroteGameOutput();recorder.Finish(InputPhase.Shutdown);
            var typed=new InputReport(lab).Preview(InputRunRoute.G7,null);
            Check(typed.Contains("[ets2]")&&typed.Contains("Epic Games")&&typed.Contains("3537:109C")&&!typed.Contains(secret),
                "Stopped session retains allowlisted game ID/title/platform, receiver choice and confirmed API write");
            recorder.ConfigEvent(secret,SupportConfigStage.PreviewFailed);
            Check(recorder.ConfigStatus().Contains("预览失败")&&!recorder.ConfigStatus().Contains(secret),"Config write stage/failure without private path or custom ID");
            Check(new InputReport(lab).ConfigStatus().Contains("上一次记录，不是本次")&&!File.ReadAllText(Path.Combine(lab.Root,"last-support-config-result.json")).Contains(secret),
                "Safe config result survives reopening without persisting a path, custom name, or serial");
            string unsafeVer=SupportDiagnostics.VersionText(source with{Executable=@"\\example.invalid\share\eurotrucks2.exe"});
            Check(unsafeVer.StartsWith("未知"),"No network lookup for unknown/network game executables");
            if(OperatingSystem.IsWindows())
            {
                var fixtureExe=Path.Combine(lab.Root,"eurotrucks2.exe");
                Directory.CreateDirectory(lab.Root);
                var original=Path.Combine(Environment.SystemDirectory,"cmd.exe");
                File.Copy(original,fixtureExe);
                var info=System.Diagnostics.FileVersionInfo.GetVersionInfo(original);
                string fileVersion=SupportDiagnostics.VersionText(source with{Executable=fixtureExe});
                Check(fileVersion.StartsWith($"{info.FileMajorPart}.{info.FileMinorPart}.{info.FileBuildPart}.{info.FilePrivatePart}")&&!fileVersion.Contains(lab.Root),
                    "Reads only numeric version parts from explicitly selected supported local file; never executes it");
            }
            win.Close();
            File.WriteAllLines(results,lines);
            return 0;
        }
        catch(Exception e) { File.WriteAllLines(results,lines.Append(e.ToString()).Prepend("FAIL")); return 1; }
    }

    private static void Pump(Engine engine)
    {
        var frame = new DispatcherFrame();
        var deadline = DateTime.UtcNow.AddSeconds(7);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(10) };
        timer.Tick += (_,_) => { if (!engine.Busy || DateTime.UtcNow >= deadline) frame.Continue=false; };
        timer.Start();
        try { Dispatcher.PushFrame(frame); }
        finally { timer.Stop(); }
        if(engine.Busy) throw new InvalidOperationException("Diagnostic test did not finish");
    }

    private sealed class RejectMotion(Exception error) : IMotionSource
    {
        public string Name => "fixture";
        internal bool Disposed { get; private set; }
        public void Open(CancellationToken token) => throw error;
        public void Heartbeat(long now) => throw new InvalidOperationException();
        public void Check() => throw new InvalidOperationException();
        public bool Drain(Action<Frame> consume) => throw new InvalidOperationException();
        public void Dispose() => Disposed = true;
    }

    private sealed class EmptyPedals : IPedalSource
    {
        public string Name => "fixture-pedals";
        public void Open() { }
        public PedalReading Read(long now) => new(false,false,0,0);
    }

    private sealed class EmptyButtons : IButtonSource
    {
        public string Name => "fixture-buttons";
        public void Open() { }
        public ButtonReading Read(long now) => new(false,false,0);
    }
}
