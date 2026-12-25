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
            var summary=new ActiveDiagnosticSummary();
            Check(summary.Span(0,8)=="未知" && summary.Changes(.05)=="未取得足够读数", "Active diagnostic: no sample is not proof of failure");
            summary.Add([0,0]);summary.Add([200,0],1);summary.Add([0,0],4);summary.Add([double.NaN,0],uint.MaxValue);
            Check(summary.Samples==3&&summary.Span(0,8)=="有变化"&&summary.Span(1,8)=="未见明显变化"&&summary.Changes(.05)=="1"&&summary.Buttons=="2", "Active diagnostic: independent LT/RT, finite samples and button count, no raw values");
            string[] chosen=null;int activeCalls=0;
            var activeDialog=win.VerifyActiveDiagnosticWindow(new(SupportCategory.Controls),x=>chosen=x,(progress,token)=>{activeCalls++;return Task.FromResult(new[]{"主动动作检测 fixture only"});});
            var skipActive=Walk(activeDialog).OfType<Button>().Single(b=>System.Windows.Automation.AutomationProperties.GetAutomationId(b)=="active-diagnostic-skip");
            skipActive.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(activeCalls==0&&chosen?.Single().Contains("跳过")==true,"Active diagnostic: real skip button does not probe");
            var runActive=win.VerifyActiveDiagnosticWindow(new(SupportCategory.Controls),x=>chosen=x,(progress,token)=>{activeCalls++;return Task.FromResult(new[]{"主动动作检测 fixture only"});});
            Walk(runActive).OfType<Button>().Single(b=>System.Windows.Automation.AutomationProperties.GetAutomationId(b)=="active-diagnostic-start").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(activeCalls==1&&chosen?.Single()=="主动动作检测 fixture only","Active diagnostic: explicit actual start button invokes only one bounded fixture");
            var testActiveReport=win.VerifyInputReportWindow(_=>{},chosen,answer:new(SupportCategory.Controls));
            Check(Walk(testActiveReport).OfType<TextBox>().Single().Text.Contains(chosen[0]),"Active diagnostic evidence appears in frozen actual report preview");testActiveReport.Close();
            var forzaFolder=Path.Combine(lab.Root,"forza-fixture");Directory.CreateDirectory(forzaFolder);
            var fixtureXml=Path.Combine(forzaFolder,"sample.xml");
            File.WriteAllText(fixtureXml,"<RawGameControllerInputMappingProfile Id='private-profile' PrimaryDeviceVidPid='305446573'><Context Context='0'><Value Key='2' VidPid='0x1234BEAD' InputType='Axis' Index='0'/><Value Key='private-value'/></Context></RawGameControllerInputMappingProfile>");
            var dtd=Path.Combine(forzaFolder,"dtd.xml");File.WriteAllText(dtd,"<!DOCTYPE X [<!ENTITY zz SYSTEM 'file:///private'>]><X>&zz;</X>");
            var forensic=string.Join("\n",ForzaSupportProfile.Inspect(forzaFolder,"fm2023"));
            Check(forensic.Contains("映射结构=1")&&forensic.Contains("解析失败=1")&&forensic.Contains("PrimaryDeviceVidPid 匹配=1")&&forensic.Contains("Value VidPid 匹配=1")&&forensic.Contains("Axis Index=0")&&!forensic.Contains("private")&&!forensic.Contains(forzaFolder),"Forza local structure caps, vJoy evidence, invalid XML refusal and private identifiers excluded");
            Check(!SupportSurvey.Normalize(new(SupportCategory.Device,SupportObservation.Unknown,"fh5",GamePlatform.Xbox,true)).ShareForzaStructure&&
                SupportSurvey.Normalize(new(SupportCategory.Game,SupportObservation.InvalidConfig,"fh5",GamePlatform.Xbox,true)).ShareForzaStructure,
                "Forza structure option is scoped to explicitly chosen issue/game/platform");
            var playerXml=Path.Combine(forzaFolder,"userrawgamecontrollermappingprofile1.xml");File.Copy(fixtureXml,playerXml);
            var selectedSummary=string.Join("\n",ForzaSupportProfile.InspectPlayer(playerXml));
            Check(selectedSummary.Contains("手动选定玩家布局")&&selectedSummary.Contains("Context 0 Key 2")&&!selectedSummary.Contains("private")&&!selectedSummary.Contains(playerXml),"Explicit player XML emits only sanitized profile and binding facts");
            Check(ForzaSupportProfile.InspectPlayer(fixtureXml).Single().Contains("未读取"),"Arbitrary XML filename is rejected");
            Check(Fm2023CompatibilityChecks.Verify(win,lab),"FM2023 actual game page entry and read-only capability recheck; Steam/Xbox guidance and disabled/unknown/occupied/missing states");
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
            // Real control trees from the actual feedback dialog. No email app or driver is started.
            string Id(DependencyObject item)=>System.Windows.Automation.AutomationProperties.GetAutomationId(item);
            Button Next(Window w)=>Walk(w).OfType<Button>().Single(b=>Id(b)=="support-feedback-next");
            RadioButton Category(Window w,SupportCategory id)=>Walk(w).OfType<RadioButton>().Single(b=>Id(b)=="support-category-"+id);
            RadioButton Observation(Window w,SupportObservation id)=>Walk(w).OfType<RadioButton>().Single(b=>Id(b)=="support-observation-"+id);
            ComboBox Combo(Window w,string id)=>Walk(w).OfType<ComboBox>().Single(b=>Id(b)==id);
            SupportAnswer accepted=null;
            var survey=win.VerifySupportSurveyWindow(a=>accepted=a);
            Check(SupportSurvey.Topics.Count==7 && !Next(survey).IsEnabled &&
                !Walk(survey).OfType<RadioButton>().Any(b=>b.IsChecked==true),"Feedback does not assume a category or issue");
            Next(survey).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(accepted==null,"No default or invisible category can advance");
            RenderSupportDialog(survey,folder,"support-feedback-01-empty.png");
            Category(survey,SupportCategory.Game).IsChecked=true;
            Observation(survey,SupportObservation.InvalidConfig).IsChecked=true;
            Combo(survey,"support-feedback-game").SelectedValue="fh5";
            Combo(survey,"support-feedback-platform").SelectedValue=GamePlatform.Xbox;
            var opt=Walk(survey).OfType<CheckBox>().Single(b=>Id(b)=="support-forza-structure");
            Check(opt.Visibility==Visibility.Visible&&opt.IsChecked!=true,"Forza structure opt-in is visible only after actual game/platform choices");opt.IsChecked=true;
            RenderSupportDialog(survey,folder,"support-feedback-02-game.png");
            Category(survey,SupportCategory.Device).IsChecked=true;
            Check(Walk(survey).OfType<RadioButton>().Count(b=>Id(b).StartsWith("support-category-")&&b.IsChecked==true)==1&&
                Observation(survey,SupportObservation.Unknown).IsChecked==true &&
                !Walk(survey).OfType<RadioButton>().Any(b=>Id(b)=="support-observation-InvalidConfig") &&
                Combo(survey,"support-feedback-game").SelectedIndex==0,
                "Main choices are mutually exclusive; switching resets old issue details and game/platform choices");
            Walk(survey).OfType<Button>().Single(b=>Equals(b.Content,"取消")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(accepted==null,"Cancel feedback does not collect or save a report");

            // Exercise every category, actual radio group, and conditional choices; exported text distinguishes self report from probe.
            foreach(var topic in SupportSurvey.Topics)
            {
                accepted=null;
                var entry=win.VerifySupportSurveyWindow(a=>accepted=a);
                Category(entry,topic.Id).IsChecked=true;
                Check(Next(entry).IsEnabled&&Observation(entry,SupportObservation.Unknown).IsChecked==true,
                    topic.Id+" can proceed even if detail is unknown");
                foreach(var choice in topic.Choices)
                {
                    Observation(entry,choice.Id).IsChecked=true;
                    Check(Walk(entry).OfType<RadioButton>().Count(b=>Id(b).StartsWith("support-observation-")&&b.IsChecked==true)==1,
                        topic.Id+" "+choice.Id+" observation is exclusive");
                }
                if(topic.GameContext)
                {
                    Combo(entry,"support-feedback-game").SelectedValue="fh5";
                    Combo(entry,"support-feedback-platform").SelectedValue=GamePlatform.Xbox;
                }
                Next(entry).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(accepted is not null && accepted.Category==topic.Id && accepted.Observation==topic.Choices.Last().Id&&
                    (topic.GameContext?accepted.GameId=="fh5"&&accepted.Platform==GamePlatform.Xbox:accepted.GameId==null&&accepted.Platform==GamePlatform.Unknown),
                    topic.Id+" answers are carried with only appropriate fixed optional fields");
                string[] knownEvidence=["PnP 相关候选节点：1","XInput 槽位 0：已找到","GameInput v3：读取失败",
                    "vJoy：状态不可读","HidHide：规则不可读","本次实时检测尚未全部结束（超时）"];
                var report=win.VerifyInputReportWindow(_=>{},knownEvidence,answer:accepted);
                string body=Walk(report).OfType<TextBox>().Single().Text;
                Check(body.Contains("玩家反馈（由玩家选择，不是软件检测结果）")&&body.Contains("["+topic.Id+"]")&&
                    body.Contains("["+accepted.Observation+"]")&&body.Contains("相关自动检测摘要")&&
                    body.Contains("本次实时检测尚未全部结束")&&body.Contains("HidHide：规则不可读")&&
                    body.Contains("游戏版本：未知")&&!body.Contains(secret),
                    topic.Id+" includes answers, relevant auto evidence, and complete partial results, with unknown version intact");
                if(topic.GameContext)
                    Check(body.Contains("反馈所指游戏（玩家自述）：地平线 5")&&body.Contains("反馈所指平台（玩家自述）：Xbox App / 微软商店")&&
                        body.Contains("反馈所指游戏的文件版本（仅查已保存的同平台游戏路径）：未知"),
                        topic.Id+" game/platform claims are separate from actual configured/detected information");
                if(topic.Id==SupportCategory.Device)Check(body.Contains("相关自动检测摘要")&&body.Contains("XInput 槽位 0：已找到"),"Device triage highlights available interface evidence");
                if(topic.Id==SupportCategory.Game)Check(body.Contains("驱动写入：")&&body.Contains("不等于游戏读取"),"Game triage preserves actual driver/game distinction");
                if(topic.Id==SupportCategory.Isolation)Check(body.Contains("HidHide：规则不可读"),"Isolation triage keeps a failed driver query instead of inventing rules");
                report.Close();
            }
            var invalid=SupportSurvey.Normalize(new(SupportCategory.Device,SupportObservation.InvalidConfig,secret,(GamePlatform)999));
            Check(invalid is {Observation:SupportObservation.Unknown,GameId:null,Platform:GamePlatform.Unknown}&&
                !string.Join("\n",SupportSurvey.Lines(new(SupportCategory.Game,SupportObservation.InvalidConfig,secret,(GamePlatform)999))).Contains(secret),
                "Cross-category, arbitrary game metadata and invalid enum inputs cannot leak or alter report meaning");
            // Returned draft reopens at the same selection; editing requires a new frozen report.
            var originalAnswer=new SupportAnswer(SupportCategory.Game,SupportObservation.InvalidConfig,"fh5",GamePlatform.Xbox);
            var restored=win.VerifySupportSurveyWindow(_=>{},originalAnswer);
            Check(Category(restored,SupportCategory.Game).IsChecked==true&&Observation(restored,SupportObservation.InvalidConfig).IsChecked==true&&
                (string)Combo(restored,"support-feedback-game").SelectedValue=="fh5"&&
                Equals(Combo(restored,"support-feedback-platform").SelectedValue,GamePlatform.Xbox),
                "Return to questionnaire restores only previously accepted finite choices");restored.Close();
            bool revised=false;
            var previewToRevise=win.VerifyInputReportWindow(_=>{},evidence,answer:originalAnswer,revise:()=>revised=true);
            RenderSupportDialog(previewToRevise,folder,"support-feedback-03-preview.png");
            Walk(previewToRevise).OfType<Button>().Single(b=>Equals(b.Content,"返回修改选择")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(revised,"Returning from preview makes a new report necessary");
            int guidedSaves=0,guidedLaunches=0;string guidedSaved=null;Uri guidedUri=null;bool guidedConsent=false;
            var guided=win.VerifyInputReportWindow(s=>{guidedSaves++;guidedSaved=s;},evidence,u=>{guidedLaunches++;guidedUri=u;},SupportMailbox.Recipient,
                ()=>guidedConsent,originalAnswer);
            string exact=Walk(guided).OfType<TextBox>().Single().Text;
            var guidedMail=Walk(guided).OfType<Button>().Single(b=>Equals(b.Content,"写邮件…"));
            guidedMail.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(guidedSaves==0&&guidedLaunches==0,"Cancel guided save cannot launch the external mail client");
            guidedConsent=true; guidedMail.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(guidedSaves==1&&guidedLaunches==1&&guidedSaved==exact&&
                guidedUri.OriginalString=="mailto:abu20@dotmail.com?subject="+Uri.EscapeDataString("Pad2Wheel 反馈")&&
                !guidedUri.OriginalString.Contains("body")&&!guidedUri.OriginalString.Contains("attachment"),
                "Actual configured mailbox and subject; launch intercepted after exactly the classified frozen report was saved");
            guided.Close();
            var lightLab=new Profiles(Path.Combine(folder,"feedback-light-"+Guid.NewGuid().ToString("N")));
            lightLab.Save(lightLab.Settings with{Light=true});
            var lightWindow=new MainWindow(lightLab,forVerification:true);
            var lightSurvey=lightWindow.VerifySupportSurveyWindow(_=>{},originalAnswer);
            RenderSupportDialog(lightSurvey,folder,"support-feedback-04-light.png");lightSurvey.Close();lightWindow.Close();
            win.Close();
            File.WriteAllLines(results,lines);
            return 0;
        }
        catch(Exception e) { File.WriteAllLines(results,lines.Append(e.ToString()).Prepend("FAIL")); return 1; }
    }

    private static void RenderSupportDialog(Window dialog,string folder,string name)
    {
        var canvas=(Canvas)dialog.Content;
        Size size=new(canvas.Width,canvas.Height);
        canvas.LayoutTransform=System.Windows.Media.Transform.Identity;
        canvas.Measure(size);canvas.Arrange(new Rect(size));canvas.UpdateLayout();
        if(canvas.Children.OfType<FrameworkElement>().Any(control=>control.Visibility==Visibility.Visible&&
            (Canvas.GetLeft(control)+control.ActualWidth>size.Width+.1 || Canvas.GetTop(control)+control.ActualHeight>size.Height+.1)))
            throw new InvalidOperationException("Feedback dialog controls exceed design bounds");
        var bitmap=new System.Windows.Media.Imaging.RenderTargetBitmap((int)size.Width,(int)size.Height,96,96,System.Windows.Media.PixelFormats.Pbgra32);
        bitmap.Render(canvas);
        var png=new System.Windows.Media.Imaging.PngBitmapEncoder();
        png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
        using var file=File.Create(Path.Combine(folder,name));png.Save(file);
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
