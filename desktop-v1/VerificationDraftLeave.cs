using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using G7Pro.Extensions;
using PortBinding=G7Pro.Extensions.Binding;

namespace G7Pro;

internal sealed partial class MainWindow
{
    internal RoutingDraft VerifyDeviceDraft
    {
        get { if(!verifying)throw new InvalidOperationException("Isolated draft fixture only.");return draft; }
    }
    internal DeviceMap VerifyAppliedMap
    {
        get { if(!verifying)throw new InvalidOperationException("Isolated draft fixture only.");return Map; }
    }
    internal bool VerifyDraftNavigate(string target)
    {
        if(!verifying)throw new InvalidOperationException("Isolated draft fixture only.");
        return Navigate(target);
    }
    internal void VerifyStageDraft(DeviceMap value)
    {
        if(!verifying||page!="devices"||draft==null)throw new InvalidOperationException("Isolated editor fixture only.");
        Stage(value);
    }
    internal void VerifyDraftUndo()
    {
        if(!verifying||page!="devices")throw new InvalidOperationException("Isolated editor fixture only.");
        History(-1);
    }
    internal void VerifyDraftTransition(bool value)
    {
        if(!verifying)throw new InvalidOperationException("Isolated transition fixture only.");
        changingHost=value;
    }
    internal bool VerifyDraftExit()
    {
        if(!verifying)throw new InvalidOperationException("Isolated exit fixture only.");
        return LeaveDraft(exiting:true);
    }
    internal void VerifyRequestDraftExit()
    {
        if(!verifying)throw new InvalidOperationException("Isolated exit fixture only.");
        RequestExit();
    }
    internal (string Pending,string Diagnostics) VerifyTargetState
    {
        get { if(!verifying)throw new InvalidOperationException();return(pendingGame,diagnosticsGameId); }
    }
    internal void VerifyOpenDraftGameTarget(GameProfile game)
    {
        if(!verifying)throw new InvalidOperationException();
        OpenGameTarget(game,true);
    }
    internal void VerifyGuideGameEntry()
    {
        if(!verifying)throw new InvalidOperationException();
        ChooseGame();
    }
    internal void VerifyOpenTemporaryDraftPairing()
    {
        if(!verifying)throw new InvalidOperationException();
        OpenPhonePanelForDraft();
    }
    internal bool VerifyDraftPairing
    {
        get { if(!verifying)throw new InvalidOperationException();return pairingOpen&&pairingFromDraft; }
    }
    internal FrameworkElement VerifyDraftCanvas
    {
        get { if(!verifying)throw new InvalidOperationException();return canvas; }
    }
    internal IDisposable VerifyRunningDraft()
    {
        if(!verifying)throw new InvalidOperationException("No physical engine in this fixture.");
        var workerField=typeof(Engine).GetField("worker",BindingFlags.Instance|BindingFlags.NonPublic)
            ??throw new InvalidOperationException("Worker fixture unavailable.");
        if(workerField.GetValue(engine)!=null)throw new InvalidOperationException("Expected inactive engine.");
        var source=new TaskCompletionSource<StopReport>();
        workerField.SetValue(engine,source.Task);
        return new DraftWorkerFixture(engine,workerField,source);
    }
    private sealed class DraftWorkerFixture(Engine owner,FieldInfo field,TaskCompletionSource<StopReport> source):IDisposable
    {
        public void Dispose(){field.SetValue(owner,null);source.TrySetResult(new StopReport(true,true,true,"synthetic"));}
    }
    internal bool VerifyDraftEngineBusy
    {
        get {if(!verifying)throw new InvalidOperationException();return engine.Busy;}
    }
}

internal static partial class Verification
{
    private static IEnumerable<DependencyObject> DraftWalk(DependencyObject node)
    {
        yield return node;
        foreach(var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>())
            foreach(var entry in DraftWalk(child))yield return entry;
    }
    private static Button DraftButton(DependencyObject node,string id) =>
        DraftWalk(node).OfType<Button>().Single(b=>AutomationProperties.GetAutomationId(b)==id);
    private static void DraftClick(Button button)
    {
        Require(button.IsEnabled,"fixture button enabled: "+AutomationProperties.GetAutomationId(button));
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private static void DraftShot(Window dialog,string folder,string key)
    {
        dialog.UpdateLayout();
        var element=(FrameworkElement)dialog.Content;
        var bitmap=new RenderTargetBitmap((int)Math.Ceiling(element.ActualWidth),(int)Math.Ceiling(element.ActualHeight),96,96,PixelFormats.Pbgra32);
        bitmap.Render(element);
        var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file=File.Create(Path.Combine(folder,"game-entry-draft-"+key+".png"));encoder.Save(file);
    }

    // Modal automation uses real WPF buttons and the production nested save
    // review. No timeout or missing dialog can silently pass the fixture.
    private static void DraftModal(Action trigger,params (string Title,Action<Window> Interact)[] sequence)
    {
        int index=0;
        var clock=Stopwatch.StartNew();
        Exception failure=null;
        var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(25)};
        void CloseKnown()
        {
            // The fixture owns the only visible MainWindow. Close unexpected
            // child dialogs too, so an accidental wrong target cannot hang CI.
            foreach(var dialog in Application.Current.Windows.OfType<Window>().Where(w=>w.IsVisible&&w is not MainWindow).ToArray())
                dialog.Close();
        }
        timer.Tick+=(_,_) =>
        {
            try
            {
                if(clock.ElapsedMilliseconds>7000)
                    throw new InvalidOperationException("Expected modal sequence timed out at "+index);
                if(index>=sequence.Length)
                {
                    if(Application.Current.Windows.OfType<Window>().Any(w=>w.IsVisible&&
                        (w.Title=="设备方案尚未保存"||w.Title=="保存分配  /  核对变化")))
                        throw new InvalidOperationException("Unexpected extra leave/review modal.");
                    return;
                }
                var stage=sequence[index];
                var dialog=Application.Current.Windows.OfType<Window>().SingleOrDefault(w=>w.IsVisible&&w.Title==stage.Title);
                if(dialog==null)return;
                index++;
                stage.Interact(dialog);
            }
            catch(Exception error){failure=error;timer.Stop();CloseKnown();}
        };
        timer.Start();
        try{trigger();}
        finally{timer.Stop();}
        if(failure!=null)throw failure;
        Require(index==sequence.Length,"actual modal sequence completed: "+index+"/"+sequence.Length);
    }

    private static void TestDeviceDraftLeave(string root,string folder)
    {
        const string leave="设备方案尚未保存",review="保存分配  /  核对变化";
        var store=new Profiles(Path.Combine(root,"draft-leave-v3"));
        var original=DeviceMap.Default;
        var savedPhone=original.Add(Source.Phone).Assign(Role.Dashboard,Source.Phone);
        store.SaveDevices(original);
        string file=Path.Combine(store.Root,"devices.json");
        byte[] persisted=File.ReadAllBytes(file);
        var win=new MainWindow(store,true);
        void Nav(string target)=>DraftClick(DraftButton(win.VerifyShell.Navigation,"nav-"+target));
        void Stored(DeviceMap model)
        {
            Require(Profiles.SameDevices(store.Devices,model)&&Profiles.SameDevices(new Profiles(store.Root).Devices,model),
                "expected in-memory and persisted assignments");
            Require(File.ReadAllBytes(file).SequenceEqual(persisted),"stored device bytes unchanged");
        }
        void StillEditing(RoutingDraft expected)
        {
            Require(win.VerifyCurrentPage=="devices"&&ReferenceEquals(win.VerifyDeviceDraft,expected)&&expected.Dirty,
                "blocked/canceled leave keeps exact device draft and page");
        }
        void Guard(Window dialog)
        {
            Require(DraftButton(dialog,"draft-leave-stay").IsDefault&&
                DraftButton(dialog,"draft-leave-discard").IsEnabled&&DraftButton(dialog,"draft-leave-save").IsEnabled,
                "three choices; continue editing is the safe default");
        }
        try
        {
            win.ShowInTaskbar=false;win.Show();
            DraftModal(()=>Nav("devices"));
            DraftModal(()=>Nav("settings"));
            Require(win.VerifyCurrentPage=="settings","clean navigation no prompt");
            DraftModal(()=>Nav("devices"));
            win.VerifyStageDraft(savedPhone);
            var dirty=win.VerifyDeviceDraft;
            Require(dirty.Dirty&&dirty.CanUndo&&Profiles.SameDevices(win.VerifyAppliedMap,original),
                "unsaved scheme never changes active mapping");
            DraftModal(()=>Nav("settings"),(leave,d=>{Guard(d);DraftShot(d,folder,"confirm");DraftClick(DraftButton(d,"draft-leave-stay"));}));
            StillEditing(dirty);Stored(original);
            var appSettings=store.Settings;
            DraftModal(()=>Nav("games"),(leave,d=>d.Close()));
            StillEditing(dirty);Stored(original);
            Require(store.Settings==appSettings,"close the guard does not change game-view preference");
            DraftModal(()=>Nav("settings"),(leave,d=>
            {
                var keyboard=new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(d),0,Key.Escape)
                    {RoutedEvent=Keyboard.PreviewKeyDownEvent};
                d.RaiseEvent(keyboard);
            }));
            StillEditing(dirty);Stored(original);

            // Exact target prep is also guarded. Cancel prevents pending game
            // fields changing, and guide modal navigation never starts.
            var target=win.VerifyTargetState;
            DraftModal(()=>win.VerifyOpenDraftGameTarget(store.Games.First(g=>g.Id=="ac")),
                (leave,d=>DraftClick(DraftButton(d,"draft-leave-stay"))));
            StillEditing(dirty);
            Require(target==win.VerifyTargetState,"guard precedes pending game/diagnostics selection");
            DraftModal(win.VerifyGuideGameEntry,(leave,d=>DraftClick(DraftButton(d,"draft-leave-stay"))));
            StillEditing(dirty);Stored(original);

            DraftModal(()=>Nav("home"),
                (leave,d=>DraftClick(DraftButton(d,"draft-leave-save"))),
                (review,d=>DraftClick(DraftButton(d,"back-review"))));
            StillEditing(dirty);Stored(original);
            using(win.VerifyRunningDraft())
            {
                DraftModal(()=>Nav("home"),
                    (leave,d=>DraftClick(DraftButton(d,"draft-leave-save"))),
                    (review,d=>
                    {
                        Require(Equals(DraftButton(d,"confirm-save").Content,"安全停止并保存")&&win.VerifyDraftEngineBusy,
                            "running save explicitly reviews safe-stop consent without stopping automatically");
                        DraftClick(DraftButton(d,"back-review"));
                    }));
                StillEditing(dirty);Stored(original);Require(win.VerifyDraftEngineBusy,"cancel leaves running input alone");
            }
            win.VerifyDraftTransition(true);
            try
            {
                DraftModal(()=>Nav("settings"),(leave,d=>
                {
                    Require(!DraftButton(d,"draft-leave-save").IsEnabled&&!DraftButton(d,"draft-leave-discard").IsEnabled,
                        "transition in progress permits neither write nor discard");
                    DraftClick(DraftButton(d,"draft-leave-stay"));
                }));
            }
            finally{win.VerifyDraftTransition(false);}
            StillEditing(dirty);Stored(original);

            // A real external file conflict after the original review is shown
            // must not be overwritten or allow navigation.
            var external=original.Assign(Role.Buttons,Source.None);
            DraftModal(()=>Nav("home"),
                (leave,d=>DraftClick(DraftButton(d,"draft-leave-save"))),
                (review,d=>{new Profiles(store.Root).SaveDevices(external);DraftClick(DraftButton(d,"confirm-save"));}),
                (review,d=>
                {
                    Require(DraftWalk(d).OfType<TextBlock>().Any(t=>t.Text.Contains("已保存的设备配置被其他窗口或程序修改")),
                        "actual save conflict remains visible in review");
                    Require(Profiles.SameDevices(new Profiles(store.Root).Devices,external),"failed save leaves external writer untouched");
                    DraftClick(DraftButton(d,"back-review"));
                }));
            StillEditing(dirty);
            new Profiles(store.Root).SaveDevices(original);
            Stored(original);

            // Success must really write reviewed values, not just navigate away.
            DraftModal(()=>Nav("home"),
                (leave,d=>DraftClick(DraftButton(d,"draft-leave-save"))),
                (review,d=>{DraftShot(d,folder,"save-review");DraftClick(DraftButton(d,"confirm-save"));}));
            persisted=File.ReadAllBytes(file);
            Require(win.VerifyCurrentPage=="home"&&win.VerifyDeviceDraft?.Dirty!=true&&!win.VerifyDraftEngineBusy,
                "successful save alone leaves page; does not start service");
            Stored(savedPhone);
            Require(Profiles.SameDevices(win.VerifyAppliedMap,savedPhone),"saved mapping now applies");
            DraftModal(()=>Nav("devices"));
            Require(win.VerifyDeviceDraft?.Dirty==false,"return after save clean");
            win.VerifyStageDraft(savedPhone.Assign(Role.Dashboard,Source.None));
            dirty=win.VerifyDeviceDraft;
            DraftModal(()=>Nav("settings"),(leave,d=>DraftClick(DraftButton(d,"draft-leave-discard"))));
            Require(win.VerifyCurrentPage=="settings"&&win.VerifyDeviceDraft?.Dirty!=true,"explicit discard leaves clean");
            Stored(savedPhone);DraftModal(()=>Nav("devices"));
            Require(Profiles.SameDevices(win.VerifyDeviceDraft.Value,savedPhone)&&!win.VerifyDeviceDraft.Dirty,
                "discard restores the last saved scheme");

            // A half wired external pedal is intentionally legal only in
            // editing. It can be discarded but must never be persisted.
            var pedal=new Port("pipe","draft-fixture-pedals",new Descriptor(1,"pedals",
                [new("gas",0,1023),new("brake",0,1023)],[]));
            var half=savedPhone.Register([pedal]).Route(Role.Pedals,new PortBinding(Role.Pedals,"pedals","gas",1));
            win.VerifyStageDraft(half);dirty=win.VerifyDeviceDraft;
            Require(dirty.Error!=null,"half pedal remains an invalid workbench draft");
            DraftModal(()=>Nav("games"),(leave,d=>
            {
                Require(!DraftButton(d,"draft-leave-save").IsEnabled&&DraftButton(d,"draft-leave-discard").IsEnabled&&
                    DraftWalk(d).OfType<TextBlock>().Any(t=>t.Text.Contains("补齐油门和刹车")),
                    "invalid draft exposes its reason and cannot save");
                DraftShot(d,folder,"invalid");DraftClick(DraftButton(d,"draft-leave-stay"));
            }));
            StillEditing(dirty);Stored(savedPhone);
            DraftModal(()=>Nav("games"),(leave,d=>DraftClick(DraftButton(d,"draft-leave-discard"))));
            Require(win.VerifyCurrentPage=="games","explicit discard invalid draft navigates");
            Stored(savedPhone);

            DraftModal(()=>Nav("devices"));win.VerifyStageDraft(savedPhone.Assign(Role.Dashboard,Source.None));
            dirty=win.VerifyDeviceDraft;
            DraftModal(()=>win.VerifyOpenTemporaryDraftPairing());
            Require(win.VerifyCurrentPage=="home"&&win.VerifyDraftPairing&&ReferenceEquals(win.VerifyDeviceDraft,dirty),
                "explicit temporary pairing visit retains unsaved draft");
            DraftModal(()=>Nav("settings"),(leave,d=>DraftClick(DraftButton(d,"draft-leave-stay"))));
            Require(win.VerifyCurrentPage=="home"&&win.VerifyDraftPairing&&ReferenceEquals(win.VerifyDeviceDraft,dirty),
                "ordinary navigation from temporary pairing still guarded");
            DraftModal(()=>DraftClick(DraftButton(win.VerifyDraftCanvas,"phone-pair-return")));
            StillEditing(dirty);Stored(savedPhone);
            bool exit=false;
            DraftModal(()=>exit=win.VerifyDraftExit(),(leave,d=>
            {
                Require(Equals(DraftButton(d,"draft-leave-save").Content,"保存并退出"),"explicit exit uses same review choice");
                d.Close();
            }));
            Require(!exit,"closing exit guard cancels before safe-stop workflow");
            StillEditing(dirty);
            DraftModal(()=>exit=win.VerifyDraftExit(),
                (leave,d=>DraftClick(DraftButton(d,"draft-leave-save"))),
                (review,d=>DraftClick(DraftButton(d,"back-review"))));
            Require(!exit,"cancel save review on exit prevents leaving");
            StillEditing(dirty);Stored(savedPhone);
            win.VerifyDraftUndo();
            Require(!win.VerifyDeviceDraft.Dirty&&win.VerifyDeviceDraft.CanRedo,"undo to saved value clears dirty flag");
            DraftModal(()=>Nav("settings"));
            Require(win.VerifyCurrentPage=="settings","clean undo history does not falsely trigger warning");
            Stored(savedPhone);
            DraftModal(()=>Nav("devices"));
            win.VerifyStageDraft(savedPhone.Assign(Role.Dashboard,Source.None));
            dirty=win.VerifyDeviceDraft;
            DraftModal(win.VerifyRequestDraftExit,
                (leave,d=>DraftClick(DraftButton(d,"draft-leave-discard"))),
                ("安全停止并退出",d=>DraftClick(DraftButton(d,"safe-stop-cancel"))));
            StillEditing(dirty);Stored(savedPhone);
            Require(win.IsVisible,"cancelling actual safety-stop after discard keeps the app and exact draft");
            File.WriteAllText(Path.Combine(folder,"draft-leave.txt"),
                "PASS: actual WPF header navigation, clean/no prompt, dirty stay/X/Escape, game target guard, guide chooser guard, save-review cancellation, running safe-stop consent, transition block, external write conflict, real reviewed save and leave, discard and restored baseline, invalid partial pedal, explicit temporary pairing isolation, exit cancellation, discard then actual safety-stop cancel keeps draft, clean undo history. No physical driver, output, service or game change.");
        }
        finally{win.Close();}
    }

    private static void TestGuideProgressNoBlue(string root,string folder)
    {
        var store=new Profiles(Path.Combine(root,"guide-progress-v3"));
        var win=new MainWindow(store,true);
        try
        {
            win.ShowInTaskbar=false;win.Show();
            DraftModal(()=>win.SetupChecklist(false,()=> "● 三轴 · 16 键",()=>GuideDrivers.HidHideFailure(false,true,2)),
                ("Pad2Wheel · 首次使用指南",d=>
                {
                    var jumps=DraftWalk(d).OfType<Button>().Where(b=>AutomationProperties.GetAutomationId(b).StartsWith("guide-step-")).ToArray();
                    Require(jumps.Length==4&&jumps.All(b=>b.IsTabStop&&b.Focusable),"four direct step buttons preserve keyboard and focus");
                    DraftClick(DraftButton(d,"guide-step-2"));
                    d.UpdateLayout();
                    var step=DraftButton(d,"guide-step-2");
                    step.ApplyTemplate();
                    var focus=(Border)step.Template.FindName("GuideFocus",step);
                    Require(focus!=null&&focus.Background==null&&focus.BorderBrush==d.Resources["PitAccent"]&&
                        focus.BorderThickness==new Thickness(1)&&!focus.IsHitTestVisible,
                        "focus is a thin themed outline, never a rectangle fill");
                    Require(step.Template.Triggers.OfType<Trigger>().All(t=>t.Property!=UIElement.IsMouseOverProperty&&
                        t.Property!=System.Windows.Controls.Primitives.ButtonBase.IsPressedProperty),
                        "no default hover or pressed background enters step template");
                    step.Focus();Keyboard.Focus(step);d.UpdateLayout();
                    Require(step.IsKeyboardFocusWithin&&focus.Opacity==1,"real loaded keyboard focus remains visible");
                    Require(DraftWalk(d).OfType<TextBlock>().Any(t=>t.Text=="选好你的设备组合"),
                        "direct step jump opens the actual connection page");
                    DraftShot(d,folder,"guide-02-focus");
                    d.Close();
                }));
            File.WriteAllText(Path.Combine(folder,"guide-progress-focus.txt"),
                "PASS: actual WPF four-step guide, direct jump to step02, real keyboard focus outline only, no default Windows blue hover/pressed chrome.");
        }
        finally{win.Close();}
    }
}
