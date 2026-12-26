using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices;
using G7Probe;
using System.Net;
using System.Net.Sockets;
using System.IO;
using System.Text;

namespace G7Pro;

// One worker owns FH4 Data Out. The control loop and the phone never wait on it.
internal sealed record RaceStatus(string State, int? Kmh = null, int? Rpm = null, int? Limit = null, int? Gear = null);
// A dedicated background writer, three bounded overwrite-free slots, no
// Diagnostics.Write/Sync or ThreadPool work. Only anonymous fixed-size
// summary lines can be queued; a slow disk may discard a summary, never
// stall the control trace, UDP receiver or either WSS loop.
internal static class PhoneHapticTrace
{
    internal const string FileName = "phone-haptics-summary.txt";
    private const int MaxBytes = 128 * 1024;
    private static readonly string[] Pending = new string[3];
    private static readonly AutoResetEvent Wake = new(false);
    private static int started;
    internal static void Write(int lane, string text)
    {
        if (text == null || text.Length > 384 || text.Contains('\r') || text.Contains('\n') ||
            Interlocked.CompareExchange(ref Pending[lane], text, null) != null) return;
        if (Interlocked.CompareExchange(ref started, 1, 0) == 0)
        {
            try
            {
                var worker = new Thread(Work) { IsBackground = true, Name = "Pad2Wheel phone haptic summary" };
                worker.Start();
            }
            catch
            {
                Volatile.Write(ref started, 0);
                Interlocked.Exchange(ref Pending[lane], null);
                return;
            }
        }
        Wake.Set();
    }
    private static void Work()
    {
        while (true)
        {
            Wake.WaitOne();
            for (int lane = 0; lane < Pending.Length; lane++)
            {
                var text = Interlocked.Exchange(ref Pending[lane], null);
                if (text == null) continue;
                try
                {
                    // Same local directory, separate file and independent I/O.
                    string folder = Diagnostics.Root;
                    Directory.CreateDirectory(folder);
                    string path = Path.Combine(folder, FileName);
                    string line = $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff zzz} PID={Environment.ProcessId} {text}" + Environment.NewLine;
                    if (File.Exists(path) && new FileInfo(path).Length + Encoding.UTF8.GetByteCount(line) > MaxBytes)
                        File.Move(path, path + ".previous", overwrite: true);
                    File.AppendAllText(path, line);
                }
                catch { } // diagnostics are optional, never part of control
            }
        }
    }
}

internal readonly record struct RacePacket(uint Timestamp, RaceStatus Status, float Speed = 0, float Slip = 0)
{
    internal static bool TryRead(ReadOnlySpan<byte> data, out RacePacket value)
    {
        value = default;
        // Same Horizon-specific lengths and offsets as FH4-震动试验-Xbox/Trial.cs.
        // RPM uses the common Data Out header. Do not treat other layouts as Horizon 4.
        if (data.Length is not (323 or 324)) return false;
        int driving = BinaryPrimitives.ReadInt32LittleEndian(data);
        uint timestamp = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
        if (driving == 0) { value = new(timestamp, new("paused")); return true; }
        if (driving != 1) return false;
        float limit = BinaryPrimitives.ReadSingleLittleEndian(data[8..]);
        float rpm = BinaryPrimitives.ReadSingleLittleEndian(data[16..]);
        float speed = BinaryPrimitives.ReadSingleLittleEndian(data[256..]);
        int gear = data[319];
        if (!float.IsFinite(speed) || speed is < 0 or > 180 || gear > 11 ||
            !float.IsFinite(limit) || limit is < 1 or > 50000 ||
            !float.IsFinite(rpm) || rpm is < 0 or > 50000 || rpm > limit * 1.3f) return false;
        float slip = 0;
        for (int offset = 180; offset < 196; offset += 4)
        {
            float wheel = Math.Abs(BinaryPrimitives.ReadSingleLittleEndian(data[offset..]));
            if (!float.IsFinite(wheel) || wheel > 200) return false;
            slip = Math.Max(slip, wheel);
        }
        value = new(timestamp, new RaceStatus("live", (int)Math.Round(speed * 3.6),
            (int)Math.Round(rpm), (int)Math.Round(limit), gear), speed, slip);
        return true;
    }
}

// Shared by the optional dashboard and independently selected grip feedback.
// Busy or malformed telemetry is never a reason to interrupt steering.
internal sealed class RaceFeed(int port = RaceFeed.Port) : IDisposable
{
    internal const int Port = 31364;
    private readonly byte[] buffer = new byte[1024];
    private Socket receiver;
    private static readonly RaceStatus Waiting = new("waiting");
    private RaceStatus current = Waiting;
    private long receivedAt, lastPoll, retryAfter;
    private uint? timestamp;
    internal long Epoch { get; private set; }
    // Diagnostic totals only; never store a packet, vehicle identity or address.
    internal long Received { get; private set; }
    internal long Accepted { get; private set; }
    internal long Paused { get; private set; }
    internal long Rejected { get; private set; }
    internal long Duplicate { get; private set; }
    internal long Overflow { get; private set; }
    internal RacePacket? Latest { get; private set; }
    internal IPEndPoint Endpoint => receiver?.LocalEndPoint as IPEndPoint;
    // Only the existing UDP worker calls this; stale/replayed packets never
    // extend receivedAt. Phone effects have their own stricter age.
    internal bool TryLatest(long now, out RacePacket frame)
    {
        frame = default;
        if (Latest is not { } packet || now < receivedAt || now - receivedAt >= Stopwatch.Frequency / 5) return false;
        frame = packet;
        return true;
    }
    private static bool Expired(long now, long before) => now - before >= Stopwatch.Frequency / 4;
    internal RaceStatus Poll(Telemetry view, bool enabled, long now)
    {
        if (!enabled || !view.Running || view.Game != "fh4" ||
            !string.Equals(view.Foreground, "ForzaHorizon4.exe", StringComparison.OrdinalIgnoreCase))
        {
            Dispose();
            return enabled ? Waiting : new("off");
        }
        if (now < retryAfter) return new("busy");
        try
        {
            if (receiver != null && Expired(now, lastPoll)) Dispose(); // never drain a suspended application's backlog
            if (receiver == null)
            {
                receiver = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                receiver.ExclusiveAddressUse = true;
                receiver.Blocking = false;
                receiver.Bind(new IPEndPoint(IPAddress.Loopback, port));
            }
            lastPoll = now;
            int count = 0;
            while (receiver.Poll(0, SelectMode.SelectRead))
            {
                if (++count > 24) { Overflow++; Dispose(); return new("stale"); }
                int size = receiver.Receive(buffer);
                Received++;
                if (!RacePacket.TryRead(buffer.AsSpan(0, size), out var packet)) { Rejected++; continue; }
                if (packet.Status.State == "paused")
                {
                    Paused++;
                    if (Latest.HasValue) Epoch++;
                    Latest = null;
                    current = packet.Status;
                    timestamp = packet.Timestamp;
                    receivedAt = now;
                    continue;
                }
                // A replay does not extend freshness. Signed deltas allow uint wrap.
                if (timestamp is { } prior && unchecked((int)(packet.Timestamp - prior)) <= 0) { Duplicate++; continue; }
                Accepted++;
                Latest = packet;
                current = packet.Status;
                timestamp = packet.Timestamp;
                receivedAt = now;
            }
            if (timestamp.HasValue && Expired(now, receivedAt))
            {
                Latest = null;
                current = new("stale");
                if (now - receivedAt >= 2 * Stopwatch.Frequency) Dispose(); // allow a restarted game clock
            }
            return current;
        }
        catch (Exception e) when (e is SocketException or InvalidOperationException or NotSupportedException)
        {
            Dispose();
            retryAfter = now + 3 * Stopwatch.Frequency;
            return new("busy");
        }
    }
    public void Dispose()
    {
        if (receiver != null || timestamp.HasValue) Epoch++;
        receiver?.Dispose();
        receiver = null;
        timestamp = null;
        Latest = null;
        retryAfter = receivedAt = lastPoll = 0;
        current = Waiting;
    }
}

// Adapted from m1-wheel/FH4-震动试验-Xbox/Trial.cs. Clock unit: milliseconds.
internal sealed class RumbleEffects
{
    private readonly Action<double, double> send;
    private readonly Action<string> eventRaised;
    private bool hadData, slipping, pulsing;
    private long latest, pulseEnd, nextSlip, nextShift;
    private uint previousTimestamp;
    private int previousGear;
    internal int Shifts { get; private set; }
    internal int Slips { get; private set; }
    internal long Suppressed { get; private set; }

    internal RumbleEffects(Action<double, double> send, Action<string> eventRaised = null)
    { this.send = send; this.eventRaised = eventRaised; }

    // Phone only: when a subscription becomes eligible, observe the current
    // game state without replaying its already-active slip or shift.
    internal void Prime(RacePacket frame, long now)
    {
        Reset();
        if (frame.Status.State != "live") return;
        previousTimestamp = frame.Timestamp;
        previousGear = frame.Status.Gear.Value;
        latest = now;
        hadData = true;
        slipping = frame.Slip >= 0.95f;
    }

    internal void Feed(RacePacket frame, long now)
    {
        if (frame.Status.State != "live") { Reset(); return; }
        Tick(now);
        if (hadData && unchecked((int)(frame.Timestamp - previousTimestamp)) <= 0) return;

        bool shift = hadData && previousGear > 0 && previousGear < 11
            && frame.Status.Gear.Value > 0 && frame.Status.Gear.Value < 11 && frame.Status.Gear.Value != previousGear;
        previousTimestamp = frame.Timestamp;
        previousGear = frame.Status.Gear.Value;
        latest = now;
        hadData = true;
        bool slipCandidate = !slipping && frame.Slip > 1.15f;
        if (frame.Speed < 3) { if (shift || slipCandidate) Suppressed++; StopPulse(); slipping = false; return; }

        if (frame.Slip < 0.95f) slipping = false;
        if (shift && now >= nextShift)
        {
            nextShift = now + 200;
            Pulse(now, 0.16, 0, 90);
            Shifts++;
            eventRaised?.Invoke("shift");
        }
        else if (!pulsing && !slipping && now >= nextSlip && frame.Slip > 1.15f)
        {
            slipping = true;
            nextSlip = now + 450;
            Pulse(now, 0.20, 0, 120);
            Slips++;
            eventRaised?.Invoke("slip");
        }
        else if (shift || slipCandidate) Suppressed++;
    }

    internal void Tick(long now)
    {
        if (hadData && now - latest >= 200) Reset();
        else if (pulsing && now >= pulseEnd) StopPulse();
    }

    internal void Reset()
    {
        hadData = false;
        slipping = false;
        StopPulse();
    }

    private void Pulse(long now, double left, double right, int duration)
    {
        pulsing = true;
        pulseEnd = now + duration;
        send(left, right);
    }

    private void StopPulse()
    {
        if (!pulsing) return;
        send(0, 0);
        pulsing = false;
    }
}

// One latest, ephemeral event. Sequence and subscription generation never
// belong to the IMU/touch input protocol. No queue or replay.
internal sealed record PhoneHapticEvent(long Generation, long Sequence, string Kind, long At);
internal sealed record PhoneHapticReportScope(long Request, long Owner, long Generation);
internal readonly record struct PhoneHapticStatus(bool Ready, PhoneHapticEvent Event, int AgeMs, bool Revoked = false, bool Resumable = false);

// The physical target must match the slot already bound by the input mixer.
internal sealed class RaceHub(int port = RaceFeed.Port, Func<int> soleSlot = null, Func<uint,ushort,uint> motor = null,
    Func<int,string> identify = null)
{
    private int CurrentSlot() => soleSlot?.Invoke() ?? Pad.Single(Pad.ReadSlot, out _);
    private volatile IPEndPoint endpoint;
    internal IPEndPoint Endpoint => endpoint;
    private volatile RaceStatus status = new("waiting");
    private volatile int slot = -1;
    private int subscribers, hapticSubscribers;
    private long hapticGeneration, hapticReadyGeneration, hapticRevokedGeneration, hapticSequence;
    private readonly object hapticClaimGate = new();
    private long hapticOwnerCounter, hapticNewestOwner, hapticGenerationCounter;
    // A previous socket's producer may drain after a newer socket pairs.
    // It may neither reclaim nor revoke the newer explicit subscription.
    private long ClaimHaptic(long owner)
    {
        lock (hapticClaimGate)
        {
            if (owner < hapticNewestOwner) return 0;
            Volatile.Write(ref hapticNewestOwner, owner);
            var gen = ++hapticGenerationCounter;
            Volatile.Write(ref hapticGeneration, gen);
            return gen;
        }
    }
    private void ReleaseHaptic(long owner, long generation)
    {
        lock (hapticClaimGate)
        {
            if (owner == hapticNewestOwner && generation == Volatile.Read(ref hapticGeneration))
                Volatile.Write(ref hapticGeneration, 0);
        }
    }
    // Immutable scope handed across threads; no read of mutable Demand
    // from the receive loop, and no acceptance based on its last status alone.
    internal bool IsCurrentReportScope(PhoneHapticReportScope scope)
    {
        if (scope == null || scope.Generation == 0) return false;
        long current = Volatile.Read(ref hapticGeneration);
        return scope.Generation == current && scope.Owner == Volatile.Read(ref hapticNewestOwner) &&
            current != Volatile.Read(ref hapticRevokedGeneration) &&
            current == Volatile.Read(ref hapticGeneration);
    }
    private volatile PhoneHapticEvent latestHaptic;
    internal bool Armed => slot >= 0;
    private string Identify(int index) => (identify ?? GripTarget.Signature)(index);
    internal void Disarm() => slot = -1;
    internal Demand Dashboard() => new(this);
    internal sealed class Demand(RaceHub hub) : IDisposable
    {
        private readonly long owner = Interlocked.Increment(ref hub.hapticOwnerCounter);
        private bool subscribed, haptics;
        private long request, generation;
        private PhoneHapticReportScope reportScope;
        internal RaceStatus Read(bool enabled, bool phoneHaptics = false, long hapticRequest = 0)
        {
            bool demand = enabled || phoneHaptics;
            if (subscribed != demand)
            {
                subscribed = demand;
                Interlocked.Add(ref hub.subscribers, demand ? 1 : -1);
            }
            if (haptics != phoneHaptics || phoneHaptics && request != hapticRequest)
            {
                if (haptics != phoneHaptics)
                    Interlocked.Add(ref hub.hapticSubscribers, phoneHaptics ? 1 : -1);
                request = hapticRequest;
                haptics = phoneHaptics;
                if (phoneHaptics)
                {
                    generation = hub.ClaimHaptic(owner);
                    reportScope = generation == 0 ? null : new(request, owner, generation);
                }
                else { hub.ReleaseHaptic(owner, generation); generation = 0; reportScope = null; }
            }
            return enabled ? hub.status : null;
        }
        internal string HapticSource => haptics ? hub.status.State : "off";
        internal PhoneHapticReportScope HapticReport => hub.IsCurrentReportScope(reportScope) ? reportScope : null;
        internal PhoneHapticStatus Haptics(Telemetry view, long now)
        {
            if (!haptics) return default;
            if (generation == 0 || generation != Volatile.Read(ref hub.hapticGeneration)) return new(false, null, 0, true);
            if (generation == Volatile.Read(ref hub.hapticRevokedGeneration)) return new(false, null, 0, true, true);
            if (generation != Volatile.Read(ref hub.hapticReadyGeneration) || !PhoneHapticSafe(view, now)) return default;
            var evt = hub.latestHaptic;
            if (evt == null || evt.Generation != generation || now < evt.At ||
                now - evt.At >= Stopwatch.Frequency / 10) return new(true, null, 0);
            return new(true, evt, (int)((now - evt.At) * 1000.0 / Stopwatch.Frequency));
        }
        public void Dispose() => Read(false);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Motors { public ushort Left, Right; }
    [DllImport("xinput1_4.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint XInputSetState(uint index, ref Motors motors);

    internal static bool Safe(Telemetry view, long now) => view.Running && view.Live && view.Fresh &&
        view.Stage == 4 && !view.Ambiguous && view.PadReady && GripTarget.Eligible(view) &&
        view.FrameAt > 0 && Frame.Seconds(now, view.FrameAt) is >= 0 and < 0.20;

    // No physical XInput slot or motor preference is required. The phone
    // still requires actual live output, fresh input and the existing FH4
    // whitelist/foreground. This is not another source of game rumble.
    internal static bool PhoneHapticSafe(Telemetry view, long now) =>
        view.Running && view.Live && view.Fresh && view.Stage == 4 && !view.Ambiguous &&
        view.PadReady && !view.Recenter && !view.ResumePending && view.Game == "fh4" &&
        string.Equals(view.Foreground, "ForzaHorizon4.exe", StringComparison.OrdinalIgnoreCase) &&
        view.FrameAt > 0 && Frame.Seconds(now, view.FrameAt) is >= 0 and < 0.20;

    internal IDisposable Run(Func<Telemetry> read, CancellationToken token, int boundSlot)
    {
        slot = boundSlot is >= 0 and <= 3 ? boundSlot : -1;
        return new Worker(this, read, token);
    }
    private sealed class Worker : IDisposable
    {
        private readonly CancellationTokenSource stop;
        private readonly Task task;
        internal Worker(RaceHub hub, Func<Telemetry> read, CancellationToken token)
        {
            stop = CancellationTokenSource.CreateLinkedTokenSource(token);
            task = Task.Factory.StartNew(() => hub.Loop(read, stop.Token), CancellationToken.None,
                TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }
        public void Dispose()
        {
            stop.Cancel();
            task.GetAwaiter().GetResult();
            stop.Dispose();
        }
    }

    private void Loop(Func<Telemetry> read, CancellationToken token)
    {
        using var receiver = new RaceFeed(port);
        int active = -1;
        uint? observed = null;
        string signature = null;
        var effects = new RumbleEffects((left, right) =>
        {
            if (left > 0 && (active < 0 || active != slot || token.IsCancellationRequested ||
                signature == null || CurrentSlot() != active || Identify(active) != signature ||
                !Safe(read(), Stopwatch.GetTimestamp())))
                throw new InvalidOperationException("手柄或游戏状态已改变。");
            if (active < 0) return;
            var motors = new Motors { Left = (ushort)Math.Round(Math.Clamp(left, 0, .20) * ushort.MaxValue) };
            uint result = motor?.Invoke((uint)active, motors.Left) ?? XInputSetState((uint)active, ref motors);
            if (result != 0 && !(left == 0 && result == 1167)) throw new InvalidOperationException("XInput " + result);
        });
        // A separate detector reuses the proven FH4 thresholds and time
        // logic, but can never call XInputSetState. The first fresh packet
        // primes the current gear/slip; no previous events are delivered.
        long phoneGeneration = 0;
        bool phonePrimed = false;
        uint? phoneObserved = null;
        long phoneFeedEpoch = -1, phoneLastAt = 0;
        var phoneEffects = new RumbleEffects((_, _) => { }, kind =>
        {
            latestHaptic = new(phoneGeneration, Interlocked.Increment(ref hapticSequence), kind, Stopwatch.GetTimestamp());
        });
        void StopPhone(bool revoke = false)
        {
            if (revoke && phonePrimed && phoneGeneration > 0)
                Volatile.Write(ref hapticRevokedGeneration, phoneGeneration);
            phonePrimed = false;
            phoneObserved = null;
            phoneFeedEpoch = -1; phoneLastAt = 0;
            phoneEffects.Reset();
            latestHaptic = null;
            Volatile.Write(ref hapticReadyGeneration, 0);
        }
        long hapticLogAt = 0;
        try
        {
            while (!token.IsCancellationRequested)
            {
                var view = read();
                long now = Stopwatch.GetTimestamp();
                try
                {
                    int requested = GripTarget.Eligible(view) ? slot : -1;
                    if (active != requested) { effects.Reset(); active = requested; }
                    if (slot >= 0 && (view.Ambiguous || active >= 0 && CurrentSlot() != slot))
                    {
                        effects.Reset();
                        Disarm();
                        active = -1;
                    }
                    if (active >= 0 && signature == null && (signature = Identify(active)) == null)
                    {
                        effects.Reset();
                        Disarm();
                        Diagnostics.Write("grip: no unique physical XInput vibration target");
                        active = -1;
                    }
                    status = receiver.Poll(view, active >= 0 || Volatile.Read(ref subscribers) > 0, now);
                    long generation = Volatile.Read(ref hapticGeneration);
                    if (phoneGeneration != generation) { StopPhone(); phoneGeneration = generation; }
                    if (generation == 0 || Volatile.Read(ref hapticSubscribers) == 0) StopPhone();
                    else if (phoneGeneration == Volatile.Read(ref hapticRevokedGeneration)) StopPhone();
                    else if (!PhoneHapticSafe(view, now) || !receiver.TryLatest(now, out var phonePacket)) StopPhone(true);
                    else if (phonePrimed && (phoneFeedEpoch != receiver.Epoch ||
                        phoneObserved != phonePacket.Timestamp && Environment.TickCount64 - phoneLastAt >= 200))
                        StopPhone(true);
                    else if (!phonePrimed)
                    {
                        latestHaptic = null;
                        phoneEffects.Prime(phonePacket, Environment.TickCount64);
                        phoneObserved = phonePacket.Timestamp;
                        phoneFeedEpoch = receiver.Epoch; phoneLastAt = Environment.TickCount64;
                        phonePrimed = true;
                        Volatile.Write(ref hapticReadyGeneration, generation);
                    }
                    else
                    {
                        if (phoneObserved != phonePacket.Timestamp)
                        {
                            phoneLastAt = Environment.TickCount64;
                            phoneEffects.Feed(phonePacket, phoneLastAt);
                            phoneObserved = phonePacket.Timestamp;
                        }
                    }
                    if (Volatile.Read(ref hapticSubscribers) > 0 &&
                        (hapticLogAt == 0 || Frame.Seconds(now, hapticLogAt) >= 5))
                    {
                        hapticLogAt = now;
                        PhoneHapticTrace.Write(0, $"FH4 phone haptics udp received={receiver.Received} accepted={receiver.Accepted} paused={receiver.Paused} " +
                            $"rejected={receiver.Rejected} duplicate={receiver.Duplicate} overflow={receiver.Overflow} " +
                            $"shift={phoneEffects.Shifts} slip={phoneEffects.Slips} suppressedSamples={phoneEffects.Suppressed}");
                    }
                    if (port == 0) endpoint = receiver.Endpoint;
                    if (active >= 0 && Safe(view, now) && receiver.Latest is { } packet)
                    {
                        if (observed != packet.Timestamp) effects.Feed(packet, Environment.TickCount64);
                        else effects.Tick(Environment.TickCount64);
                    }
                    else effects.Reset();
                }
                catch (Exception error) when (error is UserIssue or InvalidOperationException or DllNotFoundException or EntryPointNotFoundException)
                {
                    StopPhone(true);
                    Disarm();
                    Diagnostics.Write("XInput feedback disabled", error);
                    effects.Reset();
                    active = -1;
                }
                observed = receiver.Latest?.Timestamp;
                token.WaitHandle.WaitOne(active >= 0 ? 8 : 25);
            }
        }
        catch (Exception error) { Diagnostics.Write("FH4 feedback stopped", error); }
        finally
        {
            StopPhone(true);
            Disarm();
            try { effects.Reset(); }
            catch (Exception error) { Diagnostics.Write("XInput stop not confirmed", error); }
            status = new("waiting");
            endpoint = null;
        }
    }
}
