using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace G7Probe
{
    internal static class Install
    {
        internal const string ServiceName = "G7ProWheelM1";
        private const string Marker = "OpenBot G7 Pro M1 owner 853C52AF";
        private const string BinaryName = "G7ProWheel.exe";
        private const string MarkerName = "owner.txt";
        private const int MissingService = 1060, PendingDeletion = 1072;
        internal static readonly string Root = Path.Combine(Environment.GetFolderPath(
            Environment.SpecialFolder.ProgramFiles), "OpenBot-G7ProWheelM1");
        internal static readonly string Image = Path.Combine(Root, BinaryName);
        internal static readonly string[] Scratch = { "worker.txt", MotionStream.FileName, "reason.txt", "qa.txt", "reason.txt.tmp", "qa.txt.tmp" };
        private static readonly SecurityIdentifier SystemId = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        private static readonly SecurityIdentifier AdminId = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        private static readonly string Command = "\"" + Image + "\" --service";

        [StructLayout(LayoutKind.Sequential)]
        private struct ServiceConfig
        {
            internal uint Type, Start, Error;
            internal IntPtr Path, Group;
            internal uint Tag;
            internal IntPtr Dependencies, Account, Name;
        }

        private sealed class ScmHandle : SafeHandleZeroOrMinusOneIsInvalid
        {
            private ScmHandle() : base(true) { }
            protected override bool ReleaseHandle() { return CloseServiceHandle(handle); }
        }

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool CloseServiceHandle(IntPtr value);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern ScmHandle OpenSCManagerW(string machine, string database, uint access);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern ScmHandle OpenServiceW(ScmHandle manager, string name, uint access);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern ScmHandle CreateServiceW(ScmHandle manager, string name, string displayName,
            uint access, uint type, uint start, uint error, string path, string group, IntPtr tag,
            string dependencies, string account, string password);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool QueryServiceConfigW(ScmHandle service, IntPtr buffer, uint length, out uint needed);
        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool DeleteService(ScmHandle service);

        private static ScmHandle Manager(uint access)
        {
            ScmHandle handle = OpenSCManagerW(null, null, access);
            if (handle.IsInvalid)
            {
                int error = Marshal.GetLastWin32Error();
                handle.Dispose();
                throw new Win32Exception(error);
            }
            return handle;
        }

        private static int ReadConfig(out ServiceConfig config, out string path, out string account)
        {
            config = new ServiceConfig();
            path = account = null;
            using (ScmHandle manager = Manager(1))
            using (ScmHandle service = OpenServiceW(manager, ServiceName, 1))
            {
                if (service.IsInvalid) return Marshal.GetLastWin32Error();
                uint size;
                QueryServiceConfigW(service, IntPtr.Zero, 0, out size);
                if (size < Marshal.SizeOf(typeof(ServiceConfig)) || size > 65536) return 13;
                IntPtr memory = Marshal.AllocHGlobal((int)size);
                try
                {
                    if (!QueryServiceConfigW(service, memory, size, out size)) return Marshal.GetLastWin32Error();
                    config = (ServiceConfig)Marshal.PtrToStructure(memory, typeof(ServiceConfig));
                    path = Marshal.PtrToStringUni(config.Path);
                    account = Marshal.PtrToStringUni(config.Account);
                    return 0;
                }
                finally { Marshal.FreeHGlobal(memory); }
            }
        }

        internal static int Registration(out bool owned)
        {
            string path, account;
            ServiceConfig config;
            int error = ReadConfig(out config, out path, out account);
            owned = error == 0 && config.Type == 0x10 && config.Start == 3 &&
                string.Equals(path, Command, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(account, "LocalSystem", StringComparison.OrdinalIgnoreCase);
            return error;
        }

        private static bool PathEntryExists(string path)
        {
            try { File.GetAttributes(path); return true; }
            catch (FileNotFoundException) { return false; }
            catch (DirectoryNotFoundException) { return false; }
        }

        internal static bool OwnedDirectory()
        {
            if (!PathEntryExists(Root)) return false;
            GuardOrdinary(Root, true);
            DirectorySecurity security = Directory.GetAccessControl(Root, AccessControlSections.Access | AccessControlSections.Owner);
            var owner = (SecurityIdentifier)security.GetOwner(typeof(SecurityIdentifier));
            if (!AdminId.Equals(owner) && !SystemId.Equals(owner))
                throw new UserIssue("原来的测试目录归属不对，已停止以免碰到其他文件。");
            var access = security.GetAccessRules(true, true, typeof(SecurityIdentifier));
            foreach (FileSystemAccessRule rule in access)
                if (rule.AccessControlType == AccessControlType.Allow &&
                    !AdminId.Equals(rule.IdentityReference) && !SystemId.Equals(rule.IdentityReference))
                    throw new UserIssue("原来的测试目录可被其他账户写入，已停止。");
            if (!security.AreAccessRulesProtected)
                throw new UserIssue("原来的测试目录权限已变，已停止。");
            string marker = Path.Combine(Root, MarkerName);
            GuardOrdinary(marker, false);
            if (File.ReadAllText(marker, Encoding.UTF8) != Marker)
                throw new UserIssue("找到了一个同名目录，已保留其中的文件。");
            return true;
        }

        private static void GuardOrdinary(string path, bool directory)
        {
            FileAttributes attributes = File.GetAttributes(path);
            if ((attributes & FileAttributes.ReparsePoint) != 0 ||
                ((attributes & FileAttributes.Directory) != 0) != directory)
                throw new UserIssue("测试位置里有链接或同名文件，已停止。");
        }

        private static DirectorySecurity LockedDown()
        {
            var security = new DirectorySecurity();
            security.SetOwner(AdminId);
            security.SetAccessRuleProtection(true, false);
            foreach (SecurityIdentifier sid in new[] { SystemId, AdminId })
                security.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                    PropagationFlags.None, AccessControlType.Allow));
            return security;
        }

        internal static void Prepare(string original)
        {
            bool owned;
            int registration = Registration(out owned);
            if (registration != 0 && registration != MissingService)
                throw new Win32Exception(registration);
            if (registration == 0 && !owned)
                throw new UserIssue("电脑上已有同名服务，已保留它，测试没有开始。");

            GuardOrdinary(Path.GetDirectoryName(Root), true);
            if (registration == 0)
            {
                if (!OwnedDirectory()) throw new UserIssue("原来的测试文件缺失。请先运行卸载入口。");
                GuardOrdinary(Image, false);
                using (var hash = SHA256.Create())
                {
                    byte[] first, second;
                    using (var file = File.OpenRead(Image)) first = hash.ComputeHash(file);
                    using (var file = File.OpenRead(original)) second = hash.ComputeHash(file);
                    if (!first.SequenceEqual(second))
                        throw new UserIssue("电脑上已有另一版测试服务。请先运行卸载入口。");
                }
                Stop();
                ClearScratch();
                return;
            }

            if (PathEntryExists(Root))
            {
                if (!OwnedDirectory()) throw new UserIssue("找到了未清理的测试目录。请先运行卸载入口。");
                RemoveOwnedFiles();
            }
            Directory.CreateDirectory(Root, LockedDown());
            try
            {
                using (var file = new FileStream(Path.Combine(Root, MarkerName), FileMode.CreateNew))
                using (var writer = new StreamWriter(file, new UTF8Encoding(false))) writer.Write(Marker);
                if (!OwnedDirectory()) throw new UserIssue("没能确认测试目录安全。");
                File.Copy(original, Image, false);
                using (ScmHandle manager = Manager(3))
                using (ScmHandle service = CreateServiceW(manager, ServiceName, "G7 Pro 方向盘（手动）",
                    1, 0x10, 3, 1, Command, null, IntPtr.Zero, null, null, null))
                {
                    if (service.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
                }
                if (Registration(out owned) != 0 || !owned)
                    throw new UserIssue("安装结果和预期不一致。请运行卸载入口。");
            }
            catch
            {
                if (Registration(out owned) == MissingService && PathEntryExists(Path.Combine(Root, MarkerName)))
                    RemoveOwnedFiles();
                throw;
            }
        }

        internal static void Start(string mode)
        {
            bool owned;
            if (Registration(out owned) != 0 || !owned || !OwnedDirectory())
                throw new UserIssue("没找到这次的测试服务，未启动。");
            using (var status = new ServiceController(ServiceName)) status.Start(new[] { mode });
        }

        internal static ServiceControllerStatus Status()
        {
            using (var service = new ServiceController(ServiceName)) return service.Status;
        }

        internal static void Stop()
        {
            bool owned;
            int error = Registration(out owned);
            if (error == MissingService) return;
            if (error != 0) throw new Win32Exception(error);
            if (!owned) throw new UserIssue("这个同名服务不属于本工具，已保留。");
            using (var service = new ServiceController(ServiceName))
            {
                if (service.Status == ServiceControllerStatus.Stopped) return;
                if (service.Status == ServiceControllerStatus.StartPending)
                {
                    var wait = Stopwatch.StartNew();
                    while (service.Status == ServiceControllerStatus.StartPending && wait.ElapsedMilliseconds < 6000)
                    {
                        Thread.Sleep(100);
                        service.Refresh();
                    }
                }
                if (service.Status != ServiceControllerStatus.Stopped && service.Status != ServiceControllerStatus.StopPending)
                {
                    try { service.Stop(); }
                    catch (InvalidOperationException)
                    {
                        service.Refresh();
                        if (service.Status != ServiceControllerStatus.Stopped &&
                            service.Status != ServiceControllerStatus.StopPending) throw;
                    }
                }
                service.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(9));
            }
        }

        internal static void Uninstall()
        {
            bool owned;
            int error = Registration(out owned);
            if (error == 0)
            {
                if (!owned) throw new UserIssue("这个同名服务不属于本工具，已保留。");
                Stop();
                using (ScmHandle manager = Manager(1))
                using (ScmHandle service = OpenServiceW(manager, ServiceName, 0x10000))
                {
                    if (service.IsInvalid)
                    {
                        int status = Marshal.GetLastWin32Error();
                        if (status != MissingService && status != PendingDeletion) throw new Win32Exception(status);
                    }
                    else if (!DeleteService(service))
                    {
                        int status = Marshal.GetLastWin32Error();
                        if (status != MissingService && status != PendingDeletion) throw new Win32Exception(status);
                    }
                }
            }
            else if (error != MissingService && error != PendingDeletion) throw new Win32Exception(error);

            var wait = Stopwatch.StartNew();
            while (Registration(out owned) != MissingService)
            {
                if (wait.ElapsedMilliseconds >= 9000)
                    throw new UserIssue("Windows 还没移除这条服务记录。先关掉测试窗口，再运行卸载入口。");
                Thread.Sleep(150);
            }
            if (PathEntryExists(Root)) RemoveOwnedFiles();
            if (Registration(out owned) != MissingService || PathEntryExists(Root))
                throw new UserIssue("清理还没有完成，请保留本窗口提示。");
        }

        private static void RemoveOwnedFiles()
        {
            if (!OwnedDirectory()) return;
            string[] allowed = Scratch.Concat(new[] { BinaryName, MarkerName }).ToArray();
            foreach (string item in Directory.GetFileSystemEntries(Root))
            {
                if (!allowed.Contains(Path.GetFileName(item), StringComparer.OrdinalIgnoreCase))
                    throw new UserIssue("测试目录里有其他文件，已保留，避免误删。");
                GuardOrdinary(item, false);
            }

            ClearScratch();
            DeleteKnown(BinaryName);
            DeleteKnown(MarkerName);
            Directory.Delete(Root, false);
        }

        internal static void ClearScratch()
        {
            foreach (string name in Scratch) DeleteKnown(name);
        }

        private static void DeleteKnown(string name)
        {
            string path = Path.Combine(Root, name);
            if (!PathEntryExists(path)) return;
            GuardOrdinary(path, false);
            File.Delete(path);
        }
    }
}
