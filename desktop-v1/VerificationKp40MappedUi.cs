using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using Kp40Mapped;
namespace G7Pro;

internal static partial class Verification
{
    internal static int VerifyKp40MappedUi(string folder)
    {
        Directory.CreateDirectory(folder);string file=Path.Combine(folder,"kp40-mapped-main-ui.txt");
        string temp=Path.Combine(folder,"kp40-main-fixture-"+Guid.NewGuid().ToString("N"));
        try
        {
            Application.Current.ShutdownMode=ShutdownMode.OnExplicitShutdown;
            string progress=Path.Combine(folder,"kp40-mapped-ui-progress.txt");
            void Mark(string value)=>File.AppendAllText(progress,value+Environment.NewLine);
            var store=new Profiles(temp);store.SaveDevices(DeviceMap.Default);var original=File.ReadAllBytes(Path.Combine(temp,"devices.json"));
            Require(!store.Games.Single(g=>g.Id=="fh4").Allowed,"fresh fixture starts with no implicit FH4 whitelist");
            var id=new Identity(new string('A',64),new string('B',64),0,BindingProof.UniqueTopologyInference);
            var no=new HomeInputScan([],[],true,null,false);
            var ready=new HomeInputScan([],[0],true,null,false,MappedProof:id);
            var changed=ready with{MappedProof=id with{RootFingerprint=new string('C',64)}};
            static IEnumerable<DependencyObject> Walk(DependencyObject node)
            {
                yield return node;foreach(var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>())
                    foreach(var entry in Walk(child))yield return entry;
            }
            static Button ButtonAt(Window host,string name)=>Walk(host).OfType<Button>().SingleOrDefault(x=>AutomationProperties.GetAutomationId(x)==name);
            void Picker(HomeInputScan proof,HomeInputScan terminal,bool consent,bool success)
            {
                var win=new MainWindow(store,true);Exception failed=null;HomeInputTicket selected=null;
                int phase=0,ticks=0,probes=0;bool checkedUi=false;
                var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(35)};
                timer.Tick+=(_,_)=>
                {
                    var chooser=Application.Current.Windows.OfType<Window>().FirstOrDefault(w=>w.IsVisible&&w.Title=="连接设备");
                    var confirm=Application.Current.Windows.OfType<Window>().FirstOrDefault(w=>w.IsVisible&&w.Title=="北通鲲鹏40 · 官方映射实验");
                    if(chooser==null)return;
                    try
                    {
                        if(++ticks>280)throw new InvalidOperationException("Mapped picker timed out");
                        if(confirm!=null)
                        {
                            if(phase!=1)return;
                            var check=Walk(confirm).OfType<CheckBox>().Single(x=>AutomationProperties.GetAutomationId(x)=="kp40-experiment-confirm");
                            var accept=ButtonAt(confirm,"kp40-experiment-accept");
                            Require(accept?.IsEnabled==false,"firmware and explicit mapping consent required");phase=2;Mark("consent modal verified; explicit selection="+consent);
                            if(!consent){confirm.Close();return;}
                            check.IsChecked=true;Require(accept.IsEnabled,"explicit checkbox unlocks only read-only detection");
                            accept.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));return;
                        }
                        if(ButtonAt(chooser,"home-connect-refresh")?.IsEnabled!=true)return;
                        var start=ButtonAt(chooser,"home-connect-start");
                        if(phase==0)
                        {
                            var exp=ButtonAt(chooser,"home-connect-kp40-experiment");
                            Require(exp?.IsEnabled==true&&!start.IsEnabled,"mapped trial not enabled by default even if simulated target present");
                            phase=1;Mark("opening nested explicit-consent modal");
                            // A DispatcherTimer cannot schedule its next tick until
                            // its current callback returns. If we synchronously
                            // invoke ShowDialog here, that nested modal waits for
                            // the very same timer. Post the real button click
                            // outside this tick, then let the fixture inspect it.
                            chooser.Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>
                            {
                                try{exp.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));}
                                catch(Exception ex){failed=ex;timer.Stop();chooser.Close();}
                            }));return;
                        }
                        if(phase==2)
                        {
                            checkedUi=true;
                            if(!consent||proof.MappedProof==null)
                            {Require(!start.IsEnabled,"cancelled or missing identity never enables Start");timer.Stop();chooser.Close();return;}
                            Require(start.IsEnabled&&Walk(chooser).OfType<CheckBox>().Single(b=>AutomationProperties.GetAutomationId(b)=="home-connect-dashboard").IsEnabled==false,
                                "actual mapped route allows explicit start; no phone pretending physical angle");
                            phase=3;Mark("actual start button pressed; second identity scan");start.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));return;
                        }
                        if(phase==3&&!success)
                        {Require(!start.IsEnabled,"changed root requires explicit reselection");timer.Stop();chooser.Close();}
                    }
                    catch(Exception ex){failed=ex;timer.Stop();confirm?.Close();chooser.Close();}
                };
                // Independent hard fixture deadline; even an unexpected nested
                // dialog must return a failure report rather than hanging the CI.
                var deadline=new DispatcherTimer{Interval=TimeSpan.FromSeconds(20)};
                deadline.Tick+=(_,_)=>
                {
                    deadline.Stop();timer.Stop();failed=new TimeoutException("Mapped picker nested-modal deadline");
                    Mark("FAIL deadline, picker phase="+phase);
                    foreach(var modal in Application.Current.Windows.OfType<Window>().Where(w=>w.IsVisible&&(w.Title=="北通鲲鹏40 · 官方映射实验"||w.Title=="连接设备")).OrderByDescending(w=>w.Title!="连接设备").ToArray())modal.Close();
                };
                try
                {
                    Mark($"picker start consent={consent} success={success} identity={proof.MappedProof.HasValue}");
                    win.VerifyPage("home",new Telemetry("未启动"));timer.Start();deadline.Start();
                    win.VerifyHomeConnections(_=>Interlocked.Increment(ref probes)==1?no:probes==2?proof:terminal,t=>selected=t,useRuntimeMap:true);
                    Require(checkedUi&&failed==null,failed?.Message??"actual picker did not complete");
                    if(success)Require(selected?.MappedIdentity==id&&win.LastConnectionMapForTest?.IsKp40Trial==true,"actual selected main-program runtime route");
                    else Require(selected==null,"missing/cancelled/changed target never starts");
                }
                finally{deadline.Stop();timer.Stop();win.Close();}
            }
            Picker(ready,ready,false,false);Picker(no,no,true,false);Picker(ready,changed,true,false);Picker(ready,ready,true,true);
            Require(File.ReadAllBytes(Path.Combine(temp,"devices.json")).SequenceEqual(original),"all real picker scenarios preserve saved config");

            Mark("all four main picker cases complete");
            var window=new MainWindow(store,true);Window popup=null;
            try
            {
                window.ShowInTaskbar=false;window.Show();
                var mapped=new Telemetry("映射中心等待确认。",0,true,false,true,double.NaN,Throttle:160,Brake:20,MotionReady:true,PadReady:true,MappedSteering:true,MappedPosition:.425);
                window.VerifyPage("home-kp40-mapped",mapped);
                var frame=window.VerifyCockpitFrame(mapped);
                Require(frame.Wheel.MappedScale&&!frame.Wheel.WheelPresented&&frame.Angle.Contains("42.5%")&&frame.Caption.Contains("非真实角度"),"actual main HUD displays only ratio, no physical wheel or degree value");
                Render((FrameworkElement)window.Content,folder,"game-entry-kp40-mapped-ratio.png");
                Require(Walk(window.Content as FrameworkElement).OfType<TextBlock>().Any(x=>x.Text.Contains("请完成校准"))&&
                    !Walk(window.Content as FrameworkElement).OfType<TextBlock>().Any(x=>x.Text=="当前没有白名单游戏在前台"),
                    "actual mapped HUD no longer falsely describes unarmed preview as absent foreground game");
                var historic=new MappedAttemptSummary(1,6,4,3,2,1,false,false,MappingConfirmed:true,
                    FinalPhase:MappedFinalPhase.Ready,Pending:MappedPendingCode.ForegroundLost,ThrottleWrites:1,BrakeWrites:1,ArmRequests:1,ArmsAccepted:1,UniqueTargetFinds:1,AcquirePermissions:1,AcquireAttempts:1,InProgress:true);
                window.VerifyCockpitFrame(mapped with{Stage=4,MappedProgress=historic,MappedCanArm=true});
                Require(Walk(window.Content as FrameworkElement).OfType<TextBlock>().Any(x=>x.Text.Contains("本轮已成功写入 vJoy 6 次")&&x.Text.Contains("当前暂停输出")),
                    "actual returned-to-window HUD retains proven prior writes and current pause");
                Render((FrameworkElement)window.Content,folder,"game-entry-kp40-mapped-output-history.png");
                var stopped=window.VerifyCockpitFrame(mapped with{Fresh=false,MappedPosition=null,ResumePending=true});
                Require(!stopped.Wheel.WheelPresented&&!stopped.Wheel.SignalAvailable&&stopped.Angle=="—"&&stopped.Gas.Value==0&&stopped.Brake.Value==0,"stale ratio hides signal and neutral display");
                var gauge=window.VerifyCockpitFrame(mapped with{Stage=4,MappedCanArm=true}).Wheel;
                window.VerifyRestorePhysicalGauge();
                var physical=new Telemetry("已回中",4,true,false,true,Angle:450,MotionReady:true,PadReady:true);
                var uncalibrated=window.VerifyCockpitFrame(physical with{Stage=2});
                Require(!uncalibrated.Wheel.WheelPresented&&!uncalibrated.Wheel.MappedScale,"restored physical mode before calibration has no wheel or mapped scale");
                var restored=window.VerifyCockpitFrame(physical);
                Require(ReferenceEquals(gauge,restored.Wheel)&&!gauge.MappedScale&&gauge.WheelPresented&&gauge.EntityAngle==450&&restored.Angle.Contains("450.0°"),"same Gauge switches from official-ratio to exact physical D wheel without stale marker/label");

                Mark("ratio HUD / stale / physical transition verified");
                var readyProgress=new MappedAttemptSummary(0,0,0,0,0,0,false,false,MappingConfirmed:true,
                    FinalPhase:MappedFinalPhase.Ready,Pending:MappedPendingCode.ExplicitEnableRequired,InProgress:true);
                var view=mapped with{MappedPosition=0,MappedProgress=readyProgress};window.VerifyPage("home-kp40-mapped",view);
                window.VerifyMappedProfilePage();
                Require(Walk(window.Content as FrameworkElement).OfType<TextBlock>().Any(t=>t.Text=="映射输入比例")&&
                    Walk(window.Content as FrameworkElement).OfType<Slider>().Any(t=>AutomationProperties.GetName(t)=="中心死区"&&!t.IsEnabled),
                    "mapped game page uses a percentage curve and never edits physical deadzone");
                Render((FrameworkElement)window.Content,folder,"game-entry-kp40-mapped-curve.png");
                window.VerifyPage("home-kp40-mapped",view);
                var commands=new List<string>();Exception dialogError=null;int stage=0,attempts=0;
                var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(40)};
                timer.Tick+=(_,_)=>
                {
                    popup=Application.Current.Windows.OfType<Window>().FirstOrDefault(w=>w.IsVisible&&w.Title=="北通映射确认 · 仅本次");if(popup==null)return;
                    try
                    {
                        if(++attempts>260)throw new InvalidOperationException("Mapped calibration dialog timed out");
                        var start=ButtonAt(popup,"kp40-mapped-calibrate");var arm=ButtonAt(popup,"kp40-mapped-arm");
                        if(stage==0){Require(start.IsEnabled&&!arm.IsEnabled,"can't arm at unverified preview");stage=1;start.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));}
                        else if(stage==1&&commands.Contains("mapped-ack:1"))
                        {
                            Require(!arm.IsEnabled,"acknowledged cue doesn't fake completed mapping");
                            Mark("actual rendered calibration cue acknowledged");
                            view=view with{Stage=4,MappedCanArm=true,MappedCue=0,MappedDeadzone=.03,Message="已确认映射方向和中心。"};stage=2;
                        }
                        else if(stage==2&&Walk(popup).OfType<TextBlock>().Any(t=>t.Text=="03  已确认映射 · 非六轴"))
                        {
                            // Profiles intentionally default to opt-in, even for FH4.
                            // The real modal must refuse Arm despite completed mapping,
                            // until a game has actually been authorized in the fixture store.
                            Require(!arm.IsEnabled&&!start.IsEnabled&&(string)arm.Content=="完成校准并启用方向盘","confirmed mapping cannot arm a game outside whitelist; no redundant calibration");
                            Mark("actual ready view still denies unwhitelisted game");
                            store.Save(store.Games.Single(g=>g.Id=="fh4") with{Allowed=true});stage=3;
                        }
                        else if(stage==3&&arm.IsEnabled)
                        {
                            Require(store.Games.Single(g=>g.Id=="fh4").Allowed,"only explicit whitelist permits Arm");
                            Mark("actual arm enabled only after whitelist consent");
                            Render((FrameworkElement)popup.Content,folder,"game-entry-kp40-mapped-calibration.png");
                            stage=4;arm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        }
                        else if(stage==4)
                        {
                            Require(popup.IsVisible&&!arm.IsEnabled&&commands.Count(c=>c=="mapped-arm:fh4")==1,
                                "single click keeps actual foreground modal open while Engine response not received");
                            Mark("queued arm awaiting explicit Engine receipt");
                            view=view with{MappedArmed=true,MappedCanArm=false,MappedProgress=readyProgress with{
                                ArmRequests=1,ArmsAccepted=1,FinalPhase=MappedFinalPhase.PendingGame,
                                Pending=MappedPendingCode.SelectingGame,TargetCode=MappedTargetCode.Searching}};
                            stage=5;
                        }
                        else if(stage==5)
                        {
                            Require(popup.IsVisible&&!arm.IsEnabled,"accepted click without proven game still cannot close dialog");
                            Mark("accepted arm waits for unique target identity");
                            view=view with{MappedProgress=view.MappedProgress with{UniqueTargetFinds=1,
                                Pending=MappedPendingCode.SwitchToSelectedGame,TargetCode=MappedTargetCode.OwnForeground}};
                            stage=6;
                        }
                    }
                    catch(Exception ex){dialogError=ex;timer.Stop();popup.Close();}
                };
                Mark("curve page verified; opening actual calibration prompt");
                timer.Start();window.VerifyMappedDialog(()=>view,cmd=>
                {commands.Add(cmd);if(cmd=="mapped-calibrate")view=view with{Stage=1,MappedCue=1,Message="保持正中并松开输入。"};});timer.Stop();
                Mark("calibration dialog returned stage="+stage);
                Require(dialogError==null&&stage==6&&commands.SequenceEqual(["mapped-calibrate","mapped-ack:1","mapped-arm:fh4"]),dialogError?.Message??"actual displayed cue, whitelist gate and one explicit arm route only");
                // A denied request must not close the actual modal, or ask the
                // player to repeat completed calibration. One ordinary retry is
                // available after the user corrects the indicated condition.
                view=view with{MappedArmed=false,MappedCanArm=true,Stage=4,MappedProgress=readyProgress with{
                    ArmRequests=1,ArmsAccepted=1,UniqueTargetFinds=1}};
                var deniedCommands=new List<string>();int deniedStage=0,deniedTicks=0;Exception deniedError=null;
                var denyTimer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(40)};
                denyTimer.Tick+=(_,_)=>
                {
                    popup=Application.Current.Windows.OfType<Window>().FirstOrDefault(w=>w.IsVisible&&w.Title=="北通映射确认 · 仅本次");
                    if(popup==null)return;
                    try
                    {
                        if(++deniedTicks>120)throw new InvalidOperationException("denied arm modal timed out");
                        var confirm=ButtonAt(popup,"kp40-mapped-arm");
                        if(deniedStage==0&&confirm.IsEnabled)
                        {
                            deniedStage=1;confirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        }
                        else if(deniedStage==1)
                        {
                            Require(popup.IsVisible&&!confirm.IsEnabled&&deniedCommands.SequenceEqual(["mapped-arm:fh4"]),
                                "retry click still waits for new receipt, not previous accepted count");
                            view=view with{MappedProgress=view.MappedProgress with{ArmRequests=2,
                                Authorization=MappedAuthCode.SelectionDenied,Pending=MappedPendingCode.AuthorizationDenied},Message="启用未确认，当前未输出。"};
                            deniedStage=2;
                        }
                        else if(deniedStage==2&&confirm.IsEnabled)
                        {
                            Require(popup.IsVisible&&!ButtonAt(popup,"kp40-mapped-calibrate").IsEnabled,
                                "actual rejected request stays open and preserves calibration");
                            deniedStage=3;denyTimer.Stop();popup.Close();
                        }
                    }
                    catch(Exception ex){deniedError=ex;denyTimer.Stop();popup.Close();}
                };
                denyTimer.Start();window.VerifyMappedDialog(()=>view,cmd=>deniedCommands.Add(cmd));denyTimer.Stop();
                Require(deniedError==null&&deniedStage==3&&deniedCommands.SequenceEqual(["mapped-arm:fh4"]),
                    deniedError?.Message??"denied arm remains open with exactly one request and no extra calibration");
                Mark("actual denied receipt stays open; calibration preserved");
            }
            finally{if(popup?.IsVisible==true)popup.Close();window.Close();}
            var check=new List<string>();TestKp40MappedCore(check);File.WriteAllLines(file,["PASS: real WPF chooser and explicit consent; no-device/cancel/changed-root denied; temporary plan doesn't save; actual ratio HUD, stale blank, same-gauge physical restoration; real WPF cue/whitelist/arm UI in isolated synthetic fixture. No real controller, driver or game.",..check]);return 0;
        }
        catch(Exception e){File.WriteAllText(file,"FAIL: "+e);return 1;}
        finally{if(Directory.Exists(temp))Directory.Delete(temp,true);}
    }
}
