using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace G7Pro;

internal sealed record HideRules(bool Active, bool Inverse, string[] Apps, string[] Devices)
{
    internal bool Same(HideRules next) => Active == next.Active && Inverse == next.Inverse &&
        SetEquals(Apps, next.Apps) && SetEquals(Devices, next.Devices);

    internal static bool SetEquals(string[] left, string[] right) =>
        new HashSet<string>(left, StringComparer.OrdinalIgnoreCase).SetEquals(right);
}

internal interface IHideRules : IDisposable
{
    HideRules Read();
}

internal sealed class HidHide : IHideRules
{
    // HidHide v1.5.230 control device contract. The handle is exclusive, and does not auto-register the caller.
    private readonly SafeFileHandle handle;

    private HidHide(SafeFileHandle handle) => this.handle = handle;

    internal static HidHide Open()
    {
        var handle = FileOpen(@"\\.\HidHide", 0x80000000, 7, IntPtr.Zero, 3, 0x80, IntPtr.Zero);
        if (!handle.IsInvalid) return new(handle);
        int error = Marshal.GetLastWin32Error();
        handle.Dispose();
        throw new InvalidOperationException(error switch
        {
            2 or 3 => "未检测到已运行的 HidHide。若已安装，请按安装提示重启。",
            32 or 33 => "HidHide 正被占用，请先关闭它的设置窗口。",
            _ => "暂时无法读取 HidHide，请关闭它的设置窗口后重试（Windows " + error + "）。"
        }, new Win32Exception(error));
    }

    internal static string NativePath(string path)
    {
        using var file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var buffer = new StringBuilder(32768);
        uint count = FinalPath(file, buffer, (uint)buffer.Capacity, 2);
        if (count == 0 || count >= buffer.Capacity || !buffer.ToString().StartsWith(@"\Device\", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("请选择本机磁盘上的游戏主程序。");
        return buffer.ToString();
    }

    public HideRules Read() => new(ReadFlag(2052), ReadFlag(2054), ReadList(2048), ReadList(2050));
    public void Dispose() => handle.Dispose();


    private bool ReadFlag(uint function)
    {
        byte[] buffer = new byte[1];
        if (Transfer(function, null, buffer) != 1 || buffer[0] > 1)
            throw new InvalidOperationException("HidHide 返回了无法识别的开关状态。");
        return buffer[0] == 1;
    }

    private string[] ReadList(uint function)
    {
        uint size = Transfer(function, null, null);
        if (size is < 2 or > 1024 * 1024 || size % 2 != 0)
            throw new InvalidOperationException("HidHide 返回了无法识别的名单大小。");
        byte[] buffer = new byte[size];
        uint read = Transfer(function, null, buffer);
        if (read != size || (read == 2 ? buffer[0] != 0 || buffer[1] != 0 : !buffer.AsSpan()[^4..].SequenceEqual(new byte[4])))
            throw new InvalidOperationException("HidHide 名单格式不完整。");
        return Encoding.Unicode.GetString(buffer).Split('\0', StringSplitOptions.RemoveEmptyEntries);
    }

    private uint Transfer(uint function, byte[] input, byte[] output)
    {
        if (input != null || function is not (2048 or 2050 or 2052 or 2054)) throw new InvalidOperationException();
        uint code = (32769u << 16) | (1u << 14) | (function << 2);
        if (!DeviceIoControl(handle, code, input, (uint)(input?.Length ?? 0), output,
            (uint)(output?.Length ?? 0), out uint used, IntPtr.Zero))
            throw new InvalidOperationException("HidHide 操作未通过（Windows " + Marshal.GetLastWin32Error() + "）。");
        return used;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle FileOpen(string path, uint access, uint sharing, IntPtr security,
        uint creation, uint attributes, IntPtr template);

    [DllImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint FinalPath(SafeFileHandle file, StringBuilder path, uint length, uint flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle file, uint code, byte[] input, uint inputLength,
        [Out] byte[] output, uint outputLength, out uint returned, IntPtr overlap);
}
