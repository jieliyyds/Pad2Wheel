using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using G7Probe;

namespace G7Pro;

// Opt-in development window. The regular desktop keeps its original config,
// detection, first-run flow and games, even if SDL is absent.
internal sealed class FlydigiLabWindow : Window
{
    readonly Engine engine = new(diagnosticRoot: Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "OpenBot","Pad2Wheel-Labs","Flydigi134"));
    readonly DispatcherTimer timer = new() { Interval=TimeSpan.FromMilliseconds(80) };
    readonly ComboBox games = new() { MinWidth=260, DisplayMemberPath=nameof(GameProfile.Name) };
    readonly TextBlock status = new() { TextWrapping=TextWrapping.Wrap,FontSize=15 };
    readonly TextBlock live = new() { TextWrapping=TextWrapping.Wrap,FontSize=16 };
    readonly Button probe = new() { Content="只读检测（不需要 vJoy）" };
    readonly Button start = new() { Content="启动 vJoy 驾驶测试" };
    readonly Button calibrate = new() { Content="60° 手持校准" };
    readonly Button center = new() { Content="完成并回中" };
    readonly Button stop = new() { Content="停止并回中" };
    readonly Button copy = new() { Content="复制检测摘要" };
    CancellationTokenSource probeCancel;
    Task<ProbeResult> probing;
    string probeSummary="";
    bool controlsVerified;
    bool closing, allowClose;

    internal FlydigiLabWindow()
    {
        Title="Pad2Wheel · 飞智接收器实验";
        Width=690; MinWidth=580; Height=530; MinHeight=480;
        WindowStartupLocation=WindowStartupLocation.CenterScreen;
        Background=new SolidColorBrush(Color.FromRgb(19,22,28));
        Foreground=Brushes.WhiteSmoke;
        var stack=new StackPanel { Margin=new Thickness(25) };
        Content=new ScrollViewer { Content=stack, VerticalScrollBarVisibility=ScrollBarVisibility.Auto };
        stack.Children.Add(new TextBlock { Text="飞智接收器实验", FontSize=26, FontWeight=FontWeights.SemiBold });
        stack.Children.Add(new TextBlock { Text="黑武士 5 Pro / 冰原狼 4 · 原装 2.4G 接收器\n先只读检测，再左右转动手柄、依次按 RT、LT 和 A。检测会与飞智设备临时协商读取；不会写入 vJoy、驱动、固件或游戏配置。",
            TextWrapping=TextWrapping.Wrap, Margin=new Thickness(0,12,0,10), FontSize=14 });
        stack.Children.Add(Row(probe,copy));
        stack.Children.Add(new TextBlock { Text="指定测试游戏（不给未选择的游戏输出）", Margin=new Thickness(0,18,0,5) });
        games.ItemsSource=new[] { Profiles.Forza, Profiles.Truck }.Concat(GameCatalog.Entries.Select(x=>x.Profile)).ToArray();
        games.SelectedIndex=0;
        stack.Children.Add(Row(games,start));
        stack.Children.Add(Row(calibrate,center,stop));
        status.Margin=new Thickness(0,18,0,5); stack.Children.Add(status);
        live.Margin=new Thickness(0,8,0,8); stack.Children.Add(live);
        probe.Click+=async (_,_)=>await StartProbe();
        start.Click+=(_,_)=>StartDrive();
        calibrate.Click+=(_,_)=>engine.Request("calibrate");
        center.Click+=(_,_)=>engine.Request("center");
        stop.Click+=async (_,_)=>{
            if(probeCancel!=null) { probeCancel.Cancel(); return; }
            await engine.Stop(); Refresh();
        };
        copy.Click+=(_,_)=>{ try { Clipboard.SetText(probeSummary); } catch(ExternalException) { status.Text="剪贴板暂时不可用，请稍后再试。"; } };
        Closing+=CloseSafely;
        Closed+=(_,_)=>timer.Stop();
        timer.Tick+=(_,_)=>Refresh();
        timer.Start();
        Refresh();
    }

    static WrapPanel Row(params FrameworkElement[] elements)
    {
        var panel=new WrapPanel();
        foreach(var element in elements) {
            element.Margin=new Thickness(0,5,8,5);
            if(element is Button button) button.Padding=new Thickness(12,7,12,7);
            panel.Children.Add(element);
        }
        return panel;
    }

    void StartDrive()
    {
        if(closing || !controlsVerified || engine.Busy || probing!=null || games.SelectedItem is not GameProfile game) return;
        probeSummary="";
        engine.SetRouting(new([game],false,game.Id,GripFeedback:false));
        engine.Start(wireless:true,ChannelSetup.FlydigiLab);
        Refresh();
    }

    async Task StartProbe()
    {
        if(closing || engine.Busy || probing!=null) return;
        var cancel=new CancellationTokenSource();
        probeCancel=cancel;
        probeSummary="";
        controlsVerified=false;
        try
        {
            probing=Task.Run(()=>Probe(cancel.Token));
            Refresh();
            ProbeResult certificate=await probing;
            probeSummary=certificate.Summary;
            controlsVerified=certificate.ControlsVerified;
        }
        catch(OperationCanceledException) { probeSummary="已停止检测。"; }
        catch(Exception error) { probeSummary=Engine.Friendly(error)+"\n只读检测没有写入 vJoy。"; }
        finally { probing=null; probeCancel=null; cancel.Dispose(); if(!allowClose) Refresh(); }
    }

    readonly record struct ProbeResult(string Summary,bool ControlsVerified);

    static ProbeResult Probe(CancellationToken token)
    {
        using var control=new Mutex(false,Engine.ControlMutexName);
        bool held;
        try { held=control.WaitOne(0); }
        catch(AbandonedMutexException) { held=true; }
        if(!held) throw new UserIssue("已有 Pad2Wheel 版本占用输入。请正常停止，再运行只读检测。");
        try { return ProbeLocked(token); }
        finally { control.ReleaseMutex(); }
    }

    static ProbeResult ProbeLocked(CancellationToken token)
    {
        var (motion,mixer)=Channels.Create(ChannelSetup.FlydigiLab,true,openCancellation:token);
        using(motion)
        {
            motion.Open(token);
            var receiver=(FlydigiMotionSource)motion;
            var clock=Stopwatch.StartNew();
            long latest=Stopwatch.GetTimestamp();
            int frames=0, rt=0, lt=0, priorState=-1, ltOnly=0, rtOnly=0, both=0, neutral=0, aPressed=0;
            bool priorA=false;
            double peak=0, x=0, y=0, z=0, minG=double.PositiveInfinity, maxG=0;
            uint mask=0;
            while(clock.ElapsedMilliseconds<8000)
            {
                token.ThrowIfCancellationRequested();
                long now=Stopwatch.GetTimestamp();
                motion.Heartbeat(now);
                motion.Check();
                if(!motion.Drain(frame=>{
                    frames++; latest=frame.At; peak=Math.Max(peak,frame.Gyro.Length/16);
                    x=Math.Max(x,Math.Abs(frame.Gyro.X)/16);
                    y=Math.Max(y,Math.Abs(frame.Gyro.Y)/16);
                    z=Math.Max(z,Math.Abs(frame.Gyro.Z)/16);
                    var g=frame.Accel.Length/2048;
                    minG=Math.Min(minG,g); maxG=Math.Max(maxG,g);
                }))
                    throw new UserIssue("检测时六轴数据中断；未启用输出。");
                if(G7Probe.Frame.Seconds(Stopwatch.GetTimestamp(),latest)>=Steering.Timeout)
                    throw new UserIssue("连续六轴输入已中断，检测未通过。");
                if(mixer.Read(now,out var pad,out bool ambiguous) && !ambiguous) {
                    rt=Math.Max(rt,pad.Throttle);
                    lt=Math.Max(lt,pad.Brake);
                    mask|=pad.Buttons;
                    // Count transitions, not the number of polls spent holding an input.
                    int state=(pad.Brake>=48?1:0)|(pad.Throttle>=48?2:0);
                    if(state!=priorState)
                    {
                        if(pad.Brake<=3 && pad.Throttle<=3) { neutral++; priorState=0; }
                        else if(state==1 && pad.Throttle<=3) { ltOnly++; priorState=1; }
                        else if(state==2 && pad.Brake<=3) { rtOnly++; priorState=2; }
                        else if(state==3) { both++; priorState=3; }
                    }
                    bool a=(pad.Buttons&1)!=0;
                    if(a&&!priorA) aPressed++;
                    priorA=a;
                }
                token.WaitHandle.WaitOne(12);
            }
            if(frames<4) throw new UserIssue("未持续收到六轴数据。");
            bool verified=peak>=8 && ltOnly>0 && rtOnly>0 && neutral>0 && aPressed>0;
            string response=peak>=8?"观测到转动":"没观测到明显转动，请在检测期间左右转动";
            return new($"Pad2Wheel 1.3.4 飞智实验 · {FlydigiMotionSource.ModelName(receiver.Model)}\nUSB {receiver.Vendor:X4}:{receiver.Product:X4} · 无线 · 陀螺仪和加速度计已确认\n8 秒六轴帧 {frames} · {response}（最高 {peak:F1} °/s）\n陀螺三轴峰值 XYZ {x:F1} / {y:F1} / {z:F1} °/s · 合计加速度 {minG:F2}–{maxG:F2} g\nRT 最大 {rt}/255、LT 最大 {lt}/255、按键掩码 {mask:X4}\n单独 LT {ltOnly} 次 · 单独 RT {rtOnly} 次 · 双按 {both} 次 · 松开 {neutral} 次 · A {aPressed} 次\n{(verified?"检测通过，可手动启动 vJoy 测试。":"未证明体感、独立 LT/RT 和 A，驾驶测试保持关闭。")}\n没有写入 vJoy，也没有采集序列号或设备路径。",verified);
        }
    }

    void Refresh()
    {
        if(closing) { status.Text="正在停止并释放输入…"; return; }
        var s=engine.State;
        bool observing=probing!=null;
        probe.IsEnabled=!observing&&!engine.Busy;
        start.IsEnabled=probe.IsEnabled&&controlsVerified;
        games.IsEnabled=probe.IsEnabled;
        calibrate.IsEnabled=s.Fresh && s.Stage is 0 or 3 or 4;
        center.IsEnabled=s.Fresh && s.Stage>=3;
        stop.IsEnabled=engine.Busy || observing;
        stop.Content=observing?"取消检测":"停止并回中";
        copy.IsEnabled=probeSummary.Length>0&&!observing;
        status.Text=observing?"先等设备起动，然后左右转动手柄，分别按下并松开 LT、RT，再按 A；检测窗口约 8 秒。":
            engine.Busy?s.Message:probeSummary.Length>0?probeSummary:
            s.Message!="体感服务未启动。"?s.Message:"准备就绪。这里不会自动连接任何手柄。";
        live.Text=engine.Busy
          ? $"转向 {s.DisplayAngle:F1}°    RT {s.Throttle}/255    LT {s.Brake}/255    按键 {s.Buttons:X4}\n输入 {s.InputRate:F0} Hz · {(s.Live?"正在向所选前台游戏输出":"未输出")} · {s.Game}"
          : "";
    }

    async void CloseSafely(object sender,CancelEventArgs e)
    {
        if(allowClose) return;
        e.Cancel=true;
        if(closing) return;
        closing=true;
        Refresh();
        try
        {
            probeCancel?.Cancel();
            if(probing is { } active) { try { await active; } catch { /* Reported by StartProbe. */ } }
            await engine.Stop();
        }
        finally { allowClose=true; Close(); }
    }
}
