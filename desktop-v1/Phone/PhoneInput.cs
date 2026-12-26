using System.Runtime.InteropServices;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using G7Probe;

namespace G7Pro;

internal sealed record LanAdapter(string Name, IPAddress Address, int Prefix)
{
    public override string ToString() => $"{Address}    ·    {Name}";

    internal static bool Private(IPAddress ip)
    {
        if (ip.AddressFamily != AddressFamily.InterNetwork) return false;
        var b = ip.GetAddressBytes();
        return b[0] == 10 || b[0] == 172 && b[1] is >= 16 and <= 31 || b[0] == 192 && b[1] == 168;
    }

    internal bool LocalPeer(IPAddress peer)
    {
        if (Address.Equals(IPAddress.Loopback)) return Address.Equals(peer); // loopback-only integration tests
        if (peer == null || !Private(peer) || Prefix is < 1 or > 30) return false;
        var a = Address.GetAddressBytes();
        var b = peer.GetAddressBytes();
        for (int k = 0; k < Prefix; k++)
            if (((a[k / 8] ^ b[k / 8]) & (128 >> (k % 8))) != 0) return false;
        return true;
    }

    private static readonly Regex Virtual = new(
        @"virtual|虚拟|vpn|tun(?:nel)?\d*\b|wintun|tap[-_ ]|tun[-_ ]|clash|mihomo|sing-box|wireguard|tailscale|zerotier|hamachi|openvpn|vmware|vmnet|vbox|veth|hyper-v|hyperv|wsl|docker|npf_loopback|loopback|蓝牙|bluetooth|utun|anyconnect|fortinet|parallels|qemu|warp|vpnkit|surge|hiddify|shadowrocket|netbird",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static bool Eligible(string name, string description, NetworkInterfaceType type,
        OperationalStatus status, IPAddress ip, int prefix) =>
        status == OperationalStatus.Up && type is NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211 &&
        prefix is >= 1 and <= 30 && Private(ip) && !Virtual.IsMatch(name + " " + description);

    internal static LanAdapter[] Discover()
    {
        var found = new List<(LanAdapter Adapter, bool Gateway)>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            try
            {
                if (nic.OperationalStatus != OperationalStatus.Up || !nic.Supports(NetworkInterfaceComponent.IPv4)) continue;
                var properties = nic.GetIPProperties();
                foreach (var a in properties.UnicastAddresses)
                {
                    if (a.Address.AddressFamily != AddressFamily.InterNetwork ||
                        !Eligible(nic.Name, nic.Description, nic.NetworkInterfaceType, nic.OperationalStatus, a.Address, a.PrefixLength))
                        continue;
                    // Windows also marks virtual interfaces independently of the display name.
                    if (OperatingSystem.IsWindows() && !IsHardware(properties.GetIPv4Properties().Index)) continue;
                    var adapter = new LanAdapter(nic.Name, a.Address, a.PrefixLength);
                    found.Add((adapter, properties.GatewayAddresses.Any(g => adapter.LocalPeer(g.Address))));
                }
            }
            catch (NetworkInformationException) { /* adapter changed while enumerating */ }
        }
        return found.OrderByDescending(x => x.Gateway).Select(x => x.Adapter).DistinctBy(x => x.Address).ToArray();
    }

    // NET_LUID + GetIfEntry2: use hardware/interface flags even for renamed TAP adapters.
    [StructLayout(LayoutKind.Explicit, Size = 2048)]
    private struct InterfaceRow
    {
        // MIB_IF_ROW2 (Windows x64), oversized buffer. Skip NET_LUID at offset 0.
        [FieldOffset(8)] public uint Index;
        // Index, GUID, 2 x 257 UTF-16 chars, address length + 2 x 32 bytes,
        // MTU, type, tunnel, media, physical medium, access and direction precede flags.
        [FieldOffset(1152)] public byte Flags;
    }

    [DllImport("iphlpapi.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint GetIfEntry2(ref InterfaceRow row);

    private static bool IsHardware(int index)
    {
        var row = new InterfaceRow { Index = (uint)index };
        return GetIfEntry2(ref row) == 0 && (row.Flags & 1) != 0;
    }
}

internal readonly record struct PhoneSample(long Sequence, double Time, double Angle, Vec Gyro, Vec Gravity, long At, double DispatchMs = -1, long StreamId = 0)
{
    internal Frame Frame => new(At, Gyro, Gravity);
    internal bool Valid => Sequence > 0 && double.IsFinite(Time) && Time >= 0 &&
        double.IsFinite(Angle) && Math.Abs(Angle) < 1e6 && Gyro.Length <= 3000 && Gravity.Length is > 0.1 and < 80;
}

// The browser integrates at sensor cadence. Use total angle, not arrival intervals, to survive dropped frames.
internal sealed class PhoneWheel
{
    private Vec zero;
    private double lastAngle, corrected, lastTime;
    private double? previewOrigin;
    // The continuous browser angle belongs to one authenticated stream. Revoking
    // output must not redefine the preview origin at the first recovered sample.
    private bool hasReference, referenceLost;
    internal double? Preview => hasReference ? corrected :
        previewOrigin is double origin ? sample.Angle - origin : null;
    internal bool ChangedStream(PhoneSample next) => sample.At != 0 && sample.StreamId != next.StreamId;
    private long stillSince;
    private PhoneSample sample;
    internal bool Centered { get; private set; }
    internal double Angle => Centered ? corrected : 0;

    internal void Invalidate()
    {
        // Keep estimator history for display only. Angle and MaySend stay gated.
        Centered = false;
        stillSince = 0;
    }

    internal double RawAngle => sample.Angle;
    internal bool Stable => stillSince != 0 && Frame.Seconds(sample.At, stillSince) >= .30;
    internal bool Mounted => new Vec(sample.Gravity.X, sample.Gravity.Y, 0).Length > 5.5;
    internal bool Center()
    {
        if (!Stable) return false;
        zero = new Vec(sample.Gravity.X, sample.Gravity.Y, 0).Unit;
        lastAngle = sample.Angle;
        lastTime = sample.Time;
        corrected = 0;
        hasReference = Centered = true;
        referenceLost = false;
        previewOrigin = null;
        return true;
    }

    internal void Update(PhoneSample next)
    {
        if (ChangedStream(next))
        {
            // A page reload/reconnect restarts integration. Do not splice those
            // coordinates to the old stream or pretend the new pose is straight.
            Invalidate();
            hasReference = false;
            referenceLost = true;
            previewOrigin = null;
        }
        if (!hasReference && !referenceLost) previewOrigin ??= next.Angle;
        sample = next;
        var plane = new Vec(next.Gravity.X, next.Gravity.Y, 0);
        bool reliable = plane.Length > 5.5 && next.Gravity.Length is >= 8.4 and <= 11.3;
        if (reliable && next.Gyro.Length < 5)
        {
            if (stillSince == 0) stillSince = next.At;
        }
        else stillSince = 0;
        if (!hasReference) return;
        double dt = (next.Time - lastTime) / 1000;
        double predicted = corrected + next.Angle - lastAngle;
        if (reliable)
        {
            double measured = Calibration.Phase(zero, plane, new Vec(0, 0, 1));
            double error = Calibration.Wrap(measured - predicted);
            if (Math.Abs(error) < 85)
                predicted += Math.Clamp(error * Math.Clamp(dt * 5, 0, 1), -1.5, 1.5);
        }
        corrected = predicted;
        lastTime = next.Time;
        lastAngle = next.Angle;
    }
}

internal sealed class PhoneInput(bool touchPedals = false, bool touchButtons = false) : IMotionSource
{
    private readonly object sync = new();
    internal bool TouchPedals { get; } = touchPedals;
    internal bool TouchButtons { get; } = touchButtons;
    // The first mobile cockpit exposes handbrake B1, shift +/− B2/B3 and pause B7.
    internal const uint TouchKeyMask = 0x47;
    private Pad touchState;
    private long touchAt;
    private bool touchArmed;
    private long controlReadAt = long.MinValue;
    private long touchEpoch, readEpoch;
    internal enum ControlLease { Revoked, Changed, Current }
    private (bool Connected, Pad Pad) controlRead;

    // A full snapshot, never an event queue. The authenticated transport validates
    // integer ranges, capability and per-socket sequence before this boundary.
    // After start/interrupt/expiry require a neutral snapshot before any press.
    internal void OfferControls(long at, byte gas, byte brake, uint keys)
    {
        lock (sync)
        {
            if ((!TouchPedals && (gas != 0 || brake != 0)) ||
                (!TouchButtons && keys != 0) || (keys & ~TouchKeyMask) != 0 ||
                !(TouchPedals || TouchButtons) || at <= 0) return;
            if (touchAt != 0 && Frame.Seconds(at, touchAt) >= Steering.Timeout)
                Clear(true); // Irrespective of which control-loop tick sees this gap.
            if (!touchArmed)
            {
                if (gas != 0 || brake != 0 || keys != 0) return;
                touchArmed = true;
            }
            touchAt = at;
            touchState = new Pad { Throttle = gas, Brake = brake, Buttons = keys };
            Monitor.Pulse(sync);
        }
    }

    internal (bool Connected, Pad Pad) ReadControls(long now)
    {
        lock (sync)
        {
            // Same host-loop stamp for pedals and keys preserves atomic state.
            if (controlReadAt == now) return controlRead;
            if (touchAt != 0 && Frame.Seconds(now, touchAt) >= Steering.Timeout)
                Clear(true);
            controlReadAt = now;
            readEpoch = touchEpoch;
            return controlRead = touchArmed && touchAt != 0 ? (true, touchState) : (false, default);
        }
    }
    // The engine revalidates its own atomic mixer snapshot after any potentially
    // blocking work and before the native write. Same-value refreshes are valid;
    // an updated value is not silently substituted from an old sample.
    internal ControlLease CheckControls(long readAt, long? fixtureNow = null)
    {
        lock(sync)
        {
            long now=fixtureNow ?? System.Diagnostics.Stopwatch.GetTimestamp();
            if (touchAt != 0 && Frame.Seconds(now,touchAt) >= Steering.Timeout)
                Clear(true);
            if (interrupted || !touchArmed || touchAt == 0 || controlReadAt != readAt || readEpoch != touchEpoch ||
                !controlRead.Connected || diagnostic is not { } motion || Frame.Seconds(now,motion.At) >= Steering.Timeout)
                return ControlLease.Revoked;
            var old=controlRead.Pad;
            return old.Throttle == touchState.Throttle && old.Brake == touchState.Brake && old.Buttons == touchState.Buttons
                ? ControlLease.Current : ControlLease.Changed;
        }
    }

    // A center action is only local estimator/mailbox math, never driver or
    // network I/O. Serialize that tiny action with the raw touch state so a
    // stale neutral cannot establish the center while a new press is already
    // pending, including when no game is foreground.
    internal bool WithCurrentControlsForCenter(long readAt,Action center,long? fixtureNow=null)
    {
        lock(sync)
        {
            if(CheckControls(readAt,fixtureNow)!=ControlLease.Current)return false;
            center();
            return true;
        }
    }

    private PhoneSample? pending, diagnostic;
    internal PhoneSample? Diagnostic { get { lock (sync) return diagnostic; } }
    private long skipped;
    private double sampleInterval, arrivalInterval;
    internal (double Sensor, double Arrival, long Skipped) Intervals
    {
        get { lock (sync) return (sampleInterval, arrivalInterval, skipped); }
    }
    private bool interrupted;
    internal PhoneSample Current { get; private set; }
    public string Name => "手机陀螺仪";
    public void Open(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        // The new drive session has no previous pose, so a pre-start reset is not a disconnect.
        lock (sync) Clear(false);
    }
    public void Check() { }
    public void Heartbeat(long now) { }
    public void Dispose() => Interrupt();
    internal void Offer(PhoneSample sample)
    {
        lock (sync)
        {
            if (diagnostic is { } previous)
            {
                long steps = sample.Sequence - previous.Sequence;
                sampleInterval = (sample.Time - previous.Time) / Math.Max(1, steps);
                arrivalInterval = Frame.Seconds(sample.At, previous.At) * 1000;
                skipped += Math.Max(0, steps - 1) + (pending.HasValue ? 1 : 0);
            }
            pending = diagnostic = sample;
            Monitor.Pulse(sync);
        }
    }
    // New movement wakes the control thread immediately. Keep a bounded timeout for
    // XInput, cancellation and disconnect checks even if no sensor event is delivered.
    internal void WaitForUpdate()
    {
        lock (sync)
            if (!interrupted && !pending.HasValue) Monitor.Wait(sync, 2);
    }
    private void Clear(bool notify)
    {
        interrupted = notify;
        touchEpoch++;
        touchState = default;
        touchAt = 0;
        touchArmed = false;
        controlReadAt = long.MinValue;
        controlRead = default;
        pending = diagnostic = null;
        skipped = 0;
        sampleInterval = arrivalInterval = 0;
        Monitor.Pulse(sync);
    }
    internal void Interrupt() { lock (sync) Clear(true); }

    public bool Drain(Action<Frame> consume)
    {
        lock (sync)
        {
            if (interrupted) { interrupted = false; return false; }
            if (!pending.HasValue) return true;
            Current = pending.Value;
            pending = null;
        }
        consume(Current.Frame);
        return true;
    }
}
