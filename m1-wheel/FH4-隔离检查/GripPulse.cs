using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using G7Probe;

internal static class GripPulse
{
    private const uint A = 1u << 0;
    private const uint B = 1u << 1;
    private const ushort LeftStrength = 13107;
    private const int PulseMilliseconds = 160;
    private static volatile bool cancelled;

    private static int Main()
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        Console.CancelKeyPress += delegate(object sender, ConsoleCancelEventArgs args)
        {
            args.Cancel = true;
            cancelled = true;
        };
        Console.WriteLine("Pad2Wheel | G7 Pro 握把短震");
        int result = 0;
        try { Run(); }
        catch (UserIssue error) { Console.WriteLine(error.Message); result = 1; }
        catch (Win32Exception error) { Console.WriteLine("设备状态读取失败。状态码 " + error.NativeErrorCode + "。"); result = 1; }
        catch (DllNotFoundException) { Console.WriteLine("系统的 Xbox 手柄接口不可用。"); result = 1; }
        catch (EntryPointNotFoundException) { Console.WriteLine("系统的 Xbox 手柄接口不可用。"); result = 1; }

        Console.WriteLine("请截图发回结果。按回车关闭。");
        if (!Console.IsInputRedirected && !cancelled) Console.ReadLine();
        return result;
    }

    private static void Run()
    {
        string receiver = RequireReceiver();
        Pad unused;
        int slot = RequireSlot(Pad.ReadSlot, -1, out unused);
        Console.WriteLine("已找到一个 G7 Pro 2.4G 接收器，Xbox 接口有一个可读槽位。");
        ConfirmButton(slot, A, "A");
        ConfirmButton(slot, B, "B");
        if (!string.Equals(receiver, RequireReceiver(), StringComparison.OrdinalIgnoreCase))
            throw new UserIssue("接收器有变化。未发送震动，请重新开始。");

        CheckCancelled();
        RequireSlot(Pad.ReadSlot, slot, out unused);
        Console.WriteLine("已读到 A、B 按键。现在试一次左握把短震。");
        CheckCancelled();
        Pulse((uint)slot, WriteVibration, Thread.Sleep);
        Console.WriteLine("Windows 已接受短震与停止指令。请确认左握把有没有震一下。");
    }

    private static string RequireReceiver()
    {
        string[] receivers = ControllerCheck.PresentDevices().Where(ControllerCheck.IsReceiver).ToArray();
        if (receivers.Length != 1)
            throw new UserIssue("找到 " + receivers.Length + " 个 G7 Pro 2.4G 接收器。只保留一个后再测。未发送震动。");
        return receivers[0];
    }

    internal static int RequireSlot(Func<uint, Pad?> read, int expected, out Pad pad)
    {
        int slot = Pad.Single(read, out pad);
        if (slot == -2) throw new UserIssue("Xbox 接口读到多个手柄。请只保留 G7 Pro。未发送震动。");
        if (slot < 0) throw new UserIssue("Xbox 接口没有读到手柄。请确认 G7 Pro 已亮起并连上接收器。未发送震动。");
        if (expected >= 0 && expected != slot) throw new UserIssue("手柄槽位有变化。未发送震动，请重新开始。");
        return slot;
    }

    private static void ConfirmButton(int slot, uint button, string label)
    {
        Console.WriteLine("松开手柄按键，再按一下 " + label + " 并松开。");
        var timer = Stopwatch.StartNew();
        int stage = 0;
        while (timer.ElapsedMilliseconds < 20000)
        {
            CheckCancelled();
            Pad pad;
            RequireSlot(Pad.ReadSlot, slot, out pad);
            stage = NextStage(stage, pad.Buttons, button);
            if (stage == 3) return;
            Thread.Sleep(15);
        }
        throw new UserIssue("等待 " + label + " 按键超时。未发送震动。");
    }

    internal static int NextStage(int stage, uint buttons, uint requested)
    {
        if ((stage == 0 || stage == 2) && buttons == 0) return stage + 1;
        if (stage == 1 && buttons == requested) return 2;
        return stage;
    }

    private static void CheckCancelled()
    {
        if (cancelled) throw new UserIssue("测试已取消。");
    }

    internal static void Pulse(uint slot, Func<uint, ushort, uint> write, Action<int> wait)
    {
        uint start;
        uint stop;
        try
        {
            start = write(slot, LeftStrength);
            if (start == 0) wait(PulseMilliseconds);
        }
        finally { stop = write(slot, 0); }

        if (stop != 0) throw new UserIssue("Windows 未确认停止震动。若握把还在震，请关掉手柄电源。状态码 " + stop + "。");
        if (start != 0) throw new UserIssue("Windows 未接受震动指令。状态码 " + start + "。");
    }

    private static uint WriteVibration(uint slot, ushort left)
    {
        var motors = new Vibration { Left = left, Right = 0 };
        return XInputSetState(slot, ref motors);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Vibration
    {
        public ushort Left, Right;
    }

    [DllImport("xinput1_4.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint XInputSetState(uint slot, ref Vibration motors);
}