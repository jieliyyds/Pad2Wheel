using System.IO;
using System.Runtime.InteropServices;
using G7Probe;
using Microsoft.Win32;

namespace G7Pro;

internal static class EnvironmentCheck
{
    private const string Key = @"System\CurrentControlSet\Control\MediaProperties\PrivateProperties\Joystick\OEM\VID_1234&PID_BEAD";
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int DeviceSetting(uint id);

    private static bool Marked(RegistryKey root)
    {
        using var key = root.OpenSubKey(Key, false);
        return key?.GetValue("OEMData") is byte[] data && data.Length > 0 && (data[0] & 0x40) != 0;
    }

    internal static (string Axes, string Hats, string Racing) Run()
    {
        bool user = Marked(Registry.CurrentUser), machine = Marked(Registry.LocalMachine);
        string mark = user && machine ? "● 已启用（两处）" : user || machine ? "一处已启用" : "未标记";
        try
        {
            IntPtr module = DesktopVJoy.Instance.Module;
            using var probe = new VJoy(false, module);
            int Read(string name)
            {
                return NativeLibrary.TryGetExport(module, name, out IntPtr export)
                    ? Marshal.GetDelegateForFunctionPointer<DeviceSetting>(export)(1) : -1;
            }
            int count = Read("GetVJDButtonNumber");
            int hat = Read("GetVJDDiscPovNumber");
            int ffb = Read("IsDeviceFfb");
            string found = hat < 0 || ffb < 0 ? "接口未报告" : $"四向帽 {hat} · 力回馈 {(ffb != 0 ? "开" : "关")}";
            return ($"● 三轴 · {count} 键", found, mark);
        }
        catch (UserIssue error)
        {
            return (File.Exists(VJoy.LibraryPath) ? error.Message : "未安装 vJoy", "待 vJoy 可用", mark);
        }
    }
}
