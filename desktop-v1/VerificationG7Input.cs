using System.IO;
using G7Probe;

namespace G7Pro;

internal static partial class Verification
{
    internal static int VerifyG7Input(string folder)
    {
        Directory.CreateDirectory(folder);
        string result = Path.Combine(folder,"g7-input-smoke.txt");
        try
        {
            TestG7Input();
            File.WriteAllText(result,"PASS: G7 safety gates, independent input, exact pairing and x64 ABI on this package. Synthetic only.");
            return 0;
        }
        catch (Exception error) { File.WriteAllText(result,error.ToString()); return 1; }
    }

    static void TestG7Input()
    {
        string Instance(ushort product, string serial = "A") => TargetIdentity.HardwareId(product) + @"\" + serial;
        string Hardware(ushort product, ushort revision) => TargetIdentity.HardwareId(product) + $"&REV_{revision:X4}";
        TargetIdentity.Result Probe(bool wireless, params (string Id, string[] Hardware, string Service)[] rows)
        {
            var inventory = new TargetIdentity.Inventory(wireless);
            foreach (var row in rows) inventory.Inspect(row.Id, row.Hardware, row.Service, null);
            return inventory.Select();
        }

        var affected = (Instance(0x109C), new[] { Hardware(0x109C, 0x0157) }, "dc1-controller");
        foreach (ushort supported in new ushort[] { 0x0147, 0x0155 })
            Require(Probe(true, (Instance(0x1004), [Hardware(0x1004, supported)], "Dc1-Controller")).Product == 0x1004 &&
                Probe(true, (Instance(0x1004), [Hardware(0x1004, supported)], "Dc1-Controller")).Failure is null,
                "known ordinary receiver GIP identity accepted");
        Require(Probe(true, affected) is { Product: 0x109C, Failure: null }, "exact tester's 109C family route");
        Require(Probe(false, (Instance(0x1003), [Hardware(0x1003, 0x0240)], "dc1-controller")).Failure is null,
            "verified wired target unchanged");
        Require(Probe(true, (Instance(0x1004), [Hardware(0x1004, 0x0147)], "xusb22")).Instance is null &&
            Probe(true, (Instance(0x1004), [Hardware(0x1004, 0x0177)], "dc1-controller")).Instance is null &&
            Probe(true, (Instance(0x109C), [Hardware(0x109C, 0x0157)], "HidUsb")).Instance is null &&
            Probe(true, (Instance(0x109C), null, "dc1-controller")).Instance is null,
            "same shared VID/PID is not enough without legitimate driver and scoped hardware metadata");
        var hid = (TargetIdentity.HardwareId(0x6701) + @"&MI_00\A", new[] { Hardware(0x6701, 0x0157) }, "HidUsb");
        Require(Probe(true, hid) is { Instance: null, Failure: not null } &&
            Probe(true, hid).Failure.Contains("HID", StringComparison.Ordinal) &&
            Probe(true, hid, affected).Instance is null, "plain HID and overlap never enter the GIP route");
        Require(Probe(true, (@"HID\VID_045E&PID_02FF&IG_00\other", [Hardware(0x109C, 0x0157)], "dc1-controller")).Instance is null &&
            Probe(true, affected, (Instance(0x109C, "B"), [Hardware(0x109C, 0x0157)], "dc1-controller")).Instance is null &&
            Probe(true, affected, (Instance(0x1004, "B"), [Hardware(0x1004, 0x0155)], "dc1-controller")).Instance is null,
            "ignore generic Xbox child and reject more than one physical receiver");
        Require(Probe(false, affected).Instance is null, "do not route a receiver as wired");

        string fingerprint = TargetIdentity.Fingerprint(Instance(0x109C));
        Require(TargetIdentity.ValidFingerprint(fingerprint) &&
            TargetIdentity.Fingerprint(Instance(0x109C).ToLowerInvariant()) == fingerprint &&
            TargetIdentity.Fingerprint(Instance(0x109C, "B")) != fingerprint &&
            !TargetIdentity.ValidFingerprint(new string('S', 64)) &&
            !TargetIdentity.ValidFingerprint(fingerprint + ":"),
            "case-insensitive local instance equality without publishing a serial");
        int alternates = 0;
        XInputPad.BindInput(() => { }, () => alternates++);
        Require(alternates == 0, "XInput works: unchanged primary only");
        XInputPad.BindInput(() => throw new XboxInputAbsent(), () => alternates++);
        Require(alternates == 1, "only a genuinely absent XInput invokes the alternate once");
        var multiple = new UserIssue("有多个 Xbox 手柄。只保留 G7 Pro 后再测。");
        try { XInputPad.BindInput(() => throw multiple, () => alternates++); throw new InvalidOperationException(); }
        catch (UserIssue same) { Require(ReferenceEquals(same, multiple), "pass original multiple-target error through"); }
        Require(alternates == 1, "do not guess or fall back after an ambiguous XInput failure");
        Require(G7GameInput.ExpectedX64Layout(), "v3 public GameInput output and PnP structure widths");
        Require(G7GameInput.Decode(0x400 | 0x8 | 0x200, 1f, 0.5f, out var simultaneous) &&
            simultaneous.Throttle == 128 && simultaneous.Brake == 255 && simultaneous.Buttons == ((1u << 4) | (1u << 1) | (1u << 13)),
            "independent simultaneous LT/RT and existing LB/B/d-pad button assignments");
        Require(G7GameInput.Decode(0, 0, 1, out var right) && right.Throttle == 255 && right.Brake == 0 &&
            G7GameInput.Decode(0, 1, 0, out var left) && left.Throttle == 0 && left.Brake == 255 &&
            G7GameInput.Decode(0x04000000, 0, 0, out var noPaddle) && noPaddle.Buttons == 0 &&
            !G7GameInput.Decode(4, float.NaN, 1, out var neutral) && neutral.Buttons == 0 && neutral.Throttle == 0 &&
            !G7GameInput.Decode(4, 0, -0.1f, out _),
            "separate axes, no invented paddle buttons, invalid readings stay neutral");
        Console.WriteLine("PASS: G7 identity, guarded native input eligibility, independent triggers, neutral failures, instance equality. Synthetic only.");
    }
}
