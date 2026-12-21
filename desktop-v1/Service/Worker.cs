using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text;
using System.Threading;

namespace G7Probe
{
    internal sealed class Worker : ServiceBase
    {
        private readonly ManualResetEvent cancel = new ManualResetEvent(false);
        private Thread work;

        internal Worker()
        {
            ServiceName = Install.ServiceName;
            AutoLog = false;
            CanStop = true;
            CanShutdown = true;
        }

        protected override void OnStart(string[] args)
        {
            string mode = args.Length == 1 ? args[0] : "";
            work = new Thread(() => Run(mode)) { IsBackground = true };
            work.Start();
        }

        protected override void OnStop()
        {
            cancel.Set();
            if (work != null && work != Thread.CurrentThread) work.Join(5500);
        }

        protected override void OnShutdown() { OnStop(); }

        private void Run(string mode)
        {
            string reason = "方向盘读取已停止。";
            try
            {
                using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
                    if (!identity.IsSystem || !Install.OwnedDirectory())
                        throw new UserIssue("Windows 没有用预期的系统账户启动读取。");
                if (mode == "qa")
                {
                    Save("qa.txt", "running_as_system=true");
                    cancel.WaitOne(20000);
                    return;
                }
                string[] parts = mode.Split(':');
                int pid;
                ushort expectedProduct = 0;
                if ((parts.Length != 2 && parts.Length != 4) || (parts[0] != "wireless" && parts[0] != "wired") ||
                    !int.TryParse(parts[1], out pid) || pid <= 0 ||
                    (parts.Length == 4 && (parts[0] != "wireless" ||
                        !TargetIdentity.WirelessBinding(parts[2], parts[3], out expectedProduct))))
                    throw new UserIssue("启动方式不对，读取已停止。");

                using (var parent = Process.GetProcessById(pid))
                using (var report = new Report(Path.Combine(Install.Root, "worker.txt")))
                {
                    Target target = Target.Locate(parts[0] == "wireless", report);
                    if (!target.Ready) throw new UserIssue(target.Failure);
                    if (parts.Length == 4 && !target.Matches(expectedProduct, parts[3]))
                        throw new UserIssue("游戏按键和体感不是同一个 G7 Pro 接收器。没有输出。");
                    if (parent.HasExited || cancel.WaitOne(0)) return;
                    using (var gip = new Gip(target, report))
                    using (var stream = new MotionStream(true))
                    {
                        gip.Start();
                        if (gip.Failure != null) throw new UserIssue(gip.Failure + "。");
                        var wakeSignals = new WaitHandle[] { cancel, gip.ReadCompleted };
                        long begin = Stopwatch.GetTimestamp();
                        Vec rotation = new Vec();
                        long lastMotion = 0;
                        double sampleGapMs = 0;
                        Action<bool, float, float, float, ulong, byte?> capture =
                            delegate(bool gyro, float x, float y, float z, ulong unused, byte? sequence)
                            {
                                var vector = new Vec(x, y, z);
                                if (gyro) rotation = vector;
                                else
                                {
                                    long stamp = Stopwatch.GetTimestamp();
                                    if (lastMotion != 0)
                                        sampleGapMs = Math.Max(sampleGapMs, Frame.Seconds(stamp, lastMotion) * 1000);
                                    lastMotion = stamp;
                                    stream.Write(new Frame(stamp, rotation, vector));
                                }
                            };
                        while (!cancel.WaitOne(0))
                        {
                            long tick = Stopwatch.GetTimestamp();
                            double elapsed = Frame.Seconds(tick, begin);
                            long beat = stream.ClientTick;
                            if (parent.HasExited || (beat == 0 ? elapsed > 12 : Frame.Seconds(tick, beat) > 2))
                                throw new UserIssue("试跑窗口已退出或没有响应，读取已停止。");
                            sampleGapMs = 0;
                            bool saturated = gip.Poll(elapsed * 1000, capture);
                            if (gip.Failure != null) throw new UserIssue(gip.Failure + "。");
                            if (sampleGapMs >= 150) gip.ReportGap(sampleGapMs);
                            // Wake at read completion to reissue the read without waiting for a timer tick.
                            // The timeout still gives the watchdog and keepalive a turn when input is idle.
                            if (!saturated) WaitHandle.WaitAny(wakeSignals, 3);
                        }
                    }
                }
            }
            catch (UserIssue e) { reason = e.Message; }
            catch (Exception e) { reason = "读取结束，代码 0x" + Program.ErrorCode(e).ToString("X8") + "。"; }
            finally
            {
                try { if (mode != "qa") Save("reason.txt", reason); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                if (!cancel.WaitOne(0))
                    ThreadPool.QueueUserWorkItem(_ =>
                    {
                        try { Stop(); }
                        catch (Win32Exception) { }
                        catch (InvalidOperationException) { }
                    });
            }
        }

        private static void Save(string name, string text)
        {
            string path = Path.Combine(Install.Root, name);
            using (var file = new FileStream(path + ".tmp", FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(file, new UTF8Encoding(false))) writer.Write(text);
            File.Move(path + ".tmp", path);
        }
    }
}
