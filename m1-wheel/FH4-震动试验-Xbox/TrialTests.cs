using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using G7Probe;

internal static class TrialTests
{
    internal static int Run()
    {
        try
        {
            DatagramAndEffects();
            MotionAndTarget();
            ControllerSelection();
            Console.WriteLine("PASS: loopback UDP, both FH4 packet lengths, motor bounds, shift/slip, menu, timeout, reset, pinned receiver and Xbox slot, motion gate");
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
            Check(left >= 0 && left <= 0.20 && right == 0, "motor strength");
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

    private static void ControllerSelection()
    {
        const string receiver = @"USB\VID_3537&PID_1004\TEST";
        string[] devices = { receiver, @"HID\VID_1234&PID_5678\OTHER" };
        int connectedSlot = 2;
        bool extraPad = false;
        uint stopResult = 0;
        var writes = new List<ushort>();
        using (var pad = new TargetPad(receiver, 2, () => devices,
            index => index == connectedSlot || (index == 0 && extraPad) ? new Pad() : (Pad?)null,
            (index, left, right) =>
            {
                Check(index == 2 && right == 0, "pinned slot and left motor");
                writes.Add(left);
                return left == 0 ? stopResult : 0;
            }))
        {
            Check(pad.Present(), "confirmed slot readable");
            pad.Set(1, 0);
            Check(writes.Count == 1 && writes[0] == 13107, "limit to 20 percent");
            extraPad = true;
            Reject(() => pad.Set(0.17, 0), "additional slot");
            stopResult = 5;
            Reject(() => pad.Set(0, 0), "stop failure checked");
            stopResult = 0;
            pad.Set(0, 0);
            Check(writes.Count == 3 && writes[1] == 0 && writes[2] == 0, "stop retried on original slot");
            extraPad = false;
            devices = new[] { receiver, receiver + "2" };
            Reject(() => pad.Set(0.17, 0), "second receiver");
            devices = new[] { receiver + "2" };
            Reject(() => pad.Set(0.17, 0), "receiver replaced");
            devices = new[] { receiver };
            connectedSlot = 1;
            Check(!pad.Present(), "slot changed");
            Reject(() => pad.Set(0.17, 0), "another slot cannot take over");
            connectedSlot = 2;
            pad.Set(0.13, 0);
            connectedSlot = -1;
            Check(!pad.Present(), "disconnected");
            stopResult = 1167;
            pad.Dispose();
            Check(writes.Count == 5 && writes[4] == 0, "disconnect cleanup");
        }
        Check(writes.Count == 5, "no further API writes after cleanup");
    }

    private static void Reject(Action action, string label)
    {
        try { action(); }
        catch (InvalidOperationException) { return; }
        throw new InvalidOperationException(label);
    }

    private static void MotionAndTarget()
    {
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