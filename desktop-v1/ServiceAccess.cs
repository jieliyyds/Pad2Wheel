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

        internal static void RelaunchElevated(string action)
        {
            var start = new ProcessStartInfo(Environment.ProcessPath)
            {
                UseShellExecute = true, Verb = "runas", WorkingDirectory = AppContext.BaseDirectory
            };
            start.ArgumentList.Add(action);
            try
            {
                using var process = Process.Start(start) ?? throw new UserIssue("Windows 没有打开管理员窗口。");
            }
            catch (Win32Exception error) when (error.NativeErrorCode == 1223)
            { throw new UserIssue("已取消 Windows 管理员确认。"); }
        }
    }
}
