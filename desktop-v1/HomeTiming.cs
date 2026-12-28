using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace G7Pro;

internal sealed partial class MainWindow
{
    private PresentationMeter meter = new();
    private TextBlock renderStat, transportStat, outputStat, angleCaption, phoneSamples, phoneDelivery;
    private TextBlock driveStamp, driveRates, driveNote;
    private Button homeStart, homeCenter;
    private long lastStats;
    private bool renderAttached;

    private void SubscribeRendering(bool enable)
    {
        if (verifying || enable == renderAttached) return;
        if (enable) CompositionTarget.Rendering += OnRendering;
        else CompositionTarget.Rendering -= OnRendering;
        renderAttached = enable;
        meter = new();
        lastStats = 0;
    }

    private bool Animate(Telemetry s) => gauge != null && IsVisible && WindowState != WindowState.Minimized &&
        !pairingOpen && s.Running && !(store.Settings.Freeze && s.Live && !IsActive);

    private void OnRendering(object sender, EventArgs args)
    {
        var s = Snapshot;
        if (!Animate(s)) { SubscribeRendering(false); return; }
        long now = Stopwatch.GetTimestamp();
        if (!meter.Tick(now, ((RenderingEventArgs)args).RenderingTime.Ticks,
                s.MotionReady || s.Fresh ? s.FrameAt : 0, Stopwatch.Frequency)) return;
        DrawPose(s);
    }

    // Lightweight render path: no interpolation, no per-frame WPF chart or static dial rebuild.
    private void DrawPose(Telemetry s)
    {
        if(Map.IsKp40Trial||s.MappedSteering&&s.Running)
        {
            double? ratio=s.Running&&s.Fresh?s.MappedPosition:null;
            gauge.ShowMapped(ratio,s.Live);gauge.ClearMotionDetail();
            road?.Sample(null,false,false);effects?.Clear();stageAtmosphere?.ClearDrive();
            PositionWheelReadout(false);gauge.Opacity=ratio.HasValue?1:.65;
            Set(angleCaption,s.Live?"官方映射比例  /  虚拟三轴输出":"官方映射比例  /  非真实角度");
            Set(angle,ratio is double p&&double.IsFinite(p)?p.ToString("+0.0%;-0.0%;0.0%",CultureInfo.InvariantCulture):"—");
            return;
        }
        gauge.ClearMappedScale();
        bool preview = s.Preview.HasValue;
        double degrees = s.DisplayAngle;
        bool finite=double.IsFinite(degrees);
        bool visible = finite&&(preview || s.Stage == 4 && (s.Fresh || s.MotionReady));
        bool unavailable = s.Running && !visible;
        bool movingDisplay = MotionLook.Key(store.Settings.Motion)==MotionLook.Full && SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast && !detailsOpen && !pairingOpen &&
            (verifying || (IsVisible && IsActive && WindowState!=WindowState.Minimized));
        // Latest measured flow packets reuse the real input readiness gate.
        bool linked=OnboardingProgress.InputReadyNow(s,RoutingCleanupUnconfirmed);
        bool visualMotion=movingDisplay||(verifying&&motionFixture&&MotionLook.Key(store.Settings.Motion)==MotionLook.Full&&!detailsOpen&&!pairingOpen);
        if (road != null) road.Sample(visible && s.Fresh ? degrees : null,s.Live,visualMotion,linked);
        if (effects != null)
        {
            if (!movingDisplay) effects.Clear();
            else effects.Show(EffectInput.From(s, Map.Pedals != Source.None));
        }
        // A missing pose is not a zero-degree reading. Hide the entire body
        // and its shadow; only the normal fixed instrument remains.
        gauge.Signal(s.Running && visible && s.Fresh, s.Live);
        if (finite&&!unavailable&&gauge.Angle!=degrees)gauge.Angle=degrees;
        long now=Stopwatch.GetTimestamp();
        bool pedalReady=Map.Pedals!=Source.None;
        stageAtmosphere?.SampleDrive(visualMotion&&linked&&s.Running&&s.Fresh&&visible&&!s.Ambiguous&&!s.ResumePending,
            degrees,pedalReady?s.Throttle:(byte)0,pedalReady?s.Brake:(byte)0,now);
        gauge.ShowMotionDetail(movingDisplay&&s.Running&&visible&&s.Fresh,degrees,now);
        bool mayQueue=MotionLook.Key(store.Settings.Motion)==MotionLook.Full&&SystemParameters.ClientAreaAnimation&&
            !SystemParameters.HighContrast&&!detailsOpen&&!pairingOpen;
        bool canReveal=movingDisplay;
        // Dedicated verification can exercise the real native clock on RDP
        // even when the runner has desktop animation disabled.
        if(verifying&&motionFixture&&MotionLook.Key(store.Settings.Motion)==MotionLook.Full&&!detailsOpen&&!pairingOpen)
            mayQueue=canReveal=true;
        gauge.ShowWheel(s,OnboardingProgress.CenterReadyNow(s,RoutingCleanupUnconfirmed),canReveal,mayQueue,now);
        PositionWheelReadout(gauge.WheelPresented);
        double opacity = unavailable ? 0.72 : 1;
        if (gauge.Opacity != opacity) gauge.Opacity = opacity;
        Set(angleCaption, !s.Running ? "等待连接" : unavailable ? "角度不可用 · 不输出" : preview ? "输入预览  /  尚未回中" : visible && !s.Live ? "输入预览  /  未输出" : "当前角度");
        Set(angle, visible ? degrees.ToString("+0.0;-0.0;0.0", CultureInfo.InvariantCulture) + "°" : "—");
    }

    private static string Ms(double value) => value < 0 ? "—" : $"{value:F1} ms";
    private void ShowDrivingReport(Telemetry view)
    {
        if(Map.IsKp40Trial)
        {
            Set(driveStamp,"北通映射实验 · 非物理角度");
            var r=view.MappedProgress;
            Set(driveRates,r==null?"尚无本轮写入记录":$"本轮实际成功写入 {r.Writes}  ·  转向 {r.Steering}  ·  油门 {r.ThrottleWrites}  ·  刹车 {r.BrakeWrites}");
            Set(driveNote,"切回本软件会安全暂停；运行中或停止后均可导出匿名统计。");
            return;
        }
        var report = view.PreviousDrive;
        string stamp = report is null ? "仅本次打开软件有效" :
            $"{report.Game}  ·  {report.Source}  ·  {report.EndedAt.LocalDateTime:MM-dd HH:mm:ss}";
        string rates = report is null ? "还没有已结束的驾驶记录" : !report.EnoughData ? "本段不足 1 秒，不计算频率" :
            $"接纳的转向样本  {report.InputHz:F1} Hz　 ·　 vJoy 写入  {report.WriteHz:F1} Hz　 ·　 样本最长间隔  {Ms(report.LongestInputGapMs ?? -1)}";
        string note = report is null ? "进入白名单游戏且实际输出后，切回时可在这里查看。" :
            $"取结束前 {report.Seconds:F1} 秒  ·  {report.EndNote}  ·  非实时";
        Set(driveStamp, stamp);
        Set(driveRates, rates);
        Set(driveNote, note);
        driveStamp.ToolTip = stamp;
        driveNote.ToolTip = note;
    }

    private void Timing(Telemetry view)
    {
        long now = Stopwatch.GetTimestamp();
        if (now - lastStats < Stopwatch.Frequency / 5 && !verifying) return;
        lastStats = now;
        Set(renderStat, meter.Fps > 0 ? $"首页 {meter.Fps:F0} 帧/秒   ·   收到→绘制 {Ms(meter.ReceiveToFrameMs)}" : "首页帧率  —   ·   收到→绘制  —");
        Set(outputStat, "收到→vJoy  " + (view.Live ? Ms(view.OutputMs) : "待机，不输出"));
        Set(transportStat, Map.UsesPhone ? $"手机往返  {Ms(phoneHost?.Ping ?? -1)}" : "本地读取  ·  随新样本输出");
        ShowDrivingReport(view);
        if (!phoneSteering) return;
        var input = phoneHost?.Input;
        var f = input?.Diagnostic;
        if (f == null)
        {
            Set(phoneSamples, "等待手机运动数据");
            Set(phoneDelivery, "收包间隔  —    ·    跳过样本  —");
            return;
        }
        var timing = input.Intervals;
        Set(phoneSamples, $"传感器间隔  {Ms(timing.Sensor)}    ·    网页事件等待  {Ms(f.Value.DispatchMs)}");
        Set(phoneDelivery, $"收包间隔  {Ms(timing.Arrival)}    ·    跳过样本  {timing.Skipped}    ·    重复帧  {meter.Skipped}");
    }
}
