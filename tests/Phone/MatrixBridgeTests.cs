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

        Turn? Step(Motion motion, uint seq, short z, long at, uint? deviceMs = null, short x = 557, short y = -216) =>
            motion.Offer(new(new Packet(seq, deviceMs ?? seq * 20, x, y, z), at), at);

        // 8.7°/s constant X (not a steering input), small selected-axis offset.
        var actual = new Motion(2, false);
        var inverse = new Motion(2, true);
        var control = new Motion(2, false);
        long time = 1000;
        for (uint i = 1; i <= 21; i++)
        {
            time += 20;
            var ordinary = Step(control, i, 32, time, x: 0, y: 0);
            var normal = Step(actual, i, 32, time, x: (short)(557 + i % 3));
            var reversed = Step(inverse, i, 32, time);
            Require(i == 21 ? normal?.Degrees == 0 && reversed?.Degrees == 0 : normal == null && reversed == null,
                "unassigned constant X bias must not prevent startup");
            Require(i == 21 ? ordinary?.Degrees == 0 : ordinary == null,
                "startup waits for a full stationary sample window");
        }
        var moving = new Motion(2, false);
        var varying = new Motion(2, false);
        var wobbly = new Motion(2, false);
        var backlog = new Motion(2, false);
        var skipped = new Motion(2, false);
        var staleStartup = new Motion(2, false);
        for (uint i = 1; i <= 50; i++)
        {
            long at = i * 20;
            Require(Step(moving, i, 557, at) == null, "constant selected-axis rotation above 5°/s cannot arm");
            Require(Step(varying, i, (short)((i % 2 == 0 ? 3 : -3) * 64), at) == null,
                "changing selected-axis rotation below 5°/s cannot arm");
            Require(Step(wobbly, i, 32, at, x: (short)(i % 2 == 0 ? 490 : 625)) == null,
                "changing unused-axis rates are distinct from a constant offset");
            Require(Step(backlog, i, 32, 1500) == null, "a buffered burst cannot substitute for elapsed host time");
            Require(Step(skipped, i * 2, 32, at) == null, "sequence gaps cannot complete calibration");
            Require(staleStartup.Offer(new(new Packet(i, i * 20, 557, 0, 32), at), at + 200) == null,
                "stale startup frames cannot arm");
        }
        Require(staleStartup.LastAt == null, "stale startup frames never refresh the link");
        var noLink = new Motion(2, false);
        Require(Step(noLink, 1, 32, 10) == null && Step(noLink, 1, 32, 60) == null && noLink.LastAt == 10,
            "duplicate startup frame cannot arm or prevent a timeout");
        try { Step(noLink, 2, 32, 210); throw new Exception("startup link timeout accepted"); }
        catch (InvalidDataException) { }
        var invalidStartup = new Motion(2, false);
        try { Step(invalidStartup, 1, short.MaxValue, 20); throw new Exception("saturated startup frame accepted"); }
        catch (InvalidDataException) { }
        Require(invalidStartup.LastAt == null, "saturated startup frame never refreshes the link");
        var interrupted = new Motion(2, false);
        for (uint i = 1; i <= 42; i++)
        {
            var turn = Step(interrupted, i, i == 21 ? (short)557 : (short)32, i * 20);
            Require(i == 42 ? turn?.Degrees == 0 : turn == null,
                "movement right before zeroing restarts the full window");
        }

        double pos = Step(actual, 22, 3232, time += 20).Value.Degrees;
        Require(pos > 0 && Step(inverse, 22, 3232, time).Value.Degrees == -pos, "axis direction");
        for (uint i = 23; i < 99; i++)
            pos = Step(actual, i, 3232, time += 20).Value.Degrees;
        Require(pos > 60 && Step(actual, 99, 32, time += 20).Value.Degrees >= pos, "no clamping before the declared range");
        double held = Step(actual, 100, 32, time += 20).Value.Degrees;
        Require(Step(actual, 101, 32, time += 20).Value.Degrees == held, "holding position cannot silently recenter");
        Require(Step(actual, 101, 32, time + 50) == null && actual.LastAt == time, "duplicates never refresh liveness");
        try { Step(actual, 102, 0, time + 200); throw new Exception("timeout accepted"); }
        catch (InvalidDataException) { }
        try { Step(inverse, 21, 0, time); throw new Exception("backward sequence accepted"); }
        catch (InvalidDataException) { }

        // Produce a real calibrated 45° angle for the wire/mixer check.
        var routed = new Motion(2, false);
        for (uint i = 1; i <= 66; i++)
            Step(routed, i, i <= 21 ? (short)32 : (short)3232, i * 20);
        var routedTurn = Step(routed, 67, 32, 67 * 20).Value;
        Require(routedTurn.Degrees == 45, "chosen-axis integration does not use the unassigned bias");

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
            q.Writer.TryWrite(new(++seq, routedTurn.Degrees, Environment.TickCount64 - 500));
            await Task.Delay(200);
            Require(!mix.Read(Stopwatch.GetTimestamp(), out var stale, out _) && stale.Buttons == 0 &&
                stale.Throttle == 0 && stale.Brake == 0, "old local snapshots must not arm vJoy");
            Pad pad = default;
            for (int i = 0; i < 150; i++)
            {
                q.Writer.TryWrite(new(++seq, routedTurn.Degrees, Environment.TickCount64));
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
        Console.WriteLine("PASS: Matrix-sized USB/BLE frame fixtures, off-axis bias vs motion, corruption/replay/timeout, startup zero, P2W v1 + Matrix steering + controller pedals/buttons, fail-closed.");
    }
}
