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
        stageAtmosphere?.FinishTransition();stageAtmosphere?.ClearDrive();
        gauge?.ClearMotionDetail();
        gauge?.FinishWheelReveal();
        road?.ClearMotion();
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
        if(mode!=MotionLook.Full)
        {
            if(cockpitCeremony?.CurrentScene!=MotionInk.Scene.None)cockpitCeremony?.Clear();
            road?.ClearMotion();
        }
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
                if(Map.IsKp40Trial&&input.Stage==0)hint=homeCalibrate??homeGuide;
                else if(input.Stage>=3&&input.Recenter&&homeCenter.IsEnabled)hint=homeCenter;
                else if(input.Stage==0)hint=homeCalibrate??homeGuide;
            }
            else if(Map.IsKp40Trial&&!input.MappedArmed)hint=homeCalibrate??homeGuide;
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
        if(lastWaiting==false&&waiting&&lastMilestone.GetValueOrDefault()==0&&mode==MotionLook.Full&&
            (lastWaitingScanAt==0||now-lastWaitingScanAt>=Stopwatch.Frequency*4))
        {
            lastWaitingScanAt=now;
            cockpitCeremony?.Play(MotionInk.Scene.Scan,colors.Ready);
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
                road?.ClearMotion();
            }
        }
        lastMilestone=milestone;
        if(pendingMilestone==0)return;
        if(pendingMilestone!=milestone||!unobscured||MotionLook.Key(store.Settings.Motion)!=MotionLook.Full||
            (!motionFixture&&(!SystemParameters.ClientAreaAnimation||SystemParameters.HighContrast))||
            now-pendingMotionAt>Stopwatch.Frequency*2)
        {
            pendingMilestone=0;return;
        }
        if(mode!=MotionLook.Full)return;
        int play=pendingMilestone;
        pendingMilestone=0;
        if(play==lastPlayedMilestone && now-lastPlayedAt<Stopwatch.Frequency*2)return;
        lastPlayedAt=now;lastPlayedMilestone=play;
        var scene=play switch {2=>MotionInk.Scene.Center,3=>MotionInk.Scene.Live,_=>MotionInk.Scene.Link};
        cockpitCeremony?.Play(scene,colors.Ready);
        road?.PlayCue(scene,progress.InputReady,now);
    }

    private void ChooseInterfaceMotion()
    {
        var dialog=Dialog("界面动效",612,470);
        if(verifying && IsVisible)dialog.Owner=this;
        var body=(Canvas)dialog.Content;
        Add(body,Text("保留仪表的真实数值和布局，只改变界面交互的装饰动效。",14,colors.Muted),24,66,564,38);
        foreach(var (key,title,detail,x) in new[]
        {
            (MotionLook.Full,"炫酷","引导呼吸 · 流光\n粒子合成 · 精细边缘光",24),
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
        // Explicitly simulated, isolated samples use the same production
        // abstract dial geometry; they don't start/stop any device or output.
        Add(body,Text("光谱仪表  /  模拟预览，不代表实际连接",14,strong:true),24,226,564,26);
        var stages=new[]{MotionInk.Scene.Link,MotionInk.Scene.Center,MotionInk.Scene.Live};
        string[] names=["连接确认","基准对齐","信号输出"];
        var samples=new MotionInk[3];
        for(int i=0;i<3;i++)
        {
            int x=24+i*192,item=i;
            var tile=new Canvas{Background=colors.Recess,Width=180,Height=130};
            Add(body,tile,x,258,180,130);
            var sample=samples[i]=new MotionInk{DialDiameter=94};
            Add(tile,new Gauge(colors){Range=900,Angle=0,IsHitTestVisible=false},43,4,94,94);
            Add(tile,sample,1,0,178,102);
            Add(tile,Text(names[i],13,colors.Muted,align:TextAlignment.Center),8,103,164,23);
            var play=PitAction(body,"预览",()=>{
                foreach(var old in samples)old?.Clear();
                if(!CanAnimateInterface(dialog))return;
                if(stages[item]==MotionInk.Scene.Center)ShowWheelMotionPreview(dialog);
                else samples[item].Play(stages[item],colors.Accent);
            },x+53,390,74,33);
            play.IsEnabled=MotionLook.Key(store.Settings.Motion)==MotionLook.Full&&
                ((verifying&&motionFixture)||(SystemParameters.ClientAreaAnimation&&!SystemParameters.HighContrast));
            System.Windows.Automation.AutomationProperties.SetName(play,"模拟"+names[i]);
        }
        dialog.Deactivated+=(_,_)=>{foreach(var sample in samples)sample.Clear();};
        dialog.Closed+=(_,_)=>{foreach(var sample in samples)sample.Clear();};
        Add(body,Text("简洁与关闭暂停装饰预览；仪表读数始终实时。",12,colors.Muted),24,438,440,25);
        PitAction(body,"返回",dialog.Close,488,430,100,35);
        dialog.ShowDialog();
    }

    // Dedicated simulated Gauge only. No engine or device/driver references,
    // no profile changes, no hardware needed to judge the assembly.
    private void ShowWheelMotionPreview(Window owner)
    {
        var dialog=Dialog("方向盘动效预览",920,650);
        dialog.Owner=owner;
        var body=(Canvas)dialog.Content;
        Add(body,Text("模拟校准成功  /  不连接设备、不输出",14,colors.Muted),24,58,872,26);
        var studyStage=new PitLaneAtmosphere(colors);
        Add(body,studyStage,24,88,872,478);
        studyStage.Show(0,false);
        var sample=new Gauge(colors){Range=900,Angle=0,IsHitTestVisible=false};
        Add(body,sample,250,117,420,420);
        var stopped=new Telemetry("模拟预览");
        int epoch=0;
        void Replay()
        {
            if(!CanAnimateInterface(dialog))return;
            long now=Stopwatch.GetTimestamp();
            studyStage.Show(0,false);studyStage.Show(2,true);
            sample.ShowWheel(stopped with{Running=true,Stage=3,CenterEpoch=epoch},false,true,true,now);
            sample.ShowWheel(stopped with{Running=true,Stage=4,CenterEpoch=++epoch,Angle=0},true,true,true,now);
        }
        bool played=false;
        dialog.ContentRendered+=(_,_)=>{if(!played){played=true;Replay();}};
        dialog.Deactivated+=(_,_)=>{sample.FinishWheelReveal();studyStage.FinishTransition();};
        dialog.Closed+=(_,_)=>{sample.FinishWheelReveal();studyStage.FinishTransition();};
        PitAction(body,"重播",Replay,24,596,124,36);
        PitAction(body,"返回",dialog.Close,796,596,100,36);
        Add(body,Text("保留原轮身 · 动效结束完全显形",12,colors.Muted),164,603,600,24);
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
