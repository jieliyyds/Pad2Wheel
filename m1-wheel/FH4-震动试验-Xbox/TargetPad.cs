using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using G7Probe;

internal sealed class TargetPad : IDisposable
{
    internal const string ConnectionChanged = "手柄连接有变化，试验已停止。请保留一只 G7 Pro 并重开试验。";
    private readonly string receiver;
    private readonly int slot;
    private readonly Func<string[]> devices;
    private readonly Func<uint, Pad?> read;
    private readonly Func<uint, ushort, ushort, uint> write;
    private bool needsStop;

    internal TargetPad(string receiver, int slot, Func<string[]> devices, Func<uint, Pad?> read,
        Func<uint, ushort, ushort, uint> write)
    {
        this.receiver = receiver;
        this.slot = slot;
        this.devices = devices;
        this.read = read;
        this.write = write;
    }

    internal static TargetPad Confirm(Stopwatch clock, WaitHandle stop)
    {
        var receivers = Receivers(ControllerCheck.PresentDevices());
        if (receivers.Length != 1)
            throw new InvalidOperationException("检测到 " + receivers.Length + " 个 G7 Pro 2.4G 接收器。只保留一个后再试。");
        Pad unused;
        int current = GripPulse.RequireSlot(Pad.ReadSlot, -1, out unused);
        var target = new TargetPad(receivers[0], current, ControllerCheck.PresentDevices, Pad.ReadSlot, Write);
        Console.WriteLine("找到 G7 Pro 2.4G 和一个可读取的 Xbox 手柄。保持试验窗口在前台。");
        if (!target.ConfirmButton(clock, stop, 1, "A") || !target.ConfirmButton(clock, stop, 2, "B"))
            return null;
        if (!target.SameDevice()) throw new InvalidOperationException(ConnectionChanged);
        return target;
    }

    internal static void PrintDetection()
    {
        int receivers = Receivers(ControllerCheck.PresentDevices()).Length;
        Pad unused;
        int current = Pad.Single(Pad.ReadSlot, out unused);
        Console.WriteLine("检测结果，G7 Pro 2.4G 接收器 {0} 个，Xbox 手柄 {1}。", receivers,
            current == -2 ? "多个" : current >= 0 ? "1 个" : "0 个");
    }

    private static string[] Receivers(string[] nodes) => nodes.Where(ControllerCheck.IsReceiver).ToArray();

    private bool ConfirmButton(Stopwatch clock, WaitHandle stop, uint button, string label)
    {
        Console.WriteLine("松开手柄按键，再按一下 " + label + " 并松开。");
        long until = clock.ElapsedMilliseconds + 20000;
        int stage = 0;
        while (!stop.WaitOne(15) && clock.ElapsedMilliseconds < until)
        {
            Pad unused;
            int current = Pad.Single(read, out unused);
            if (current != slot) throw new InvalidOperationException(ConnectionChanged);
            stage = GripPulse.NextStage(stage, unused.Buttons, button);
            if (stage == 3) return true;
        }
        if (stop.WaitOne(0)) return false;
        throw new InvalidOperationException("等待 " + label + " 按键超时。请重开试验。");
    }

    internal bool Present() => read((uint)slot).HasValue;

    private bool SameDevice()
    {
        var receivers = Receivers(devices());
        if (receivers.Length != 1 || !receiver.Equals(receivers[0], StringComparison.OrdinalIgnoreCase))
            return false;
        Pad unused;
        return Pad.Single(read, out unused) == slot;
    }

    internal void Set(double left, double right)
    {
        bool on = left != 0 || right != 0;
        if (on && !SameDevice()) throw new InvalidOperationException(ConnectionChanged);
        if (!on && !needsStop) return;
        if (on) needsStop = true;
        uint code = write((uint)slot, Strength(left), Strength(right));
        if (!on && (code == 0 || code == 1167))
        {
            needsStop = false;
            return;
        }
        if (code != 0)
            throw new InvalidOperationException(on
                ? "Windows 未接受震动指令。状态码 " + code + "。"
                : "Windows 未确认停止震动。状态码 " + code + "。");
    }

    private static ushort Strength(double value) =>
        (ushort)Math.Round(Math.Max(0, Math.Min(0.20, value)) * ushort.MaxValue);

    public void Dispose()
    {
        try { Set(0, 0); }
        catch (Exception) { Console.WriteLine("Windows 未确认停止震动。若握把还在震，请关掉手柄电源。"); }
    }

    private static uint Write(uint index, ushort left, ushort right)
    {
        var vibration = new Vibration { Left = left, Right = right };
        return XInputSetState(index, ref vibration);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Vibration
    {
        public ushort Left, Right;
    }

    [DllImport("xinput1_4.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint XInputSetState(uint index, ref Vibration vibration);
}
