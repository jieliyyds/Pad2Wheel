using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace G7Pro.Extensions;

// All paths originate from Windows enumeration, never from a deserialized file.
internal static class WindowsPorts
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Dcb
    {
        public uint Size, Baud, Flags;
        public ushort Reserved, XonLimit, XoffLimit;
        public byte Bits, Parity, Stops, Xon, Xoff, Error, Eof, Event;
        public ushort Reserved2;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct Timeouts { public uint Interval, PerByte, Total, SendByte, SendTotal; }
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, uint shared, IntPtr security, uint creation, uint flags, IntPtr template);
    [DllImport("kernel32.dll")] private static extern bool SetCommState(SafeFileHandle h, ref Dcb config);
    [DllImport("kernel32.dll")] private static extern bool SetCommTimeouts(SafeFileHandle h, ref Timeouts time);
    [DllImport("kernel32.dll")] private static extern bool PurgeComm(SafeFileHandle h, uint flags);
    [DllImport("hid.dll")] private static extern void HidD_GetHidGuid(out Guid guid);
    [DllImport("cfgmgr32.dll", CharSet=CharSet.Unicode)]
    private static extern int CM_Get_Device_Interface_List_Size(out int size, ref Guid guid, string id, uint flags);
    [DllImport("cfgmgr32.dll", CharSet=CharSet.Unicode)]
    private static extern int CM_Get_Device_Interface_List(ref Guid guid, string id, [Out] char[] list, int size, uint flags);
    internal static string[] Com()
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DEVICEMAP\SERIALCOMM");
        return key?.GetValueNames().Select(n => key.GetValue(n) as string).Where(s => new Port("com", s).Valid).Distinct().Order().ToArray() ?? [];
    }
    internal static Stream OpenCom(string name)
    {
        if (!Com().Contains(name)) throw new IOException("未发现串口。");
        var handle = CreateFile(@"\\.\" + name, 0xc0000000, 0, 0, 3, 0x40000000, 0);
        try
        {
            // 115200 8N1, no flow control. Return as soon as any byte arrives.
            var config = new Dcb { Size = (uint)Marshal.SizeOf<Dcb>(), Bits = 8, Baud = 115200, Flags = 1, Xon = 17, Xoff = 19 };
            var time = new Timeouts { Interval = uint.MaxValue, PerByte = uint.MaxValue, Total = 3000 };
            if (handle.IsInvalid || !SetCommState(handle, ref config) || !SetCommTimeouts(handle, ref time) || !PurgeComm(handle, 8))
                throw new IOException("串口被占用或不支持 115200 8N1。");
            return new FileStream(handle, FileAccess.Read, 1, true);
        }
        catch { handle.Dispose(); throw; }
    }
    // Keep the generic provider policy unchanged; only the explicitly requested
    // 8K verification may examine the exact 10FC paths with IG collections.
    internal static bool IsEightKPath(string path)
    {
        const string product = @"\\?\HID#VID_3537&PID_10FC";
        return path.Length > product.Length && path.StartsWith(product,StringComparison.OrdinalIgnoreCase) &&
            path[product.Length] is '&' or '#';
    }
    internal static bool AllowedHidPath(string path, bool onlyEightK = false)
    {
        if (onlyEightK) return IsEightKPath(path);
        var canonical=path.ToUpperInvariant();
        return canonical.StartsWith(@"\\?\HID#VID_", StringComparison.Ordinal) && !canonical.Contains("VID_1234&PID_BEAD") &&
            !canonical.Contains("&IG_"); // vJoy or XInput
    }
    internal static IEnumerable<(string Key,string Path)> Hid(bool onlyEightK = false)
    {
        HidD_GetHidGuid(out var guid);
        if (CM_Get_Device_Interface_List_Size(out int n, ref guid, null, 0) != 0 || n is < 2 or > 1048576) yield break;
        var data = new char[n];
        if (CM_Get_Device_Interface_List(ref guid, null, data, n, 0) != 0) yield break;
        foreach (string path in new string(data).Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            var canonical = path.ToUpperInvariant();
            if (!AllowedHidPath(path, onlyEightK)) continue;
            yield return (Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)))[..32], path);
        }
    }
    internal static SafeFileHandle Open(string path, bool read)
    {
        var h = CreateFile(path, read ? 0x80000000u : 0, 3, 0, 3, 0x40000000, 0);
        if (!h.IsInvalid) return h;
        h.Dispose();
        throw new Win32Exception();
    }
}

// Win64 hidpi.h. Resolve fields by the preparsed report descriptor, not vendor byte offsets.
// Accept one complete absolute input report. Incomplete/multiple report IDs fail closed.
internal sealed class GenericHIDProvider(Port port) : LiveProvider(port)
{
    [StructLayout(LayoutKind.Explicit, Size=64)]
    internal struct Caps
    {
        [FieldOffset(0)] public ushort Usage;
        [FieldOffset(2)] public ushort Page;
        [FieldOffset(4)] public ushort Size;
        [FieldOffset(46)] public ushort Buttons;
        [FieldOffset(48)] public ushort Values;
        [FieldOffset(50)] public ushort Count;
    }
    [StructLayout(LayoutKind.Explicit, Size=72)]
    internal struct Field
    {
        [FieldOffset(0)] public ushort Page;
        [FieldOffset(2)] public byte ReportId;
        [FieldOffset(3)] public byte Alias;
        [FieldOffset(12)] public byte Range;
        [FieldOffset(15)] public byte Absolute;
        [FieldOffset(16)] public byte HasNull;
        [FieldOffset(18)] public ushort Bits;
        [FieldOffset(20)] public ushort Count;
        [FieldOffset(40)] public int Min;
        [FieldOffset(44)] public int Max;
        [FieldOffset(56)] public ushort Usage;
        [FieldOffset(58)] public ushort LastUsage;
        [FieldOffset(68)] public ushort Index;
        [FieldOffset(70)] public ushort LastIndex;
    }
    [StructLayout(LayoutKind.Sequential)]
    internal struct Datum { public ushort Index, Reserved; public uint Raw; }
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("hid.dll", ExactSpelling=true)] private static extern byte HidD_GetProductString(SafeFileHandle device, [Out] byte[] buffer, uint bytes);
    [DllImport("hid.dll")] private static extern byte HidD_GetPreparsedData(SafeFileHandle device, out IntPtr preparsed);
    [DllImport("hid.dll")] private static extern byte HidD_FreePreparsedData(IntPtr preparsed);
    [DllImport("hid.dll")] private static extern byte HidD_FlushQueue(SafeFileHandle device);
    [DllImport("hid.dll")] private static extern int HidP_GetCaps(IntPtr p, out Caps caps);
    [DllImport("hid.dll")] private static extern int HidP_GetValueCaps(int type, [Out] Field[] fields, ref ushort count, IntPtr p);
    [DllImport("hid.dll")] private static extern int HidP_GetButtonCaps(int type, [Out] Field[] fields, ref ushort count, IntPtr p);
    [DllImport("hid.dll")] private static extern int HidP_GetData(int type, [Out] Datum[] values, ref uint length, IntPtr p, byte[] report, uint size);
    private const int Ok = 0x110000;
    internal sealed class Layout
    {
        private readonly List<Field> axes = [], keys = [];
        internal readonly Descriptor Description;
        internal readonly byte Id;
        internal Layout(string address, Caps caps, Field[] values, Field[] buttons)
        {
            var fields = values.Concat(buttons).ToArray();
            if (caps.Page != 1 || caps.Usage is not (4 or 5 or 8) || fields.Length == 0 ||
                fields.Any(f => f.ReportId != fields[0].ReportId || f.Alias != 0))
                throw new InvalidDataException("需要单份完整的摇杆、手柄或多轴控制器报告。");
            Id = fields[0].ReportId;
            foreach (var f in values)
            {
                bool desktop = f.Page == 1 && f.Usage is >= 0x30 and <= 0x38;
                bool simulation = f.Page == 2 && f.Usage is >= 0xc4 and <= 0xc8;
                if (!desktop && !simulation) continue;
                if (f.Absolute == 0 || f.HasNull != 0 || f.Bits is 0 or > 32 || f.Min >= f.Max ||
                    f.Range == 0 && f.Count != 1) throw new InvalidDataException("暂不支持相对轴或数组。");
                axes.AddRange(Expand(f, desktop ? 0x38 : 0xc8));
            }
            foreach (var f in buttons.Where(b => b.Page == 9)) keys.AddRange(Expand(f, 32));
            Description = new(1, "hid-" + address, axes.Select(f =>
                new Axis("axis" + f.Usage.ToString("X2"), f.Min, f.Max)).ToArray(),
                keys.Select(f => "b" + f.Usage).ToArray());
            if (!Description.Valid) throw new InvalidDataException("缺少可用控件或控件重复。");
        }
        private static IEnumerable<Field> Expand(Field f, int max)
        {
            int end = f.Range == 0 ? f.Usage : f.LastUsage;
            if (end < f.Usage || end > max || f.Range != 0 && f.LastIndex - f.Index != end - f.Usage)
                throw new InvalidDataException("不支持此 HID 控件范围。");
            for (int i = f.Usage; i <= end; i++)
            {
                yield return f;
                f.Index++;
                f.Usage++;
            }
        }
        internal Report ConvertData(long seq, ReadOnlySpan<Datum> data)
        {
            Dictionary<ushort,uint> table = new();
            foreach (var d in data) table.Add(d.Index, d.Raw);
            double[] decoded = new double[axes.Count];
            for (int i = 0; i < decoded.Length; i++)
            {
                var f = axes[i];
                if (!table.TryGetValue(f.Index, out uint raw)) throw new InvalidDataException("HID 缺少轴。");
                int shift = 32 - f.Bits;
                decoded[i] = f.Min < 0 ? (int)(raw << shift) >> shift : (double)raw;
            }
            return new(seq, decoded, keys.Select(k => (int)(table.GetValueOrDefault(k.Index) & 1)).ToArray());
        }
    }
    private static Layout Parse(string key, IntPtr p, out Caps caps)
    {
        if (HidP_GetCaps(p, out caps) != Ok || caps.Size is < 1 or > 1024 || caps.Count is < 1 or > 256 ||
            caps.Buttons > 32 || caps.Values > 32) throw new InvalidDataException("HID 描述符不受支持。");
        var fields = new Field[caps.Values];
        var buttons = new Field[caps.Buttons];
        if (fields.Length != 0 && HidP_GetValueCaps(0, fields, ref caps.Values, p) != Ok ||
            buttons.Length != 0 && HidP_GetButtonCaps(0, buttons, ref caps.Buttons, p) != Ok)
            throw new InvalidDataException("无法解析 HID 报告。");
        return new(key, caps, fields, buttons);
    }
    internal static IEnumerable<(Port Port, string Label)> Discover()
    {
        foreach (var (key,path) in WindowsPorts.Hid())
        {
            Layout layout;
            string label = null;
            try
            {
                using var h = WindowsPorts.Open(path, false);
                if (HidD_GetPreparsedData(h, out var p) == 0) continue;
                try { layout = Parse(key, p, out _); }
                finally { HidD_FreePreparsedData(p); }
                // Only after parsing this very collection as a valid gaming input.
                // Read the product name, never the serial or raw instance path.
                var product = new byte[254]; // Up to 126 UTF-16 code units plus the NUL.
                if (HidD_GetProductString(h, product, (uint)product.Length) != 0)
                    label = DeviceDisplayName.CleanHidProduct(Encoding.Unicode.GetString(product).TrimEnd('\0'));
            }
            catch (Exception e) when (e is Win32Exception or InvalidDataException or IOException) { continue; }
            yield return (new Port("hid", key, layout.Description), label);
        }
    }
    protected override async Task Pump(CancellationToken ct)
    {
        var path = WindowsPorts.Hid().Single(d => d.Key == Connection.Address).Path;
        using var h = WindowsPorts.Open(path, true);
        if (HidD_GetPreparsedData(h, out var p) == 0) throw new IOException();
        try
        {
            var layout = Parse(Connection.Address, p, out var caps);
            Announce(layout.Description);
            using var stream = new FileStream(h, FileAccess.Read, 1, true);
            using var close = ct.Register(stream.Dispose);
            byte[] report = new byte[caps.Size];
            var values = new Datum[caps.Count];
            long seq = 0;
            if (HidD_FlushQueue(h) == 0) throw new IOException();
            while (!ct.IsCancellationRequested)
            {
                int count = await stream.ReadAsync(report.AsMemory(), ct);
                uint n = (uint)values.Length;
                if (count != report.Length || report[0] != layout.Id ||
                    HidP_GetData(0, values, ref n, p, report, (uint)count) != Ok)
                    throw new InvalidDataException("HID 输入报告不完整。");
                Publish(layout.ConvertData(++seq, values.AsSpan(0, (int)n)));
            }
        }
        finally { HidD_FreePreparsedData(p); }
    }
}
