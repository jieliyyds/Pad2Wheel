using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace G7Pro;

internal sealed partial class MainWindow
{
    internal void VerifyEnableInterfaceMotion()
    {
        if(!verifying)throw new InvalidOperationException("Requires isolated verification.");
        motionFixture=true;
    }
    internal (CockpitButton Cue,CockpitButton Guide,CockpitButton Center,MotionInk Ceremony) VerifyMotionElements()
    {
        if(!verifying||!motionFixture)throw new InvalidOperationException("Requires motion fixture.");
        return (homeCue,(CockpitButton)homeGuide,(CockpitButton)homeCenter,cockpitCeremony);
    }
    internal void VerifyMotionNavigate(string target)
    {
        if(!verifying||!motionFixture)throw new InvalidOperationException("Requires motion fixture.");
        Navigate(target);
    }
    internal (Window Dialog,MotionInk[] Steps) VerifyMotionCalibrationSurface()
    {
        if(!verifying||!motionFixture)throw new InvalidOperationException("Requires motion fixture.");
        var dialog=Dialog("60° 手持快速校准",596,338);
        var steps=AddCalibrationSteps((Canvas)dialog.Content);
        dialog.Owner=this;
        return (dialog,steps);
    }
    internal void VerifyPaintCalibration(MotionInk[] steps,int stage,Window dialog)
    {
        if(!verifying||!motionFixture)throw new InvalidOperationException("Requires motion fixture.");
        PaintCalibrationMotion(steps,stage,dialog);
    }
    internal MotionInk VerifyShowReceipt()
    {
        if(!verifying||!motionFixture||page!="devices")throw new InvalidOperationException("Requires motion device fixture.");
        // Demonstrate the same visual path, but do not claim a real save occurred.
        historyCue="模拟 · 设备分配已保存";
        RefreshDevices(Snapshot);
        draftReceiptInk.Play(MotionInk.Scene.Receipt,colors.Good);
        return draftReceiptInk;
    }
}

internal static partial class Verification
{
    private static void TestInterfaceMotionV2(string root,string folder)
    {
        var store=new Profiles(Path.Combine(root,"motion-v2-fixture"));
        store.SaveDevices(DeviceMap.Default);
        var devicePath=Path.Combine(store.Root,"devices.json");
        byte[] deviceBytes=File.ReadAllBytes(devicePath);
        var original=store.Settings;
        var win=new MainWindow(store,true);
        Window popup=null;
        var stopped=new Telemetry("体感服务已停止。");
        var waiting=stopped with{Message="等待数据",Running=true};
        var fresh=waiting with{Fresh=true,MotionReady=true,PadReady=true};
        var recenter=fresh with{Stage=3,Recenter=true,Preview=18.5,Message="等待回中"};
        var centered=fresh with{Stage=4,Angle=0,CenterEpoch=1,Message="已回中"};
        var live=centered with{Live=true,Angle=-83.25,Throttle=156,Brake=47,Game="fh4",Foreground="forzahorizon4.exe",FrameAt=Stopwatch.GetTimestamp()};

        static IEnumerable<DependencyObject> Walk(DependencyObject node)
        {
            yield return node;
            foreach(var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>())
                foreach(var entry in Walk(child))yield return entry;
        }
        static void Wait(Func<bool> ready,string label,int timeout=3500)
        {
            if(ready())return;
            var frame=new DispatcherFrame();
            var clock=Stopwatch.StartNew();
            var tick=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(16)};
            tick.Tick+=(_,_)=>{if(ready()||clock.ElapsedMilliseconds>timeout)frame.Continue=false;};
            tick.Start();
            try{Dispatcher.PushFrame(frame);}
            finally{tick.Stop();}
            Require(ready(),label);
        }
        string Name(string key)=>"game-entry-motion-v2-"+key+".png";
        void Shot(string key)=>Render((FrameworkElement)win.Content,folder,Name(key));
        void ShotDialog(Window dialog,string key)
        {
            dialog.UpdateLayout();
            var element=(FrameworkElement)dialog.Content;
            var bitmap=new RenderTargetBitmap((int)Math.Ceiling(element.ActualWidth),(int)Math.Ceiling(element.ActualHeight),96,96,PixelFormats.Pbgra32);
            bitmap.Render(element);
            var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var file=File.Create(Path.Combine(folder,Name(key)));encoder.Save(file);
        }
        void Mid(MotionInk ink,MotionInk.Scene expected,string label)
        {
            Wait(()=>ink.CurrentScene==expected&&ink.Phase>.13&&ink.Phase<.90,label+": real WPF clock");
        }
        void Exact(Telemetry input,(Gauge Wheel,Segments Gas,Segments Brake,string Angle,string Caption,string GasText,string BrakeText,string Pit) frame)
        {
            Require(frame.Wheel.Angle==input.Angle&&frame.Gas.Value==input.Throttle&&frame.Brake.Value==input.Brake,
                "motion does not interpolate, delay or round live pose/pedals");
        }
        void ChooseMode(string mode,bool screenshot=false,bool previewWheel=false)
        {
            var page=win.VerifyPage("settings",stopped);
            var entry=Walk(page).OfType<Button>().Single(x=>AutomationProperties.GetAutomationId(x)=="interface-motion-settings");
            Require(Canvas.GetLeft(entry)==238 && entry.Width==210,"new selector fits beside, not over, existing appearance controls");
            Exception error=null;
            win.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(()=>
            {
                popup=Application.Current.Windows.OfType<Window>().Single(w=>w.IsVisible&&w.Title=="界面动效");
                try
                {
                    var buttons=Walk(popup).OfType<Button>().Where(b=>AutomationProperties.GetAutomationId(b).StartsWith("interface-motion-")).ToArray();
                    Require(buttons.Length==3&&buttons.All(b=>b.IsEnabled),"three real, reachable motion choices");
                    if(screenshot)ShotDialog(popup,"chooser");
                    if(previewWheel)
                    {
                        Exception previewError=null;
                        var previewButton=Walk(popup).OfType<Button>().Single(b=>AutomationProperties.GetName(b)=="模拟基准对齐");
                        Require(previewButton.IsEnabled,"wheel assembly preview is available in full mode");
                        win.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(()=>{
                            var demo=Application.Current.Windows.OfType<Window>().Single(w=>w.IsVisible&&w.Title=="方向盘动效预览");
                            try
                            {
                                var specimen=Walk(demo).OfType<Gauge>().Single();
                                Wait(()=>specimen.WheelRevealInFlight&&specimen.RevealPhase>.10&&specimen.RevealPhase<.9,
                                    "isolated preview uses the actual finite assembly");
                                ShotDialog(demo,"wheel-preview");
                                Wait(()=>!specimen.WheelRevealInFlight&&specimen.WheelPresented,
                                    "isolated preview settles opaque");
                                var replay=Walk(demo).OfType<Button>().Single(b=>Equals(b.Content,"重播"));
                                replay.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                                Require(specimen.WheelRevealStarts==2,"replay starts one new synthetic assembly");
                            }
                            catch(Exception e){previewError=e;}
                            finally{demo.Close();}
                        }));
                        previewButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        if(previewError!=null)throw previewError;
                    }
                    buttons.Single(b=>AutomationProperties.GetAutomationId(b)=="interface-motion-"+mode)
                        .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                catch(Exception e){error=e;popup.Close();}
            }));
            entry.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            popup=null;
            if(error!=null)throw error;
            Require(new Profiles(store.Root).Settings.Motion==mode&&store.Settings.Motion==mode,
                "actual settings click persists exactly one choice");
            Require((store.Settings with{Motion=original.Motion})==original &&
                File.ReadAllBytes(devicePath).SequenceEqual(deviceBytes),"the appearance choice never rewrites routing or other preferences");
        }
        try
        {
            var unmet=new OnboardingProgress(false,false,false,false,false,false,false,false);
            var cue=MainWindow.GuideCue.Action;
            Require(MainWindow.OnboardingCue(0,unmet,false,false)==cue&&
                MainWindow.OnboardingCue(0,unmet,false,true)==MainWindow.GuideCue.None&&
                MainWindow.OnboardingCue(0,unmet,true,false)==MainWindow.GuideCue.None&&
                MainWindow.OnboardingCue(0,unmet with{DriverReady=true},false,false)==MainWindow.GuideCue.Advance,
                "driver step points to actionable unmet work, never falsely advances");
            Require(MainWindow.OnboardingCue(1,unmet with{Running=true},false,false)==MainWindow.GuideCue.None&&
                MainWindow.OnboardingCue(1,unmet with{NeedsDiagnostics=true},false,false)==MainWindow.GuideCue.Diagnostic&&
                MainWindow.OnboardingCue(2,unmet,false,false)==MainWindow.GuideCue.None&&
                MainWindow.OnboardingCue(2,unmet with{InputReady=true},false,false)==cue&&
                MainWindow.OnboardingCue(3,unmet,false,false)==cue&&
                MainWindow.OnboardingCue(3,unmet with{Whitelist=true},false,false)==MainWindow.GuideCue.None&&
                MainWindow.OnboardingCue(3,unmet with{Live=true},false,false)==MainWindow.GuideCue.Advance,
                "next/finish highlighting follows real prerequisites; manual navigation unchanged");
            var rotation=new RotateTransform();
            MainWindow.SetGuideDemo(rotation,true);
            Wait(()=>rotation.Angle>4,"instruction demo real rotation");
            MainWindow.SetGuideDemo(rotation,false);
            Require(rotation.Angle==0&&!DependencyPropertyHelper.GetValueSource(rotation,RotateTransform.AngleProperty).IsAnimated,
                "deactivation/reduced demonstration is static");
            MainWindow.SetGuideDemo(rotation,true);
            Wait(()=>rotation.Angle>4,"instruction demo restarts on activation");
            MainWindow.SetGuideDemo(rotation,false);
            win.VerifyEnableInterfaceMotion();win.ShowInTaskbar=false;win.ShowActivated=true;win.Show();
            win.VerifyPage("home",stopped);
            win.UpdateLayout();
            win.Dispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);
            var first=win.VerifyMotionElements();
            var firstRoad=Walk(win.Content as DependencyObject).OfType<PitRoad>().Single();
            var firstStage=Walk(win.Content as DependencyObject).OfType<PitLaneAtmosphere>().Single();
            Require(firstStage.State==0&&firstStage.Starts==0&&!firstStage.InFlight&&!firstStage.IsHitTestVisible&&!firstStage.Focusable,
                "quiet first-launch PIT LANE stage is decorative and creates no fake connection");
            Require(!firstRoad.CueActive&&!firstRoad.TrailActive&&firstRoad.CueStarts==0,"no fabricated flow on first launch");
            Require(ReferenceEquals(first.Cue,first.Guide)&&first.Ceremony.CurrentScene==MotionInk.Scene.None,
                "first launch calls out guide, no false online burst");
            Require(first.Guide.HintInk is {IsHitTestVisible:false,Focusable:false}&&
                first.Guide.Template.FindName("MotionTap",first.Guide)==null,
                "noninteractive guidance remains, click ripple overlay removed completely");
            Mid(first.Guide.HintInk,MotionInk.Scene.Hint,"visible breathing guide");Shot("01-guide-mid");
            int started=first.Guide.HintInk.Starts;
            for(int i=0;i<12;i++)win.VerifyCockpitFrame(stopped);
            Require(first.Guide.HintInk.Starts==started,"refresh cannot retrigger hint clocks");
            Wait(()=>first.Guide.HintInk.Phase>=.999,"guide settles without looping");
            Shot("02-guide-settled");
            Require(!File.ReadAllBytes(Path.Combine(folder,Name("01-guide-mid"))).SequenceEqual(
                File.ReadAllBytes(Path.Combine(folder,Name("02-guide-settled")))),"animated and settled WPF frames differ");
            win.VerifyCockpitFrame(waiting);
            Mid(first.Ceremony,MotionInk.Scene.Scan,"real waiting-data spectral glints");Shot("04-waiting-scan");
            win.VerifyCockpitFrame(fresh);
            Mid(first.Ceremony,MotionInk.Scene.Link,"actual input ready edge");
            Require(firstStage.State==1&&firstStage.Starts==1,"real link changes the passive stage exactly once");Shot("05-connected");
            int once=first.Ceremony.Starts,sideOnce=firstRoad.CueStarts;
            Require(sideOnce==1,"real mechanical latch triggers one matching side flow");
            for(int i=0;i<12;i++)win.VerifyCockpitFrame(fresh);
            Require(first.Ceremony.Starts==once&&firstRoad.CueStarts==sideOnce&&firstStage.Starts==1,"same link state not celebrated repeatedly");
            // A short loss/return in uncalibrated waiting must not start another
            // scan repeatedly. The physical state itself still updates now.
            win.VerifyCockpitFrame(waiting);
            Require(first.Ceremony.CurrentScene!=MotionInk.Scene.Scan,"short weak-input flicker cannot restart scanning");
            win.VerifyCockpitFrame(fresh);
            foreach(int stage in new[]{0,1,2,3})
            {
                var prior=fresh with{Stage=stage,Preview=stage==3?18.5:null,Recenter=stage==3};
                Require(!win.VerifyCockpitFrame(prior).Wheel.WheelPresented,
                    "connection or uncompleted calibration never reveals a wheel");
            }
            win.VerifyCockpitFrame(recenter);
            var needCenter=win.VerifyMotionElements();
            Require(ReferenceEquals(needCenter.Cue,needCenter.Center)&&needCenter.Center.IsEnabled,
                "actual recenter state selects enabled center control");
            Mid(needCenter.Center.HintInk,MotionInk.Scene.Hint,"recenter prompt");Shot("06-recenter-hint");
            var entity=win.VerifyCockpitFrame(centered).Wheel;
            Require(entity.WheelPresented&&entity.WheelRevealStarts==1&&entity.EntityAngle==0,
                "genuine 3→4 accepted-center edge presents and reveals exactly once");
            Wait(()=>entity.WheelRevealInFlight&&entity.RevealPhase>.10&&entity.RevealPhase<.90,
                "actual native Gauge assembly clock visibly advances");
            var early=centered with{Angle=52.125};
            Exact(early,win.VerifyCockpitFrame(early));
            Require(entity.EntityAngle==early.Angle&&entity.WheelPresented&&entity.WheelRevealInFlight,
                "during the native reveal the entity follows the exact underlying angle");
            Mid(first.Ceremony,MotionInk.Scene.Center,"confirmed centering lock");
            Require(firstStage.State==2,"confirmed center selects the standing visual stage");Shot("07-centered");
            var actual=win.VerifyCockpitFrame(live);
            Exact(live,actual);
            Mid(first.Ceremony,MotionInk.Scene.Live,"output edge");
            Require(firstStage.State==3,"only actual output selects the live stage");Shot("08-live");
            Wait(()=>!entity.WheelRevealInFlight&&entity.RevealPhase>=1,
                "actual native Gauge clock finishes and releases the assembly");
            var lost=live with{Fresh=false,Live=false,MotionReady=false,PadReady=false,ResumePending=true};
            var afterLoss=win.VerifyCockpitFrame(lost);
            Require(first.Ceremony.CurrentScene==MotionInk.Scene.None&&afterLoss.Angle=="—"&&afterLoss.Gas.Value==0
                &&afterLoss.Brake.Value==0&&!afterLoss.Wheel.SignalLive&&!afterLoss.Wheel.WheelPresented&&
                !firstRoad.CueActive&&!firstRoad.TrailActive,"loss cancels events, clears the actual wheel with no reference illustration");
            Require(firstStage.State==0&&!firstStage.InFlight,"real loss drops ambient light and clears the finite clock immediately");
            Shot("09-disconnected");
            win.VerifyPage("home",live);
            var rebuiltStage=Walk(win.Content as DependencyObject).OfType<PitLaneAtmosphere>().Single();
            Require(rebuiltStage.State==3&&rebuiltStage.Starts==0&&!rebuiltStage.InFlight,"rebuild shows actual stage without fake celebration");
            Require(win.VerifyMotionElements().Ceremony.CurrentScene==MotionInk.Scene.None,
                "rebuild of already-running state never replays success");
            win.VerifyPage("home",stopped);
            win.VerifyMotionNavigate("devices");
            var panels=Walk(win.Content as DependencyObject).OfType<CutPanel>().ToArray();
            Wait(()=>panels.Any(p=>p.Opacity<.94),"real staggered existing panels");
            Shot("10-nav-mid");
            Wait(()=>panels.All(p=>p.Opacity==1),"stagger settles at exact opacity");
            Shot("11-nav-settled");
            var receipt=win.VerifyShowReceipt();
            Mid(receipt,MotionInk.Scene.Receipt,"verified receipt decoration");Shot("12-save-sweep-synthetic");
            // The same three-step production drawing is exercised independently;
            // it uses synthetic stage selection, never the physical service.
            var calibration=win.VerifyMotionCalibrationSurface();
            popup=calibration.Dialog;popup.Show();
            win.VerifyPaintCalibration(calibration.Steps,1,popup);
            Mid(calibration.Steps[0],MotionInk.Scene.Hint,"stage 1 actual row");ShotDialog(popup,"13-calibration-stage1");
            win.VerifyPaintCalibration(calibration.Steps,2,popup);
            Require(calibration.Steps[0].CurrentScene==MotionInk.Scene.None,"inactive calibration row clears");
            Mid(calibration.Steps[1],MotionInk.Scene.Hint,"stage 2 actual row");ShotDialog(popup,"14-calibration-stage2");
            popup.Close();popup=null;
            ChooseMode(MotionLook.Reduced,true);
            win.VerifyPage("home",stopped);
            win.UpdateLayout();win.Dispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);
            var reduced=win.VerifyMotionElements();
            Require(reduced.Guide.HintInk.CurrentScene==MotionInk.Scene.Hint&&reduced.Guide.HintInk.Phase==1&&
                reduced.Guide.HintInk.Starts==0&&!reduced.Guide.PolishEnabled,
                "reduced is static guidance only");
            Shot("15-reduced");
            win.VerifyCockpitFrame(fresh);Exact(live,win.VerifyCockpitFrame(live));
            Require(reduced.Ceremony.CurrentScene==MotionInk.Scene.None,"reduced never animates success");
            var reducedStage=Walk(win.Content as DependencyObject).OfType<PitLaneAtmosphere>().Single();
            Require(reducedStage.State==3&&reducedStage.Starts==0&&!reducedStage.InFlight,"reduced stage has no decoration clocks");
            ChooseMode(MotionLook.Off);
            win.VerifyPage("home",stopped);
            win.UpdateLayout();win.Dispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);
            var off=win.VerifyMotionElements();
            Require(off.Cue==null&&off.Guide.HintInk.CurrentScene==MotionInk.Scene.None&&!off.Guide.PolishEnabled,
                "off removes decoration, not the actual control");
            Shot("16-off");
            Exact(live,win.VerifyCockpitFrame(live));
            Require(off.Ceremony.CurrentScene==MotionInk.Scene.None&&off.Guide.IsEnabled,
                "off retains exact input and normal buttons");
            var offStage=Walk(win.Content as DependencyObject).OfType<PitLaneAtmosphere>().Single();
            Require(offStage.State==3&&offStage.Starts==0&&!offStage.InFlight,"off stage is static and does not alter live input");
            // Entity validation independent of the fixed-scale marker. Off
            // and reduced must still expose the true wheel without ceremony.
            var offEntity=win.VerifyCockpitFrame(centered).Wheel;
            Require(offEntity.WheelPresented&&!offEntity.WheelRevealInFlight&&offEntity.WheelRevealStarts==0,
                "motion off still displays an immediate actual wheel");
            Require(win.VerifyCockpitFrame(centered with{Angle=-450}).Wheel.EntityAngle==-450,
                "motion off preserves the exact negative multi-turn angle");
            ChooseMode(MotionLook.Full);
            win.VerifyPage("home",stopped);win.UpdateLayout();
            var unready=win.VerifyCockpitFrame(recenter).Wheel;
            Require(!unready.WheelPresented,"uncalibrated pose presents no wheel");
            var formed=win.VerifyCockpitFrame(centered).Wheel;
            Require(formed.WheelPresented&&formed.WheelRevealStarts==1,
                "observed new successful center produces one entity reveal");
            foreach(double raw in new[]{0d,.0625,45.125,90,179,181,270,359,361,450,720.125,0,-90,-179,-181,-270,-359,-361,-450,-720.125,0})
            {
                var t=centered with{Angle=raw};
                var frame=win.VerifyCockpitFrame(t);
                Require(ReferenceEquals(frame.Wheel,formed)&&formed.EntityAngle==raw&&formed.Angle==raw&&
                    frame.Angle==raw.ToString("+0.0;-0.0;0.0",System.Globalization.CultureInfo.InvariantCulture)+"°"&&
                    formed.WheelRevealStarts==1,"fixed raw multi-turn entity, not compressed scale "+raw);
            }
            // No game foreground is still a genuinely calibrated preview.
            Require(formed.WheelPresented,"white-list/game focus is not the calibration predicate");
            var stage4Recenter=centered with{CenterEpoch=2,Angle=0};
            Require(win.VerifyCockpitFrame(stage4Recenter).Wheel.WheelRevealStarts==1,
                "normal recenter inside stage 4 is no second reveal");
            foreach(var invalid in new[]{
                stage4Recenter with{Fresh=false,MotionReady=true,Angle=77},
                stage4Recenter with{ResumePending=true,Angle=78},
                stage4Recenter with{Ambiguous=true,Angle=79},
                stage4Recenter with{ExternalIssue="模拟输入问题",Angle=80},
                stage4Recenter with{Recenter=true,Angle=81},
                stage4Recenter with{Preview=12,Angle=82}})
            {
                var hidden=win.VerifyCockpitFrame(invalid).Wheel;
                Require(!hidden.WheelPresented&&!hidden.WheelRevealInFlight&&hidden.EntityAngle==0,
                    "invalid stage4 cannot display/reposition/reanimate stale entity");
                var back=win.VerifyCockpitFrame(stage4Recenter).Wheel;
                Require(back.WheelPresented&&back.WheelRevealStarts==1,
                    "soft pause recovery never replays formation");
            }
            win.VerifyCockpitFrame(recenter with{CenterEpoch=3});
            Require(!formed.WheelPresented,"real loss or new calibration hides entity");
            var second=centered with{CenterEpoch=4};
            Require(win.VerifyCockpitFrame(second).Wheel.WheelRevealStarts==2,
                "a genuinely new accepted center can create one new formation");
            Wait(()=>formed.WheelRevealInFlight&&formed.RevealPhase>.10&&formed.RevealPhase<.90,
                "second real assembly can advance before an interruption");
            var interrupted=second with{Fresh=false,ResumePending=true,MotionReady=false,Angle=72};
            Require(!win.VerifyCockpitFrame(interrupted).Wheel.WheelPresented&&!formed.WheelRevealInFlight,
                "mid-assembly soft pause immediately removes entity and its clock");
            Require(win.VerifyCockpitFrame(second).Wheel.WheelPresented&&formed.WheelRevealStarts==2&&
                !formed.WheelRevealInFlight,"recovering same completed stage never replays assembly");
            win.VerifyPage("home",second);win.UpdateLayout();
            var rebuilt=win.VerifyCockpitFrame(second).Wheel;
            Require(rebuilt.WheelPresented&&rebuilt.WheelRevealStarts==0&&!rebuilt.WheelRevealInFlight,
                "already-calibrated navigation/rebuild is static, no fabricated event");
            // Retained steering decoration may never become the control axis.
            // Deterministic fixture timestamps test the actual measured segment,
            // reverse, repeat, disable and transport loss independently.
            if(!SystemParameters.HighContrast)
            {
                var physical=new Gauge(new Colorset(store.Settings)){Range=900};
                long at=Stopwatch.GetTimestamp(), one=Math.Max(1,Stopwatch.Frequency/1000);
                foreach(int range in new[]{180,360,540,720,900})
                {
                    physical.Range=range;
                    foreach(double actualAngle in new[]{range/2d,0d,-range/2d})
                    {
                        physical.Angle=actualAngle;
                        var specimen=centered with{Angle=actualAngle};
                        physical.ShowWheel(specimen,true,false,false,at);
                        Require(physical.WheelPresented&&physical.EntityAngle==actualAngle,
                            "range only changes fixed gauge scale, not raw entity pose");
                    }
                }
                physical.ShowWheel(centered with{Angle=double.NaN},true,false,false,at);
                Require(!physical.WheelPresented&&!physical.WheelRevealInFlight,
                    "non-finite underlying angle cannot authorize the entity");
                physical.Range=900;
                physical.Signal(true,true);
                physical.Angle=0;physical.ShowMotionDetail(true,0,at);
                Require(!physical.MotionDetailVisible,"first valid sample is not a fictitious trail");
                physical.Angle=45;physical.ShowMotionDetail(true,45,at+one*16);
                Require(physical.Angle==45&&physical.MotionDetailVisible&&physical.MotionDetailExtent<=10,
                    "moving trail is bounded and exact wheel pose is preserved");
                physical.Angle=40;physical.ShowMotionDetail(true,40,at+one*32);
                Require(physical.Angle==40&&physical.MotionDetailExtent<=2,
                    "reverse resets the trail to the real new measured segment");
                physical.ShowMotionDetail(true,40,at+one*250);
                Require(!physical.MotionDetailVisible,"stationary measured input has no free-running sheen");
                physical.Angle=25;physical.ShowMotionDetail(true,25,at+one*265);
                physical.ShowMotionDetail(false,25,at+one*266);
                Require(!physical.MotionDetailVisible&&physical.Angle==25,"disabled motion keeps the actual angle");
                physical.ShowMotionDetail(true,25,at+one*270);
                physical.Angle=15;physical.ShowMotionDetail(true,15,at+one*285);
                physical.Signal(false,false);
                Require(!physical.MotionDetailVisible&&physical.Angle==15,
                    "loss immediately removes optional trail; does not change retained last pose");
            }
            // The accepted legacy artwork must genuinely be drawn by WPF,
            // in original asset coordinates and at the same 608px dial extent.
            static IEnumerable<Drawing> ArtworkParts(Drawing drawing)
            {
                yield return drawing;
                if(drawing is DrawingGroup group)
                    foreach(var child in group.Children)
                        foreach(var part in ArtworkParts(child))yield return part;
            }
            var originalWheel=WheelArtwork.For(PitPalette.Resolve(store.Settings));
            Require(WheelArtwork.AssemblyTargetCount>=80&&WheelArtwork.AssemblyTargetCount<=184,
                "bounded particle cloud sampled from the actual original wheel alpha mask");
            var originalImage=ArtworkParts(originalWheel).OfType<ImageDrawing>().Single();
            Require(originalImage.ImageSource is BitmapImage originalBitmap&&
                originalBitmap.UriSource.OriginalString=="pack://application:,,,/Assets/Wheel.png"&&
                originalBitmap.PixelWidth==800&&originalBitmap.PixelHeight==800&&originalBitmap.IsFrozen&&
                originalImage.Rect==new Rect(0,0,800,800)&&
                Math.Abs(originalWheel.Bounds.Width-608)<.01&&Math.Abs(originalWheel.Bounds.Height-608)<.01&&
                originalWheel.IsFrozen,"retained original bitmap, native 800px extent and cached exact 608px dial scaling");
            // This sample sequence is explicitly synthetic input. Render exact
            // production WPF geometry at fixed phases independently of runner
            // speed; the earlier checks exercise the real advancing clocks.
            ChooseMode(MotionLook.Full,previewWheel:true);
            win.VerifyPage("home",stopped);
            win.UpdateLayout();
            double[] phases=[.05,.22,.39,.56,.73,.90];
            int studyIndex=0;
            void Study(string label)
            {
                win.UpdateLayout();
                var view=(FrameworkElement)win.Content;
                view.Measure(new Size(1600,1000));view.Arrange(new Rect(0,0,1600,1000));view.UpdateLayout();
                var raw=new RenderTargetBitmap(1600,1000,96,96,PixelFormats.Pbgra32);
                raw.Render(view);
                var art=new DrawingVisual();
                using(var dc=art.RenderOpen())
                {
                    dc.DrawImage(raw,new Rect(0,0,1600,1000));
                    dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(225,13,15,19)),null,new Rect(1050,950,515,35),5,5);
                    var caption=new FormattedText("PIT LANE  /  模拟输入  /  "+label,
                        System.Globalization.CultureInfo.InvariantCulture,FlowDirection.LeftToRight,
                        new Typeface("Microsoft YaHei UI"),16,Brushes.White,1);
                    dc.DrawText(caption,new Point(1062,957));
                }
                var bitmap=new RenderTargetBitmap(1600,1000,96,96,PixelFormats.Pbgra32);bitmap.Render(art);
                var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using var file=File.Create(Path.Combine(folder,$"game-entry-vector-wheel-study-{studyIndex++:D2}.png"));encoder.Save(file);
            }
            var visualStage=Walk(win.Content as DependencyObject).OfType<PitLaneAtmosphere>().Single();
            Study("未连接");
            win.VerifyCockpitFrame(fresh);
            var artwork=win.VerifyMotionElements().Ceremony;
            var spectral=new Colorset(store.Settings).Ready;
            foreach(double phase in phases)
            {
                artwork.VerificationFrame(MotionInk.Scene.Link,spectral,phase);
                visualStage.VerificationPhase(0,phase);Study("输入合位");
            }
            artwork.Clear();visualStage.FinishTransition();
            win.VerifyCockpitFrame(recenter);
            Study("右转 · 等待回中");
            var sampleWheel=win.VerifyCockpitFrame(centered).Wheel;
            foreach(double phase in phases)
            {
                artwork.VerificationFrame(MotionInk.Scene.Center,spectral,phase);
                sampleWheel.VerificationWheelPhase(phase);
                visualStage.VerificationPhase(1,phase);
                Study("真回中 · 粒子合成方向盘");
            }
            sampleWheel.FinishWheelReveal();
            artwork.Clear();visualStage.FinishTransition();
            // Settled and explicit phase 1 must render the same fully opaque
            // wheel, proving the transient particle cloud does not linger.
            byte[] GaugePixels()
            {
                win.UpdateLayout();
                int width=(int)Math.Ceiling(sampleWheel.ActualWidth),height=(int)Math.Ceiling(sampleWheel.ActualHeight);
                var raster=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
                raster.Render(sampleWheel);
                byte[] pixels=new byte[width*height*4];raster.CopyPixels(pixels,width*4,0);
                return pixels;
            }
            var settledPixels=GaugePixels();
            sampleWheel.VerificationWheelPhase(.39);
            Require(!GaugePixels().SequenceEqual(settledPixels),"mid-phase really changes the rendered wheel");
            sampleWheel.FinishWheelReveal();
            Require(GaugePixels().SequenceEqual(settledPixels),
                "completed particle phase has no retained particle geometry or ghost wheel");
            Exact(live,win.VerifyCockpitFrame(live));
            foreach(double phase in phases)
            {
                artwork.VerificationFrame(MotionInk.Scene.Live,spectral,phase);
                visualStage.VerificationPhase(2,phase);Study("允许输出");
            }
            artwork.Clear();visualStage.FinishTransition();
            // Same live UI, different genuine fixture angle. Demonstrate the
            // measured directional trail only when Windows motion is enabled.
            var moved=live with{Angle=-117.25,FrameAt=Stopwatch.GetTimestamp()};
            Exact(moved,win.VerifyCockpitFrame(moved));
            Shot("vector-wheel-real-pose-synthetic");
              // Independent optical signal test at deterministic timestamps:
              // geometry reacts to actual measured delta and pedal channels;
              // a stationary neutral sample and disconnection remove motion.
              long opticAt=Stopwatch.GetTimestamp();
              visualStage.ClearDrive();
              visualStage.SampleDrive(true,0,0,0,opticAt);
              Require(!visualStage.DriveVisible,"neutral first sample never manufactures motion");
              visualStage.SampleDrive(true,-35,181,77,opticAt+Stopwatch.Frequency/20);
              Require(visualStage.DriveVisible&&visualStage.DriveValues.Turn<0&&
                   Math.Abs(visualStage.DriveValues.Gas-181/255d)<.00001&&Math.Abs(visualStage.DriveValues.Brake-77/255d)<.00001,
                   "signed turning and independent real pedals drive only optical accents");
              Shot("cinematic-real-signal-synthetic");
              visualStage.SampleDrive(true,-35,0,0,opticAt+Stopwatch.Frequency/10);
              Require(!visualStage.DriveVisible,"stationary neutral removes moving flow");
              visualStage.SampleDrive(true,40,255,0,opticAt+Stopwatch.Frequency*3/20);
              Require(visualStage.DriveVisible,"positive motion and gas light their lanes");
              visualStage.SampleDrive(false,40,255,255,opticAt+Stopwatch.Frequency/5);
              Require(!visualStage.DriveVisible,"loss instantly clears optical signals");

            // Actual WPF samples from the same in-place entity, no reconstructed
            // animation in post. Preserve the full real signed multi-turn angle.
            foreach(double v in new[]{0d,45,90,180,270,360,450,360,270,180,90,0,-90,-180,-270,-360,-450})
            {
                var sample=live with{Angle=v,FrameAt=Stopwatch.GetTimestamp()};
                Exact(sample,win.VerifyCockpitFrame(sample));
                Require(sampleWheel.EntityAngle==v,"visual study raw angle exactly "+v);
                Study("轮身真实跟手 "+v.ToString("+0;-0;0")+"°");
            }
            win.VerifyCockpitFrame(lost);
            Study("断流 · 无输出");
            File.WriteAllText(Path.Combine(folder,"motion-vector-wheel-study.txt"),
                "Synthetic input, actual production WPF drawing at sampled phases. 0 idle; 1-6 link; 7 turn; 8-13 center; 14-19 live; 20-36 true raw multi-turn poses (includes 0/45/90); 37 loss. This is a visual study, not hardware or elapsed timing evidence.");
            File.WriteAllText(Path.Combine(folder,"motion-v2.txt"),
                "PASS: actual WPF UI, real finite animation clock mid/settled frames, sequential guide, click ripple removed, real waiting/link/center/output edges (synthetic input), static on rebuild, loss cancellation, actual page navigation, calibration row decoration, synthetic save receipt, native click setting persistence, reduced/off, exact pose/pedals, no route or other preference rewrite. No physical controller/driver/game/performance benchmark.");
        }
        finally{if(popup?.IsVisible==true)popup.Close();win.Close();}
    }
}
