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
            TestChannels([]);
            File.WriteAllText(result,"PASS: G7 safety gates, independent input, exact pairing, selected pad loss/reuse and x64 ABI on this package. Synthetic only.");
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
        // Use the real arbitration with injected notifications; no GameInput/Windows needed.
        var retained = new List<nint>();
        var released = new List<nint>();
        G7Discovery NewWindow() => new(handle => { retained.Add(handle); return 1; },
            handle => { released.Add(handle); return 0; });
        using (var late = NewWindow())
        {
            Require(late.Count == 0, "initial enumeration was empty");
            G7Discovery.ObserveWindow(default, _ =>
            {
                late.Connected(1, Instance(0x109C));
                late.Connected(1, Instance(0x109C).ToLowerInvariant());
            });
            Require(late.Take(default).Device == 1 && retained.Count == 1,
                "candidate arriving after initial enumeration was reliably acquired, duplicate notification ignored");
            released.Add(1); // the returned reference now belongs to the caller
        }
        using (var miss = NewWindow())
        {
            G7Discovery.ObserveWindow(default, _ => miss.Connected(2, Instance(0x6701)));
            try { _ = miss.Take(default); throw new InvalidOperationException("wrong physical root accepted"); }
            catch (UserIssue noMatch) { Require(noMatch.Message.Contains("没有找到"), "unsupported mode stays no match"); }
        }
        using (var empty = NewWindow())
        {
            G7Discovery.ObserveWindow(default, _ => { });
            try { _ = empty.Take(default); throw new InvalidOperationException("no notification accepted"); }
            catch (UserIssue noMatch) { Require(noMatch.Message.Contains("没有找到"), "window timed out without an eligible callback"); }
        }
        using (var ambiguous = NewWindow())
        {
            ambiguous.Connected(2, Instance(0x109C, "B"));
            G7Discovery.ObserveWindow(default, _ => ambiguous.Connected(3, Instance(0x109C, "C")));
            try { _ = ambiguous.Take(default); throw new InvalidOperationException("first device chosen"); }
            catch (UserIssue collision) { Require(collision.Message.Contains("多个"), "late second receiver invalidates selection"); }
        }
        using (var dropped = NewWindow())
        {
            dropped.Connected(4, Instance(0x109C));
            G7Discovery.ObserveWindow(default, _ => dropped.Disconnected(4));
            try { _ = dropped.Take(default); throw new InvalidOperationException("disconnected target chosen"); }
            catch (UserIssue interrupted) { Require(interrupted.Message.Contains("连接"), "pending receiver was unplugged"); }
        }
        using (var cancelled = NewWindow())
        using (var cancel = new CancellationTokenSource())
        {
            try
            {
                G7Discovery.ObserveWindow(cancel.Token, _ =>
                {
                    cancelled.Connected(5, Instance(0x109C));
                    cancel.Cancel();
                });
                throw new InvalidOperationException("cancellation ignored");
            }
            catch (OperationCanceledException) { }
        }
        Require(retained.OrderBy(x => x).SequenceEqual(released.OrderBy(x => x)), "all acquired references are either transferred once or released once");
        Require(G7GameInput.VerifyDiscoveryKinds(),
            "discovery mask, callback cleanup, precise empty/metadata/topology reports, and physical 109C Gamepad matching, alias endpoint IDs, no arbitrary pairing");
        // Exact production selector eligibility with injected, already validated scan proof;
        // no hardware, UI automation, registry, or driver output required.
        var plainPad = new HomeInputScan([],[0],true,null,false);
        Require(plainPad.DetectedRows(false,false).All(x=>!x.Row.Title.Contains("G7")) && plainPad.Xbox()!=null && plainPad.G7()==null,
            "generic XInput slot has no guessed G7 identity");
        Require(!ConnectionPlan.Layout(ConnectPlan.Unselected,DeviceMap.Default,true).CanStart &&
            ConnectionPlan.Resolve(ConnectPlan.Unselected,DeviceMap.Default,plainPad)==null &&
            ConnectionPlan.Presets.All(x=>!ConnectionPlan.Title(x).Contains("G7")), "neutral preset text and unselected fresh route");
        var candidate = new HomeReceiver(0x109C, fingerprint);
        bool Select(HomeInputScan scan) =>
            ConnectionPlan.Resolve(ConnectPlan.G7, DeviceMap.Default, scan) is not null;
        Require(Select(new([candidate],[],true,fingerprint,false)) &&
            !Select(new([candidate],[],true,null,false)) &&
            !Select(new([candidate],[],true,TargetIdentity.Fingerprint(Instance(0x109C,"B")),false)) &&
            !Select(new([candidate,new(0x109C, "other")],[],true,fingerprint,false)),
            "109C picker opens only on the single verified physical proof");
        var oldReceiver = new HomeReceiver(0x1004,"fixture");
        Require(Select(new([oldReceiver],[0],true,null,false)) &&
            !Select(new([oldReceiver],[0,1],true,null,false)) &&
            !Select(new([oldReceiver],[0],true,null,true)),
            "1004 picker keeps the original single-slot guard");
        string originalFp=TargetIdentity.Fingerprint(Instance(0x1004));
        var original=new HomeReceiver(0x1004,originalFp);
        var fallback=new HomeInputScan([original],[],true,originalFp,true);
        Require(fallback.G7() is {Product:0x1004,Slot:-1,UsesGameInput:true} && fallback.G7PhonePad()==null &&
            fallback.Matches(fallback.G7(),forProbe:false)&&!new HomeInputScan([original],[],true,originalFp,false,XInputComplete:false).Matches(fallback.G7(),false) &&
            new HomeInputScan([original],[0],true,originalFp,false).G7() is {Slot:0,UsesGameInput:false} &&
            new HomeInputScan([original],[0],true,originalFp,true).G7()==null &&
            new HomeInputScan([original],[],true,null,false).G7()==null &&
            new HomeInputScan([original],[],true,fingerprint,false).G7()==null &&
            new HomeInputScan([original,new(0x109C,fingerprint)],[],true,originalFp,false).G7()==null,
            "1004 alternate ticket requires unique same-root proof and successful four-slot absence; legacy XInput wins, phone path remains XInput-only");
        Require(HomeInputScan.ProbeProduct([original],[],true,true)==0x1004 &&
            HomeInputScan.ProbeProduct([original],[],true,false)==0 &&
            HomeInputScan.ProbeProduct([original],[0],true,true)==0 &&
            HomeInputScan.ProbeProduct([candidate],[0],true,false)==0x109C,
            "1004 fallback only after verified no live XInput; 109C route preserved");
        int refs1004=0;
        using(var native1004=new G7Discovery(_=>++refs1004,_=>--refs1004,0x1004))
        {
            native1004.Connected(1,@"BTHENUM\VID_3537&PID_1022\fixture");
            native1004.Connected(2,@"ROOT\VJOY\fixture");
            native1004.Connected(3,Instance(0x109C));
            native1004.Connected(4,Instance(0x1004));
            native1004.Connected(4,Instance(0x1004).ToLowerInvariant());
            Require(native1004.Count==1&&native1004.Take(default).Device==4,"1004 accepts exact receiver only, unrelated BT/vJoy/109C ignored");
            refs1004--;
        }
        using(var collision1004=new G7Discovery(_=>++refs1004,_=>--refs1004,0x1004))
        {
            collision1004.Connected(1,Instance(0x1004));collision1004.Connected(2,Instance(0x1004));
            bool blocked=false;try{collision1004.Take(default);}catch(UserIssue){blocked=true;}
            Require(blocked,"two eligible 1004 endpoints never arbitrarily acquire one");
        }
        Require(refs1004==0,"1004 retains/releases exact references");
        var sequence=new G7InputCapture(true);
        foreach(var sample in G7InputCapture.FixtureFrames())sequence.Sample(sample.Axes,sample.Buttons,sample.State);
        Require(sequence.Complete&&sequence.Left.Index==1&&sequence.Left.Invert&&sequence.Right.Index==3&&!sequence.Right.Invert &&
            GameInputGenericLayout.FromCapture(sequence.Codes,sequence.Neutral,sequence.Left.Index,sequence.Right.Index,sequence.Left.Invert,sequence.Right.Invert)!=null,
            "1004 learns independently shuffled axes/polarity, simultaneous presses and 14 semantic keys");
        float[] rest=[.5f,1,.5f,0,.5f,.5f];
        Require(GameInputGenericLayout.ObserveTrigger(rest,[0,1,.5f,0,.5f,.5f])==null&&
            GameInputGenericLayout.ObserveTrigger(rest,[.5f,0,.5f,1,.5f,.5f])==null&&
            !GameInputGenericLayout.DualTrigger(rest,[.5f,0,.5f,0,.5f,.5f],new(1,true),new(3,false)),
            "centered stick, coupled/multiple axes, and no simultaneous proof rejected");
        var interruptedCapture=new G7InputCapture(true);
        foreach(var sample in G7InputCapture.FixtureFrames().Take(15))interruptedCapture.Sample(sample.Axes,sample.Buttons,sample.State);
        interruptedCapture.Missing();
        Require(!interruptedCapture.Complete&&interruptedCapture.Neutral==-1&&interruptedCapture.Codes.All(c=>c==-1),
            "capture interruption discards partial proof");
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
