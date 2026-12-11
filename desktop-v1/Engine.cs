using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using G7Probe;

namespace G7Pro;

internal sealed record Telemetry(string Message, int Stage = 0, bool Running = false, bool Live = false,
    bool Fresh = false, double Angle = 0, byte Throttle = 0, byte Brake = 0, double InputRate = 0,
    double OutputRate = 0, string Game = "", string Foreground = "", long FrameAt = 0,
    bool Recenter = false, bool ResumePending = false);

internal sealed record StopReport(bool Neutral, bool Service, bool Released, string Detail)
{
    internal string Summary => $"回中并松开扳机　{(Neutral ? "已确认" : "待检查")}\n" +
        $"停止并清理服务　{(Service ? "已确认" : "待检查")}\n" +
        $"释放虚拟方向盘　{(Released ? "已完成" : "待检查")}";
}

internal sealed class Engine
{
    private readonly ConcurrentQueue<string> requests = new();
    private CancellationTokenSource cancellation;
    private Task<StopReport> worker;
    private Telemetry state = new("体感服务未启动。");
    private Routing routing = new([], true, "");
    internal Telemetry State => Volatile.Read(ref state);
    internal bool Busy => worker is { IsCompleted: false };

    internal void SetRouting(Routing rules) => Volatile.Write(ref routing, rules);
    internal void Request(string command) { if (Busy) requests.Enqueue(command); }

    internal void Start(bool wireless)
    {
        if (Busy) return;
        while (requests.TryDequeue(out _)) { }
        cancellation?.Dispose();
        cancellation = new CancellationTokenSource();
        CancellationToken token = cancellation.Token;
        Publish(new("正在准备体感服务…", Running: true));
        worker = Task.Run(() =>
        {
            try { return Run(wireless, token); }
            catch (Exception error)
            {
                Diagnostics.Write("control worker could not run", error);
                string message = Friendly(error);
                Publish(new(message));
                return new StopReport(false, false, false, message);
            }
        });
    }

    internal Task<StopReport> Stop()
    {
        if (worker is null) return Task.FromResult(new StopReport(true, true, true, ""));
        cancellation?.Cancel();
        return worker;
    }

    private void Publish(Telemetry snapshot) => Volatile.Write(ref state, snapshot);

    private StopReport Run(bool wireless, CancellationToken token)
    {
        using var exclusion = new Mutex(false, @"Global\OpenBot.G7ProWheelM1.Control");
        bool held;
        try { held = exclusion.WaitOne(0); }
        catch (AbandonedMutexException) { held = true; }
        if (!held)
        {
            Publish(new("请先退出已有的方向盘试跑版。"));
            return new(true, true, true, "");
        }

        VJoy output = null;
        MotionStream stream = null;
        bool serviceTouched = false;
        string result = "";
        StopReport shutdown = null;
        try
        {
            token.ThrowIfCancellationRequested();
            Diagnostics.Write("checking vJoy");
            using (var probe = DesktopVJoy.Instance.Open(false)) { }
            Diagnostics.Write("vJoy checked, binding original controller");
            var controller = new Controller();
            controller.Bind();
            token.ThrowIfCancellationRequested();
            serviceTouched = true;
            Diagnostics.Write("starting motion service");
            ServiceAccess.Run("start", wireless ? "wireless" : "wired", Environment.ProcessId.ToString());
            string scratch = Path.Combine(Install.Root, MotionStream.FileName);
            var startup = Stopwatch.StartNew();
            while (!File.Exists(scratch))
            {
                CheckService();
                if (startup.ElapsedMilliseconds > 10000) throw new UserIssue("体感数据等待超时。");
                if (token.WaitHandle.WaitOne(15)) token.ThrowIfCancellationRequested();
            }
            while (stream is null)
            {
                try { stream = new MotionStream(false); }
                catch (IOException) when (startup.ElapsedMilliseconds < 10000)
                { if (token.WaitHandle.WaitOne(15)) token.ThrowIfCancellationRequested(); }
            }

            Diagnostics.Write("motion stream opened");
            var session = new DriveSession();
            var foreground = new Foreground();
            Func<string> foregroundExecutable = foreground.Executable;
            var inputRate = new Rate();
            var outputRate = new Rate();
            string activeId = "";
            long checkAt = 0;
            bool previouslySent = false;
            long lastControlTick = 0;
            bool wasFresh = false;
            Pad previousPad = default;
            double previousTurn = 0;
            while (!token.IsCancellationRequested)
            {
                long now = Stopwatch.GetTimestamp();
                bool wasLive = output is not null;
                if (wasLive && Frame.Seconds(now, lastControlTick) >= Steering.Timeout)
                {
                    Neutral(output);
                    session.Lost("方向盘输出中断，已回中。");
                }
                lastControlTick = now;
                stream.Beat(now);
                if (now >= checkAt)
                {
                    CheckService();
                    checkAt = now + Stopwatch.Frequency / 5;
                }
                bool newSample = false;
                if (!stream.Drain(frame =>
                {
                    if (session.Accept(frame, wasLive))
                    {
                        newSample = true;
                        inputRate.Add();
                    }
                }))
                {
                    Diagnostics.Write("motion overflow or buffer discontinuity");
                    session.Lost("体感数据积压，方向盘已回中。");
                }
                bool connected = controller.Read(out var pad, out bool ambiguous);
                now = Stopwatch.GetTimestamp();
                bool fresh = session.UpdateInput(now, connected, ambiguous, pad, wasLive);
                if (fresh != wasFresh)
                {
                    double age = session.Latest.At == 0 ? -1 : Frame.Seconds(now, session.Latest.At) * 1000;
                    Diagnostics.Write($"input ready={fresh} motionAgeMs={age:F0} pad={connected} ambiguous={ambiguous} stage={session.Stage}");
                    wasFresh = fresh;
                }
                while (requests.TryDequeue(out string request))
                {
                    if (request == "calibrate") session.StartCalibration(now, fresh);
                    else if (request == "cancel") session.CancelCalibration();
                    else if (request == "center") session.Center(fresh, pad);
                }
                session.CheckCalibration(now);

                string name = foreground.Current();
                var profile = Volatile.Read(ref routing).Match(name, foregroundExecutable);
                string nextId = profile?.Id ?? "";
                if (!string.Equals(activeId, nextId, StringComparison.Ordinal))
                {
                    Neutral(output);
                    session.ResetGate();
                    previouslySent = false;
                    activeId = nextId;
                }
                bool live = profile is not null && session.MaySend(fresh, pad);
                if (!live)
                {
                    if (output is not null)
                    {
                        Neutral(output);
                        output.Dispose();
                        output = null;
                        Diagnostics.Write("vJoy device released");
                    }
                    previouslySent = false;
                }
                else
                {
                    double turn = profile.Output(session.Angle);
                    if (output is null)
                    {
                        Diagnostics.Write("acquiring vJoy device");
                        output = DesktopVJoy.Instance.Open(true);
                        Diagnostics.Write("vJoy device acquired");
                    }
                    if (!previouslySent || newSample || turn != previousTurn ||
                        pad.Brake != previousPad.Brake || pad.Throttle != previousPad.Throttle || pad.Buttons != previousPad.Buttons)
                    {
                        output.Send(turn, pad);
                        outputRate.Add();
                        previousPad = pad;
                        previousTurn = turn;
                        previouslySent = true;
                    }
                }
                double inputHz = inputRate.Measure(now);
                double outputHz = outputRate.Measure(now);
                Publish(new Telemetry(session.Message, session.Stage, true, live, fresh, session.Angle,
                    pad.Throttle, pad.Brake, fresh ? inputHz : 0, live ? outputHz : 0, nextId, name, session.Latest.At,
                    session.Recenter, session.ResumePending));
                token.WaitHandle.WaitOne(2);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) { Diagnostics.Write("control stopped after error", error); result = Friendly(error); }
        finally
        {
            shutdown = Shutdown(
                () => output?.Neutral() ?? true,
                () =>
                {
                    try { stream?.Dispose(); }
                    finally { if (serviceTouched) ServiceAccess.Run("remove"); }
                },
                () => output?.Dispose(), result);
            exclusion.ReleaseMutex();
            Diagnostics.Write($"control stopped neutral={shutdown.Neutral} service={shutdown.Service} released={shutdown.Released}");
        }
        Publish(new(shutdown.Detail.Length == 0 ? "体感服务已停止。" : shutdown.Detail));
        return shutdown;
    }

    internal static StopReport Shutdown(Func<bool> center, Action stop, Action release, string detail = "")
    {
        bool neutral = false, service = false, released = false;
        try
        {
            neutral = center();
            if (!neutral) detail = Join(detail, "Windows 没确认已回中。");
        }
        catch (Exception error) { detail = Join(detail, Friendly(error)); }
        try { stop(); service = true; }
        catch (Exception error) { detail = Join(detail, Friendly(error)); }
        try { release(); released = true; }
        catch (Exception error) { detail = Join(detail, Friendly(error)); }
        return new(neutral, service, released, detail);
    }
    private static void CheckService()
    {
        string reason = Path.Combine(Install.Root, "reason.txt");
        if (File.Exists(reason)) throw new UserIssue(File.ReadAllText(reason));
    }

    private static void Neutral(VJoy output)
    {
        if (output is not null && !output.Neutral()) throw new UserIssue("Windows 没确认方向已回中，请检查 vJoy。");
    }

    internal static string Friendly(Exception error) => error is UserIssue or InvalidOperationException
        ? error.Message : $"操作未完成（0x{error.HResult:X8}）。";

    private static string Join(string first, string error) => first.Length == 0 ? error : first + "\n" + error;

    private sealed class Rate
    {
        private long start = Stopwatch.GetTimestamp();
        private int count;
        private double rate;
        internal void Add() => count++;
        internal double Measure(long now)
        {
            double span = Frame.Seconds(now, start);
            if (span >= 1)
            {
                rate = count / span;
                count = 0;
                start = now;
            }
            return rate;
        }
    }
}

internal sealed class DriveSession
{
    internal Frame Latest { get; private set; }
    internal int Stage { get; private set; }
    internal string Message { get; private set; } = "手柄可用后，先做手持校准。";
    internal double Angle => steering?.Centered == true ? steering.Angle : 0;
    private readonly List<Frame> still = [];
    private readonly List<Frame> turn = [];
    private readonly LiveGate gate = new();
    private Steering steering;
    private long started, nextCheck, lastGoodPad;
    private bool waitingForMotionCenter;
    internal const double StandbyTimeout = 1.5;
    internal bool Recenter { get; private set; }
    internal bool ResumePending { get; private set; }
    internal int BriefPauseMs { get; private set; }
    internal const double BriefPadTimeout = 0.100;

    internal bool Accept(Frame frame, bool wasLive = true)
    {
        if (frame.At <= Latest.At) return false;
        double gap = Latest.At == 0 ? 0 : Frame.Seconds(frame.At, Latest.At);
        Latest = frame;
        if (Stage == 1) still.Add(frame);
        if (Stage == 2) turn.Add(frame);
        if (Stage == 4)
        {
            if (gap >= Steering.Timeout) MotionGap(gap, wasLive);
            else if (!waitingForMotionCenter) steering.Update(frame);
        }
        return true;
    }

    private void MotionGap(double gap, bool wasLive)
    {
        if (Stage != 4) return;
        if (wasLive || gap > StandbyTimeout || Math.Abs(Angle) >= 180)
        {
            Lost($"体感数据中断 {gap * 1000:F0} 毫秒，方向盘已回中。");
            return;
        }
        gate.Reset();
        waitingForMotionCenter = true;
        ResumePending = true;
        Message = "体感短暂中断，等待数据恢复。";
    }

    internal bool IsFresh(long now) => Latest.At != 0 && Frame.Seconds(now, Latest.At) is >= 0 and < Steering.Timeout;
    internal bool UpdateInput(long now, bool connected, bool ambiguous, Pad pad, bool wasLive = true)
    {
        if (Latest.At == 0) return false;
        bool motion = IsFresh(now);
        double padAge = lastGoodPad == 0 ? double.PositiveInfinity : Frame.Seconds(now, lastGoodPad);
        if (!motion)
        {
            double gap = Frame.Seconds(now, Latest.At);
            if (gap < 0 || Stage is 1 or 2)
                Lost($"体感数据中断 {gap * 1000:F0} 毫秒，方向盘已回中。");
            else if (Stage == 4 && (!waitingForMotionCenter || wasLive || gap > StandbyTimeout))
                MotionGap(gap, wasLive);
        }
        else if (ambiguous || ((Stage is 1 or 2 or 4) && padAge >= BriefPadTimeout &&
            (!connected || ResumePending && !waitingForMotionCenter && BriefPauseMs == 0)))
        {
            if (Stage is 1 or 2 or 4)
                Lost(ambiguous ? "检测到多个手柄，方向盘已回中。" : "手柄按键读取中断，方向盘已回中。");
        }
        else if (waitingForMotionCenter)
        {
            if (connected && InputsReleased(pad) && steering.TryResumeNearCenter(Latest))
            {
                waitingForMotionCenter = ResumePending = false;
                Message = "体感已恢复，方向盘已就绪。";
            }
            else Message = "体感已恢复。摆正手柄、松开按键和扳机后续用。";
        }
        else if (!connected && Stage == 4)
        {
            if (!ResumePending)
            {
                gate.Reset();
                BriefPauseMs = 0;
            }
            ResumePending = true;
            Message = "手柄按键暂时读不到，方向盘已暂停。";
        }
        else if (connected && ResumePending)
        {
            if (BriefPauseMs == 0) BriefPauseMs = Math.Max(1, (int)Math.Round(padAge * 1000));
            bool ready = Math.Abs(Angle) <= 3 && InputsReleased(pad);
            ResumePending = !ready;
            Message = ready ? $"手柄按键已恢复（{BriefPauseMs} 毫秒）。" :
                $"手柄按键已恢复（{BriefPauseMs} 毫秒）。摆正手柄、松开按键和扳机后续用。";
        }
        if (connected) lastGoodPad = now;
        return motion && connected;
    }

    private static bool InputsReleased(Pad pad) => pad.Throttle <= 3 && pad.Brake <= 3 && pad.Buttons == 0;

    internal bool MaySend(bool fresh, Pad pad) => gate.Check(Stage == 4 && steering?.Centered == true && !ResumePending,
        fresh, fresh ? 0 : Steering.Timeout, pad.Throttle, pad.Brake);

    internal void ResetGate() => gate.Reset();

    internal void StartCalibration(long now, bool fresh)
    {
        if (!fresh) { Message = "请先等到手柄送来体感数据。"; return; }
        still.Clear();
        turn.Clear();
        steering = null;
        gate.Reset();
        started = now;
        Recenter = ResumePending = waitingForMotionCenter = false;
        Stage = 1;
        Message = "第 1 步　竖握手柄，松开两个扳机，保持正中。";
    }

    internal void CheckCalibration(long now)
    {
        try
        {
            if (Stage == 1 && Frame.Seconds(now, started) >= 1.25)
            {
                Calibration.Still(still);
                turn.Add(Latest);
                started = nextCheck = now;
                Stage = 2;
                Message = "第 2 步　慢慢向右转约 60°，在右边停稳。";
            }
            if (Stage != 2 || now < nextCheck) return;
            if (Frame.Seconds(now, started) > 18) throw new UserIssue("没读到足够转角。请竖握手柄后重做。");
            nextCheck = now + Stopwatch.Frequency / 10;
            var calibration = Calibration.FromShortTurn(still, turn);
            if (calibration is null) return;
            steering = new Steering(calibration);
            Stage = 3;
            Message = "第 3 步　转回正中，松开两个扳机，再按回中。";
        }
        catch (UserIssue error) { Stage = 0; Message = error.Message; }
    }

    internal void CancelCalibration()
    {
        if (Stage is 1 or 2) Lost("校准已取消。");
    }

    internal void Center(bool fresh, Pad pad)
    {
        if (!fresh || steering is null || pad.Throttle > 3 || pad.Brake > 3 || !steering.Center(Latest))
        { if (!Recenter) Message = "请先完成校准，再停稳并松开两个扳机。"; return; }
        Stage = 4;
        Recenter = ResumePending = waitingForMotionCenter = false;
        gate.Reset();
        Message = "已回中。白名单游戏进入前台时启用方向盘。";
    }

    internal void Lost(string message)
    {
        if (Stage == 0) return;
        steering?.Invalidate();
        Stage = steering is null ? 0 : 3;
        Recenter = steering is not null;
        ResumePending = waitingForMotionCenter = false;
        gate.Reset();
        Message = message;
    }
}

internal sealed class Foreground
{
    private IntPtr previous;
    private uint previousPid;
    private string found = "";
    private string executable;
    private bool checkedExecutable;
    private long expires;

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);

    internal string Current()
    {
        IntPtr window = GetForegroundWindow();
        if (window == IntPtr.Zero) return "";
        GetWindowThreadProcessId(window, out uint pid);
        long now = Stopwatch.GetTimestamp();
        if (window == previous && pid == previousPid && now < expires) return found;
        previous = window;
        previousPid = pid;
        expires = now + Stopwatch.Frequency / 3;
        found = "";
        executable = null;
        checkedExecutable = false;
        if (pid == 0 || pid == Environment.ProcessId) return found;
        try
        {
            using var process = Process.GetProcessById((int)pid);
            found = process.ProcessName + ".exe";
        }
        catch (ArgumentException) { }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
        return found;
    }

    internal string Executable()
    {
        if (checkedExecutable || found.Length == 0) return executable;
        checkedExecutable = true;
        try
        {
            using var process = Process.GetProcessById((int)previousPid);
            executable = process.MainModule?.FileName;
        }
        catch (ArgumentException) { }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
        return executable;
    }
}
