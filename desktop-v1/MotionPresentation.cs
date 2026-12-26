using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace G7Pro;

internal sealed partial class MainWindow
{
    // Only explicit isolated WPF verification may override the visibility gate;
    // never application launch, hotkeys, input, driver or actual engine state.
    private bool motionFixture;
    private CockpitButton homeCue;
    private Button homeCalibrate;
    private MotionInk cockpitCeremony, draftReceiptInk;
    private int? lastMilestone;
    private bool? lastWaiting;
    private int pendingMilestone,lastPlayedMilestone;
    private long pendingMotionAt,lastPlayedAt,lastWaitingScanAt;

    private string InterfaceCueMode(Window host)
    {
        if(verifying && !motionFixture)return MotionLook.Off;
        bool fixture = verifying && motionFixture;
        if(!fixture && (host?.IsActive!=true || !host.IsVisible || host.WindowState==WindowState.Minimized ||
            SystemParameters.HighContrast))return MotionLook.Off;
        string mode=MotionLook.Key(store.Settings.Motion);
        return mode==MotionLook.Full && !fixture && !SystemParameters.ClientAreaAnimation ? MotionLook.Reduced : mode;
    }

    private bool CanAnimateInterface(Window host) => InterfaceCueMode(host)==MotionLook.Full;

    private void ClearInterfaceMotion()
    {
        homeCue?.SetHint(MotionLook.Off,null);
        homeCue=null;
        cockpitCeremony?.Clear();
        draftReceiptInk?.Clear();
    }

    private void ResetHomeMotion()
    {
        lastMilestone=null; lastWaiting=null; pendingMilestone=lastPlayedMilestone=0;
        pendingMotionAt=lastPlayedAt=lastWaitingScanAt=0;
        homeCalibrate=null;
    }

    private static void PointCue(ref CockpitButton current, Button target,string mode,Brush ink)
    {
        var next=mode==MotionLook.Off?null:target as CockpitButton;
        if(next?.IsEnabled!=true)next=null;
        if(!ReferenceEquals(current,next))current?.SetHint(MotionLook.Off,null);
        current=next;
        current?.SetHint(mode,ink);
    }

    // UI recommendation only: browsing the four numbered pages never means
    // a prerequisite was completed. Do not animate an advance button instead
    // of an actual unmet action (or while the action is blocked).
    internal enum GuideCue { None, Action, Diagnostic, Advance }
    internal static GuideCue OnboardingCue(int step,OnboardingProgress progress,bool checking,bool driverBusy)
    {
        if(checking)return GuideCue.None;
        return step switch
        {
            0=>progress.DriverReady?GuideCue.Advance:driverBusy?GuideCue.None:GuideCue.Action,
            1=>progress.InputReady?GuideCue.Advance:progress.NeedsDiagnostics?GuideCue.Diagnostic:
                progress.Running?GuideCue.None:GuideCue.Action,
            2=>!progress.InputReady?GuideCue.None:progress.CenterReady?GuideCue.Advance:GuideCue.Action,
            3=>progress.Live?GuideCue.Advance:!progress.Whitelist?GuideCue.Action:GuideCue.None,
            _=>GuideCue.None
        };
    }

    private void RefreshHomeMotion(Telemetry input,OnboardingProgress progress)
    {
        string mode=InterfaceCueMode(this);
        bool unobscured=!detailsOpen&&!pairingOpen;
        if(!unobscured)mode=MotionLook.Off;
        // Use the existing interpretation of real telemetry. At most ONE
        // currently actionable button is called out. Never highlight a disabled
        // control or a "start" action while the existing input is live.
        Button hint = null;
        if(!progress.Live && mode!=MotionLook.Off)
        {
            if(progress.NeedsDiagnostics)hint=homeGuide;
            else if(!progress.Running)hint=progress.DriverReady?homeStart:homeGuide;
            else if(!progress.InputReady)hint=homeGuide;
            else if(!progress.CenterReady)
            {
                if(input.Stage>=3&&input.Recenter&&homeCenter.IsEnabled)hint=homeCenter;
                else if(input.Stage==0)hint=homeCalibrate??homeGuide;
            }
            else if(!progress.GameForeground)hint=homeGuide;
        }
        PointCue(ref homeCue,hint,mode,hint==homeStart||hint==homeCenter?hint?.Foreground??colors.Accent:colors.Accent);

        // A rebuild first paints the currently observed state without celebrating
        // it. Only valid rising transitions from the preceding telemetry trigger
        // an effect; stale/ambiguous input cancels immediately. If a calibration
        // dialog is closing, allow a short foreground-return window, not replay.
        int milestone = progress.Live?3:progress.CenterReady?2:progress.InputReady?1:0;
        long now=Stopwatch.GetTimestamp();
        bool waiting=input.Running&&!progress.InputReady&&!progress.NeedsDiagnostics&&!input.Ambiguous&&!input.ResumePending;
        if(!input.Running)lastWaitingScanAt=0;
        // Intermittent weak input must not restart the visual scan on every
        // transition. A later explicit restart may show it immediately.
        if(lastWaiting==false&&waiting&&mode==MotionLook.Full&&
            (lastWaitingScanAt==0||now-lastWaitingScanAt>=Stopwatch.Frequency*4))
        {
            lastWaitingScanAt=now;
            cockpitCeremony?.Play(MotionInk.Scene.Scan,colors.Accent);
        }
        else if(!waiting&&cockpitCeremony?.CurrentScene==MotionInk.Scene.Scan)
            cockpitCeremony.Clear();
        lastWaiting=waiting;
        if(lastMilestone is int old)
        {
            if(milestone>old)
            {
                pendingMilestone=milestone;
                pendingMotionAt=now;
            }
            else if(milestone<old)
            {
                pendingMilestone=0;
                if(cockpitCeremony?.CurrentScene!=MotionInk.Scene.Scan)cockpitCeremony?.Clear();
            }
        }
        lastMilestone=milestone;
        if(pendingMilestone==0)return;
        if(pendingMilestone!=milestone||!unobscured||MotionLook.Key(store.Settings.Motion)!=MotionLook.Full||
            now-pendingMotionAt>Stopwatch.Frequency*2)
        {
            pendingMilestone=0;return;
        }
        if(mode!=MotionLook.Full)return;
        int play=pendingMilestone;
        pendingMilestone=0;
        if(play==lastPlayedMilestone && now-lastPlayedAt<Stopwatch.Frequency*2)return;
        lastPlayedAt=now;lastPlayedMilestone=play;
        cockpitCeremony?.Play(play switch
        {
            2=>MotionInk.Scene.Center,3=>MotionInk.Scene.Live,_=>MotionInk.Scene.Link
        },play==1?colors.Accent:colors.Good);
    }

    private void ChooseInterfaceMotion()
    {
        var dialog=Dialog("界面动效",612,271);
        if(verifying && IsVisible)dialog.Owner=this;
        var body=(Canvas)dialog.Content;
        Add(body,Text("保留仪表的真实数值和布局，只改变界面交互的装饰动效。",14,colors.Muted),24,66,564,38);
        foreach(var (key,title,detail,x) in new[]
        {
            (MotionLook.Full,"炫酷","引导呼吸 · 涟漪\n仪表光环 · 错峰入场",24),
            (MotionLook.Reduced,"简洁","静态引导强调\n关闭装饰动画",216),
            (MotionLook.Off,"关闭","不显示额外装饰\n仪表仍实时响应",408)
        })
        {
            bool chosen=store.Settings.Motion==key;
            var button=PitAction(body,"",() =>
            {
                dialog.Close();
                if(key==store.Settings.Motion)return;
                string pendingHotkey=hotkeyField?.Text;
                // Like palette changes: display preference only. No Route(),
                // service start/restart, device save or game profile write.
                store.Save(store.Settings with { Motion=key });
                Rebuild();
                if(pendingHotkey!=null&&hotkeyField!=null)hotkeyField.Text=pendingHotkey;
            },x,114,180,97);
            button.Background=chosen?colors.Recess:colors.Panel;
            button.BorderBrush=chosen?colors.Accent:colors.Edge;
            Identify(button,"interface-motion-"+key);
            AutomationProperties.SetName(button,title+(chosen?"，已选":""));
            var tile=new Canvas{Width=166,Height=82,IsHitTestVisible=false};
            Add(tile,Text(title+(chosen?"  ✓":""),18,chosen?colors.Accent:colors.Ink,strong:true),10,7,149,26);
            Add(tile,Text(detail,12.5,colors.Muted),10,39,149,41);
            button.Content=tile;
        }
        Add(body,Text("简洁和关闭会暂停底座背景装饰；原底座选择保留。",12,colors.Muted),24,226,445,25);
        PitAction(body,"返回",dialog.Close,488,220,100,35);
        dialog.ShowDialog();
    }

    // The original instructions, locations, and stage meanings are unchanged.
    private MotionInk[] AddCalibrationSteps(Canvas body)
    {
        string[] labels=["1   竖握手柄，正中稳住一秒，松开扳机",
            "2   向右转约 60°，在右边停稳",
            "3   转回正中并松开扳机，再点回中"];
        var rows=new MotionInk[3];
        for(int i=0;i<rows.Length;i++)
        {
            rows[i]=new MotionInk();
            Add(body,rows[i],15,60+i*43,565,37);
            Add(body,Text(labels[i],16),26,66+i*43,525);
        }
        return rows;
    }

    private void PaintCalibrationMotion(MotionInk[] steps,int stage,Window dialog)
    {
        string mode=InterfaceCueMode(dialog);
        for(int i=0;i<steps.Length;i++)
            steps[i].Hint(i+1==stage?mode:MotionLook.Off,colors.Accent);
    }
}
