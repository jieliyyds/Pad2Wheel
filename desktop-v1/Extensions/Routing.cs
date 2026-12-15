using System.Diagnostics;
using G7Probe;

namespace G7Pro.Extensions;

// Device is the immutable identity, not a transient COM number. Input is declared
// by the device. Output is 0 for steering, 1/2 for gas/brake, 1..14 for buttons.
internal sealed record Binding(Role Role, string Device, string Input, int Output,
    bool Reverse = false, double Low = 0, double High = 1, double Press = .65, double Release = .35, int Degrees = 900)
{
    internal const string XInput = "@pad";
    internal double Position(double value, bool centered)
    {
        double fraction = centered ? (value + 1) / 2 : value;
        double position = Math.Clamp((fraction - Low) / (High - Low), 0, 1);
        return Reverse ? 1 - position : position;
    }
}

internal sealed record Rack(Port[] Ports, Binding[] Routes)
{
    internal static readonly Rack Empty = new([], []);
    internal IEnumerable<Port> Used => Ports.Where(p => p.Identity != null && Routes.Any(r => r.Device == p.Identity.Id));
    internal bool Triggers => Routes.Any(r => r.Device == Binding.XInput);
    internal bool Valid(DeviceMap map)
    {
        if (Ports is not { Length: <= 8 } || Routes is not { Length: <= 17 } ||
            Ports.Any(p => p is not { Valid:true }) || Routes.Any(r => r == null) ||
            Ports.Select(p => p.Type + ":" + p.Address).Distinct(StringComparer.OrdinalIgnoreCase).Count() != Ports.Length) return false;
        var known = Ports.Select(p => p.Identity).OfType<Descriptor>().ToArray();
        if (known.Select(d => d.Id).Distinct().Count() != known.Length) return false;
        HashSet<int> buttons = [];
        HashSet<(Role, int)> channels = [];
        HashSet<(string,string)> inputs = [];
        foreach (var r in Routes)
        {
            if (!channels.Add((r.Role,r.Output)) || !inputs.Add((r.Device,r.Input)) ||
                !(r.Low >= 0 && r.High <= 1 && r.High - r.Low >= .05 && r.Release >= 0 && r.Release < r.Press && r.Press <= 1) ||
                r.Degrees is < 90 or > 2160) return false;
            bool axis;
            if (r.Device == Binding.XInput)
            {
                if (r.Role != Role.Auxiliary || !map.Has(Source.Pad) || map.Pedals != Source.External ||
                    r.Input is not ("LT" or "RT") || r.Reverse) return false;
                axis = true;
            }
            else
            {
                var d = known.FirstOrDefault(x => x.Id == r.Device);
                if (d == null) return false;
                axis = d.Axes.Any(a => a.Key == r.Input);
                if (!axis && (!d.Buttons.Contains(r.Input) || r.Reverse)) return false;
            }
            if (r.Role != Role.Auxiliary && map[r.Role] != Source.External) return false;
            switch (r.Role)
            {
                case Role.Steering when axis && r.Output == 0: break;
                case Role.Pedals when axis && r.Output is 1 or 2: break;
                case Role.Auxiliary or Role.Buttons when r.Output is >= 1 and <= 14 && buttons.Add(r.Output): break;
                default: return false;
            }
        }
        return new[] { Role.Steering, Role.Pedals, Role.Buttons }.All(r => (map[r] == Source.External) == Routes.Any(b => b.Role == r)) &&
            (map.Pedals != Source.External || Routes.Count(r => r.Role == Role.Pedals) == 2);
    }
}

// Latch only while a valid route is active. A lost peripheral disarms the entire
// composite; no reassignment to another endpoint and no reconnect in the background.
internal sealed class ExtensionBus : IDisposable
{
    private readonly Rack rack;
    private readonly LiveProvider[] readers;
    private readonly Task[] retiring;
    private readonly Func<Port,LiveProvider> create;
    private readonly Port[] ports;
    private readonly Dictionary<string, ProviderSample> batch = [];
    private readonly HashSet<int> latched = [];
    private readonly HashSet<int> released = [];
    private readonly XInputPad pad;
    private readonly HashSet<(string,string)> signed = [];
    private bool ready;
    private CancellationToken lifetime;
    internal string Problem { get; private set; }
    internal AbsoluteSource Steering { get; }
    internal ExtensionBus(Rack rack, XInputPad pad, Func<Port,LiveProvider> factory = null)
    {
        this.rack = rack;
        this.pad = pad;
        create = factory ?? (p => p.Create());
        ports = rack.Used.ToArray();
        readers = ports.Select(create).ToArray();
        retiring = new Task[readers.Length];
        foreach (var port in rack.Used)
            foreach (var a in port.Identity.Axes.Where(a => a.Center != null)) signed.Add((port.Identity.Id,a.Key));
        if (rack.Routes.Any(r => r.Role == Role.Steering)) Steering = new();
    }
    internal void Open(CancellationToken token)
    {
        lifetime = token;
        if (rack.Triggers) pad.Triggers.Open();
        foreach (var reader in readers) reader.Open(token);
    }
    internal void Reset() { latched.Clear(); released.Clear(); }
    internal void Retry()
    {
        Reset();
        ready = false;
        for (int i = 0; i < readers.Length; i++)
        {
            if (readers[i].Failed && retiring[i] == null) retiring[i] = readers[i].CloseAsync();
        }
    }
    internal bool Apply(long now, ref Pad result, ref bool ambiguous)
    {
        batch.Clear();
        for (int i = 0; i < readers.Length; i++)
        {
            if (retiring[i] is { IsCompleted: true } closed)
            {
                // Never reopen a cannot-be-shared Windows COM handle until its
                // previous owner has actually exited. Do not block control while it closes.
                closed.GetAwaiter().GetResult();
                readers[i] = create(ports[i]);
                readers[i].Open(lifetime);
                retiring[i] = null;
            }
            var reader = readers[i];
            var value = reader.Read(now);
            if (value == null)
            {
                Problem = reader.DeviceId + " · " + (retiring[i] != null ? "等待旧连接释放" : reader.Status);
                ready = false;
                Reset();
                result = default;
                return false;
            }
            batch.Add(reader.DeviceId, value);
        }
        PedalReading triggers = default;
        if (rack.Triggers)
        {
            triggers = pad.Triggers.Read(now);
            if (!triggers.Connected || triggers.Ambiguous)
            {
                ambiguous |= triggers.Ambiguous;
                Problem = "XInput 扳机不可用";
                Reset();
                result = default;
                ready = false;
                return false;
            }
        }
        Problem = null;
        bool arming = true;
        foreach (var r in rack.Routes)
        {
            double value = 0;
            bool axis = true;
            if (r.Device == Binding.XInput)
                value = (r.Input == "LT" ? triggers.Brake : triggers.Throttle) / 255.0;
            else if (!(axis = batch[r.Device].Axes.TryGetValue(r.Input, out value)))
                value = batch[r.Device].Buttons[r.Input];
            double normalized = r.Position(value, signed.Contains((r.Device,r.Input)));
            if (r.Role == Role.Steering)
                Steering.Offer(batch[r.Device].Clock.ReceivedAt, (normalized - .5) * r.Degrees);
            else if (r.Role == Role.Pedals)
            {
                if (r.Output == 1) result.Throttle = (byte)Math.Round(normalized * 255);
                else result.Brake = (byte)Math.Round(normalized * 255);
                if (normalized > .012) arming = false;
            }
            else
            {
                // Explicit aux binding owns that virtual key, not an OR with its former button.
                uint mask = 1u << (r.Output - 1);
                result.Buttons &= ~mask;
                if (normalized <= (axis ? r.Release : 0)) { latched.Remove(r.Output); released.Add(r.Output); }
                else if (normalized >= (axis ? r.Press : 1) && released.Contains(r.Output)) latched.Add(r.Output);
                if (!released.Contains(r.Output)) arming = false;
                if (latched.Contains(r.Output)) result.Buttons |= mask;
            }
        }
        if (!ready && !arming)
        {
            result = default;
            Problem = "请先松开外设按键、手刹和踏板";
            return false;
        }
        return ready = true;
    }
    internal Task CloseAsync() => Task.WhenAll(readers.Select(reader => reader.CloseAsync()));
    public void Dispose() => _ = CloseAsync();
}

// Absolute steering has no IMU and never enters gyro calibration. The declared
// physical range is independent of game profiles. Every start still needs manual arm.
internal sealed class AbsoluteSource : IMotionSource
{
    private long at, sent;
    internal double Degrees { get; private set; }
    internal void Offer(long when, double degrees) { at = when; Degrees = degrees; }
    public string Name => "外设绝对转角";
    public void Open(CancellationToken token) => token.ThrowIfCancellationRequested();
    public void Heartbeat(long now) { }
    public void Check() { }
    public bool Drain(Action<Frame> consume)
    {
        if (at > sent) { sent = at; consume(new Frame(at, default, default)); }
        return true;
    }
    public void Dispose() { }
}
