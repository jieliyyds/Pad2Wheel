using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

internal static class ControllerCheck
{
    private const uint PresentOnly = 0x100;
    private const string Receiver = @"USB\VID_3537&PID_1004\";
    private const string XboxId = @"\VID_045E&PID_02FF";

    private static void Main()
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        Console.WriteLine("Pad2Wheel | 手柄只读检查");
        string[] present = null;
        try
        {
            present = PresentDevices();
            Console.WriteLine("设备管理器：2.4G 接收器 {0}，Xbox 兼容设备节点 {1}",
                present.Count(IsReceiver), present.Count(IsXboxNode));
        }
        catch (Win32Exception error) { Console.WriteLine("设备管理器：读取失败（" + error.NativeErrorCode + "）"); }

        try { Console.WriteLine("Xbox 手柄接口（XInput）：可读取 {0} 个槽位", CountXInput()); }
        catch (Win32Exception error) { Console.WriteLine("Xbox 手柄接口：读取失败（" + error.NativeErrorCode + "）"); }
        catch (DllNotFoundException) { Console.WriteLine("Xbox 手柄接口：无法使用"); }
        catch (EntryPointNotFoundException) { Console.WriteLine("Xbox 手柄接口：无法使用"); }

        try { PrintHidHide(present); }
        catch (Win32Exception error) { Console.WriteLine("HidHide：读取失败（Windows " + error.NativeErrorCode + "）"); }
        catch (InvalidDataException) { Console.WriteLine("HidHide：返回的状态格式无法识别"); }

        Console.WriteLine("请截图发回以上结果。");
        if (!Console.IsInputRedirected) Console.ReadLine();
    }

    internal static bool IsReceiver(string id)
    {
        return id.StartsWith(Receiver, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsXboxNode(string id)
    {
        int start = id.IndexOf(XboxId, StringComparison.OrdinalIgnoreCase);
        if (start < 0) return false;
        int end = start + XboxId.Length;
        return end == id.Length || id[end] == '&' || id[end] == '\\';
    }

    internal static string[] PresentDevices()
    {
        uint length;
        uint result = CM_Get_Device_ID_List_SizeW(out length, null, PresentOnly);
        if (result != 0) throw new Win32Exception((int)result);
        var bytes = new byte[checked((int)length * 2)];
        result = CM_Get_Device_ID_ListW(null, bytes, length, PresentOnly);
        if (result != 0) throw new Win32Exception((int)result);
        return DecodeList(bytes);
    }

    private static int CountXInput()
    {
        int count = 0;
        for (uint slot = 0; slot < 4; slot++)
        {
            XInputState state;
            uint result = XInputGetState(slot, out state);
            if (result == 0) count++;
            else if (result != 1167) throw new Win32Exception((int)result);
        }
        return count;
    }

    private static void PrintHidHide(string[] present)
    {
        using (var handle = CreateFileW(@"\\.\HidHide", 0x80000000, 7, IntPtr.Zero, 3, 0x80, IntPtr.Zero))
        {
            if (handle.IsInvalid)
            {
                int error = Marshal.GetLastWin32Error();
                if (error != 2 && error != 3) throw new Win32Exception(error);
                Console.WriteLine("HidHide：未找到运行中的控制设备");
                return;
            }

            bool active = ReadFlag(handle, 2052);
            bool inverse = ReadFlag(handle, 2054);
            uint size = Query(handle, 2050, null);
            if (size < 2 || size > 1024 * 1024 || size % 2 != 0) throw new InvalidDataException();
            var bytes = new byte[size];
            if (Query(handle, 2050, bytes) != size || bytes[size - 1] != 0 || bytes[size - 2] != 0)
                throw new InvalidDataException();

            var listed = new HashSet<string>(DecodeList(bytes).Where(id => IsReceiver(id) || IsXboxNode(id)),
                StringComparer.OrdinalIgnoreCase);
            string connected = present == null ? "未知" : present.Count(listed.Contains).ToString();
            Console.WriteLine("HidHide：屏蔽 {0}，反向名单 {1}，名单中相关设备节点 {2}（当前连接 {3}）",
                active ? "开启" : "关闭", inverse ? "开启" : "关闭", listed.Count, connected);
        }
    }

    private static bool ReadFlag(SafeFileHandle handle, uint function)
    {
        var bytes = new byte[1];
        if (Query(handle, function, bytes) != 1 || bytes[0] > 1) throw new InvalidDataException();
        return bytes[0] != 0;
    }

    private static uint Query(SafeFileHandle handle, uint function, byte[] output)
    {
        uint code = (32769u << 16) | (1u << 14) | (function << 2);
        uint read;
        if (!DeviceIoControl(handle, code, IntPtr.Zero, 0, output, output == null ? 0u : (uint)output.Length,
            out read, IntPtr.Zero)) throw new Win32Exception(Marshal.GetLastWin32Error());
        return read;
    }

    private static string[] DecodeList(byte[] bytes)
    {
        return Encoding.Unicode.GetString(bytes).Split(new[] { '\0' }, StringSplitOptions.RemoveEmptyEntries);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XInputState
    {
        public uint PacketNumber;
        public ushort Buttons;
        public byte LeftTrigger, RightTrigger;
        public short LeftX, LeftY, RightX, RightY;
    }

    [DllImport("xinput1_4.dll")]
    private static extern uint XInputGetState(uint slot, out XInputState state);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint CM_Get_Device_ID_List_SizeW(out uint length, string filter, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint CM_Get_Device_ID_ListW(string filter, [Out] byte[] buffer, uint length, uint flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security,
        uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint code, IntPtr input, uint inputLength,
        [Out] byte[] output, uint outputLength, out uint read, IntPtr overlap);
}
