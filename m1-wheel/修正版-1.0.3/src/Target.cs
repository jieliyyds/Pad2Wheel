using System;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;

namespace G7Probe
{
    internal sealed class Target
    {
        private static readonly Guid GipClass = new Guid("020bc73c-0dca-4ee3-96d5-ab006ada5938");
        private readonly string instance;
        internal readonly ushort Product;
        internal bool Ready { get { return instance != null; } }
        internal readonly string Failure;
        internal bool Matches(ushort expectedProduct, string fingerprint)
        {
            return Ready && Product == expectedProduct && (Product == 0x1004 || Product == 0x109C) &&
                TargetIdentity.ValidFingerprint(fingerprint) &&
                string.Equals(TargetIdentity.Fingerprint(instance), fingerprint, StringComparison.Ordinal);
        }

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        private static extern int CM_Locate_DevNodeW(out uint node, string deviceId, uint flags);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        private static extern int CM_Get_Device_Interface_List_SizeW(
            out uint chars, ref Guid interfaceClass, string deviceId, uint flags);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        private static extern int CM_Get_Device_Interface_ListW(
            ref Guid interfaceClass, string deviceId, [Out] char[] paths, uint chars, uint flags);

        private Target(ushort product, string instanceId, string failure)
        {
            Product = product;
            instance = instanceId;
            Failure = failure;
        }

        internal static Target Locate(bool wireless, Report report)
        {
            var inventory = new TargetIdentity.Inventory(wireless);
            TargetIdentity.Result selected;
            try
            {
                using (var query = new ManagementObjectSearcher(
                    "SELECT PNPDeviceID,HardwareID,Service FROM Win32_PnPEntity WHERE Present=TRUE"))
                using (var rows = query.Get())
                {
                    foreach (ManagementObject row in rows)
                    using (row)
                        inventory.Inspect(row["PNPDeviceID"] as string, row["HardwareID"] as string[],
                            row["Service"] as string, line => report.Line("{0}", line));
                }
                selected = inventory.Select();
            }
            catch (ManagementException error)
            {
                report.Line("target_inventory_error=0x{0:X8}", error.HResult);
                selected = inventory.Failure("Windows 设备清单读不到。");
            }
            catch (UnauthorizedAccessException error)
            {
                report.Line("target_inventory_error=0x{0:X8}", error.HResult);
                selected = inventory.Failure("Windows 没允许读取设备清单。");
            }
            return new Target(selected.Product, selected.Instance, selected.Failure);
        }

        internal static bool OwnPhysicalDevice(string id, ushort product)
        {
            return TargetIdentity.OwnPhysicalDevice(id, product);
        }

        internal bool Present()
        {
            uint node;
            return Ready && CM_Locate_DevNodeW(out node, instance, 0) == 0;
        }

        internal string ExactDriverInterface(Report report)
        {
            Guid id = GipClass;
            uint count;
            int status = CM_Get_Device_Interface_List_SizeW(out count, ref id, instance, 0);
            if (status != 0 || count < 2 || count > 32768)
            {
                report.Line("gip_device_interface_lookup config_error=0x{0:X8} result=none", status);
                return null;
            }
            var names = new char[count];
            status = CM_Get_Device_Interface_ListW(ref id, instance, names, count, 0);
            string[] matches = status == 0
                ? new string(names).Split(new[] { '\0' }, StringSplitOptions.RemoveEmptyEntries)
                : new string[0];
            report.Line("gip_device_interface_lookup config_error=0x{0:X8} scoped_matches={1}", status, matches.Length);
            return matches.Length == 1 ? matches[0] : null;
        }

        internal static int PublicIdentityRank(ushort vendor, ushort product, ushort expected)
        {
            if (vendor == 0x3537 && product == expected) return 2;
            if (vendor == 0x045E && product == 0x02FF) return 1;
            return 0;
        }
    }
}
