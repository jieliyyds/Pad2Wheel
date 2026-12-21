using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Principal;
using System.ServiceProcess;
using System.Threading;

namespace G7Probe
{
    internal static class Program
    {
        internal static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
        private static string Executable { get { return Process.GetCurrentProcess().MainModule.FileName; } }

        internal static int ErrorCode(Exception error)
        {
            var native = error as Win32Exception;
            return native == null ? error.HResult : native.NativeErrorCode;
        }

        private static int Main(string[] args)
        {

            using (var identity = WindowsIdentity.GetCurrent())
            {
                if (args.Length == 1 && args[0] == "--service")
                {
                    if (!identity.IsSystem || !string.Equals(Executable, Install.Image, StringComparison.OrdinalIgnoreCase)) return 2;
                    ServiceBase.Run(new Worker());
                    return 0;
                }
                if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator)) return 2;
            }

            Console.SetOut(new StreamWriter(Console.OpenStandardOutput(), new System.Text.UTF8Encoding(false)) { AutoFlush = true });
            using (var command = new Mutex(false, @"Global\OpenBot.G7ProWheel.V1.ServiceCommand"))
            {
                bool held;
                try { held = command.WaitOne(0); }
                catch (AbandonedMutexException) { held = true; }
                if (!held) return 3;
                try
                {
                    if (args.Length == 1 && args[0] == "remove")
                    {
                        Install.Uninstall();
                        Console.WriteLine("已停止并移除 V1 体感服务。");
                        return 0;
                    }
                    if (args.Length == 1 && args[0] == "qa") { VerifyLifecycle(); return 0; }
                    int pid;
                    if ((args.Length != 3 && args.Length != 5) || args[0] != "start" ||
                        (args[1] != "wireless" && args[1] != "wired") ||
                        !int.TryParse(args[2], out pid) || pid <= 0) return 2;
                    string fingerprint = args.Length == 5 ? args[4] : null;
                    ushort expectedProduct = 0;
                    if (args.Length == 5 && (args[1] != "wireless" ||
                        !TargetIdentity.WirelessBinding(args[3], fingerprint, out expectedProduct))) return 2;
                    using (var process = Process.GetProcessById(pid))
                        if (process.HasExited) return 2;
                    using (var report = new Report(null))
                    {
                        var target = Target.Locate(args[1] == "wireless", report);
                        if (!target.Ready) throw new UserIssue(target.Failure);
                        if (fingerprint != null && !target.Matches(expectedProduct, fingerprint))
                            throw new UserIssue("游戏按键和体感不是同一个 G7 Pro 接收器。没有输出。");
                    }
                    Install.Prepare(Executable);
                    try { Install.Start(args[1] + ":" + pid + (fingerprint == null ? "" : ":" + args[3] + ":" + fingerprint)); }
                    catch { Install.Uninstall(); throw; }
                    Console.WriteLine("已请求启动体感服务。");
                    return 0;
                }
                catch (UserIssue error) { Console.WriteLine(error.Message); return 1; }
                catch (Exception error) { Console.WriteLine("Windows 操作失败，代码 0x" + ErrorCode(error).ToString("X8") + "。"); return 1; }
                finally { command.ReleaseMutex(); }
            }
        }

        private static void VerifyLifecycle()
        {
            bool owned;
            if (Install.Registration(out owned) != 1060 || Directory.Exists(Install.Root))
                throw new UserIssue("验收需要 V1 服务及其目录均不存在。");
            try
            {
                Install.Prepare(Executable);
                if (Install.Registration(out owned) != 0 || !owned || Install.Status() != ServiceControllerStatus.Stopped)
                    throw new UserIssue("未核对到手动服务。");
                Install.Start("qa");
                var wait = Stopwatch.StartNew();
                string proof = Path.Combine(Install.Root, "qa.txt");
                while (!File.Exists(proof) && wait.ElapsedMilliseconds < 5500) Thread.Sleep(60);
                if (!File.Exists(proof) || File.ReadAllText(proof) != "running_as_system=true")
                    throw new UserIssue("未核对到系统账户。");
                Install.Stop();
                if (Install.Status() != ServiceControllerStatus.Stopped) throw new UserIssue("服务未停止。");
            }
            finally { Install.Uninstall(); }
            if (Install.Registration(out owned) != 1060 || Directory.Exists(Install.Root)) throw new UserIssue("清理未通过。");
            Console.WriteLine("手动注册、系统账户启动、停止、卸载和目录回读通过。");
        }
    }
}
