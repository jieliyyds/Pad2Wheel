// In-process WPF acceptance: uses temporary profiles, sends no user input to a game.
using System.IO;
using System.Windows.Input;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace G7Pro;
internal static class GuideTests
{
    static string report;
    static IEnumerable<DependencyObject> All(DependencyObject root)
    {
        yield return root;
        foreach(var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach(var item in All(child)) yield return item;
    }
    static void Check(bool b,string what){if(!b)throw new Exception(what); File.AppendAllText(report,"PASS: "+what+Environment.NewLine);}

    internal static int Run(string folder)
    {
        string root=Path.Combine(folder,"guide-"+Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        report=Path.Combine(root,"result.txt");
        var app=Application.Current;app.ShutdownMode=ShutdownMode.OnExplicitShutdown;
        try
        {
            foreach(string close in new[]{"完成指引","跳过","×","Esc"})
            {
                string local=Path.Combine(root,Guid.NewGuid().ToString("N"));
                var store=new Profiles(local);
                var main=new MainWindow(store,true);
                Check(store.NeedsSetupGuide(), "empty profile prompts");
                Exception failure=null; bool visited=false;
                app.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(()=>{
                    var d=Guide();
                    try{
                        void Click(string text)=>All(d).OfType<Button>().Single(b=>b.Content as string==text).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        void Has(string label) => Check(All(d).OfType<TextBlock>().Any(b=>b.Text.Contains(label)), label);
                        void Shot(string key)
                        {
                            d.UpdateLayout();
                            var c=(FrameworkElement)d.Content;
                            var bmp=new RenderTargetBitmap((int)d.Width,(int)d.Height,96,96,PixelFormats.Pbgra32);
                            bmp.Render(c);
                            var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bmp));
                            using var f=File.Create(Path.Combine(root,key+".png"));encoder.Save(f);
                        }
                        Has("先让游戏认出");
                        if(close=="完成指引"){
                            Shot("01-environment");Click("下一步  ›");Has("只用手柄");Has("先把手柄接好");Has("XInput 通道可用按键和扳机，不代表体感受支持");Has("不用另跑 BAT");Has("尚未启动");Shot("02-assign");
                            Click("下一步  ›");Has("慢慢向右转约 60°");Shot("03-g7");Click("手机转向");Has("不用右转 60°");Shot("03-phone");
                            Click("‹  上一步");Has("只用手柄");Click("下一步  ›");Click("下一步  ›");Has("校准完成，不代表游戏已经绑好方向盘");
                            Has("Steam《地平线 4》和《欧卡 2》");
                            Has("确认游戏白名单");Has("列入名单不等于已兼容");Has("这是独立体验");
                            Check(!All(d).OfType<Button>().Any(b=>b.Content as string == "打开游戏配置  ›"),"isolated first-run never opens real game configuration");
                            Shot("04-game");
                            d.Width=508; d.Height=378; d.UpdateLayout();
                            var scroller=All(d).OfType<ScrollViewer>().Single();
                            Check(scroller.ExtentHeight>scroller.ViewportHeight,"compact viewport scrolls instead of clipping");
                            var finish=All(d).OfType<Button>().Single(b=>b.Content as string=="完成指引");
                            Check(finish.IsVisible && finish.ActualHeight>0,"compact viewport retains fixed footer");
                        }
                        visited=true; if(close=="Esc"){var key=new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(d),0,Key.Escape){RoutedEvent=Keyboard.PreviewKeyDownEvent};d.RaiseEvent(key);}
                        else Click(close);
                    }catch(Exception e){failure=e; d.Close();}
                }));
                main.FirstRun();if(failure!=null)throw failure;
                Check(visited && !new Profiles(local).NeedsSetupGuide(),close+" persists across relaunch");
                Check(Directory.GetFiles(local).Select(Path.GetFileName).Order().SequenceEqual(new[]{"game-defaults-v2","welcome-guide.seen"}),"no device, game or preference rewrite");
                bool reopened=false;
                app.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(()=>{
                    var d=Guide();reopened=true;d.Close();
                }));
                main.SetupChecklist();Check(reopened,"manual settings entry reopens");
            }
            foreach(var f in new[]{"settings.json","devices.json","game-custom.json"}){
                var p=Path.Combine(root,Path.GetFileNameWithoutExtension(f));Directory.CreateDirectory(p);
                var path=Path.Combine(p,f);File.WriteAllText(path,"{}");
                var s=new Profiles(p);Check(!s.NeedsSetupGuide()&&File.ReadAllText(path)=="{}","preserve pre-existing "+f);
            }
            foreach(var scenario in new[] {
                ("● 三轴 · 16 键",new GuideDrivers.Card("已开启 · 两个当前路径获准","实测夹具注入",GuideDrivers.State.Ready),
                    "设备 1 · 三轴 · 16 键","两个当前路径获准",0),
                ("未安装 vJoy",GuideDrivers.HidHideFailure(false,true,2),"未检测到","未检测到",2),
                ("● 三轴 · 12 键",GuideDrivers.HidHideFailure(true,true,2),"需要配置","驱动未响应",0),
                ("vJoy 设备被其他程序占用",GuideDrivers.HidHideFailure(false,false,5),"设备被其他程序占用","暂无法确认",0),
                ("● 三轴 · 16 键",GuideDrivers.HidHideRules(new HideRules(true,true,[],[@"HID\VID_1234&PID_BEAD&COL01\fixture"]),"main","motion"),
                    "设备 1 · 三轴 · 16 键","vJoy 被列入隐藏名单",0)
            })
            {
                var receiver=new MainWindow(new Profiles(Path.Combine(root,"status")),true);
                var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(50)};
                int tries=0; bool match=false;
                timer.Tick+=(_,_)=>{
                    var d=app.Windows.Cast<Window>().FirstOrDefault(w=>w.IsVisible && w.Title.Contains("首次使用指南"));
                    if(d==null)return;
                    var labels=All(d).OfType<TextBlock>().Select(b=>b.Text).ToArray();
                    match=labels.Any(label=>label.Contains(scenario.Item3)) && labels.Any(label=>label.Contains(scenario.Item4)) &&
                        All(d).OfType<Button>().Count(b=>b.Content as string=="打开官方下载  ↗")==scenario.Item5;
                    if(match|| ++tries>100){timer.Stop();d.Close();}
                };
                timer.Start();receiver.SetupChecklist(false,()=>scenario.Item1,()=>scenario.Item2);timer.Stop();
                Check(match,"vJoy / HidHide independent evidence and exact download affordance: "+scenario.Item3+" / "+scenario.Item4);
            }
            // Exercise the actual conditional preparation entry, substituting only driver
            // state, the modal approval result, and the privileged CLI operation.
            var missingDevice=new VJoyFirstSetup.Snapshot(true,3,false,true,false,true,false);
            foreach(var eligible in new[]{false,true})
            {
                var guideMain=new MainWindow(new Profiles(Path.Combine(root,eligible?"auto-vjoy":"no-auto-vjoy")),true);
                int reads=0, launches=0, approvals=0, ticks=0; bool observed=false; Exception failure=null;
                var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(40)};
                timer.Tick+=(_,_)=>{
                    var d=app.Windows.Cast<Window>().FirstOrDefault(w=>w.IsVisible && w.Title.Contains("首次使用指南"));
                    if(d==null)return;
                    try
                    {
                        if(++ticks>150)throw new Exception("vJoy setup UI timed out");
                        if(reads==0||!All(d).OfType<Button>().Any(x=>Equals(x.Content,"↻  重新检测")&&x.IsEnabled))return;
                        var action=All(d).OfType<Button>().SingleOrDefault(x=>AutomationProperties.GetName(x)=="自动创建缺失的 vJoy 设备 1");
                        if(!eligible){Check(action==null&&launches==0,"configured device never offers auto-create");observed=true;timer.Stop();d.Close();return;}
                        if(approvals==0)
                        {
                            Check(action!=null,"eligible missing device offers conditional auto-create");
                            action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                            Check(approvals==1&&launches==0,"declining actual confirmation does not invoke setup");
                            action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                            Check(approvals==2&&launches==1,"confirmed actual button invokes setup once");
                            return;
                        }
                        Check(action==null&&launches==1&&All(d).OfType<TextBlock>().Any(x=>x.Text.Contains("测试 SDK 已就绪")),
                            "result displayed, repeat create unavailable");
                        observed=true;timer.Stop();d.Close();
                    }
                    catch(Exception error){failure=error;timer.Stop();d.Close();}
                };
                timer.Start();
                guideMain.SetupChecklist(false,()=> "未安装 vJoy",()=>GuideDrivers.HidHideFailure(false,true,2),
                    readFirstSetup: ()=>{Interlocked.Increment(ref reads);return !eligible||launches>0 ?
                        missingDevice with{Status=1,ValidAxesAndButtons=true,AnyConfiguredDevice=true}:missingDevice;},
                    applyFirstSetup: ()=>{launches++;return Task.FromResult(new VJoyFirstSetup.Result(true,"测试 SDK 已就绪"));},
                    confirmFirstSetup: ()=>++approvals==2);
                timer.Stop();if(failure!=null)throw failure;
                Check(observed,"actual vJoy preparation UI fixture completed without native driver writes");
                guideMain.Close();
            }
            var routeRoot=Path.Combine(root,"open-game-config");
            var routeWindow=new MainWindow(new Profiles(routeRoot),true);
            bool routeCalled=false;
            Exception routeFailure=null;
            app.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(()=>{
                var d=Guide();
                try {
                    for(int i=0;i<3;i++)
                        All(d).OfType<Button>().Single(b=>b.Content as string=="下一步  ›").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    All(d).OfType<Button>().Single(b=>b.Content as string=="打开游戏配置  ›").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }catch(Exception ex){routeFailure=ex;d.Close();}
            }));
            routeWindow.SetupChecklist(true,openGameChooser:()=>{
                Check(!app.Windows.Cast<Window>().Any(w=>w.IsVisible && w.Title.Contains("首次使用指南")),
                    "normal guide closes before requesting real game chooser");
                routeCalled=true;
            });
            if(routeFailure is not null)throw routeFailure;
            Check(routeCalled && Directory.GetFiles(routeRoot).Select(Path.GetFileName).Order().SequenceEqual(new[]{"game-defaults-v2","welcome-guide.seen"}),
                "open game chooser does not write profiles or game files");
            VerifyEntry(root);
            VerifyRules();
            Check(MainWindow.VerifyGuidePlacement(),"centering, negative monitor origin, scaling and clamps");
            return 0;
        }
        catch(Exception err){File.AppendAllText(report,err.ToString());return 1;}
    }

    private static void VerifyEntry(string root)
    {
        foreach(var (view,expected) in new[]
        {
            (new Telemetry("未开始"),"先让游戏认出方向盘"),
            (new Telemetry("输入等待",Running:true),"选好你的设备组合"),
            (new Telemetry("待回中",Stage:3,Running:true,Fresh:true),"把转向校准到正中"),
            (new Telemetry("已回中",Stage:4,Running:true,Fresh:true),"第一次进游戏")
        })
        {
            var scratch=Path.Combine(root,"home-guide-"+Guid.NewGuid().ToString("N"));
            var main=new MainWindow(new Profiles(scratch),true);
            var home=main.VerifyPage("home",view);
            var entry=All(home).OfType<Button>().Single(b=>System.Windows.Automation.AutomationProperties.GetAutomationId(b)=="home-onboarding-guide");
            bool visited=false;
            Exception err=null;
            Application.Current.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(()=>{
                var guide=Guide();
                try {
                    Check(All(guide).OfType<TextBlock>().Any(b=>b.Text.Contains(expected)), "actual home guide routes to "+expected);
                    All(guide).OfType<Button>().Single(b=>System.Windows.Automation.AutomationProperties.GetName(b)=="查看第4步：试车")
                        .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Check(All(guide).OfType<TextBlock>().Any(b=>b.Text.Contains("确认游戏白名单")), "direct step navigation without marking completed");
                    visited=true;
                }catch(Exception ex){err=ex;}finally{guide.Close();}
            }));
            entry.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(err!=null)throw err;
            Check(visited && Directory.GetFiles(scratch).Select(Path.GetFileName).SequenceEqual(new[]{"game-defaults-v2"}),"opening existing home guide does not write preferences or mark welcome");
        }
        var profile=Profiles.Forza;
        var stopped=new Telemetry("未启动");
        var failure=new InputAttempt(1,"1.3.4",InputRunRoute.G7,InputPhase.ChannelBinding,InputResult.Failed,InputFault.G7Mode);
        Check(OnboardingProgress.Read(stopped,failure,profile,false,false).NeedsDiagnostics,"failed input points to diagnostics");
        Check(OnboardingProgress.Read(stopped,failure,profile,false,false).NextStep==1,"failed input lands on connection step");
        var unknown=OnboardingProgress.Read(stopped,null,profile,false,false);
        Check(!unknown.DriverReady&&!unknown.InputReady&&!unknown.CenterReady&&!unknown.Live,"preconfigured game does not mark walkthrough complete");
        var live=new Telemetry("实测夹具",Stage:4,Running:true,Live:true,Fresh:true,Game:"fh4");
        var ready=OnboardingProgress.Read(live,null,profile,true,false);
        Check(ready.DriverReady&&ready.InputReady&&ready.CenterReady&&ready.Live,"only observed current output completes guidance");
        Check(!OnboardingProgress.Read(live with {Ambiguous=true},null,profile,true,false).Live,"ambiguous input cannot complete guidance");
        Check(!OnboardingProgress.Read(live with {Fresh=false},null,profile,true,false).CenterReady,"stale input cannot count as calibration");
        Check(!OnboardingProgress.Read(live with {Recenter=true},null,profile,true,false).CenterReady,"recenter requirement revokes readiness");
        Check(!OnboardingProgress.Read(live,null,profile,true,true).InputReady,"cleanup unconfirmed revokes readiness");
        Check(!OnboardingProgress.Read(stopped,null,profile with {Allowed=false},false,false).Whitelist,"disabled whitelist stays disabled");
    }

    private static Window Guide() => Application.Current.Windows.Cast<Window>().Single(w=>w.IsVisible && w.Title.Contains("首次使用指南"));

    private static void VerifyRules()
    {
        string main = @"\Device\HarddiskVolume3\Pad2Wheel.exe", motion = @"\Device\HarddiskVolume3\G7Pro.Motion.exe";
        var normal = new HideRules(true,false,[main,motion],["fixture"]);
        var inverted = new HideRules(true,true,[@"\Device\HarddiskVolume3\forzahorizon4.exe"],["fixture"]);
        Check(GuideDrivers.HidHideRules(normal,main,motion).Tone == GuideDrivers.State.Ready,"normal HidHide allowlist with both current executable paths");
        Check(GuideDrivers.HidHideRules(inverted,main,motion).Tone == GuideDrivers.State.Ready,"inverse HidHide list permits unlisted current apps");
        Check(GuideDrivers.HidHideRules(normal with { Apps = [main] },main,motion).Detail.Contains("体感组件：未获准"),"different extracted motion path not assumed allowed");
        Check(GuideDrivers.HidHideRules(inverted with { Apps = [main] },main,motion).Detail.Contains("Pad2Wheel：未获准"),"inverse list excludes explicitly listed current app");
        Check(GuideDrivers.HidHideRules(normal,main,null).Detail.Contains("体感组件：无法确认"),"unknown actual path never reported missing");
        Check(GuideDrivers.HidHideRules(normal with { Active = false },main,motion).Status.Contains("未开启"),"driver present but hiding off");
        Check(GuideDrivers.HidHideRules(normal with { Devices = [] },main,motion).Status.Contains("未选"),"hiding on without targeted device not reported effective");
        foreach(string id in new[]{@"HID\VID_1234&PID_BEAD&COL01\fixture",@"ROOT\vjoy\fixture"})
        {
            var wrong=normal with {Devices=[id]};
            var warning=GuideDrivers.HidHideRules(wrong,main,motion);
            Check(warning.Tone==GuideDrivers.State.Advice && warning.Detail.Contains("仅取消勾选 vJoy Device"),"active wrongly hidden vJoy is a corrective warning despite both app paths approved");
            Check(GuideDrivers.HidHideRules(wrong with {Inverse=true,Apps=[]},main,motion).Tone==GuideDrivers.State.Advice,"inverse wrong-vJoy rule also warns instead of green ready");
            Check(GuideDrivers.HidHideRules(wrong with {Active=false},main,motion).Tone==GuideDrivers.State.Ready,"disabled rule is not misreported as active vJoy hiding");
        }
        Check((normal with {Devices=[@"ROOT\HIDCLASS\fixture"]}).HasKnownVJoyDevice(_=>"vjoy"),"exact registered PnP service proves a less recognizable vJoy instance");
        Check(!(normal with {Devices=[@"HID\VID_1234&PID_BEADB\fixture",@"ROOT\VJOYOther\fixture"]}).HasKnownVJoyDevice(),"similar names do not identify vJoy");
        Check(GuideDrivers.HidHideFailure(false,true,32).Status.Contains("正被占用"),"driver sharing violation not reported absent");
        Check(GuideDrivers.HidHideFailure(false,false,2).Status.Contains("无法确认"),"missing registry access does not imply not installed");
    }
}
