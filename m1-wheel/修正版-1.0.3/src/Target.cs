using System;
using System.Collections.Generic;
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
            ushort wanted = wireless ? (ushort)0x1004 : (ushort)0x1003;
            ushort revision = wireless ? (ushort)0x0155 : (ushort)0x0240;
            var matching = new List<string>();
            bool otherLink = false;
            string blocked = null;
            try
            {
                using (var query = new ManagementObjectSearcher(
                    "SELECT PNPDeviceID,HardwareID,Service FROM Win32_PnPEntity WHERE Present=TRUE"))
                using (var rows = query.Get())
                {
                    foreach (ManagementObject row in rows)
                    using (row)
                    {
                        string id = row["PNPDeviceID"] as string;
                        string[] hardware = row["HardwareID"] as string[];
                        if (id == null || hardware == null) continue;
                        ushort product;
                        if (OwnPhysicalDevice(id, 0x1003)) product = 0x1003;
                        else if (OwnPhysicalDevice(id, 0x1004)) product = 0x1004;
                        else continue;
                        string service = row["Service"] as string;
                        bool stock = string.Equals(service, "dc1-controller", StringComparison.OrdinalIgnoreCase);
                        bool revisionMatches = Array.Exists(hardware, value =>
                            string.Equals(value, HardwareId(wanted) + "&REV_" + revision.ToString("X4"),
                                StringComparison.OrdinalIgnoreCase));
                        report.Line("physical=3537:{0:X4} stock_dc1={1} expected_revision={2}",
                            product, stock, product == wanted && revisionMatches);
                        if (product != wanted) otherLink = true;
                        else if (!stock) blocked = "Windows 没把手柄交给原厂驱动";
                        else if (!revisionMatches) blocked = "设备版本和这次要测的不同";
                        else matching.Add(id);
                    }
                }
            }
            catch (ManagementException error)
            {
                report.Line("target_inventory_error=0x{0:X8}", error.HResult);
                return new Target(wanted, null, "Windows 设备清单读不到");
            }
            catch (UnauthorizedAccessException error)
            {
                report.Line("target_inventory_error=0x{0:X8}", error.HResult);
                return new Target(wanted, null, "Windows 没允许读取设备清单");
            }

            if (otherLink || matching.Count > 1)
                return new Target(wanted, null, "同时找到了多个连接。请只保留这次要测的一种");
            if (blocked != null)
                return new Target(wanted, null, blocked);
            if (matching.Count == 0)
                return new Target(wanted, null, "Windows 没找到这次选择的 G7 Pro");
            return new Target(wanted, matching[0], null);
        }

        private static string HardwareId(ushort product)
        {
            return @"USB\VID_3537&PID_" + product.ToString("X4");
        }

        internal static bool OwnPhysicalDevice(string id, ushort product)
        {
            return id.StartsWith(HardwareId(product) + "\\", StringComparison.OrdinalIgnoreCase);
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
