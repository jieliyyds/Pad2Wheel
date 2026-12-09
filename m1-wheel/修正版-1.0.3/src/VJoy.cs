using System;
using System.IO;
using System.Runtime.InteropServices;

namespace G7Probe
{
    internal sealed class VJoy : IDisposable
    {
        private const uint Id = 1, X = 0x30, Y = 0x31, Z = 0x32;
        // Brunner 2.2.2.0 defines VERSION_N from the first three version components.
        internal const ushort SupportedApiVersion = 0x0222;

        // Official 2.2.2.0 uses JOYSTICK_POSITION_V3, including four trailing LONG fields.
        [StructLayout(LayoutKind.Explicit, Size = 124)]
        internal struct Position
        {
            [FieldOffset(0)] internal byte Id;
            [FieldOffset(16)] internal int X;
            [FieldOffset(20)] internal int Y;
            [FieldOffset(24)] internal int Z;
            [FieldOffset(76)] internal uint Buttons;
            [FieldOffset(80)] internal uint Hat0;
            [FieldOffset(84)] internal uint Hat1;
            [FieldOffset(88)] internal uint Hat2;
            [FieldOffset(92)] internal uint Hat3;
        }

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate bool Enabled();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate bool Match(out ushort dll, out ushort driver);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int Status(uint id);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate bool Acquire(uint id);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void Release(uint id);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate bool AxisExists(uint id, uint axis);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate bool Scaling(uint id, uint axis, out int value);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate bool Update(uint id, ref Position position);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr LoadLibraryExW(string name, IntPtr file, uint flags);
        [DllImport("kernel32.dll", CharSet = CharSet.Ansi, ExactSpelling = true)]
        private static extern IntPtr GetProcAddress(IntPtr module, string name);
        [DllImport("kernel32.dll")] private static extern bool FreeLibrary(IntPtr module);

        private IntPtr module;
        private bool owned, neutral;
        private readonly bool ownsModule;
        private readonly Release release;
        private readonly Update update;
        private readonly Range steer, throttle, brake;

        private struct Range
        {
            internal int Min, Max;
            internal int Value(double part) { return Min + (int)Math.Round((Max - (double)Min) * part); }
        }

        internal static string LibraryPath
        {
            get
            {
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                    "vJoy", "x64", "vJoyInterface.dll");
            }
        }

        private T Bind<T>(string name) where T : class
        {
            IntPtr p = GetProcAddress(module, name);
            if (p == IntPtr.Zero)
                throw new UserIssue("vJoy 的组件版本不对。请用说明书里的安装包。");
            return Marshal.GetDelegateForFunctionPointer(p, typeof(T)) as T;
        }

        private Range GetRange(uint axis)
        {
            var r = new Range();
            if (!Bind<AxisExists>("GetVJDAxisExist")(Id, axis) ||
                !Bind<Scaling>("GetVJDAxisMin")(Id, axis, out r.Min) ||
                !Bind<Scaling>("GetVJDAxisMax")(Id, axis, out r.Max) ||
                r.Min < 0 || r.Max <= r.Min)
                throw new UserIssue("vJoy 1 号需要打开 X、Y 和 Z 三条轴。设好后再开启试跑。");
            return r;
        }

        internal static IntPtr LoadVerifiedLibrary()
        {
            string path = LibraryPath;
            if (!File.Exists(path))
                throw new UserIssue("没找到 vJoy。请先按说明书装官方 2.2.2.0，保留默认安装位置。");
            // Only look in the default Program Files folder; never load a DLL from the ZIP or current folder.
            for (string p = path; !string.Equals(p, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                StringComparison.OrdinalIgnoreCase); p = Path.GetDirectoryName(p))
                if ((File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0)
                    throw new UserIssue("vJoy 文件被移到了链接目录，请用官方包安装到默认位置。");
            IntPtr loadedModule = LoadLibraryExW(path, IntPtr.Zero, 0x00000900);
            if (loadedModule == IntPtr.Zero)
                throw new UserIssue("vJoy 组件加载失败，Windows 代码 " + Marshal.GetLastWin32Error() + "。");
            return loadedModule;
        }

        internal VJoy(bool claim, IntPtr sharedModule = default(IntPtr))
        {
            ownsModule = sharedModule == IntPtr.Zero;
            module = ownsModule ? LoadVerifiedLibrary() : sharedModule;
            try
            {
                if (!Bind<Enabled>("vJoyEnabled")())
                    throw new UserIssue("Windows 还没启用 vJoy。请检查设备与内存完整性提示。");
                ushort dll, driver;
                if (!Bind<Match>("DriverMatch")(out dll, out driver) || driver != SupportedApiVersion || dll != SupportedApiVersion)
                    throw new UserIssue("vJoy 驱动和组件需要同为官方 2.2.2.0。");
                int status = Bind<Status>("GetVJDStatus")(Id);
                if (status != 1)
                    throw new UserIssue(status == 2 ? "vJoy 1 号已被别的程序占用，请先退出那个程序。"
                        : "没找到可用的 vJoy 1 号。请在设置工具里启用 1 号。");
                steer = GetRange(X);
                throttle = GetRange(Y);
                brake = GetRange(Z);
                if (Bind<Status>("GetVJDButtonNumber")(Id) < 14)
                    throw new UserIssue("请在 vJoy 设 16 个按钮，再开启试跑。");
                release = Bind<Release>("RelinquishVJD");
                update = Bind<Update>("UpdateVJD");
                if (claim)
                {
                    if (!Bind<Acquire>("AcquireVJD")(Id))
                        throw new UserIssue("vJoy 1 号还没能打开，可能正在被其他程序使用。");
                    owned = true;
                    Send(0, new Pad());
                }
            }
            catch { Dispose(); throw; }
        }

        internal static Position Pack(int x, int y, int z, uint buttons)
        {
            return new Position { Id = (byte)Id, X = x, Y = y, Z = z, Buttons = buttons,
                Hat0 = uint.MaxValue, Hat1 = uint.MaxValue, Hat2 = uint.MaxValue, Hat3 = uint.MaxValue };
        }

        internal void Send(double steering, Pad pad)
        {
            var position = Pack(steer.Value((steering + 1) * 0.5),
                throttle.Value(pad.Throttle / 255.0), brake.Value(pad.Brake / 255.0), pad.Buttons);
            neutral = steering == 0 && pad.Throttle == 0 && pad.Brake == 0 && pad.Buttons == 0;
            if (!update(Id, ref position))
            {
                neutral = false;
                throw new UserIssue("方向盘数据没写进去。请停车，确认 Windows 还能看到 vJoy 1 号。");
            }
        }

        internal bool Neutral()
        {
            if (!owned || neutral) return true;
            var position = Pack(steer.Value(0.5), throttle.Min, brake.Min, 0);
            for (int n = 0; n < 3; n++)
                if (update(Id, ref position)) return neutral = true;
            return false;
        }

        public void Dispose()
        {
            try
            {
                if (owned)
                {
                    if (!Neutral()) Console.WriteLine("Windows 没确认方向盘已回中。停车后请检查 vJoy。");
                    release(Id);
                    owned = false;
                }
            }
            finally
            {
                if (ownsModule && module != IntPtr.Zero) FreeLibrary(module);
                module = IntPtr.Zero;
            }
        }
    }
}
