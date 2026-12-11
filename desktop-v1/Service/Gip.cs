using System;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace G7Probe
{
    internal sealed class Gip : IDisposable
    {
        private const int Pending = 997, NotReady = 996, AccessDenied = 5, Timeout = 1460;
        private const int BufferSize = 4096;
        private const uint Subscribe = 0x40001C10, Enumerate = 0x40001CD0;
        private const string SystemEndpoint = @"\\.\XboxGIP_Admin";

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security,
            uint creation, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool DeviceIoControl(SafeFileHandle file, uint code, IntPtr input, uint inputSize,
            IntPtr output, uint outputSize, IntPtr count, IntPtr operation);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool ReadFile(SafeFileHandle file, IntPtr buffer, uint size, IntPtr count, IntPtr operation);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool WriteFile(SafeFileHandle file, IntPtr buffer, uint size, IntPtr count, IntPtr operation);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetOverlappedResult(SafeFileHandle file, IntPtr operation, out uint count, bool wait);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CancelIoEx(SafeFileHandle file, IntPtr operation);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr VirtualAlloc(IntPtr address, UIntPtr size, uint allocation, uint protect);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool VirtualFree(IntPtr address, UIntPtr size, uint free);

        private readonly Target target;
        private readonly Report report;
        private readonly GipIngress ingress = new GipIngress();
        private readonly GipPackets parser;
        private readonly byte[] copy = new byte[BufferSize];
        private SafeFileHandle file;
        private Operation read;
        private Operation write;
        private double nextHeartbeat;
        private int heartbeats;
        private bool heartbeatPending;
        private double heartbeatStarted, lastHeartbeatMs;
        private int saturatedBatches, reportedGaps;
        private bool sawFocus;
        private bool lastFocus;
        internal string Failure { get; private set; }
        internal WaitHandle ReadCompleted { get { return read.Completed; } }

        internal Gip(Target device, Report log)
        {
            target = device;
            report = log;
            parser = new GipPackets(device.Product, ingress);
        }

        internal void Start()
        {
            if (!target.Present())
            {
                Failure = "测试前手柄已断开";
                return;
            }
            file = Open(SystemEndpoint, "system_service");
            if (file == null) return;

            Failure = null;
            read = new Operation();
            write = new Operation();
            if (!read.Ready || !write.Ready)
            {
                Fail("allocate", !read.Ready ? read.Error : write.Error, "没能准备好读取通道");
                return;
            }
            QueueRead();
            if (Failure != null) return;

            // Use the upstream subscription with the ordinary system service identity.
            // No broker, security setting change, or focus override is used.
            int error = write.Control(file, Subscribe, 0x0F38);
            if (error != 0)
            {
                // A driver can have basic enumeration without the optional WGI subscription.
                // Do not continue past a permission error or use a different security context.
                if (error != 1 && error != 50 && error != 87)
                {
                    Fail("subscribe", error, "原厂驱动没接受读取请求");
                    return;
                }
                report.Line("gip_optional_subscription_unavailable win32={0} continuing_with_default=true", error);
            }
            error = write.Control(file, Enumerate, null);
            if (error != 0) Fail("enumerate", error, "原厂驱动没返回手柄清单");
            else report.Line("gip_context_requested=true");
        }

        private SafeFileHandle Open(string path, string label)
        {
            var handle = CreateFileW(path, 0xC0000000, 3, IntPtr.Zero, 3, 0x60000000, IntPtr.Zero);
            int error = Marshal.GetLastWin32Error();
            if (!handle.IsInvalid)
            {
                report.Line("gip_open endpoint={0} win32=0", label);
                return handle;
            }
            handle.Dispose();
            report.Line("gip_endpoint={0}", label);
            Fail("open", error, "打不开原厂驱动的体感通道");
            return null;
        }

        private void Fail(string stage, int error, string reason)
        {
            report.Line("gip_failed stage={0} win32={1} hex=0x{1:X8}", stage, error);
            Failure = error == AccessDenied ? reason + "，Windows 拒绝了当前权限（代码 5）"
                : reason + "（代码 " + error.ToString(Program.Invariant) + "）";
        }

        private void QueueRead()
        {
            int error = read.BeginRead(file);
            if (error != 0) Fail("read_start", error, "原厂驱动没接受数据读取");
        }

        // A full batch gets another turn immediately. The caller still checks cancellation and its watchdog.
        internal bool Poll(double now, Action<bool, float, float, float, ulong, byte?> motion)
        {
            if (Failure != null || file == null) return false;
            ingress.Tick(now);
            bool saturated = DrainReads(now, motion);
            if (saturated) saturatedBatches++;
            if (Failure == null) PollHeartbeat(now);
            ingress.Report(report);
            return saturated && Failure == null;
        }

        private bool DrainReads(double now, Action<bool, float, float, float, ulong, byte?> motion)
        {
            for (int batch = 0; batch < 16; batch++)
            {
                uint bytes;
                int error = read.TryComplete(file, out bytes);
                if (error == NotReady) return false;
                if (error != 0)
                {
                    Fail("read_complete", error, "原厂驱动停止了数据读取");
                    return false;
                }
                if (bytes > copy.Length)
                {
                    Fail("read_length", 13, "原厂驱动返回了无法识别的数据");
                    return false;
                }
                ingress.ReadCompleted();
                Marshal.Copy(read.Data, copy, 0, (int)bytes);
                ulong previous = parser.Device;
                parser.Process(copy, (int)bytes, motion, delegate(bool focused)
                {
                    if (!sawFocus || lastFocus != focused)
                        report.Line("gip_driver_focus={0} elapsed_ms={1:F0}", focused, now);
                    sawFocus = true;
                    lastFocus = focused;
                });
                if (previous == 0 && parser.Device != 0)
                    report.Line("gip_arrival_verified=3537:{0:X4}", target.Product);
                QueueRead();
                if (Failure != null) return false;
            }
            return true;
        }

        private void PollHeartbeat(double now)
        {
            if (heartbeatPending)
            {
                uint ignored;
                int error = write.TryComplete(file, out ignored);
                if (error == NotReady && now - heartbeatStarted < 550) return;
                if (error == NotReady) error = Timeout;
                if (error != 0)
                {
                    Fail("heartbeat", error, "原厂驱动没接受临时体感请求");
                    return;
                }

                lastHeartbeatMs = now - heartbeatStarted;
                heartbeatPending = false;
                heartbeats++;
            }

            if (parser.Device == 0 || now < nextHeartbeat) return;
            if (!target.Present())
            {
                Failure = "测试中手柄已断开";
                report.Line("gip_disconnected=true");
                return;
            }

            int writeError = write.BeginHeartbeat(file, parser.Device);
            if (writeError != 0)
            {
                Fail("heartbeat", writeError, "原厂驱动没接受临时体感请求");
                return;
            }
            heartbeatPending = true;
            heartbeatStarted = now;
            nextHeartbeat = now + 310;
        }

        internal void ReportGap(double gapMs)
        {
            if (reportedGaps >= 64) return;
            reportedGaps++;
            try
            {
                report.Line("gip_motion_gap_ms={0:F0} saturated_batches={1} packets={2} motion={3} malformed={4} " +
                    "heartbeat_pending={5} last_heartbeat_ms={6:F0}", gapMs, saturatedBatches,
                    parser.Packets, parser.MotionPackets, parser.Malformed, heartbeatPending, lastHeartbeatMs);
            }
            catch (System.IO.IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        internal string Reason()
        {
            report.Line("gip_summary arrival_verified={0} identity_ambiguous={1} heartbeats={2} " +
                "frames={3} packets={4} malformed={5} driver_focus_seen={6}", parser.Device != 0,
                parser.Ambiguous, heartbeats, parser.MotionPackets, parser.Packets, parser.Malformed, sawFocus);
            if (Failure != null) return Failure;
            if (parser.Ambiguous) return "找到了不止一个同型号手柄，没能确认是哪一只";
            if (parser.Device == 0) return "通道打开了，但原厂驱动没有报出这只手柄";
            if (parser.MotionPackets == 0) return "找到了手柄，但原厂驱动没送来能识别的体感数据";
            return "收到体感格式的数据，但这轮没确认两种数值都随动作变化";
        }

        public void Dispose()
        {
            if (read != null) read.Close(file);
            if (write != null) write.Close(file);
            if (file != null) file.Dispose();
        }

        private sealed class Operation
        {
            private readonly IntPtr action;
            private readonly ManualResetEvent signal = new ManualResetEvent(false);
            internal readonly IntPtr Data;
            internal readonly int Error;
            private bool outstanding;

            internal bool Ready { get { return Data != IntPtr.Zero; } }
            internal WaitHandle Completed { get { return signal; } }

            internal Operation()
            {
                Data = VirtualAlloc(IntPtr.Zero, (UIntPtr)BufferSize, 0x3000, 4);
                Error = Data == IntPtr.Zero ? Marshal.GetLastWin32Error() : 0;
                action = Marshal.AllocHGlobal(32);
            }

            private void Prepare()
            {
                signal.Reset();
                for (int offset = 0; offset < 32; offset += 8) Marshal.WriteInt64(action, offset, 0);
                Marshal.WriteIntPtr(action, 24, signal.SafeWaitHandle.DangerousGetHandle());
            }

            private int Started(bool immediate)
            {
                int error = immediate ? 0 : Marshal.GetLastWin32Error();
                outstanding = immediate || error == Pending;
                return outstanding ? 0 : error;
            }

            internal int BeginRead(SafeFileHandle handle)
            {
                Prepare();
                return Started(ReadFile(handle, Data, BufferSize, IntPtr.Zero, action));
            }

            internal int TryComplete(SafeFileHandle handle, out uint bytes)
            {
                bytes = 0;
                if (!outstanding) return 6;
                bool success = GetOverlappedResult(handle, action, out bytes, false);
                int error = success ? 0 : Marshal.GetLastWin32Error();
                if (error != NotReady) outstanding = false;
                return error;
            }

            internal int Control(SafeFileHandle handle, uint code, int? input)
            {
                Prepare();
                if (input.HasValue) Marshal.WriteInt32(Data, input.Value);
                int error = Started(DeviceIoControl(handle, code, input.HasValue ? Data : IntPtr.Zero,
                    input.HasValue ? 4U : 0U, IntPtr.Zero, 0, IntPtr.Zero, action));
                return error == 0 ? Wait(handle) : error;
            }

            internal int BeginHeartbeat(SafeFileHandle handle, ulong device)
            {
                Prepare();
                Marshal.WriteInt64(Data, 0, unchecked((long)device));
                Marshal.WriteInt32(Data, 8, 0x0F);
                Marshal.WriteInt32(Data, 12, 2);
                Marshal.WriteInt32(Data, 16, 0);
                Marshal.WriteInt16(Data, 20, 0xF2);
                return Started(WriteFile(handle, Data, 22, IntPtr.Zero, action));
            }

            private int Wait(SafeFileHandle handle)
            {
                if (!signal.WaitOne(550))
                {
                    Cancel(handle);
                    return Timeout;
                }
                uint bytes;
                return TryComplete(handle, out bytes);
            }

            private void Cancel(SafeFileHandle handle)
            {
                if (!outstanding) return;
                uint ignored;
                CancelIoEx(handle, action);
                GetOverlappedResult(handle, action, out ignored, true);
                outstanding = false;
            }

            internal void Close(SafeFileHandle handle)
            {
                Cancel(handle);
                Marshal.FreeHGlobal(action);
                if (Data != IntPtr.Zero) VirtualFree(Data, UIntPtr.Zero, 0x8000);
                signal.Dispose();
            }
        }
    }

    internal sealed class GipPackets
    {
        private const int Header = 20;
        private readonly ushort product;
        private readonly GipIngress ingress;
        internal ulong Device { get; private set; }
        internal bool Ambiguous { get; private set; }
        internal int Packets { get; private set; }
        internal int MotionPackets { get; private set; }
        internal int Malformed { get; private set; }

        internal GipPackets(ushort productId, GipIngress trace = null)
        {
            product = productId;
            ingress = trace;
        }

        internal void Process(byte[] bytes, int count, Action<bool, float, float, float, ulong, byte?> motion,
            Action<bool> focus)
        {
            if (count < 0 || count > bytes.Length) throw new ArgumentOutOfRangeException("count");
            int offset = 0;
            while (count - offset >= Header)
            {
                ulong device = BitConverter.ToUInt64(bytes, offset);
                byte command = bytes[offset + 8], flags = bytes[offset + 9], sequence = bytes[offset + 10];
                uint length = BitConverter.ToUInt32(bytes, offset + 12);
                int payload = offset + Header;
                if (length > count - payload)
                {
                    Malformed++;
                    if (ingress != null) ingress.InvalidEnvelope();
                    return;
                }
                Packets++;
                if (command == 0x02 && (flags & 0x20) != 0 && length >= 12 && device != 0 &&
                    BitConverter.ToUInt64(bytes, payload) == device &&
                    BitConverter.ToUInt16(bytes, payload + 8) == 0x3537 &&
                    BitConverter.ToUInt16(bytes, payload + 10) == product)
                {
                    if (Device != 0 && Device != device) Ambiguous = true;
                    Device = Ambiguous ? 0 : device;
                }
                if (command == 0xE0 && (flags & 0x20) != 0 && length >= 4)
                    focus(BitConverter.ToUInt32(bytes, payload) != 0);
                if (Device != 0 && device == Device && command == 0x10 && length == 60 &&
                    bytes[payload] == 0xE0)
                {
                    // Decode native signed counts. Axis orientation and calibration on 1003/1004 are unverified.
                    MotionPackets++;
                    motion(true, BitConverter.ToInt16(bytes, payload + 13),
                        BitConverter.ToInt16(bytes, payload + 15), BitConverter.ToInt16(bytes, payload + 17), 0, sequence);
                    motion(false, BitConverter.ToInt16(bytes, payload + 19),
                        BitConverter.ToInt16(bytes, payload + 21), BitConverter.ToInt16(bytes, payload + 23), 0, sequence);
                    if (ingress != null) ingress.MotionAccepted();
                }
                else if (ingress != null)
                    ingress.OtherPacket(Device != 0 && device == Device, command, length,
                        length > 0 && bytes[payload] == 0xE0);
                offset = payload + (int)length;
            }
            if (offset != count)
            {
                Malformed++;
                if (ingress != null) ingress.InvalidEnvelope();
            }
        }
    }

    // Observes only timing and packet headers. Never changes packet acceptance or device requests.
    internal sealed class GipIngress
    {
        private const double RecoveryAtMs = 150;
        private const double StallAtMs = 250;
        private double now, lastPoll = -1, lastMotion = -1;
        private long readNumber, lastMotionRead;
        private Window window, recovered;
        private bool stallReported;
        private int rows;

        private struct Window
        {
            internal double Gap, Since, MaxPoll;
            internal long Reads;
            internal int Stick, Other, BadLength, BadTag, Foreign10, BadEnvelope;
            internal bool HasOther, HasCandidate, CandidateTagE0;
            internal byte OtherCommand;
            internal uint OtherLength, CandidateLength;
        }

        internal void Tick(double elapsed)
        {
            now = elapsed;
            if (lastPoll >= 0) window.MaxPoll = Math.Max(window.MaxPoll, now - lastPoll);
            lastPoll = now;
        }

        internal void ReadCompleted() { readNumber++; }
        internal void InvalidEnvelope() { window.BadEnvelope++; }

        internal void OtherPacket(bool matches, byte command, uint length, bool tagE0)
        {
            if (command == 0x10)
            {
                if (!matches) window.Foreign10++;
                else if (length != 60) window.BadLength++;
                else window.BadTag++;
                // Prefer a motion-like envelope for the known device over other 0x10 traffic.
                if (matches && (!window.HasCandidate || tagE0 && !window.CandidateTagE0))
                {
                    window.HasCandidate = true;
                    window.CandidateLength = length;
                    window.CandidateTagE0 = tagE0;
                }
            }
            else if (matches && command == 0x20) window.Stick++;
            else
            {
                window.Other++;
                if (matches && !window.HasOther)
                {
                    window.HasOther = true;
                    window.OtherCommand = command;
                    window.OtherLength = length;
                }
            }
        }

        internal void MotionAccepted()
        {
            if (lastMotion >= 0 && now - lastMotion >= RecoveryAtMs)
            {
                recovered = window;
                recovered.Since = lastMotion;
                recovered.Gap = now - lastMotion;
                // The completion that brought this recovered frame is outside the gap count.
                recovered.Reads = Math.Max(0, readNumber - lastMotionRead - 1);
            }
            lastMotion = now;
            lastMotionRead = readNumber;
            window = default(Window);
            stallReported = false;
        }

        internal void Report(Report report)
        {
            if (rows >= 64) return;
            if (recovered.Gap > 0)
            {
                Write(report, "end", recovered);
                recovered = default(Window);
            }
            else if (!stallReported && lastMotion >= 0 && now - lastMotion >= StallAtMs)
            {
                stallReported = true;
                var open = window;
                open.Since = lastMotion;
                open.Gap = now - lastMotion;
                open.Reads = readNumber - lastMotionRead;
                Write(report, "open", open);
            }
        }

        private void Write(Report report, string state, Window data)
        {
            rows++;
            string sample = data.HasCandidate
                ? string.Format(Program.Invariant, "{0}/{1}", data.CandidateLength, data.CandidateTagE0 ? 1 : 0) : "-";
            string other = data.HasOther
                ? string.Format(Program.Invariant, "{0:X2}/{1}", data.OtherCommand, data.OtherLength) : "-";
            try
            {
                // Reuse the gap prefix so the existing collector can capture these diagnostics.
                report.Line("gip_motion_gap_ms={0:F0} edge={1} since={2:F0} poll={3:F0} reads={4} " +
                    "stick20={5} other={6} len10={7} tag10={8} foreign10={9} envelope={10} shape10={11} shapeOther={12}",
                    data.Gap, state, data.Since, data.MaxPoll, data.Reads, data.Stick,
                    data.Other, data.BadLength, data.BadTag, data.Foreign10, data.BadEnvelope, sample, other);
            }
            catch (System.IO.IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
