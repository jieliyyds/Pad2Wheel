using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;

internal static class TrialTests
{
    internal static int Run()
    {
        try
        {
            DatagramAndEffects();
            MotionAndTarget();
            Console.WriteLine("PASS: loopback UDP, both FH4 packet lengths, motor bounds, shift/slip, menu, timeout, reset, device IDs, motion gate");
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }

    private static void DatagramAndEffects()
    {
        var data = new byte[324];
        Write(data, 0, BitConverter.GetBytes(1));
        Write(data, 4, BitConverter.GetBytes(51u));
        Write(data, 256, BitConverter.GetBytes(12f));
        Write(data, 188, BitConverter.GetBytes(-0.42f));
        data[319] = 3;
        using (var receiver = Program.CreateReceiver())
        using (var sender = new UdpClient())
        {
            var local = (IPEndPoint)receiver.LocalEndPoint;
            Check(local.Address.Equals(IPAddress.Loopback), "listen scope");
            try
            {
                using (var duplicate = Program.CreateReceiver()) throw new InvalidOperationException("duplicate bind accepted");
            }
            catch (SocketException error)
            {
                Check(error.SocketErrorCode == SocketError.AddressAlreadyInUse ||
                    error.SocketErrorCode == SocketError.AccessDenied, "exclusive bind refused");
            }
            sender.Send(data, data.Length, local);
            Check(receiver.Poll(500000, SelectMode.SelectRead), "loopback timed out");
            var buffer = new byte[1024];
            Check(receiver.Receive(buffer) == 324, "datagram length");
            data = buffer;
        }
        DrivingData frame;
        Check(DrivingData.TryRead(data, 324, out frame) && frame.Driving && frame.Timestamp == 51 &&
            frame.Speed == 12 && frame.Gear == 3 && frame.Slip == 0.42f, "field offsets");
        Check(DrivingData.TryRead(data, 323, out frame), "323-byte variant");
        Check(!DrivingData.TryRead(data, 311, out frame), "foreign datagram");
        Write(data, 184, BitConverter.GetBytes(float.NaN));
        Check(!DrivingData.TryRead(data, 324, out frame), "unsafe numeric input");

        var writes = new List<bool>();
        var effects = new RumbleEffects((left, right) =>
        {
            Check(left >= 0 && left <= 0.18 && right >= 0 && right <= 0.18, "motor strength");
            writes.Add(left != 0 || right != 0);
        });
        frame = new DrivingData { Driving = true, Gear = 3, Speed = 12, Timestamp = 1 };
        effects.Feed(frame, 1);
        Check(writes.Count == 0, "first gear is not a shift");
        frame.Gear = 4;
        effects.Feed(frame, 10);
        Check(writes.Count == 0, "duplicates do not trigger a shift");
        frame.Timestamp = 2;
        effects.Feed(frame, 11);
        Check(effects.Shifts == 1 && writes[0], "shift pulse");
        effects.Tick(101);
        Check(writes.Count == 2 && !writes[1], "shift pulse stopped");
        frame.Timestamp = 3;
        frame.Slip = 1.4f;
        effects.Feed(frame, 120);
        Check(effects.Slips == 1 && writes[2], "slip pulse");
        effects.Reset();
        Check(writes.Count == 4 && !writes[3], "foreground reset stopped pulse");
        frame.Timestamp++;
        frame.Slip = 0;
        effects.Feed(frame, 150);
        frame.Timestamp++;
        frame.Gear = 5;
        effects.Feed(frame, 250);
        Check(writes.Count == 5 && writes[4], "second shift");
        frame.Driving = false;
        effects.Feed(frame, 253);
        Check(writes.Count == 6 && !writes[5], "menu stopped pulse");
        frame.Driving = true;
        frame.Timestamp++;
        effects.Feed(frame, 620);
        frame.Timestamp++;
        frame.Slip = 1.5f;
        effects.Feed(frame, 630);
        effects.Tick(900);
        Check(writes.Count == 8 && !writes[7], "timeout stopped pulse");
    }

    private static void MotionAndTarget()
    {
        Check(TargetPad.Supported(0x3537, 0x1004), "native receiver");
        Check(TargetPad.Supported(0x045E, 0x02FF), "Xbox identity");
        Check(!TargetPad.Supported(0x045E, 0x028E), "other device rejected");
        var now = Stopwatch.Frequency * 10;
        Check(MotionStatus.StampsFresh(now, now, now - 1), "fresh timestamps");
        Check(!MotionStatus.StampsFresh(now, now, now - Stopwatch.Frequency / 4), "stale client");
        Check(!MotionStatus.StampsFresh(now, now - Stopwatch.Frequency / 4, now), "stale motion");
        Check(!MotionStatus.StampsFresh(now, now + 1, now), "future sample");

        string path = Path.Combine(Path.GetTempPath(), "FH4 体感自测 " + Guid.NewGuid().ToString("N"));
        try
        {
            var bytes = new byte[16 + 128 * 40];
            Write(bytes, 0, BitConverter.GetBytes(1L));
            Write(bytes, 56, BitConverter.GetBytes(1L));
            long stamp = Stopwatch.GetTimestamp();
            Write(bytes, 8, BitConverter.GetBytes(stamp));
            Write(bytes, 64, BitConverter.GetBytes(stamp));
            File.WriteAllBytes(path, bytes);
            using (var motion = new MotionStatus(path)) Check(motion.Fresh(), "read fresh motion from real map");
        }
        finally { File.Delete(path); }
    }

    private static void Write(byte[] buffer, int offset, byte[] value)
    { Buffer.BlockCopy(value, 0, buffer, offset, value.Length); }

    private static void Check(bool ok, string label)
    { if (!ok) throw new InvalidOperationException(label); }
}