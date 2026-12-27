using G7Pro.Extensions;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using G7Probe;

namespace G7Pro;

internal sealed record Telemetry(string Message, int Stage = 0, bool Running = false, bool Live = false,
    bool Fresh = false, double Angle = 0, byte Throttle = 0, byte Brake = 0, double InputRate = 0,
    double OutputRate = 0, string Game = "", string Foreground = "", long FrameAt = 0,
    bool Recenter = false, bool ResumePending = false, uint Buttons = 0,
    bool MotionReady = false, bool PadReady = false, bool Ambiguous = false,
    double? Preview = null, double OutputMs = -1, string CenterHint = null, int CenterEpoch = 0, string ExternalIssue = null,
    bool GripEnabled = false, double SentTurn = 0, DrivingReport PreviousDrive = null,
    bool MappedSteering=false,double? MappedPosition=null,double MappedDeadzone=0,int MappedCue=0,bool MappedCanArm=false,bool MappedArmed=false,MappedAttemptSummary MappedProgress=null)
{
    internal double DisplayAngle => Preview ?? Angle;
}

internal sealed record StopReport(bool Neutral, bool Service, bool Released, string Detail)
{
    internal bool Confirmed => Neutral && Service && Released;
    internal string Summary => $"回中并松开扳机　{(Neutral ? "已确认" : "待检查")}\n" +
        $"停止并清理服务　{(Service ? "已确认" : "待检查")}\n" +
        $"释放虚拟方向盘　{(Released ? "已完成" : "待检查")}";
}

internal sealed partial class Engine(InputReport inputReport = null, Action preflightFixture = null,
    Func<ChannelSetup,bool,(IMotionSource Motion,InputMixer Mixer)> channelsFixture = null, string diagnosticRoot = null)
{
    internal readonly RaceHub Race = new();
    private readonly ConcurrentQueue<string> requests = new();
    private CancellationTokenSource cancellation;
    private Task<StopReport> worker;
    private Task externalClosed = Task.CompletedTask;
    private Telemetry state = new("体感服务未启动。");
    private readonly DrivingHistory drivingHistory = new(Stopwatch.Frequency);
    private Routing routing = new([], true, "");
    internal Telemetry State => ProtectMappedView(Volatile.Read(ref state));
    internal bool Busy => worker is { IsCompleted: false };
    internal bool CleanupUnconfirmed => Volatile.Read(ref mappedCleanupUnconfirmed)!=0 || worker is { IsCompleted: true } last &&
        (!last.IsCompletedSuccessfully || !last.Result.Confirmed);
    internal bool ReleasingExternal => !Volatile.Read(ref externalClosed).IsCompleted;

    internal void SetRouting(Routing rules) => Volatile.Write(ref routing, rules);
    internal void Request(string command) { if (Busy) requests.Enqueue(command); }

    private readonly CenterMailbox remote = new();
    internal void RequestCenter(RemoteCenter press)
    {
        if (!Busy) { press.Cancel("stopped"); return; }
        remote.Submit(press);
    }

    internal void Start(bool wireless, ChannelSetup setup = null)
    {
        if (Busy) return;
        setup ??= ChannelSetup.Default;
        if(Volatile.Read(ref mappedCleanupUnconfirmed)!=0)
        {inputReport?.Block(InputReport.Route(setup),InputFault.Cleanup);Publish(new("北通实验上轮清理未确认。不要再次启动，请安全退出并检查设备。"));return;}
        if (ReleasingExternal)
        {
            inputReport?.Block(InputReport.Route(setup), InputFault.BusyClosing);
            Publish(new("外设仍在关闭。请稍等，确认设备释放后再启动。", PreviousDrive: drivingHistory.Previous));
            return;
        }
        if(setup.Steering==ChannelSetup.Kp40MappedMotion)setup=setup with{MappedEventEpoch=Interlocked.Read(ref mappedEventEpoch)};
        inputReport?.Begin(InputReport.Route(setup),setup.HomeInput);
        remote.Cancel();
        while (requests.TryDequeue(out _)) { }
        cancellation?.Dispose();
        cancellation = new CancellationTokenSource();
        CancellationToken token = cancellation.Token;
        Publish(new("正在准备体感服务…", Running: true, PreviousDrive: drivingHistory.Previous));
        worker = Task.Run(() =>
        {
            try { return Run(wireless, setup, token); }
            catch (Exception error)
            {
                inputReport?.Finish(InputPhase.ControlLock, InputReport.Classify(error, InputPhase.ControlLock));
                ControlTrace("control worker could not run", error);
                string message = Friendly(error);
                Publish(new(message, PreviousDrive: drivingHistory.Previous));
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

    private void ControlTrace(string stage, Exception error = null) => Diagnostics.Write(stage, error, diagnosticRoot);

    private void Publish(Telemetry snapshot) => Volatile.Write(ref state, snapshot);

    private StopReport Run(bool wireless, ChannelSetup setup, CancellationToken token)
    {
        using var exclusion = new Mutex(false, @"Global\OpenBot.G7ProWheelM1.Control");
        bool held;
        try { held = exclusion.WaitOne(0); }
        catch (AbandonedMutexException) { held = true; }
        if (!held)
        {
            inputReport?.Finish(InputPhase.ControlLock, InputFault.OtherInstance);
            Publish(new("请先退出已有的方向盘试跑版。", PreviousDrive: drivingHistory.Previous));
            return new(true, true, true, "");
        }

        if(setup.Steering==ChannelSetup.Kp40MappedMotion)
        {
            try{return RunMappedTrial(setup,token);}
            finally{exclusion.ReleaseMutex();}
        }
        VJoy output = null;
        IMotionSource motion = null;
        ExtensionBus external = null;
        string result = "";
        StopReport shutdown = null;
        var inputPhase = InputPhase.VJoyPreflight;
        var inputFault = InputFault.None;
        try
        {
            token.ThrowIfCancellationRequested();
            inputReport?.At(InputPhase.VJoyPreflight);
            ControlTrace("checking vJoy");
            if (preflightFixture != null) preflightFixture();
            else using (var probe = DesktopVJoy.Instance.Open(false)) { }
            inputReport?.CheckedVJoy();
            inputPhase = InputPhase.ChannelBinding;
            var (source, mixer) = channelsFixture?.Invoke(setup, wireless) ?? Channels.Create(setup, wireless, openCancellation: token);
            ControlTrace($"vJoy checked, binding inputs: steering={source.Name} pedals={mixer.Pedals.Name} buttons={mixer.Buttons.Name}");
            // G7 alone can acquire something during input binding. An earlier
            // pad error must not dispose an independently paired phone/external source.
            if (source is G7ProMotionSource) motion = source;
            external = mixer.Bus;
            external?.Open(token);
            mixer.Pedals.Open();
            mixer.Buttons.Open();
            if (source is G7ProMotionSource g7)
                inputReport?.G7Controls(g7.UsesAlternatePad ? (g7.AlternateProduct==0x1004?G7ControlsRoute.GameInput1004:G7ControlsRoute.GameInput109C) :
                    mixer.GripSlot >= 0 ? G7ControlsRoute.XInput : G7ControlsRoute.NotConfirmed);
            token.ThrowIfCancellationRequested();
            motion = source;
            inputPhase = InputPhase.MotionOpen;
            inputReport?.At(inputPhase);
            motion.Open(token);
            inputReport?.OpenedMotion();
            inputPhase = InputPhase.InputRunning;

            var phone = motion as PhoneInput;
            var absolute = source as AbsoluteSource;
            var session = new DriveSession(phone != null, absolute != null, setup.UsesPhoneControls);
            using var race = Race.Run(() => State, token, mixer.GripSlot);
            var foreground = new Foreground();
            Func<string> foregroundExecutable = foreground.Executable;
            var inputRate = new Rate();
            var outputRate = new Rate();
            string activeId = "", activeProcess = "";
            long checkAt = 0;
            bool previouslySent = false;
            bool reportedWrite = false;
            long lastControlTick = 0;
            bool wasFresh = false;
            Pad previousPad = default;
            double previousTurn = 0, outputMs = -1;
            GameProfile tuning = null;
            while (!token.IsCancellationRequested)
            {
                long now = Stopwatch.GetTimestamp();
                bool wasLive = output is not null;
                int priorCenter = session.CenterEpoch;
                DriveEnd? ended = null;
                if (wasLive && Frame.Seconds(now, lastControlTick) >= Steering.Timeout)
                {
                    Neutral(output);
                    session.Lost("方向盘输出中断，已回中。");
                    ended = DriveEnd.ControlStall;
                }
                lastControlTick = now;
                motion.Heartbeat(now);
                if (now >= checkAt)
                {
                    motion.Check();
                    checkAt = now + Stopwatch.Frequency / 5;
                }
                long padAt = Stopwatch.GetTimestamp();
                bool connected = mixer.Read(padAt, out var pad, out bool ambiguous);
                if (mixer.SelectedPadLost)
                {
                    inputPhase = InputPhase.InputRunning;
                    var interrupted = new UserIssue("所选手柄已断开或不能安全区分，底座已停止输出。请重新连接并选择手柄。");
                    interrupted.Data["Pad2Wheel.InputFault"] = InputFault.InputsPaused;
                    throw interrupted;
                }
                if (Race.Armed && mixer.GripSlot < 0) Race.Disarm();
                SteeringBatch samples = default;
                bool drained = motion.Drain(frame =>
                {
                    if (phone != null ? session.AcceptPhone(phone.Current) : absolute != null ? session.AcceptAbsolute(frame, absolute.Degrees) : session.Accept(frame, wasLive))
                    {
                        samples.Add(frame.At);
                        inputRate.Add();
                    }
                });
                bool newSample = samples.Count != 0;
                if (!drained)
                {
                    inputReport?.Pause(InputFault.MotionPaused);
                    ControlTrace(phone == null ? "motion overflow or buffer discontinuity" : "phone session changed, manual center required");
                    if (phone != null) session.PhoneInterrupted();
                    else session.Lost("体感数据积压，方向盘已回中。");
                }
                // A touch invalidation or normal new state can race the motion drain.
                // Re-read a changed, still-current lease before accepting a center request.
                bool touchFrameUnstable=false;
                if(setup.UsesPhoneControls)
                {
                    var lease=RefreshTouchSnapshot(phone,mixer,ref padAt,ref pad,ref connected,ref ambiguous);
                    if(lease==PhoneInput.ControlLease.Revoked) { connected=false;pad=default; }
                    touchFrameUnstable=lease==PhoneInput.ControlLease.Changed;
                }
                now = Stopwatch.GetTimestamp();
                if (external != null && !connected && session.Stage is 1 or 2 or 4)
                    session.Lost("外设不可用，已停止输出。请检查设备后重新启动。");
                bool fresh = session.UpdateInput(now, connected, ambiguous, pad, wasLive) && !touchFrameUnstable;
                if (wasLive && ended is null)
                {
                    if (!drained) ended = phone == null ? DriveEnd.Steering : DriveEnd.Phone;
                    else if (ambiguous) ended = DriveEnd.Ambiguous;
                    else if (!connected) ended = mixer.ExternalFailed ? DriveEnd.External : DriveEnd.Pad;
                    else if (!fresh || priorCenter != session.CenterEpoch)
                        ended = phone == null ? DriveEnd.Steering : DriveEnd.Phone;
                }
                if (fresh != wasFresh)
                {
                    if (!fresh) inputReport?.Pause(ambiguous || !connected ? InputFault.InputsPaused : InputFault.MotionPaused);
                    double age = session.Latest.At == 0 ? -1 : Frame.Seconds(now, session.Latest.At) * 1000;
                    ControlTrace($"input ready={fresh} motionAgeMs={age:F0} pad={connected} ambiguous={ambiguous} stage={session.Stage}");
                    wasFresh = fresh;
                }
                while (requests.TryDequeue(out string request))
                {
                    remote.Cancel();
                    if (request == "retry-external" && external != null && !connected)
                    {
                        session.Lost("正在重连外设。成功后请手动回中。");
                        external.Retry();
                    }
                    else if (request == "calibrate") session.StartCalibration(now, fresh);
                    else if (request == "cancel") session.CancelCalibration();
                    else if (request == "center")
                    {
                        if (!setup.UsesPhoneControls) session.Center(fresh,pad);
                        else if (!phone.WithCurrentControlsForCenter(padAt,()=>
                            session.Center(fresh&&session.IsFresh(Stopwatch.GetTimestamp()),pad)))
                            session.Center(false,pad);
                    }
                }
                if (!setup.UsesPhoneControls) remote.Process(session, now, fresh, pad);
                else if (!phone.WithCurrentControlsForCenter(padAt,()=>
                {
                    long centerAt=Stopwatch.GetTimestamp();
                    remote.Process(session,centerAt,fresh&&session.IsFresh(centerAt),pad);
                }))
                    remote.Process(session,Stopwatch.GetTimestamp(),false,default);
                session.CheckCalibration(now);

                string name = foreground.Current();
                var rules = Volatile.Read(ref routing);
                var profile = rules.Match(name, foregroundExecutable);
                string nextId = profile?.Id ?? "";
                if (Routing.TargetChanged(activeId,activeProcess,nextId,name))
                {
                    Neutral(output);
                    session.ResetGate();
                    external?.Reset();
                    previouslySent = false;
                    activeId = nextId; activeProcess=profile==null?"":name;
                    if(profile is not null)
                    {
                        inputReport?.MatchedGame(profile.Id,profile.Platform);
                        reportedWrite = false;
                    }
                    ended ??= DriveEnd.Foreground;
                }
                // Tuning changes may be previewed immediately but must not step the
                // virtual wheel while negotiating a turn or holding a control.
                tuning = GameProfile.ForOutput(tuning, profile, session.Angle, pad, fresh);
                // Capture the gate AFTER any foreground/center reset, BEFORE
                // MaySend can open it with the earlier zero snapshot.
                bool gateAlreadyOpen=session.OutputGateActive;
                bool live = !touchFrameUnstable && profile is not null && (external == null || previouslySent || pad.Buttons == 0) && session.MaySend(fresh, pad);
                bool wrote = false;
                long observedAt = now;
                if (external != null && !fresh) external.Reset();
                if (live && output is null)
                {
                    inputPhase = InputPhase.VJoyAcquire;
                    ControlTrace("acquiring vJoy device");
                    output = DesktopVJoy.Instance.Open(true);
                    ControlTrace("vJoy device acquired");
                    if(setup.UsesPhoneControls)
                    {
                        string currentName=foreground.Current();
                        var currentProfile=Volatile.Read(ref routing).Match(currentName,foregroundExecutable);
                        if(Routing.TargetChanged(nextId,name,currentProfile?.Id??"",currentName))
                        {
                            live=false;session.ResetGate();ended??=DriveEnd.Foreground;
                        }
                    }
                }
                // vJoy.Open/foreground work can block. Never send a previously
                // sampled nonzero touch state across a revoke/timeout or update.
                // No PhoneInput lock is held across native driver operations.
                if(live && setup.UsesPhoneControls)
                {
                    long beforeCheck=padAt;
                    var lease=RefreshTouchSnapshot(phone,mixer,ref padAt,ref pad,ref connected,ref ambiguous);
                    long checkedAt=Stopwatch.GetTimestamp();
                    if(lease==PhoneInput.ControlLease.Revoked || !connected || ambiguous || !session.IsFresh(checkedAt))
                    {
                        session.PhoneInterrupted();
                        fresh=false;pad=default;live=false;ended??=DriveEnd.Phone;
                    }
                    else if(lease==PhoneInput.ControlLease.Changed)
                    {
                        // Another legitimate input update won the bounded retry.
                        // Neutralize this frame instead of forwarding an older press.
                        // A persistent authenticated stream can recover next tick.
                        session.RecheckGateAfterTouchChange(wasLive,gateAlreadyOpen,priorCenter);
                        pad=default;fresh=false;live=false;
                    }
                    else if(padAt!=beforeCheck)
                    {
                        // If the gate was just opened on an old zero snapshot,
                        // the newer pressed state must not inherit that permission.
                        session.RecheckGateAfterTouchChange(wasLive,gateAlreadyOpen,priorCenter);
                        fresh=session.UpdateInput(checkedAt,connected,ambiguous,pad,wasLive);
                        live=profile is not null&&(external==null||previouslySent||pad.Buttons==0)&&session.MaySend(fresh,pad);
                    }
                }
                if (!live)
                {
                    if (output is not null)
                    {
                        Neutral(output);
                        output.Dispose();
                        output = null;
                        ControlTrace("vJoy device released");
                    }
                    previouslySent = false;
                    outputMs = -1;
                }
                else
                {
                    double turn = tuning.Output(session.Angle, setup.PhoneHandheld);
                    if (!previouslySent || newSample || turn != previousTurn ||
                        pad.Brake != previousPad.Brake || pad.Throttle != previousPad.Throttle || pad.Buttons != previousPad.Buttons)
                    {
                        inputPhase = InputPhase.VJoyOutput;
                        output.Send(turn, pad);
                        if(!reportedWrite)
                        {
                            inputReport?.WroteGameOutput();
                            reportedWrite = true;
                        }
                        observedAt = Stopwatch.GetTimestamp();
                        wrote = true;
                        if (newSample) outputMs = Frame.Seconds(observedAt, session.Latest.At) * 1000;
                        outputRate.Add();
                        previousPad = pad;
                        previousTurn = turn;
                        previouslySent = true;
                    }
                }
                inputPhase = InputPhase.InputRunning;
                // The report observes the existing gate and completed writes, never controls them.
                // Close the old segment even when another eligible game starts in this cycle.
                if (priorCenter != session.CenterEpoch) ended ??= DriveEnd.Gate;
                drivingHistory.Cycle(now, observedAt, profile?.Name, motion.Name, samples, live, wrote, ended);
                double inputHz = inputRate.Measure(now);
                double outputHz = outputRate.Measure(now);
                Publish(new Telemetry(session.Message, session.Stage, true, live, fresh, session.Angle,
                    pad.Throttle, pad.Brake, session.IsFresh(now) ? inputHz : 0, live ? outputHz : 0, nextId, name, session.Latest.At,
                    session.Recenter, session.ResumePending, pad.Buttons, session.IsFresh(now), connected && !ambiguous, ambiguous,
                    session.IsFresh(now) ? session.Preview : null, outputMs, session.CenterGate(fresh, pad), session.CenterEpoch,
                    external?.Problem, rules.WantsGrip(profile), live ? previousTurn : 0, drivingHistory.Previous));
                if (phone != null) phone.WaitForUpdate();
                else token.WaitHandle.WaitOne(2);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            inputFault = InputReport.Classify(error, inputPhase);
            if (inputFault == InputFault.VJoyWrite) inputPhase = InputPhase.VJoyOutput;
            ControlTrace("control stopped after error", error);
            result = Friendly(error);
        }
        finally
        {
            long endedAt = Stopwatch.GetTimestamp();
            remote.Cancel("stopped");
            shutdown = Shutdown(
                () => output?.Neutral() ?? true,
                () => motion?.Dispose(),
                () => output?.Dispose(), result);
            // Confirm external I/O has released only AFTER the safety shutdown above.
            // Keep track of a timed-out close so a new run cannot race the same port.
            if (external != null)
            {
                try
                {
                    Task closing = external.CloseAsync();
                    Volatile.Write(ref externalClosed, closing);
                    closing.WaitAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult();
                }
                catch (Exception error)
                {
                    ControlTrace("external handle close not confirmed", error);
                    shutdown = shutdown with { Released = false, Detail = Join(shutdown.Detail, "外设连接尚未确认关闭。请检查设备。") };
                }
            }
            exclusion.ReleaseMutex();
            drivingHistory.End(endedAt, result.Length == 0 ? DriveEnd.Stopped : DriveEnd.Error);
            ControlTrace($"control stopped neutral={shutdown.Neutral} service={shutdown.Service} released={shutdown.Released}");
            if (inputFault != InputFault.None) inputReport?.Finish(inputPhase, inputFault);
            else inputReport?.Finish(InputPhase.Shutdown,
                shutdown.Neutral && shutdown.Service && shutdown.Released && shutdown.Detail.Length == 0 ? InputFault.None : InputFault.Cleanup);
        }
        Publish(new(shutdown.Detail.Length == 0 ? "体感服务已停止。" : shutdown.Detail, PreviousDrive: drivingHistory.Previous));
        return shutdown;
    }

    // Use the exact raw touch state cached by BOTH mixer readers. Normal
    // touch changes get one retry; a revoked session may never borrow a
    // newly connected zero snapshot to extend the previous output lease.
    private static PhoneInput.ControlLease RefreshTouchSnapshot(PhoneInput phone,InputMixer mixer,
        ref long readAt,ref Pad pad,ref bool connected,ref bool ambiguous)
    {
        long now=Stopwatch.GetTimestamp();
        var lease=phone.CheckControls(readAt);
        if(lease!=PhoneInput.ControlLease.Changed)return lease;
        readAt=Math.Max(readAt+1,now);
        connected=mixer.Read(readAt,out pad,out ambiguous);
        return phone.CheckControls(readAt);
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
    private readonly PhoneWheel phoneWheel;
    private readonly bool absolute;
    private readonly bool strictPhoneControls;
    private double absoluteAngle;
    internal DriveSession(bool usePhone = false, bool useAbsolute = false, bool usePhoneControls = false)
    {
        strictPhoneControls = usePhone && usePhoneControls;
        if (useAbsolute)
        {
            absolute = true;
            Stage = 3;
            Recenter = true;
            Message = "外设绝对轴：摆正至中心 ±3°、松开输入后回中。";
            return;
        }
        if (!usePhone) return;
        phoneWheel = new PhoneWheel();
        Stage = 3;
        Recenter = true;
        Message = strictPhoneControls ? "等待手机。连接后请摆正停稳，松开全部触控再回中。" : "等待手机。连接后请摆正停稳，松开扳机并回中。";
    }
    internal double Angle => absolute ? Stage == 4 ? absoluteAngle : 0 : phoneWheel?.Angle ?? (steering?.Centered == true ? steering.Angle : 0);
    // Presentation-only: preview the phone while the output gate still requires manual center.
    internal double? Preview => absolute && Stage != 4 ? absoluteAngle : phoneWheel is { Centered: false } && Latest.At != 0 ? phoneWheel.Preview : null;
    internal bool AcceptAbsolute(Frame frame, double degrees)
    {
        if (!absolute || frame.At <= Latest.At || !double.IsFinite(degrees)) return false;
        if (Latest.At != 0 && Frame.Seconds(frame.At, Latest.At) >= .20) Lost("外设转角中断，请重新回中。");
        Latest = frame;
        absoluteAngle = degrees;
        return true;
    }
    internal bool AcceptPhone(PhoneSample sample)
    {
        if (phoneWheel == null || !sample.Valid || sample.At <= Latest.At) return false;
        if (Latest.At != 0 && (phoneWheel.ChangedStream(sample) ||
            Frame.Seconds(sample.At, Latest.At) >= Steering.Timeout)) PhoneInterrupted();
        Latest = sample.Frame;
        phoneWheel.Update(sample);
        return true;
    }
    internal void PhoneInterrupted()
    {
        Latest = default;
        Lost("手机数据中断，输出已归零。恢复后需手动回中。");
    }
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
        if (absolute) { Lost("外设转角中断，请重新回中。"); return; }
        if (phoneWheel != null)
        {
            Lost("手机数据超时，方向盘已回中。请重新摆正并回中。");
            return;
        }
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
        if (strictPhoneControls && (!connected || ambiguous))
        {
            // A lost touch channel must not auto-resume through the physical-pad
            // short-pause path. All axes/keys neutral, new manual center required.
            if (Stage == 4) Lost("手机触控数据中断，输出已归零。恢复后请松开触控并手动回中。");
            return false;
        }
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
        return motion && connected && !ambiguous;
    }

    private static bool InputsReleased(Pad pad) => pad.Throttle <= 3 && pad.Brake <= 3 && pad.Buttons == 0;
    private static bool TouchReleased(Pad pad) => pad.Throttle == 0 && pad.Brake == 0 && pad.Buttons == 0;

    internal bool MaySend(bool fresh, Pad pad) => gate.Check(Stage == 4 && (absolute || (phoneWheel?.Centered ?? steering?.Centered) == true) && !ResumePending,
        fresh && (!strictPhoneControls || gate.Active || TouchReleased(pad)), fresh ? 0 : Steering.Timeout, pad.Throttle, pad.Brake);

    internal bool OutputGateActive => gate.Active;
    internal void RecheckGateAfterTouchChange(bool wasLive,bool gateAlreadyOpen,int priorCenter)
    {
        // A prior live output on a different whitelisted target does not
        // authorize this target's subsequently changed touch state.
        if(!wasLive || !gateAlreadyOpen || priorCenter!=CenterEpoch) gate.Reset();
    }
    internal void ResetGate() => gate.Reset();

    internal void StartCalibration(long now, bool fresh)
    {
        if (absolute || phoneWheel != null) return;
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

    internal int CenterEpoch { get; private set; }
    internal double? PhoneAngle => phoneWheel?.RawAngle;
    internal string CenterGate(bool fresh, Pad pad)
    {
        if (!fresh) return "input";
        if (Stage < 3) return "calibrate";
        if (strictPhoneControls && !TouchReleased(pad) || pad.Throttle > 3 || pad.Brake > 3 || phoneWheel != null && pad.Buttons != 0) return "release";
        if (absolute && (Math.Abs(absoluteAngle) > 3 || !InputsReleased(pad))) return "release";
        if (phoneWheel is { Mounted: false }) return "mount";
        return phoneWheel is { Stable: false } ? "moving" : "ready";
    }

    internal bool Center(bool fresh, Pad pad)
    {
        if (absolute)
        {
            if (!fresh || !InputsReleased(pad) || Math.Abs(absoluteAngle) > 3)
            { Message = "请摆正绝对轴至中心 ±3° 并松开输入。"; return false; }
        }
        else if (phoneWheel != null)
        {
            if (!fresh || !InputsReleased(pad) || strictPhoneControls && !TouchReleased(pad) || !phoneWheel.Center())
            { Message = "请将手机屏幕朝向自己，摆正静止半秒，松开扳机和按键再回中。"; return false; }
        }
        else if (!fresh || steering is null || pad.Throttle > 3 || pad.Brake > 3 || !steering.Center(Latest))
        { if (!Recenter) Message = "请先完成校准，再停稳并松开两个扳机。"; return false; }
        CenterEpoch++;
        Stage = 4;
        Recenter = ResumePending = waitingForMotionCenter = false;
        gate.Reset();
        Message = "已回中。白名单游戏进入前台时启用方向盘。";
        return true;
    }

    internal void Lost(string message)
    {
        if (Stage == 0) return;
        CenterEpoch++;
        steering?.Invalidate();
        phoneWheel?.Invalidate();
        Stage = !absolute && steering is null && phoneWheel is null ? 0 : 3;
        Recenter = Stage == 3;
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
