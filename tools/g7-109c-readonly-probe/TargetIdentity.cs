using System;
using System.Collections.Generic;
using System.Globalization;

namespace G7Probe
{
    // Stable USB identities, never the per-instance suffix. GIP and plain HID are different transports.
    internal static class TargetIdentity
    {
        internal static string Fingerprint(string identity)
        {
            using (var sha = System.Security.Cryptography.SHA256.Create())
            {
                byte[] bytes = System.Text.Encoding.UTF8.GetBytes(identity.ToUpperInvariant());
                return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "");
            }
        }

        internal static bool ValidFingerprint(string value)
        {
            if (value == null || value.Length != 64) return false;
            foreach (char ch in value)
                if (!((ch >= '0' && ch <= '9') || (ch >= 'A' && ch <= 'F'))) return false;
            return true;
        }

        internal static bool WirelessBinding(string product, string fingerprint, out ushort expected)
        {
            expected = product == "1004" ? (ushort)0x1004 : product == "109C" ? (ushort)0x109C : (ushort)0;
            return expected != 0 && ValidFingerprint(fingerprint);
        }

        internal static string HardwareId(ushort product)
        {
            return @"USB\VID_3537&PID_" + product.ToString("X4", CultureInfo.InvariantCulture);
        }

        internal static bool OwnPhysicalDevice(string id, ushort product)
        {
            return id != null && id.Length > HardwareId(product).Length + 1 &&
                id.StartsWith(HardwareId(product) + @"\", StringComparison.OrdinalIgnoreCase);
        }

        internal sealed class Result
        {
            internal readonly ushort Product;
            internal readonly string Instance;
            internal readonly string Failure;

            internal Result(ushort product, string instance, string failure)
            {
                Product = product;
                Instance = instance;
                Failure = failure;
            }
        }

        // Select accepts only present PnP rows supplied by Target.Locate. No guessing from a device
        // name or the generic Xbox child, and never use a HID-mode row as a GIP target.
        internal sealed class Inventory
        {
            private readonly bool wireless;
            private readonly ushort expected;
            private readonly List<Result> candidates = new List<Result>();
            private int desiredPhysical, otherPhysical;
            private bool alternate;
            private string blocked;

            internal Inventory(bool wirelessMode)
            {
                wireless = wirelessMode;
                expected = wireless ? (ushort)0x1004 : (ushort)0x1003;
            }

            internal Result Failure(string reason) { return new Result(expected, null, reason); }

            internal void Inspect(string id, string[] hardware, string service, Action<string> trace)
            {
                if (id == null) return;
                ushort plain = wireless ? (ushort)0x6701 : (ushort)0x6700;
                if (OwnPhysicalDevice(id, plain) ||
                    id.StartsWith(HardwareId(plain) + @"&MI_00\", StringComparison.OrdinalIgnoreCase))
                {
                    alternate = true; // a mode hint only; never contributes a candidate
                    return;
                }

                ushort product;
                if (OwnPhysicalDevice(id, 0x1003)) product = 0x1003;
                else if (OwnPhysicalDevice(id, 0x1004)) product = 0x1004;
                else if (OwnPhysicalDevice(id, 0x109C)) product = 0x109C;
                else return;

                bool mode = wireless == (product != 0x1003);
                bool stock = string.Equals(service, "dc1-controller", StringComparison.OrdinalIgnoreCase);
                bool revision = ApprovedHardware(hardware, product);
                if (trace != null)
                    trace(string.Format(CultureInfo.InvariantCulture,
                        "physical=3537:{0:X4} selected_link={1} stock_dc1={2} approved_identity={3}", product, mode, stock, revision));
                if (!mode) { otherPhysical++; return; }
                desiredPhysical++;
                if (!stock) blocked = "Windows 没把手柄交给 Xbox Gaming Device 驱动。";
                else if (!revision) blocked = "找到了 G7 Pro 的连接，但当前设备版本不在已验证范围。";
                else candidates.Add(new Result(product, id, null));
            }

            internal Result Select()
            {
                if (desiredPhysical > 1 || (desiredPhysical != 0 && otherPhysical != 0) || otherPhysical > 1)
                    return Failure("同时找到了多个连接。请只保留这次要测的一种。");
                if (candidates.Count == 1)
                {
                    if (!alternate) return candidates[0];
                    return Failure("G7 Pro 同时显示 Xbox Gaming Device 和 HID，等待重新连接完成再启动。");
                }
                if (alternate)
                    return Failure("检测到 G7 Pro 的 HID 模式，不是可读取体感的 Xbox Gaming Device。等设备重新连接后再启动。");
                if (blocked != null) return Failure(blocked);
                if (otherPhysical == 1)
                    return Failure(wireless ? "当前识别到的是有线连接，请选择有线。" : "当前识别到的是 2.4G 接收器，请选择 2.4G。");
                return Failure("Windows 没找到这次选择的 G7 Pro。");
            }
        }

        private static bool ApprovedHardware(string[] hardware, ushort product)
        {
            if (hardware == null) return false;
            string key = HardwareId(product);
            string revisionPrefix = key + "&REV_";
            foreach (string item in hardware)
            {
                if (item == null || !item.StartsWith(revisionPrefix, StringComparison.OrdinalIgnoreCase) ||
                    item.Length != revisionPrefix.Length + 4) continue;
                ushort revision;
                if (!ushort.TryParse(item.Substring(revisionPrefix.Length), NumberStyles.AllowHexSpecifier,
                        CultureInfo.InvariantCulture, out revision)) continue;
                // 1004 overlaps another model: require the GIP Windows driver AND an observed
                // G7 Pro receiver revision. 109C is a distinct, positively identified G7 Pro
                // GIP dongle; readiness still additionally requires a matching GIP arrival/data.
                if ((product == 0x1003 && revision == 0x0240) ||
                    (product == 0x1004 && (revision == 0x0155 || revision == 0x0147)) ||
                    (product == 0x109C && revision != 0 && revision != 0xFFFF))
                    return true;
            }
            return false;
        }
    }
}
