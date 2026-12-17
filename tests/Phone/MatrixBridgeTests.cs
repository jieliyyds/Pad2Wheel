using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Pipelines;
using System.Text;
using System.Threading.Channels;
using G7Probe;
using G7Pro.Extensions;
using Pad2Wheel.Matrix;

namespace G7Pro;

internal static partial class Verification
{
    private static async Task TestMatrixBridge(bool nativePipe)
    {
        byte[] wire = new byte[20];
        "MGY1"u8.CopyTo(wire);
        BinaryPrimitives.WriteUInt32LittleEndian(wire.AsSpan(4), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(wire.AsSpan(8), 20);
        BinaryPrimitives.WriteInt16LittleEndian(wire.AsSpan(16), -517);
        BinaryPrimitives.WriteUInt16LittleEndian(wire.AsSpan(18), SerialFrames.Crc(wire.AsSpan(4, 14)));
        var framer = new SerialFrames();
        var corrupted = (byte[])wire.Clone();
        corrupted[13] ^= 32;
        Require(new[] { (byte)'M', (byte)'G' }.Concat(corrupted).Select(framer.Append).All(p => p == null),
            "CRC and malformed prefixes must not refresh the link");
        var parsed = wire.Select(framer.Append).OfType<Packet>().Single();
        Require(parsed == Packet.Read(wire.AsSpan(4,14)) && parsed.Z == -517 && Packet.Read(wire) == null, "same USB/BLE payload");
        Require(SerialFrames.Crc("123456789"u8) == 0x29b1, "CRC known vector");

        var actual = new Motion(2, false);
        var inverse = new Motion(2, true);
        long time = 1000;
        Turn? Step(Motion axis, uint seq, short z, long at, uint? deviceMs = null) =>
            axis.Offer(new(new Packet(seq, deviceMs ?? seq * 20, 0, 0, z), at), at);
        for (uint i = 1; i <= 12; i++)
        {
            time += 20;
            var x = Step(actual, i, 32, time);
            var y = Step(inverse, i, 32, time);
            Require(i == 12 ? x?.Degrees == 0 && y?.Degrees == 0 : x == null && y == null, "stationary zero before any output");
        }
        double pos = Step(actual, 13, 3232, time += 20).Value.Degrees;
        Require(pos > 0 && Step(inverse, 13, 3232, time).Value.Degrees == -pos, "axis direction");
        for (uint i = 14; i < 90; i++)
            pos = Step(actual, i, 3232, time += 20).Value.Degrees;
        Require(pos > 60 && Step(actual, 90, 32, time += 20).Value.Degrees >= pos, "no clamping before the declared range");
        double held = Step(actual, 91, 32, time += 20).Value.Degrees;
        Require(Step(actual, 92, 32, time += 20).Value.Degrees == held, "holding position cannot silently recenter");
        Require(Step(actual, 92, 32, time + 50) == null && actual.LastAt == time, "duplicates never refresh liveness");
        try { Step(actual, 93, 0, time + 200); throw new Exception("timeout accepted"); }
        catch (InvalidDataException) { }
        try { Step(inverse, 12, 0, time); throw new Exception("backward sequence accepted"); }
        catch (InvalidDataException) { }

        // Use the actual P2W encoder, external provider and XInput mixer. Native IPC
        // is optional for sandboxes that cannot open Unix-domain sockets.
        var pipeSuffix = "matrix-" + Guid.NewGuid().ToString("N")[..12];
        var q = Channel.CreateBounded<Turn>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropOldest });
        using var stop = new CancellationTokenSource();
        var fixture = nativePipe ? null : new Pipe();
        async Task SimulatePipe()
        {
            using var channel = fixture.Writer.AsStream();
            async Task WriteLine(string line) => await channel.WriteAsync(Encoding.UTF8.GetBytes(line + "\n"), stop.Token);
            await WriteLine(MatrixPipe.Description);
            await foreach (Turn next in q.Reader.ReadAllAsync(stop.Token)) await WriteLine(MatrixPipe.Line(next));
        }
        var server = nativePipe ? MatrixPipe.Serve(q.Reader, stop.Token, "P2W." + pipeSuffix) : SimulatePipe();
        var descriptor = new Descriptor(1, "matrix-gyro", [new("wheel",-90,90,0)], []);
        var p = new Port("pipe", pipeSuffix, descriptor);
        var setup = DeviceMap.Default.Register([p]).Route(Role.Steering, new Binding(Role.Steering, descriptor.Id,"wheel",0,Degrees:360));
        var controller = new XInputPad(() => {}, (out Pad sample, out bool many) =>
        { sample = new Pad { Throttle = 160, Brake = 70, Buttons = 8 }; many = false; return true; });
        var (steer, mix) = Channels.Create(setup.Bind(null), true, controller,
            nativePipe ? null : port => new SerialProtocolProvider(port, fixture.Reader.AsStream()));
        using var bus = mix.Bus;
        try
        {
            bus.Open(default);
            mix.Pedals.Open(); mix.Buttons.Open();
            long seq = 0;
            q.Writer.TryWrite(new(++seq, 45, Environment.TickCount64 - 500));
            await Task.Delay(200);
            Require(!mix.Read(Stopwatch.GetTimestamp(), out var stale, out _) && stale.Buttons == 0 &&
                stale.Throttle == 0 && stale.Brake == 0, "old local snapshots must not arm vJoy");
            Pad pad = default;
            for (int i = 0; i < 150; i++)
            {
                q.Writer.TryWrite(new(++seq, 45, Environment.TickCount64));
                if (mix.Read(Stopwatch.GetTimestamp(), out pad, out _)) break;
                await Task.Delay(20);
            }
            Require(pad.Throttle == 160 && pad.Brake == 70 && pad.Buttons == 8, "original gamepad oil/brake/buttons");
            double deg = 0;
            steer.Drain(_ => deg = ((AbsoluteSource)steer).Degrees);
            Require(deg == 90, "named pipe feeds the external steering axis with 180° physical to 360° virtual");
            stop.Cancel();
            await UntilReady(() => !mix.Read(Stopwatch.GetTimestamp(), out pad, out _) &&
                pad.Buttons == 0 && pad.Brake == 0 && pad.Throttle == 0, "loss must zero the combined inputs");
        }
        finally
        {
            stop.Cancel();
            try { await server.WaitAsync(TimeSpan.FromSeconds(3)); }
            catch (OperationCanceledException) { }
            await bus.CloseAsync();
        }
        Console.WriteLine("PASS: Matrix-sized USB/BLE frame fixtures, corruption/replay/timeout, zero on explicit new session, P2W v1 + Matrix steering + controller pedals/buttons, fail-closed.");
    }
}
