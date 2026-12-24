using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using G7Probe;

namespace G7Pro;

// Deliberately only offers creation of a *missing* device 1 on an otherwise
// unconfigured matching driver. Existing devices and all HidHide rules stay untouched.
internal static class VJoyFirstSetup
{
    internal enum Decision { Ready, CreateMissing, Manual }
    internal record Snapshot(bool DriverMatches, int Status, bool ValidAxesAndButtons,
        bool RegistryKnown, bool AnyConfiguredDevice, bool CliAvailable, bool EngineBusy);
    internal record Result(bool Ready, string Detail);
    internal const string Arguments = "1 -a x y z -b 16 -p 1 -e all";

    internal static Decision Plan(Snapshot s)
    {
        if (s.DriverMatches && s.Status == 1 && s.ValidAxesAndButtons) return Decision.Ready;
        if (s.DriverMatches && s.Status == 3 && s.RegistryKnown &&
            !s.AnyConfiguredDevice && s.CliAvailable && !s.EngineBusy) return Decision.CreateMissing;
        return Decision.Manual;
    }

    private static string CliPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "vJoy", "x64", "vJoyConfig.exe");
    private static bool SafeCli()
    {
        try
        {
            string root = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            if (string.IsNullOrWhiteSpace(root) || !File.Exists(CliPath)) return false;
            for (string p = CliPath; !string.Equals(p, root, StringComparison.OrdinalIgnoreCase); p = Path.GetDirectoryName(p))
                if (p == null || (File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0) return false;
            return true;
        }
        catch { return false; }
    }
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate bool Enabled();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate bool Match(out ushort dll, out ushort driver);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int Status(uint id);

    internal static Snapshot Read(bool engineBusy)
    {
        bool known=false, any=true, matching=false, valid=false;
        int status=-1;
        try
        {
            using var key=Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\vjoy\Parameters", false);
            if(key != null)
            {
                any=key.GetSubKeyNames().Any(n=>n.StartsWith("Device",StringComparison.OrdinalIgnoreCase));
                known=true;
            }
        }
        catch { }
        if (!engineBusy)
        try
        {
            nint module=DesktopVJoy.Instance.Module;
            T Get<T>(string name) where T:Delegate =>
                Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(module,name));
            matching=Get<Enabled>("vJoyEnabled")() &&
                Get<Match>("DriverMatch")(out ushort dll,out ushort driver) &&
                dll==VJoy.SupportedApiVersion && driver==VJoy.SupportedApiVersion;
            if (matching)
            {
                var readStatus=Get<Status>("GetVJDStatus");
                status=readStatus(1);
                // Other live virtual devices also prevent automated creation/refresh.
                if (Enumerable.Range(2,15).Any(i=>readStatus((uint)i)!=3)) any=true;
                if(status==1)
                {
                    using var probe=new VJoy(false,module); // non-claiming SDK verification
                    valid=true;
                }
            }
        }
        catch { }
        return new(matching,status,valid,known,any,SafeCli(),engineBusy);
    }

    // UI supplies explicit confirmation and checks its own engine status immediately before launch.
    // Recheck fresh state after confirmation; never execute a stale plan.
    internal static async Task<Result> Apply(bool explicitlyConfirmed, Func<Snapshot> inspect,
        Func<Task<bool>> runApprovedCli)
    {
        var decision=Plan(inspect());
        if(decision==Decision.Ready) return new(true,"设备 1 已就绪，无需修改。");
        if(decision!=Decision.CreateMissing || !explicitlyConfirmed)
            return new(false,"未修改 vJoy。已有配置、驱动问题、运行中或状态不明，请手动核对。");
        try
        {
            if(!await runApprovedCli())
                return new(false,"未确认配置工具成功结束。请勿重复运行，先检查 vJoy 或重启后重新检测。");
            // Some upstream errors report exit code zero. Only the SDK confirms readiness.
            return Plan(inspect())==Decision.Ready
                ? new(true,"vJoy 设备 1 已通过运行所需的 SDK 检查：X/Y/Z 与至少 14 键。")
                : new(false,"配置工具已结束，但 SDK 尚未确认可用。请关闭相关程序，必要时正常重启 Windows，再检测。");
        }
        catch(Win32Exception e) when(e.NativeErrorCode==1223)
        { return new(false,"已取消管理员授权，未确认创建。"); }
        catch { return new(false,"未确认 vJoy 配置成功，请重新检测；不要重复强制创建。"); }
    }

    // The desktop engine and HidHide use the same named Windows mutex. Own and
    // release it on one dedicated thread: Mutex ownership is thread-affine, and
    // an await continuation cannot safely release a lock acquired elsewhere.
    internal const string ControlMutex = @"Global\OpenBot.G7ProWheelM1.Control";
    internal static Task<Result> ApplyUnderControlLockAsync(bool confirmed, Func<Snapshot> inspect,
        Func<Task<bool>> launch, string mutexName = ControlMutex) =>
        Task.Factory.StartNew(() =>
        {
            try
            {
                using var guard = new Mutex(false, mutexName);
                bool held;
                try { held = guard.WaitOne(0); }
                catch (AbandonedMutexException) { held = true; }
                if (!held) return new Result(false,"另一个 Pad2Wheel 正在运行或配置驱动。请等待其结束后重新检测；未改动 vJoy。");
                try { return Apply(confirmed,inspect,launch).GetAwaiter().GetResult(); }
                finally { guard.ReleaseMutex(); }
            }
            catch { return new Result(false,"暂时无法获得驱动配置独占权限。未确认创建，请重新检测。"); }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    internal static Task<Result> CreateMissingAsync(bool explicitlyConfirmed, Func<bool> engineBusy,
        Action waitingLong = null) =>
        ApplyUnderControlLockAsync(explicitlyConfirmed,()=>Read(engineBusy()), () =>
        {
            if (engineBusy() || !SafeCli()) return Task.FromResult(false);
            using var process=Process.Start(new ProcessStartInfo(CliPath,Arguments)
            {
                UseShellExecute=true, Verb="runas", WorkingDirectory=Path.GetDirectoryName(CliPath)
            });
            if(process==null) return Task.FromResult(false);
            // 90 seconds is an information threshold, not permission to release
            // the lock. Keep it throughout driver refresh even if the elevated
            // official tool takes longer; never kill or relaunch that tool.
            if (!process.WaitForExit(90000))
            {
                try { waitingLong?.Invoke(); } catch { } // UI may no longer be available
                process.WaitForExit();
            }
            return Task.FromResult(process.ExitCode==0);
        });
}
