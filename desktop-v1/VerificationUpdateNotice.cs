using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace G7Pro;

internal sealed partial class MainWindow
{
    internal void VerifyUpdateFixture(Func<Task<UpdateResult>> check,Action<Uri> open)
    {
        if(!verifying||IsLoaded)throw new InvalidOperationException("Install fixture before actual Loaded entry point.");
        verifyUpdateCheck=check;
        verifyProjectLink=open;
    }
    internal (UpdateResult Result,Border Notice,bool Pending,bool Watching) VerifyUpdateState
    {
        get
        {
            if(!verifying)throw new InvalidOperationException();
            return(update,updateNotice,queuedUpdate!=null,updateNoticeWatch?.IsEnabled==true);
        }
    }
    internal void VerifyUpdateAgain()
    {
        if(!verifying)throw new InvalidOperationException();
        _=CheckUpdatesAfterLaunch();
    }
    internal void VerifyRepeatUpdateOffer()
    {
        if(!verifying)throw new InvalidOperationException();
        QueueUpdateNotice(update);
        RefreshUpdateNotice();
    }
    internal void VerifyUpdatePlacement()
    {
        if(!verifying)throw new InvalidOperationException();
        RefreshUpdateNotice();
    }
    internal FrameworkElement[] VerifyUpdateCritical =>
        verifying?[titleBar,navigation,homeGuide,homeStart,homeCalibrate,homeCenter]:
            throw new InvalidOperationException();
}

internal static partial class Verification
{
    private static void TestStartupUpdateNotice(string root,string folder)
    {
        var stopped=new Telemetry("体感服务已停止。");
        var running=stopped with{Running=true,Fresh=true,MotionReady=true,PadReady=true,Stage=4,Live=true,Angle=31.7};
        // Deliberately fictitious future version; no publication or real
        // download occurs. This uses the real Loaded/startup and WPF buttons.
        var future=new UpdateResult(UpdateState.Upgrade,"v9.8.7",new Uri(UpdateCheck.Website),
            "官网已确认正式 Windows 版本，但未提供更新摘要；请前往官网查看下载。",UpdateSource.Website);
        var backupFuture=new UpdateResult(UpdateState.Upgrade,"v9.8.8",new Uri(UpdateCheck.Project+"/releases/tag/v9.8.8"),
            "备用渠道返回的模拟更新摘要。",UpdateSource.GitHub);
        Profiles NewStore(string label,bool light=false,string motion=MotionLook.Full)
        {
            var store=new Profiles(Path.Combine(root,"update-notice-"+label));
            store.Save(store.Settings with{Light=light,Motion=motion});
            store.SaveDevices(DeviceMap.Default);
            return store;
        }
        void Wait(Func<bool> ready,string label,int timeout=4000)
        {
            if(ready())return;
            var frame=new DispatcherFrame();
            var clock=Stopwatch.StartNew();
            var tick=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(15)};
            tick.Tick+=(_,_)=>{if(ready()||clock.ElapsedMilliseconds>=timeout)frame.Continue=false;};
            tick.Start();
            try{Dispatcher.PushFrame(frame);}
            finally{tick.Stop();}
            Require(ready(),label);
        }
        void Pump(int ms=100)
        {
            var clock=Stopwatch.StartNew();
            Wait(()=>clock.ElapsedMilliseconds>=ms,"dispatcher runs posted continuation",ms+1000);
        }
        void Show(MainWindow win)
        {
            win.ShowInTaskbar=false;win.ShowActivated=true;win.Show();
            win.Activate();
            Wait(()=>win.IsLoaded&&win.IsActive&&((FrameworkElement)win.Content).ActualWidth>1,"actual foreground WPF startup");
        }
        void Shot(MainWindow win,string name)
        {
            var view=(FrameworkElement)win.Content;
            win.UpdateLayout();view.UpdateLayout();
            var bitmap=new RenderTargetBitmap((int)Math.Ceiling(view.ActualWidth),
                (int)Math.Ceiling(view.ActualHeight),96,96,PixelFormats.Pbgra32);
            bitmap.Render(view);
            var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var file=File.Create(Path.Combine(folder,"game-entry-update-notice-"+name+".png"));encoder.Save(file);
        }
        void Geometry(MainWindow win)
        {
            win.UpdateLayout();
            var view=(FrameworkElement)win.Content;
            var card=win.VerifyUpdateState.Notice;
            Require(card!=null&&card.IsLoaded&&card.ActualWidth>=299,"real right-corner notice laid out");
            Rect Bounds(FrameworkElement x)=>x.TransformToAncestor(view).TransformBounds(new Rect(0,0,x.ActualWidth,x.ActualHeight));
            var r=Bounds(card);
            Require(r.Left>=0&&r.Top>=64&&r.Right<=view.ActualWidth+1&&r.Bottom<=view.ActualHeight+1,
                "notice fully within client area");
            Require(view.ActualWidth-r.Right<=26&&r.Width<=381,"native right-aligned compact card");
            Require(win.VerifyUpdateCritical.Where(x=>x?.IsVisible==true).All(x=>!Bounds(x).IntersectsWith(r)),
                "does not cover caption/navigation, connection, guide or calibration controls");
            var report=DraftButton(view,"input-diagnostic-preview");
            var diag=DraftButton(view,"diagnostics");
            if(report.IsVisible&&diag.IsVisible)
                Require(!Bounds(report).IntersectsWith(r)&&!Bounds(diag).IntersectsWith(r),"does not cover diagnostic actions");
            Require(VisualTreeHelper.GetParent(card)==view&&card.Focusable==false,
                "single in-app card, not a modal/focus-capturing overlay");
        }
        void SameFiles(Profiles store,byte[][] original)
        {
            Require(File.ReadAllBytes(Path.Combine(store.Root,"settings.json")).SequenceEqual(original[0])&&
                File.ReadAllBytes(Path.Combine(store.Root,"devices.json")).SequenceEqual(original[1]),"update flow cannot rewrite preferences or device assignments");
        }
        byte[][] Stored(Profiles s)=>[File.ReadAllBytes(Path.Combine(s.Root,"settings.json")),File.ReadAllBytes(Path.Combine(s.Root,"devices.json"))];

        var store=NewStore("main");
        byte[][] original=Stored(store);
        var response=new TaskCompletionSource<UpdateResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var seenLinks=new List<Uri>();
        int requests=0;
        var win=new MainWindow(store,true);
        try
        {
            win.VerifyUpdateFixture(()=>++requests==1?response.Task:Task.FromResult(future),seenLinks.Add);
            win.VerifyEnableInterfaceMotion();
            win.VerifyPage("home",running);
            Show(win);
            Wait(()=>requests==1&&win.VerifyUpdateState.Result.State==UpdateState.Checking,"automatic query starts asynchronously once at Loaded");
            Require(win.VerifyUpdateState.Notice==null&&seenLinks.Count==0,"no loading window, download or browser");
            win.VerifyUpdateAgain();win.VerifyUpdateAgain();
            response.SetResult(future);
            Wait(()=>win.VerifyUpdateState.Result.State==UpdateState.Upgrade,"stable metadata completed");
            Require(win.VerifyUpdateState.Pending&&win.VerifyUpdateState.Notice==null&&requests==1,
                "discovery while driving waits without overlaying the wheel");
            win.VerifyPage("devices",stopped);
            Require(win.VerifyUpdateState.Notice==null&&win.VerifyUpdateState.Pending,"device editing remains undisturbed");
            win.VerifyPage("home",stopped);
            Wait(()=>win.VerifyUpdateState.Notice?.IsLoaded==true,"pending stable update displays after returning to idle home");
            Pump(320);
            Geometry(win);
            Require(Application.Current.Windows.OfType<Window>().Count(w=>w.IsVisible)==1&&seenLinks.Count==0,
                "non-modal notice, zero unsolicited browser opens");
            var card=win.VerifyUpdateState.Notice;
            Require(DraftWalk(card).OfType<TextBlock>().Any(t=>t.Text.Contains("当前 "+UpdateCheck.InstalledVersion)&&t.Text.Contains(future.Version))&&
                DraftWalk(card).OfType<TextBlock>().Any(t=>t.Text==future.Summary),
                "exact installed and newer release tag plus actual supplied summary are visible");
            Shot(win,"dark");
            win.Width=900;win.Height=570;win.UpdateLayout();win.VerifyUpdatePlacement();
            Pump(700);Geometry(win);Shot(win,"compact");
            for(int i=0;i<8;i++)win.VerifyRepeatUpdateOffer();
            Require(ReferenceEquals(win.VerifyUpdateState.Notice,card)&&requests==1,"refresh does not recreate or recheck notice");
            DraftClick(DraftButton(card,"update-notice-later"));
            Require(win.VerifyUpdateState.Notice==null&&!win.VerifyUpdateState.Watching&&seenLinks.Count==0,
                "later closes card without action or lingering watch");
            win.VerifyRepeatUpdateOffer();win.VerifyUpdateAgain();Pump();
            Require(win.VerifyUpdateState.Notice==null&&requests==1&&!win.VerifyUpdateState.Watching,
                "same version does not automatically reappear or re-query");
            Require(win.VerifyDraftNavigate("settings"),"normal settings navigation");
            var body=(FrameworkElement)win.Content;
            var status=DraftWalk(body).OfType<TextBlock>().Single(t=>AutomationProperties.GetAutomationId(t)=="update-status");
            var open=DraftButton(body,"open-update-release");
            Require(status.Text==future.Text&&open.Visibility==Visibility.Visible,"dismissed result is still findable in Settings");
            DraftClick(DraftButton(body,"check-updates"));
            Wait(()=>requests==2&&win.VerifyUpdateState.Result.State==UpdateState.Upgrade,"manual recheck succeeds");
            Require(win.VerifyUpdateState.Notice==null&&seenLinks.Count==0,"manual result remains inline, no repeat popup");
            DraftClick(DraftButton(body,"check-updates"));
            Require(requests==2&&status.Text.Contains("间隔 4 秒")&&open.Visibility==Visibility.Visible,
                "rapid manual recheck is locally cooled down; no extra website/GitHub request and result remains usable");
            DraftClick(open);
            Require(seenLinks.SequenceEqual([future.ReleasePage]),"manual button opens only canonical exact tag");
            SameFiles(store,original);
        }
        finally{win.Close();}

        // New window, light/reduced rendering and actual explicit download link.
        store=NewStore("light",light:true,motion:MotionLook.Off);original=Stored(store);
        response=new(TaskCreationOptions.RunContinuationsAsynchronously);seenLinks.Clear();
        bool browserUnavailable=true;
        win=new MainWindow(store,true);
        try
        {
            win.VerifyUpdateFixture(()=>response.Task,url=>
            {
                if(browserUnavailable)throw new Win32Exception("test browser not available");
                seenLinks.Add(url);
            });
            win.VerifyPage("home",stopped);Show(win);
            Wait(()=>win.VerifyUpdateState.Result.State==UpdateState.Checking,"second startup pending");
            var focus=win.VerifyUpdateCritical[2];
            focus.Focus();Keyboard.Focus(focus);
            Require(ReferenceEquals(Keyboard.FocusedElement,focus),"actual focus before notification");
            response.SetResult(backupFuture);
            Wait(()=>win.VerifyUpdateState.Notice?.IsLoaded==true,"light notice loaded");
            Geometry(win);
            Require(ReferenceEquals(Keyboard.FocusedElement,focus),"notice does not steal keyboard focus");
            var card=win.VerifyUpdateState.Notice;
            Require(!DependencyPropertyHelper.GetValueSource(card,UIElement.OpacityProperty).IsAnimated&&card.Opacity==1,
                "off motion shows an immediately static notification");
            Shot(win,"light");
            var open=DraftButton(card,"update-notice-open");
            DraftClick(open);
            Require(ReferenceEquals(win.VerifyUpdateState.Notice,card)&&seenLinks.Count==0&&
                DraftWalk(card).OfType<TextBlock>().Any(t=>t.Text.Contains("未能打开浏览器")),
                "default browser failure keeps visible safe retry rather than pretending download");
            browserUnavailable=false;
            DraftClick(open);
            Require(seenLinks.SequenceEqual([backupFuture.ReleasePage])&&win.VerifyUpdateState.Notice==null&&!win.VerifyUpdateState.Watching,
                "explicit primary action opens only exact canonical release page and dismisses notice");
            SameFiles(store,original);
        }
        finally{win.Close();}

        foreach(var result in new[]{new UpdateResult(UpdateState.Latest),new UpdateResult(UpdateState.NoStableRelease),new UpdateResult(UpdateState.Unavailable)})
        {
            store=NewStore(result.State.ToString());original=Stored(store);requests=0;seenLinks.Clear();
            win=new MainWindow(store,true);
            try
            {
                win.VerifyUpdateFixture(()=>{requests++;return Task.FromResult(result);},seenLinks.Add);
                Show(win);Wait(()=>win.VerifyUpdateState.Result.State==result.State,"startup outcome "+result.State);
                Require(requests==1&&win.VerifyUpdateState.Notice==null&&!win.VerifyUpdateState.Pending&&!win.VerifyUpdateState.Watching&&seenLinks.Count==0,
                    "no popup for current version, preview-only, or unavailable network");
                SameFiles(store,original);
            }
            finally{win.Close();}
        }

        // Closing the card versus losing active context: either stops the
        // watcher and does not replay an already seen update.
        foreach(bool closeButton in new[]{true,false})
        {
            store=NewStore(closeButton?"close":"context");win=new MainWindow(store,true);
            try
            {
                win.VerifyUpdateFixture(()=>Task.FromResult(future),_=>throw new InvalidOperationException("No explicit opening"));
                win.VerifyPage("home",stopped);Show(win);
                Wait(()=>win.VerifyUpdateState.Notice?.IsLoaded==true,"new candidate shown");
                if(closeButton)DraftClick(DraftButton(win.VerifyUpdateState.Notice,"update-notice-close"));
                else win.VerifyPage("home",running);
                Require(win.VerifyUpdateState.Notice==null&&!win.VerifyUpdateState.Watching,
                    "close or active drive transition removes notification");
                win.VerifyPage("home",stopped);win.VerifyRepeatUpdateOffer();
                Require(win.VerifyUpdateState.Notice==null,"closed or interrupted notice does not replay automatically");
            }
            finally{win.Close();}
        }

        // An explicit recheck started while an older notification is pending
        // supersedes the old offer immediately, even during the new request.
        store=NewStore("pending-manual");requests=0;win=new MainWindow(store,true);
        var manualResponse=new TaskCompletionSource<UpdateResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            win.VerifyUpdateFixture(()=>++requests==1?Task.FromResult(future):manualResponse.Task,_=>{});
            win.VerifyPage("settings",stopped);Show(win);
            Wait(()=>win.VerifyUpdateState.Pending,"auto notice deferred while Settings is open");
            DraftClick(DraftButton((FrameworkElement)win.Content,"check-updates"));
            Require(requests==2&&win.VerifyUpdateState.Result.State==UpdateState.Checking&&!win.VerifyUpdateState.Pending,
                "manual request immediately clears pending older notice");
            Require(win.VerifyDraftNavigate("home"),"return home during manual check");
            Pump(700);
            Require(win.VerifyUpdateState.Notice==null&&!win.VerifyUpdateState.Watching,"old offer cannot appear during new check");
            manualResponse.SetResult(new(UpdateState.Latest));
            Wait(()=>win.VerifyUpdateState.Result.State==UpdateState.Latest,"manual response completed");
            Require(win.VerifyUpdateState.Notice==null,"manual updated outcome still inline only");
        }
        finally{win.Close();}

        // Tiny work areas (e.g. very high DPI or short displays) wait until
        // the complete card fits, instead of clipping the action row.
        store=NewStore("tiny");response=new(TaskCreationOptions.RunContinuationsAsynchronously);win=new MainWindow(store,true);
        try
        {
            win.VerifyUpdateFixture(()=>response.Task,_=>{});
            win.VerifyPage("home",stopped);Show(win);
            Wait(()=>win.VerifyUpdateState.Result.State==UpdateState.Checking,"tiny fixture request pending");
            win.MinHeight=0;win.Height=340;win.UpdateLayout();Pump();
            Require(win.ActualHeight<=360,"actual short work area fixture");
            response.SetResult(future);
            Wait(()=>win.VerifyUpdateState.Pending,"small host defers complete card");
            Require(win.VerifyUpdateState.Notice==null,"no partially clipped small-host notification");
            win.Height=570;win.UpdateLayout();win.VerifyUpdatePlacement();
            Wait(()=>win.VerifyUpdateState.Notice?.IsLoaded==true,"resize restores room for complete pending card");
            Geometry(win);
        }
        finally{win.Close();}

        // A manual request before Loaded supersedes scheduled launch check.
        store=NewStore("manual-first");requests=0;win=new MainWindow(store,true);
        try
        {
            win.VerifyUpdateFixture(()=>{requests++;return Task.FromResult(future);},_=>{});
            win.VerifyPage("settings",stopped);
            DraftClick(DraftButton((FrameworkElement)win.Content,"check-updates"));
            Show(win);Pump(150);
            Require(requests==1&&win.VerifyUpdateState.Result.State==UpdateState.Upgrade&&win.VerifyUpdateState.Notice==null,
                "manual-before-startup coalesces duplicate requests and shows inline only");
        }
        finally{win.Close();}

        // Closing while HTTP is outstanding must not revive the window or UI.
        store=NewStore("exit");response=new(TaskCreationOptions.RunContinuationsAsynchronously);win=new MainWindow(store,true);
        win.VerifyUpdateFixture(()=>response.Task,_=>throw new InvalidOperationException("No explicit opening"));
        Show(win);
        Wait(()=>win.VerifyUpdateState.Result.State==UpdateState.Checking,"closing with request in progress");
        win.Close();response.SetResult(future);Pump();
        Require(win.VerifyUpdateState.Notice==null&&!win.VerifyUpdateState.Pending&&!win.VerifyUpdateState.Watching,
            "late async response cannot revive closed window or start a timer");

        File.WriteAllText(Path.Combine(folder,"startup-update-notice.txt"),
            "PASS: actual Loaded starts one asynchronous metadata check; synthetic live drive/device-page deferral; dark/compact/light actual in-app popup; critical action bounds; no activation or focus theft; exact version and summary; motion off; later/close/click/browser-failure behavior; manual recheck, local cooldown, fixed official website and exact canonical fallback link; no-repeat refresh; current/no stable/network error silent; manual-first coalescing; pending offer superseded by explicit recheck; tiny viewport complete-card deferral; async close cleanup; settings and device bytes unchanged. Synthetic release responses only; no actual browser, download, install, driver, or hardware action.");
    }
}
