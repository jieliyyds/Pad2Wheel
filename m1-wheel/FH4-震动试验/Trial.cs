using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Windows.Gaming.Input;

internal static class Program
{
    internal const int Port = 31364;
    private static readonly ManualResetEvent Stop = new ManualResetEvent(false);
    private static readonly ManualResetEvent Done = new ManualResetEvent(false);
    private static readonly ConsoleHandler HandleConsole = OnConsoleControl;

    private delegate bool ConsoleHandler(uint action);
    [DllImport("kernel32.dll")]
    private static extern bool SetConsoleCtrlHandler(ConsoleHandler handler, bool add);
    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);

    [MTAThread]
    private static int Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        if (args.Length == 1 && args[0] == "--self-test") return TrialTests.Run();
        if (args.Length == 1 && args[0] == "--check-controller")
        {
            Console.WriteLine("Windows 手柄接口可用，当前识别 {0} 个手柄。", Gamepad.Gamepads.Count);
            return 0;
        }
        SetConsoleCtrlHandler(HandleConsole, true);
        var clock = Stopwatch.StartNew();
        try
        {
            Console.WriteLine("Pad2Wheel | 地平线 4 震动试验");
            string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "OpenBot-G7ProWheelV1", "motion.bin");
            using (var motion = new MotionStatus(path))
            using (var receiver = CreateReceiver())
            {
                if (!motion.Fresh()) throw new InvalidOperationException("请先在 Pad2Wheel 启动 2.4G 体感，再重开试验。");
                using (var pad = TargetPad.Confirm(clock, Stop))
                {
                    if (pad == null) return 0;
                    if (!motion.Fresh()) throw new InvalidOperationException("体感已停止更新，请重开试验。");
                    pad.Set(0, 0.18);
                    try { Stop.WaitOne(100); }
                    finally { pad.Set(0, 0); }
                    if (Stop.WaitOne(0)) return 0;
                    Console.WriteLine("已尝试一次轻震。请切回《地平线 4》开车，窗口会在 3 分钟后退出。");
                    Run(clock, motion, receiver, pad);
                }
            }
        }
        catch (FileNotFoundException) { Console.WriteLine("请先在 Pad2Wheel 启动 2.4G 体感，再重开试验。"); }
        catch (DirectoryNotFoundException) { Console.WriteLine("请先在 Pad2Wheel 启动 2.4G 体感，再重开试验。"); }
        catch (UnauthorizedAccessException) { Console.WriteLine("Windows 未允许读取体感状态。请以管理员身份重开本工具。"); }
        catch (SocketException e)
        {
            Console.WriteLine(e.SocketErrorCode == SocketError.AddressAlreadyInUse
                ? "本机端口 31364 已被占用。请关闭占用端口的工具或旧试验窗口。"
                : "无法接收《地平线 4》的数据（" + e.SocketErrorCode + "）。");
        }
        catch (InvalidOperationException e) { Console.WriteLine(e.Message); }
        catch (Exception e) { Console.WriteLine("试验已停止。Windows 返回 0x{0:X8}。", e.HResult); }
        finally { Done.Set(); }
        if (!Stop.WaitOne(0) && !Console.IsInputRedirected)
        {
            Console.WriteLine("按回车关闭。");
            Console.ReadLine();
        }
        return 0;
    }

    private static bool OnConsoleControl(uint action)
    {
        Stop.Set();
        if (action != 0 && action != 1) Done.WaitOne(1200);
        return true;
    }

    internal static Socket CreateReceiver()
    {
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        try
        {
            socket.ExclusiveAddressUse = true;
            socket.Bind(new IPEndPoint(IPAddress.Loopback, Port));
            socket.Blocking = false;
            return socket;
        }
        catch { socket.Dispose(); throw; }
    }

    private static void Run(Stopwatch clock, MotionStatus motion, Socket receiver, TargetPad pad)
    {
        var output = new RumbleEffects(pad.Set);
        var buffer = new byte[1024];
        long until = clock.ElapsedMilliseconds + 180000;
        IntPtr lastWindow = IntPtr.Zero;
        uint lastPid = 0;
        bool gameWindow = false;
        bool dataReported = false;
        int drivingPackets = 0;
        try
        {
            while (!Stop.WaitOne(0) && clock.ElapsedMilliseconds < until)
            {
                long now = clock.ElapsedMilliseconds;
                if (!pad.Present()) { Console.WriteLine("手柄已断开或连接数变化，试验停止。"); break; }
                if (!motion.Fresh()) { Console.WriteLine("体感或 Pad2Wheel 已停止更新，试验停止。"); break; }
                IntPtr window = GetForegroundWindow();
                uint pid;
                GetWindowThreadProcessId(window, out pid);
                bool changed = window != lastWindow || pid != lastPid;
                if (changed)
                {
                    lastWindow = window;
                    lastPid = pid;
                    gameWindow = window != IntPtr.Zero && IsForza(pid);
                    output.Reset();
                }

                // Only process a bounded batch so incoming packets cannot delay stop checks.
                for (int i = 0; i < 24 && receiver.Poll(0, SelectMode.SelectRead); i++)
                {
                    int size;
                    try { size = receiver.Receive(buffer); }
                    catch (SocketException e)
                    {
                        if (e.SocketErrorCode == SocketError.WouldBlock) break;
                        if (e.SocketErrorCode == SocketError.MessageSize) continue;
                        throw;
                    }
                    if (!gameWindow || changed) continue;
                    DrivingData data;
                    if (!DrivingData.TryRead(buffer, size, out data)) continue;
                    if (data.Driving)
                    {
                        drivingPackets++;
                        if (!dataReported)
                        {
                            Console.WriteLine("已收到游戏驾驶数据。");
                            dataReported = true;
                        }
                    }
                    output.Feed(data, now);
                }
                output.Tick(now);
                if (Stop.WaitOne(10)) break;
            }
        }
        finally
        {
            output.Reset();
            Console.WriteLine("有效驾驶数据 {0} 份，换挡短震 {1} 次，打滑短震 {2} 次。",
                drivingPackets, output.Shifts, output.Slips);
            if (drivingPackets == 0) Console.WriteLine("请检查游戏的「数据输出」及 127.0.0.1:31364，并进入自由驾驶。");
        }
    }

    private static bool IsForza(uint pid)
    {
        if (pid == 0) return false;
        try
        {
            using (var process = Process.GetProcessById((int)pid))
                return process.ProcessName.Equals("ForzaHorizon4", StringComparison.OrdinalIgnoreCase);
        }
        catch (ArgumentException) { return false; }
        catch (InvalidOperationException) { return false; }
        catch (Win32Exception) { return false; }
    }
}

internal struct DrivingData
{
    internal bool Driving;
    internal uint Timestamp;
    internal float Speed, Slip;
    internal byte Gear;

    internal static bool TryRead(byte[] bytes, int size, out DrivingData frame)
    {
        frame = default(DrivingData);
        if (size != 323 && size != 324) return false;
        int race = BitConverter.ToInt32(bytes, 0);
        if (race != 0 && race != 1) return false;
        frame.Timestamp = BitConverter.ToUInt32(bytes, 4);
        if (race == 0) return true;
        frame.Driving = true;
        frame.Speed = BitConverter.ToSingle(bytes, 256);
        frame.Gear = bytes[319];
        if (!Valid(frame.Speed, 180) || frame.Speed < 0) return false;
        for (int offset = 180; offset < 196; offset += 4)
        {
            float slip = Math.Abs(BitConverter.ToSingle(bytes, offset));
            if (!Valid(slip, 200)) return false;
            frame.Slip = Math.Max(frame.Slip, slip);
        }
        return true;
    }

    private static bool Valid(float value, float limit) =>
        !float.IsNaN(value) && !float.IsInfinity(value) && value <= limit;
}

internal sealed class RumbleEffects
{
    private readonly Action<double, double> send;
    private bool hadData, slipping, pulsing;
    private long latest, pulseEnd, nextSlip, nextShift;
    private uint previousTimestamp;
    private byte previousGear;
    internal int Shifts { get; private set; }
    internal int Slips { get; private set; }

    internal RumbleEffects(Action<double, double> send) { this.send = send; }

    internal void Feed(DrivingData frame, long now)
    {
        if (!frame.Driving) { Reset(); return; }
        Tick(now);
        if (hadData && unchecked((int)(frame.Timestamp - previousTimestamp)) <= 0) return;

        bool shift = hadData && previousGear > 0 && previousGear < 11
            && frame.Gear > 0 && frame.Gear < 11 && frame.Gear != previousGear;
        previousTimestamp = frame.Timestamp;
        previousGear = frame.Gear;
        latest = now;
        hadData = true;
        if (frame.Speed < 3) { StopPulse(); slipping = false; return; }

        if (frame.Slip < 0.95f) slipping = false;
        if (shift && now >= nextShift)
        {
            nextShift = now + 200;
            Shifts++;
            Pulse(now, 0, 0.17, 90);
        }
        else if (!pulsing && !slipping && now >= nextSlip && frame.Slip > 1.15f)
        {
            slipping = true;
            nextSlip = now + 450;
            Slips++;
            Pulse(now, 0.13, 0.08, 120);
        }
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

internal sealed class TargetPad : IDisposable
{
    private readonly Gamepad pad;
    private int disconnected;
    private bool needsStop;
    private TargetPad(Gamepad pad)
    {
        this.pad = pad;
        Gamepad.GamepadRemoved += Removed;
    }

    private void Removed(object sender, Gamepad removed)
    {
        if (pad.Equals(removed)) Interlocked.Exchange(ref disconnected, 1);
    }

    internal static TargetPad Confirm(Stopwatch clock, WaitHandle stop)
    {
        var pads = Gamepad.Gamepads;
        if (pads.Count != 1) throw new InvalidOperationException("请只连接 G7 Pro 一个手柄，再开试验。");
        var pad = pads[0];
        var raw = RawGameController.FromGameController(pad);
        if (raw == null || !Supported(raw.HardwareVendorId, raw.HardwareProductId))
            throw new InvalidOperationException("Windows 没有识别到本试验支持的 G7 Pro 2.4G 手柄。");
        var target = new TargetPad(pad);
        try
        {
            Console.WriteLine("确认已只连接 G7 Pro 2.4G。请松开后按一下手柄的 A 键。");
            long until = clock.ElapsedMilliseconds + 20000;
            bool released = false;
            while (!stop.WaitOne(15) && clock.ElapsedMilliseconds < until)
            {
                if (!target.Present()) break;
                bool down = (pad.GetCurrentReading().Buttons & GamepadButtons.A) != 0;
                if (down && released) return target;
                if (!down) released = true;
            }
            target.Dispose();
            if (stop.WaitOne(0)) return null;
            throw new InvalidOperationException("未确认到手柄。请只保留 G7 Pro 并重开试验。");
        }
        catch { target.Dispose(); throw; }
    }

    internal static bool Supported(ushort vendor, ushort product) =>
        (vendor == 0x3537 && product == 0x1004) || (vendor == 0x045E && product == 0x02FF);

    internal bool Present()
    {
        var pads = Gamepad.Gamepads;
        return Volatile.Read(ref disconnected) == 0 && pads.Count == 1 && pad.Equals(pads[0]);
    }

    internal void Set(double left, double right)
    {
        bool on = left != 0 || right != 0;
        if (on && !Present()) throw new InvalidOperationException("手柄已断开或连接数变化，试验停止。");
        if (on) needsStop = true;
        pad.Vibration = new GamepadVibration { LeftMotor = left, RightMotor = right };
        if (!on) needsStop = false;
    }

    public void Dispose()
    {
        Gamepad.GamepadRemoved -= Removed;
        if (!needsStop || Volatile.Read(ref disconnected) != 0) return;
        try { Set(0, 0); }
        catch (Exception) { Console.WriteLine("Windows 未确认已停震。若持续震动，请关闭手柄。"); }
    }
}

internal sealed class MotionStatus : IDisposable
{
    private const int Size = 16 + 128 * 40;
    private readonly MemoryMappedFile map;
    private readonly MemoryMappedViewAccessor view;

    internal MotionStatus(string path)
    {
        using (var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            if (file.Length != Size) throw new InvalidOperationException("体感数据文件版本不匹配。");
            map = MemoryMappedFile.CreateFromFile(file, null, Size, MemoryMappedFileAccess.Read, HandleInheritability.None, false);
            try { view = map.CreateViewAccessor(0, Size, MemoryMappedFileAccess.Read); }
            catch { map.Dispose(); throw; }
        }
    }

    internal bool Fresh()
    {
        long sequence = view.ReadInt64(0);
        if (sequence <= 0) return false;
        long slot = 16 + (sequence % 128) * 40;
        if (view.ReadInt64(slot) != sequence) return false;
        long sample = view.ReadInt64(slot + 8), client = view.ReadInt64(8);
        return view.ReadInt64(slot) == sequence && StampsFresh(Stopwatch.GetTimestamp(), sample, client);
    }

    internal static bool StampsFresh(long now, long sample, long client) =>
        FreshStamp(now, sample) && FreshStamp(now, client);

    private static bool FreshStamp(long now, long stamp) =>
        stamp > 0 && now >= stamp && now - stamp < Stopwatch.Frequency / 4;

    public void Dispose() { view.Dispose(); map.Dispose(); }
}