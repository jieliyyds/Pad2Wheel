using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using G7Probe;

namespace G7Probe
{
    // Shared with the audited M1 buffer layout. Only the V1 service uses this directory.
    internal static class Install
    {
        internal static readonly string Root = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "OpenBot-G7ProWheelV1");
    }
}

namespace G7Pro
{
    internal static class ServiceAccess
    {
        internal static bool Admin
        {
            get
            {
                using var id = WindowsIdentity.GetCurrent();
                return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
            }
        }

        internal static void RequireStopped()
        {
            IntPtr manager = OpenSCManagerW(null, null, 1);
            if (manager == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                IntPtr service = OpenServiceW(manager, "G7ProWheelV1", 4);
                if (service == IntPtr.Zero)
                {
                    int error = Marshal.GetLastWin32Error();
                    if (error == 1060) return;
                    throw new Win32Exception(error);
                }
                try
                {
                    if (!QueryServiceStatus(service, out var state)) throw new Win32Exception(Marshal.GetLastWin32Error());
                    if (state.CurrentState != 1) throw new InvalidOperationException("请先停止体感服务，再切换防抢输入。");
                }
                finally { CloseServiceHandle(service); }
            }
            finally { CloseServiceHandle(manager); }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ServiceStatus
        {
            public uint Type, CurrentState, Controls, ExitCode, ServiceExitCode, Checkpoint, WaitHint;
        }

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
        private static extern IntPtr OpenSCManagerW(string computer, string database, uint access);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
        private static extern IntPtr OpenServiceW(IntPtr manager, string name, uint access);
        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool QueryServiceStatus(IntPtr service, out ServiceStatus status);
        [DllImport("advapi32.dll")]
        private static extern bool CloseServiceHandle(IntPtr handle);

        internal static string Run(params string[] arguments)
        {
            var path = Path.Combine(AppContext.BaseDirectory, "G7Pro.Motion.exe");
            if (!File.Exists(path)) throw new UserIssue("缺少体感服务文件，请完整解压。");
            var start = new ProcessStartInfo(path)
            {
                WorkingDirectory = Environment.SystemDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                StandardOutputEncoding = System.Text.Encoding.UTF8,
            };
            foreach (string argument in arguments) start.ArgumentList.Add(argument);
            using var process = Process.Start(start) ?? throw new UserIssue("Windows 没能打开体感服务工具。");
            var read = process.StandardOutput.ReadToEndAsync();
            if (!process.WaitForExit(30000)) throw new UserIssue("操作超时。请稍后在全局设置运行彻底卸载。");
            string message = read.GetAwaiter().GetResult().Trim();
            if (process.ExitCode != 0) throw new UserIssue(message.Length == 0 ? "体感服务操作没有完成。" : message);
            return message;
        }

        internal static void RelaunchElevated(string action, string receipt=null)
        {
            bool window = action is "--start" or "--connect-devices";
            var lease = Program.Instance;
            string transfer = window ? (lease ??
                throw new UserIssue("无法交接当前 Pad2Wheel 窗口。请在当前窗口中重试。")).PrepareTransfer() : null;
            var start = new ProcessStartInfo(Environment.ProcessPath)
            {
                UseShellExecute = true, Verb = "runas", WorkingDirectory = AppContext.BaseDirectory
            };
            start.ArgumentList.Add(action);
            if (transfer != null) start.ArgumentList.Add(transfer);
            if (transfer != null && action=="--connect-devices" && receipt!=null) start.ArgumentList.Add(receipt);
            try
            {
                using var process = Process.Start(start) ?? throw new UserIssue("Windows 没有打开管理员窗口。");
                if (window && !lease.AwaitTransferAcceptance())
                    throw new UserIssue("管理员窗口没有完成交接，当前窗口已保留。请用同一 Windows 账户重试。");
            }
            catch (Win32Exception error) when (error.NativeErrorCode == 1223)
            {
                if (window) lease.CancelTransfer();
                throw new UserIssue("已取消 Windows 管理员确认。");
            }
            catch
            {
                if (window) lease.CancelTransfer();
                throw;
            }
        }
    }
}
