using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace G7Pro.Extensions;

internal sealed record Axis(string Key, double Min, double Max, double? Center = null)
{
    internal bool Valid => Descriptor.KeyOk(Key) && Min >= -1e10 && Max <= 1e10 && Max - Min >= 1e-8 &&
        (Center is not double c || c - Min >= 1e-8 && Max - c >= 1e-8);
    internal double Normalize(double value)
    {
        if (!(value >= Min && value <= Max)) throw new InvalidDataException("轴超出设备声明范围。");
        if (Center is not double c) return (value - Min) / (Max - Min);
        return (value - c) / (value < c ? c - Min : Max - c);
    }
}
internal sealed record Descriptor(int Version, string Id, Axis[] Axes, string[] Buttons)
{
    internal static bool KeyOk(string key) => key is { Length: >= 1 and <= 40 } &&
        key.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '_' or '-' or '.');
    internal bool Valid => Version == 1 && KeyOk(Id) && Axes is { Length: <= 16 } &&
        Buttons is { Length: <= 32 } && Axes.Length + Buttons.Length > 0 && Axes.All(a => a is { Valid:true }) &&
        Buttons.All(KeyOk) && Axes.Select(a => a.Key).Concat(Buttons).Distinct().Count() == Axes.Length + Buttons.Length;
    internal bool Matches(Descriptor other) => other is { Valid:true } && Id == other.Id &&
        Axes.SequenceEqual(other.Axes) && Buttons.SequenceEqual(other.Buttons);
    internal ProviderSample Decode(Report report, long now)
    {
        if (report.Seq < 1 || report.Axes?.Length != Axes.Length || report.Buttons?.Length != Buttons.Length ||
            report.Ms is double ms && !(ms >= 0 && double.IsFinite(ms)))
            throw new InvalidDataException("完整快照或时间无效。");
        Dictionary<string, double> axes = new();
        Dictionary<string, byte> buttons = new();
        for (int i = 0; i < Axes.Length; i++) axes.Add(Axes[i].Key, Axes[i].Normalize(report.Axes[i]));
        for (int i = 0; i < Buttons.Length; i++) buttons.Add(Buttons[i], report.Buttons[i] switch
            { 0 => 0, 1 => 1, _ => throw new InvalidDataException("按钮不是 0 或 1。") });
        return new(new(now, report.Seq, report.Ms), SourceHealth.Ready, axes, buttons);
    }
}
internal sealed record Report(long Seq, double[] Axes, int[] Buttons, double? Ms = null, long? HostMs = null);
internal sealed record Port(string Type, string Address, Descriptor Identity = null)
{
    internal bool Valid => (Identity == null || Identity.Valid) && Address != null && (Type switch
    {
        "pipe" => Descriptor.KeyOk(Address),
        "com" => Regex.IsMatch(Address, @"\ACOM[1-9][0-9]{0,3}\z"),
        "hid" => Address.Length == 32 && Address.All(char.IsAsciiHexDigit),
        _ => false
    });
    internal LiveProvider Create()
    {
        if (!Valid) throw new InvalidDataException("设备地址或能力无效。");
        return Type == "hid" ? new GenericHIDProvider(this) : new SerialProtocolProvider(this);
    }
}

// A provider is single-use. A broken stream stays revoked until the user reconnects.
// Workers own all blocking I/O; the drive loop reads one immutable snapshot per source.
internal abstract class LiveProvider(Port port) : InputProvider
{
    protected Port Connection => port;
    private readonly object lifecycle = new();
    private readonly CancellationTokenSource stop = new();
    private Task worker = Task.CompletedTask;
    private Task closing;
    private ProviderSample latest;
    private volatile Descriptor descriptor;
    private volatile string failure;
    private bool opened;
    internal override string DeviceId => descriptor?.Id ?? port.Identity?.Id ?? port.Address;
    internal bool Failed => failure != null;
    internal string Status => failure ?? (descriptor == null ? "正在读取能力" : latest == null ? "等待完整数据" : "在线");
    internal Descriptor Identity => descriptor;
    internal override void Open(CancellationToken token)
    {
        lock (lifecycle)
        {
            if (opened || closing != null) throw new InvalidOperationException();
            opened = true;
            worker = Task.Run(async () =>
            {
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(stop.Token, token);
                try { linked.Token.ThrowIfCancellationRequested(); await Pump(linked.Token); }
                catch (Exception error) { failure ??= error is InvalidDataException ? error.Message : "连接中断或设备不可用"; }
                finally { failure ??= "连接已关闭"; Volatile.Write(ref latest, null); }
            });
        }
    }
    protected abstract Task Pump(CancellationToken ct);
    protected void Announce(Descriptor value)
    {
        if (descriptor != null || value is not { Valid:true } || port.Identity != null && !port.Identity.Matches(value))
            throw new InvalidDataException("设备身份或能力不匹配，请重新登记。");
        descriptor = value;
    }
    protected void Publish(Report frame)
    {
        long now = Stopwatch.GetTimestamp();
        var before = Volatile.Read(ref latest);
        if (failure != null || before != null && (frame.Seq <= before.Clock.Sequence ||
            now - before.Clock.ReceivedAt >= Stopwatch.Frequency / 5 ||
            frame.Ms is double ms && before.Clock.DeviceMilliseconds is double old && ms <= old))
            throw new InvalidDataException("数据中断或重复，请重连。");
        Volatile.Write(ref latest, descriptor.Decode(frame, now));
    }
    internal override ProviderSample Read(long now)
    {
        var value = Volatile.Read(ref latest);
        if (value != null && now - value.Clock.ReceivedAt >= Stopwatch.Frequency / 5)
            _ = CloseAsync("超过 200 ms 未更新，请重连");
        return failure == null ? value : null;
    }
    internal Task CloseAsync(string reason = "已关闭")
    {
        lock (lifecycle)
        {
            if (closing != null) return closing;
            failure ??= reason;
            Volatile.Write(ref latest, null);
            return closing = Retire(stop.CancelAsync(), worker);
        }
    }
    private async Task Retire(Task cancellation, Task completion)
    {
        try
        {
            try { await cancellation.ConfigureAwait(false); }
            catch (Exception error) { Diagnostics.Write("external reader cancel callback failed", error); }
            await completion.ConfigureAwait(false);
        }
        finally { stop.Dispose(); }
    }
    public override void Dispose() => _ = CloseAsync();
}

internal sealed class SerialProtocolProvider(Port port, Stream fixture = null) : LiveProvider(port)
{
    private static readonly JsonSerializerOptions Wire = new(JsonSerializerDefaults.Strict)
    {
        MaxDepth = 6, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };
    protected override async Task Pump(CancellationToken ct)
    {
        using Stream stream = fixture ?? (Connection.Type == "pipe" ? new NamedPipeClientStream(".", "P2W." + Connection.Address,
            PipeDirection.In, PipeOptions.Asynchronous, TokenImpersonationLevel.Anonymous) : WindowsPorts.OpenCom(Connection.Address));
        if (stream is NamedPipeClientStream pipe) await pipe.ConnectAsync(2500, ct);
        using var close = ct.Register(stream.Dispose);
        byte[] line = new byte[4096], buffer = new byte[4096];
        int size = 0, skipped = 0;
        bool serial = Connection.Type == "com";
        while (!ct.IsCancellationRequested)
        {
            int n = await stream.ReadAsync(buffer.AsMemory(), ct);
            if (n == 0) throw new EndOfStreamException();
            for (int i = 0; i < n; i++)
            {
                if (buffer[i] == 10)
                {
                    // A board can already be streaming when the user opens COM.
                    // Ignore a bounded preamble; never accept data before its header.
                    var bytes = line.AsSpan(0, size);
                    bool header = bytes.IndexOf("\"Version\""u8) >= 0;
                    if (serial && Identity == null && !header && ++skipped < 512) { size = 0; continue; }
                    if (Identity == null || header)
                    {
                        var descriptor = JsonSerializer.Deserialize<Descriptor>(bytes, Wire);
                        if (Identity == null) Announce(descriptor);
                        else if (!Identity.Matches(descriptor)) throw new InvalidDataException("设备能力发生变化。");
                    }
                    else
                    {
                        var frame = JsonSerializer.Deserialize<Report>(bytes, Wire);
                        if (frame?.HostMs is long stamp)
                        {
                            if (Connection.Type != "pipe") throw new InvalidDataException("主机时间只适用于本机桥接。");
                            long clock = Environment.TickCount64;
                            // For same-PC producers, cached pipe bytes must not look like live input.
                            if (stamp < clock - 150 || stamp > clock) { size = 0; continue; }
                        }
                        Publish(frame);
                    }
                    size = 0;
                }
                else if (size == line.Length) throw new InvalidDataException("输入行过长。");
                else line[size++] = buffer[i];
            }
        }
    }
}
