using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using G7Probe;

namespace G7Pro;

internal static partial class Verification
{
    internal static int Verify1004Ui(string folder)
    {
        Directory.CreateDirectory(folder);
        string report=Path.Combine(folder,"g7-1004-ui.txt");
        string root=Path.Combine(folder,"g7-1004-fixture-"+Guid.NewGuid().ToString("N"));
        Application.Current.ShutdownMode=ShutdownMode.OnExplicitShutdown;
        MainWindow window=null;
        try
        {
            var store=new Profiles(Path.Combine(root,"app"));
            window=new MainWindow(store,true);
            var receiver=new HomeReceiver(0x1004,TargetIdentity.Fingerprint(@"USB\VID_3537&PID_1004\fixture"));
            var labels=new GenericControllerLabels(new int[6],new int[16],[new(-1,new int[8])]);
            var summary=new GameInputProbeSummary(2,2,0,[new(0,0,0xF,GameInputEndpointResult.UnprovenTopology),
                new(0x045E,0x02FF,0xF,GameInputEndpointResult.GenericCaptureRequired,labels)],1);
            var ready=new HomeInputScan([receiver],[],true,receiver.Root,true,GameInputProbe:summary);
            var missing=ready with {ProvenGameInput=null};
            var changed=ready with {Slots=[0],HasAnotherXbox=false};
            Require(MainWindow.Verify1004Receipt(ready.G7()),"1004 fallback UAC selection hint preserves -1 route and revalidation");
            static IEnumerable<DependencyObject> All(DependencyObject node)
            {
                yield return node;
                foreach(var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>())
                    foreach(var item in All(child))yield return item;
            }
            void Picker(HomeInputScan first,HomeInputScan second,bool expectSelected,bool expectChange)
            {
                window.VerifyPage("home",new Telemetry("未启动"));
                HomeInputTicket ticket=null;Exception failure=null;int probes=0,tries=0;bool clicked=false,checkedUi=false;
                var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(30)};
                timer.Tick+=(_,_) =>
                {
                    var d=Application.Current.Windows.OfType<Window>().FirstOrDefault(w=>w.IsVisible&&w.Title=="连接设备");
                    if(d==null)return;
                    try
                    {
                        if(++tries>200)throw new InvalidOperationException("Picker verification timed out.");
                        var controls=All(d).OfType<Button>().ToArray();
                        Button Find(string id)=>controls.SingleOrDefault(b=>AutomationProperties.GetAutomationId(b)==id);
                        var row=Find("device-found-G7");var start=Find("home-connect-start");var refresh=Find("home-connect-refresh");
                        if(row==null||start==null||refresh?.IsEnabled!=true)return;
                        if(!clicked)
                        {
                            Require(row.IsEnabled==(first.G7()?.UsesGameInput==true),"actual detected receiver row eligibility");
                            Require(!start.IsEnabled,"fresh home picker requires explicit plan choice");
                            if(first.G7()==null)
                            {
                                Require(!start.IsEnabled,"missing proof cannot start");
                                checkedUi=true;timer.Stop();d.Close();return;
                            }
                            Require(AutomationProperties.GetName(row).Contains("双扳机"),"actual picker displays first-use trigger capture");
                            row.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                            start.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));clicked=true;checkedUi=true;
                        }
                        else if(expectChange)
                        {
                            Require(!Find("home-connect-start").IsEnabled&&All(d).OfType<TextBlock>().Any(t=>t.Text.Contains("输入已变化")),
                                "changed route requires reselect, no automatic XInput substitution");
                            timer.Stop();d.Close();
                        }
                    }
                    catch(Exception ex){failure=ex;timer.Stop();d.Close();}
                };
                timer.Start();
                window.VerifyHomeConnections(_=>Interlocked.Increment(ref probes)==1?first:second,selected=>ticket=selected);
                timer.Stop();
                if(failure!=null)throw failure;
                Require(checkedUi&&(expectSelected?ticket==first.G7():ticket==null),"actual home picker returns only the verified route");
            }
            Picker(ready,ready,true,false);
            Picker(missing,missing,false,false);
            Picker(ready,changed,false,true);

            // A generic XInput slot is not evidence of a G7 or any specific
            // model. No hidden default plan is picked on fresh profiles.
            window.VerifyPage("home",new Telemetry("未启动"));
            var generic = new HomeInputScan([],[0],true,null,false);
            bool genericChecked=false; Exception genericFailure=null; int genericTries=0;
            var genericTimer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(30)};
            genericTimer.Tick+=(_,_) =>
            {
                var d=Application.Current.Windows.OfType<Window>().FirstOrDefault(w=>w.IsVisible&&w.Title=="连接设备");
                if(d==null)return;
                try
                {
                    if(++genericTries>200)throw new InvalidOperationException("Generic picker verification timed out.");
                    var controls=All(d).OfType<Button>().ToArray();
                    Button Find(string id)=>controls.SingleOrDefault(b=>AutomationProperties.GetAutomationId(b)==id);
                    if(Find("home-connect-refresh")?.IsEnabled!=true)return;
                    Require(Find("device-found-G7")==null&&Find("home-connect-g7")==null&&
                        Find("home-connect-g7phonepad")==null,"unmatched G7 options are not presented as connected input");
                    var slot=Find("device-found-Xbox");
                    Require(slot!=null&&AutomationProperties.GetName(slot).Contains("XInput 手柄")&&
                        !AutomationProperties.GetName(slot).Contains("G7"),"generic slot shows neutral capability only");
                    Require(Find("home-connect-xbox")?.IsEnabled==true && !Find("home-connect-start").IsEnabled,
                        "generic user must explicitly choose a compatible plan");
                    genericChecked=true;genericTimer.Stop();d.Close();
                }
                catch(Exception ex){genericFailure=ex;genericTimer.Stop();d.Close();}
            };
            genericTimer.Start();
            window.VerifyHomeConnections(_=>generic,_=>{throw new InvalidOperationException("Generic input started without selection.");});
            genericTimer.Stop();
            if(genericFailure!=null)throw genericFailure;
            Require(genericChecked,"actual WPF generic picker is brand-neutral");

            // No physical receivers or XInput slots. The actual WPF picker
            // must offer the independent full-phone plan and open the existing
            // pairing route, without saving over the user's default scheme.
            window.VerifyPage("home",new Telemetry("未启动"));
            var noHardware=new HomeInputScan([],[],true,null,false);
            HomeInputTicket fullTicket=null;Exception fullError=null;int fullTicks=0;
            bool fullClicked=false;
            var fullTimer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(30)};
            fullTimer.Tick+=(_,_) =>
            {
                var d=Application.Current.Windows.OfType<Window>().FirstOrDefault(w=>w.IsVisible&&w.Title=="连接设备");
                if(d==null)return;
                try
                {
                    if(++fullTicks>200)throw new InvalidOperationException("Full phone picker timed out.");
                    var controls=All(d).OfType<Button>().ToArray();
                    Button Find(string id)=>controls.SingleOrDefault(b=>AutomationProperties.GetAutomationId(b)==id);
                    if(fullClicked||Find("home-connect-refresh")?.IsEnabled!=true)return;
                    var full=Find("home-connect-phone-full");var start=Find("home-connect-start");
                    Require(full?.IsEnabled==true && Find("home-connect-phone")?.IsEnabled==true &&
                        Find("home-connect-xbox")?.IsEnabled==false&&!start.IsEnabled,
                        "with no controller, full mode and legacy steering-only remain distinct choices");
                    full.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    start=All(d).OfType<Button>().Single(b=>AutomationProperties.GetAutomationId(b)=="home-connect-start");
                    Require(start.IsEnabled&&Equals(start.Content,"扫码配对"),
                        "explicit full mobile plan enters QR pairing, not XInput/admin");
                    fullClicked=true;fullTimer.Stop();
                    start.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                catch(Exception error){fullError=error;fullTimer.Stop();d.Close();}
            };
            fullTimer.Start();
            window.VerifyHomeConnections(_=>noHardware,selected=>fullTicket=selected,useRuntimeMap:true);
            fullTimer.Stop();
            if(fullError!=null)throw fullError;
            Require(fullClicked&&fullTicket?.Kind==HomeInputKind.Phone,"no-device picker confirms a phone-only ticket");
            Require(window.LastConnectionMapForTest is {PhonePedals:true,PhoneButtons:true,PhoneHandheld:true,UsesPad:false,Steering:Source.Phone,Dashboard:Source.Phone},
                "actual selected runtime map includes the independent handheld touch scheme");
            Require(All(window.VerifyDraftCanvas).OfType<Button>().Any(b=>AutomationProperties.GetAutomationId(b)=="phone-pair-start"),
                "no-device full-phone plan opens the actual QR pairing surface");
            var pairGuide=All(window.VerifyDraftCanvas).OfType<TextBlock>().Select(t=>t.Text).ToArray();
            Require(pairGuide.Any(t=>t.Contains("双手横持手机"))&&pairGuide.Any(t=>t.Contains("松开油刹和按键"))&&
                !pairGuide.Any(t=>t.Contains("手机平贴在转盘轴心")),
                "standalone handheld pairing guides the actual horizontal touch setup, not a physical wheel mount");
            Require(store.Devices==DeviceMap.Default&&!File.Exists(Path.Combine(store.Root,"devices.json")),
                "one-run phone full mode leaves saved mapping unchanged");


            // Actual WPF capture dialog with synthetic samples. No native reads,
            // no game or output service, writes go only into a fresh temp profile.
            int frame=0;var frames=G7InputCapture.FixtureFrames();
            bool Read(out float[] axes,out byte[] buttons,out int state)
            {
                var sample=frames[Math.Min(frame++,frames.Length-1)];
                axes=sample.Axes;buttons=sample.Buttons;state=sample.State;return true;
            }
            bool saved=false;
            var signature=G7CaptureStorage.MakeSignature(0,1,5,TargetIdentity.Fingerprint("fixture endpoint"),0x1004);
            Require(window.ShowG7Capture(true,Read,(codes,neutral,left,right)=>
            {
                Require(left?.Index==1&&left?.Invert==true&&right?.Index==3&&right?.Invert==false,
                    "actual wizard learned physically exercised trigger indices and polarity");
                G7CaptureStorage.Save(root,receiver.Root,signature,codes,neutral,left,right);saved=true;
            })&&saved,"actual no-output WPF capture reaches persisted semantic mapping");
            var mapped=G7CaptureStorage.Load(root,receiver.Root,signature);
            Require(mapped!=null&&mapped.Read([.5f,0,.5f,1,.5f,.5f],new byte[16],[1],out var dual)&&dual.Brake==255&&dual.Throttle==255,
                "reopened capture persists independent two-trigger mapping");
            byte[] prior=File.ReadAllBytes(Path.Combine(root,"g7-1004-input-map.json"));
            window.VerifyG7CaptureOpened=dialog=>dialog.Loaded+=(_,_)=>All(dialog).OfType<Button>().Single(b=>Equals(b.Content,"取消（不启动）")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(!window.ShowG7Capture(true,Read,(_,_,_,_)=>throw new InvalidOperationException("Cancelled wizard saved")) &&
                File.ReadAllBytes(Path.Combine(root,"g7-1004-input-map.json")).SequenceEqual(prior),
                "cancelled capture does not modify prior mapping or start output");
            File.WriteAllText(report,"PASS: actual home picker, same-root 1004 GameInput fallback, missing proof refused, route-change reselection, UAC hint, no-device full-phone QR route (without persisted config overwrite), full WPF LT/RT/dual/buttons capture, restart persistence and cancellation. Synthetic samples only; no hardware or output.");
            return 0;
        }
        catch(Exception ex){File.WriteAllText(report,"FAIL: "+ex);return 1;}
        finally{window?.Close();if(Directory.Exists(root))Directory.Delete(root,true);}
    }
}
