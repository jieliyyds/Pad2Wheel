using System.Buffers.Binary;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

namespace Pad2Wheel.Matrix;

// Wire protocol from SunnyDay00's Matrix.3 (Pad2Wheel PR #2). Translate to
// the upstream local P2W v1 contract; the adapter never opens vJoy.
internal readonly record struct Packet(uint Seq, uint Ms, short X, short Y, short Z)
{
    internal static Packet? Read(ReadOnlySpan<byte> data) => data.Length == 14 ? new Packet(
        BinaryPrimitives.ReadUInt32LittleEndian(data), BinaryPrimitives.ReadUInt32LittleEndian(data[4..]),
        BinaryPrimitives.ReadInt16LittleEndian(data[8..]), BinaryPrimitives.ReadInt16LittleEndian(data[10..]),
        BinaryPrimitives.ReadInt16LittleEndian(data[12..])) : null;
}

internal sealed class SerialFrames
{
    private readonly byte[] buffer = new byte[20];
    private int used;
    private void Drop(int n) { used -= n; buffer.AsSpan(n, used).CopyTo(buffer); }
    internal Packet? Append(byte next)
    {
        buffer[used++] = next;
        while (used >= 4 && !buffer.AsSpan(0, 4).SequenceEqual("MGY1"u8)) Drop(1);
        if (used < 20) return null;
        var packet = Crc(buffer.AsSpan(4, 14)) == BinaryPrimitives.ReadUInt16LittleEndian(buffer.AsSpan(18))
            ? Packet.Read(buffer.AsSpan(4, 14)) : null;
        Drop(packet.HasValue ? 20 : 1);
        return packet;
    }
    internal static ushort Crc(ReadOnlySpan<byte> bytes)
    {
        ushort crc = 0xffff;
        foreach (byte value in bytes)
        {
            crc ^= (ushort)(value << 8);
            for (int i = 0; i < 8; i++)
                crc = (ushort)((crc << 1) ^ ((crc & 0x8000) != 0 ? 0x1021 : 0));
        }
        return crc;
    }
}

internal readonly record struct Received(Packet Packet, long At);
internal readonly record struct Turn(long Seq, double Degrees, long At);
internal sealed class Motion(int axis, bool reverse)
{
    internal const int Timeout = 200;
    private const int ZeroWindowMs = 400;
    private const int ZeroSamples = 12;
    private const int MaxSteeringBias = 5 * 64; // preserve the selected-axis ceiling
    private const int MaxWindowSpread = 96; // 1.5°/s peak-to-peak per axis
    private Packet? prior;
    private double angle, previousRate, load;
    private double? bias;
    private int settled;
    private uint firstZeroMs;
    private long firstZeroAt;
    private (short X, short Y, short Z) low, high;
    private long outputSeq;
    internal long? LastAt { get; private set; }
    internal Turn? Offer(Received data, long now)
    {
        if (data.At > now || now - data.At >= Timeout || LastAt is long at && data.At < at) return null;
        uint dt = 0;
        bool contiguous = true;
        if (prior is Packet last)
        {
            uint ds = unchecked(data.Packet.Seq - last.Seq);
            dt = unchecked(data.Packet.Ms - last.Ms);
            if (ds == 0) return null; // duplicates do not refresh liveness
            if (ds > 10 || dt is < 10 or >= Timeout || data.At - LastAt.Value >= Timeout)
                throw new InvalidDataException("运动数据中断或顺序异常，请重新连接并回中。");
            contiguous = ds == 1 && dt <= 80;
        }
        double x = data.Packet.X / 64d, y = data.Packet.Y / 64d, z = data.Packet.Z / 64d;
        if (Math.Max(Math.Abs(x), Math.Max(Math.Abs(y), Math.Abs(z))) >= 511)
            throw new InvalidDataException("运动数据超出量程，请停稳后重新连接并回中。");
        prior = data.Packet;
        LastAt = data.At;
        int raw = axis == 0 ? data.Packet.X : axis == 1 ? data.Packet.Y : data.Packet.Z;
        // Matrix.3 only reports rates. The user must hold the wheel physically
        // still; a smooth constant rotation can be indistinguishable from bias.
        // This check rejects detectable motion, not constant off-axis offsets.
        // Learn the chosen axis once at startup; never adapt zero while driving.
        if (bias is not double zero)
        {
            if (Math.Abs(raw) > MaxSteeringBias) { settled = 0; return null; }
            var p = data.Packet;
            var nextLow = (X: Math.Min(low.X, p.X), Y: Math.Min(low.Y, p.Y), Z: Math.Min(low.Z, p.Z));
            var nextHigh = (X: Math.Max(high.X, p.X), Y: Math.Max(high.Y, p.Y), Z: Math.Max(high.Z, p.Z));
            if (settled == 0 || !contiguous || nextHigh.X - nextLow.X > MaxWindowSpread ||
                nextHigh.Y - nextLow.Y > MaxWindowSpread || nextHigh.Z - nextLow.Z > MaxWindowSpread)
            {
                settled = 0;
                load = 0;
                firstZeroMs = p.Ms;
                firstZeroAt = data.At;
                low = high = (p.X, p.Y, p.Z);
            }
            else { low = nextLow; high = nextHigh; }
            load += raw;
            if (++settled < ZeroSamples || unchecked(p.Ms - firstZeroMs) < ZeroWindowMs ||
                data.At - firstZeroAt < ZeroWindowMs) return null;
            bias = load / settled / 64d;
            return new(++outputSeq, 0, data.At);
        }
        double rate = raw / 64d - zero;
        if (Math.Abs(rate) < .35) rate = 0;
        angle = Math.Clamp(angle + (previousRate + rate) * dt / 2000d, -90, 90);
        previousRate = rate;
        return new(++outputSeq, reverse ? -angle : angle, data.At);
    }
}

internal static class MatrixPipe
{
    internal const string Name = "P2W.matrix-gyro";
    internal const string Description = """{"Version":1,"Id":"matrix-gyro","Axes":[{"Key":"wheel","Min":-90,"Max":90,"Center":0}],"Buttons":[]}""";
    internal static string Line(Turn turn) => JsonSerializer.Serialize(new { turn.Seq, Axes = new[] { turn.Degrees }, Buttons = Array.Empty<int>(), HostMs = turn.At });
    internal static async Task Serve(ChannelReader<Turn> turns, CancellationToken token, string name = Name)
    {
        while (!token.IsCancellationRequested)
        {
            using var pipe = new NamedPipeServerStream(name, PipeDirection.Out, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await pipe.WaitForConnectionAsync(token);
            // No StreamWriter: synchronous Dispose could block on a vanished reader.
            async Task Put(string line) => await pipe.WriteAsync(Encoding.UTF8.GetBytes(line + "\n"), token);
            try
            {
                await Put(Description);
                while (await turns.WaitToReadAsync(token))
                {
                    if (!turns.TryRead(out var turn) || Environment.TickCount64 - turn.At >= 100) continue;
                    await Put(Line(turn));
                }
                return;
            }
            catch (IOException) when (!token.IsCancellationRequested) { /* preview closed; same selected board only */ }
        }
    }
}
