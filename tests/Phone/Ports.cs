using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using G7Probe;
using G7Pro.Extensions;
using static G7Pro.Extensions.GenericHIDProvider;

namespace G7Pro;

internal static partial class Verification
{
    private static void TestPorts()
    {
        var caps = new Caps { Page = 1, Usage = 4 };
        var layout = new Layout(new string('1',32), caps,
            [new Field { Page=1, Absolute=1, Usage=48, Range=1, LastUsage=49, Index=1, LastIndex=2, Min=-2048, Max=2047, Bits=12 }],
            [new Field { Page=9, Usage=1, Range=1, LastUsage=3, Index=3, LastIndex=5 }]);
        var report = layout.ConvertData(1, [new Datum {Index=1, Raw=2048}, new Datum {Index=2, Raw=2047}, new Datum {Index=5, Raw=1}]);
        var value = layout.Description.Decode(report, 15);
        Require(Marshal.SizeOf<Caps>() == 64 && Marshal.SizeOf<Field>() == 72 && Marshal.SizeOf<Datum>() == 8 &&
            value.Axes["axis30"] == 0 && value.Axes["axis31"] == 1 && value.Buttons["b3"] == 1 &&
            value.Buttons["b1"] == 0, "signed HID logical ranges and sparse buttons");
        try { layout.ConvertData(2, []); throw new Exception("missing HID axis accepted"); } catch (InvalidDataException) { }
        try { _ = new Layout("a", caps, [new Field { ReportId=1 }], [new Field { ReportId=2 }]); throw new Exception(); } catch (InvalidDataException) { }
        Require(!new Port("pipe",@"..\files").Valid && !new Port("com","NUL").Valid && !new Port("lan","127.0.0.1").Valid,
            "no untrusted paths or network listener");
        foreach (var bad in new Report[] { new(2, [0], [0,0,0]), new(0, [0,0], [0,0,0]), new(1,[2048,0],[0,0,0]), new(4,[0,0],[0,2,0]) })
            try { layout.Description.Decode(bad, 55); throw new Exception("invalid frame"); } catch (InvalidDataException) { }
        var calibration = new Binding(Role.Steering, "test","axis",0, true, .1,.9);
        Require(calibration.Position(.1,false) == 1 && calibration.Position(.9,false) == 0 &&
            calibration.Position(0,true) == .5, "reverse, calibration, center");
        var drive = new DriveSession(false,true);
        drive.AcceptAbsolute(new Frame(100,default,default), 30);
        Require(!drive.Center(true, default) && !drive.MaySend(true,default), "off-center absolute cannot arm");
        drive.AcceptAbsolute(new Frame(200,default,default), 0);
        Require(drive.Center(true, default) && drive.MaySend(true,default), "absolute explicit arm");
        drive.AcceptAbsolute(new Frame(400,default,default), 135);
        Require(drive.Angle == 135, "raw absolute angle");
        drive.AcceptAbsolute(new Frame(Stopwatch.Frequency,default,default), -20);
        Require(!drive.MaySend(true,default), "absolute loss disarms");
        var p = new Port("pipe","test",new(1,"pedals",[new Axis("a",0,1), new Axis("b",0,1)],[]));
        var setup = DeviceMap.Default.Register([p]).Route(Role.Pedals,new Binding(Role.Pedals,"pedals","a",1),
            new Binding(Role.Pedals,"pedals","b",2)).Route(Role.Auxiliary,new Binding(Role.Auxiliary,Binding.XInput,"LT",3),
            new Binding(Role.Auxiliary,Binding.XInput,"RT",2));
        var routes = LogicalOutput.Table(setup);
        Require(routes[4].Auxiliary && routes[4].Origin == "手柄 / RT" && routes[3].Origin == "手柄 A", "aux owns key 2");
        var independent = setup.Add(Source.Phone).Assign(Role.Steering, Source.Phone).Remove(Source.Pad);
        var guide = GuideRow.Build(independent,true);
        var historical = Profiles.Forza with { Done = 1023 };
        var marked = guide[1].Mark(guide[3].Mark(historical,true), true);
        Require(!independent.UsesPad && independent.CanStart && guide[0].Output.Origin == "手机体感" &&
            !guide[0].Checked(marked) && guide[1].Checked(marked) && !guide[3].Checked(marked) &&
            marked.CheckedActions.SequenceEqual(["gas:Y"]) && guide.Skip(3).All(r => !r.Output.Assigned), "no phantom controller/history");
        string scratch = Path.Combine(Path.GetTempPath(), "P2W-action-" + Guid.NewGuid().ToString("N"));
        try
        {
            var saved = marked with { Id = Guid.NewGuid().ToString("N"), Process = "guide.exe" };
            new Profiles(scratch).Save(saved);
            var profiles = new Profiles(scratch);
            var custom = profiles.Games.Single(g => g.Id == saved.Id);
            Require(guide[1].Checked(custom), "guide persists by action");
            profiles.RemoveCustom(custom, () => {});
            Require(new Profiles(scratch).Games.All(g => g.Id != saved.Id), "custom removal with progress");
        }
        finally { if (Directory.Exists(scratch)) Directory.Delete(scratch,true); }
        using (var mobile = new PhoneInput())
        {
            var (motion, noPad) = Channels.Create(independent.Bind(mobile),true,null,candidate=>new TestProvider(candidate));
            using var io = noPad.Bus;
            io.Open(default);
            noPad.Pedals.Open();
            noPad.Buttons.Open();
            Require(motion == mobile && noPad.GripSlot == -1 && SpinWait.SpinUntil(() =>
                noPad.Read(Stopwatch.GetTimestamp(), out var sample, out _) && sample.Buttons == 0,1000), "phone+pedals without XInput");
            Require(SpinWait.SpinUntil(() => !noPad.Read(Stopwatch.GetTimestamp(), out var sample, out _) &&
                sample.Buttons == 0 && sample.Brake == 0 && sample.Throttle == 0 && noPad.ExternalFailed,1000),
                "stale independent pedals fail closed and report the external source");
        }
        Console.WriteLine("PASS: no-controller phone + pedals, optional keys, output ownership, action progress and stale stop");
        Pad xinput = new() { Buttons=7 };
        bool padOnline = true;
        var fake = new XInputPad(()=>{},(out Pad result,out bool multiple)=>{ result=xinput; multiple=false; return padOnline; });
        var (_,mixer) = Channels.Create(setup.Bind(null),true,fake, candidate=>new TestProvider(candidate));
        using var bus = mixer.Bus;
        mixer.Buttons.Open();
        bus.Open(default);
        Pad pad = default;
        bool Read() => mixer.Read(Stopwatch.GetTimestamp(),out pad,out _);
        Require(SpinWait.SpinUntil(Read, 1000) && pad.Buttons == 1, "explicit shift overrides former buttons");
        xinput.Brake=220;
        Require(Read() && pad.Buttons==5 && pad.Brake==0, "LT shift only");
        xinput.Brake=120;
        Require(Read() && pad.Buttons==5, "LT hysteresis");
        xinput.Brake=0; xinput.Throttle=230;
        Require(Read() && pad.Buttons==3 && pad.Throttle==0, "RT shift only");
        bus.Reset();
        Require(Read() && pad.Buttons==1, "no latched shift after reset");
        padOnline = false;
        Require(!Read() && !mixer.ExternalFailed && pad.Buttons == 0 && pad.Throttle == 0 && pad.Brake == 0,
            "XInput loss cannot be misreported as an external device loss");
        Console.WriteLine("PASS: external pedals + independent buttons + LT/RT overrides, hysteresis and reset");
        Console.WriteLine("PASS: HID descriptor fixture, signed data, sparse keys, calibration, invalid inputs and absolute steering");
    }
    private sealed class TestProvider(Port port) : LiveProvider(port)
    {
        protected override async Task Pump(CancellationToken ct)
        {
            Announce(Connection.Identity);
            Publish(new Report(1,[0,0],[]));
            await Task.Delay(Timeout.Infinite,ct);
        }
    }
    private static async Task TestBridges(string folder)
    {
        var dir = Path.Combine(Path.GetTempPath(), "P2W-" + Guid.NewGuid().ToString("N"));
        var id = Guid.NewGuid().ToString("N");
        string Name(string d) => d + id;
        var streams = new Dictionary<string, Process>();
        Process Start(string key, string file)
        {
            var info = new ProcessStartInfo("dotnet") { RedirectStandardInput = true, RedirectStandardOutput = true, UseShellExecute = false };
            info.ArgumentList.Add(Path.Combine(folder,"bin/Debug/net10.0/Bridge.dll"));
            info.ArgumentList.Add("stdout");
            info.ArgumentList.Add(Path.Combine(folder, file + ".json"));
            return streams[Name(key)] = Process.Start(info);
        }
        LiveProvider Open(Port port) => new SerialProtocolProvider(port, streams[port.Address].StandardOutput.BaseStream);
        async Task<Port> Identify(string key)
        {
            var candidate = new Port("pipe", Name(key));
            using var client = Open(candidate);
            client.Open(default);
            await Until(() => client.Read(Stopwatch.GetTimestamp()) != null, () => client.Status);
            return candidate with { Identity = client.Identity };
        }
        static async Task Until(Func<bool> ok, Func<string> reason)
        {
            var t = Stopwatch.StartNew();
            while (!ok()) { if (t.ElapsedMilliseconds > 4500) throw new Exception(reason()); await Task.Delay(8); }
        }
        static void Set(Process device, string frame) { device.StandardInput.WriteLine(frame); device.StandardInput.Flush(); }
        static void Stop(Process device) { if (!device.HasExited) { device.Kill(); device.WaitForExit(); } }
        using var pedals = Start("p", "pedals");
        using var levers = Start("s", "levers");
        void Restart(string key, string file)
        {
            Stop(streams[Name(key)]);
            Start(key,file);
        }
        try
        {
            var p = await Identify("p");
            var s = await Identify("s");
            Restart("p","pedals");
            Restart("s","levers");
            var map = DeviceMap.Empty.Add(Source.Phone).Assign(Role.Steering, Source.Phone)
                .Register([p,s]).Route(Role.Pedals, new Binding(Role.Pedals,p.Identity.Id,"travel",1), new Binding(Role.Pedals,p.Identity.Id,"load",2))
                .Route(Role.Auxiliary, new Binding(Role.Auxiliary,s.Identity.Id,"down",5), new Binding(Role.Auxiliary,s.Identity.Id,"up",6),
                    new Binding(Role.Auxiliary,s.Identity.Id,"pull",7));
            var profiles = new Profiles(dir);
            profiles.SaveDevices(map);
            var saved = new Profiles(dir).Devices;
            Require(saved.Valid && saved.Hardware.Routes.Length == 5 && saved.Steering == Source.Phone && !saved.Assign(Role.Pedals, Source.None).Hardware.Triggers, "saved independent routes");
            Require(!saved.Register([p,p]).Valid && !saved.Register([s]).Valid && !saved.Route(Role.Auxiliary,new Binding(Role.Auxiliary,s.Identity.Id,"pull",7,false,0,1,.4,.5)).Valid, "reject ambiguous or stale descriptors");
            var (_,mixer) = Channels.Create(saved.Bind(new PhoneInput()), true, factory:Open);
            using (var bus = mixer.Bus)
            {
                bus.Open(default);
                Pad pad = default;
                bool Read() => mixer.Read(Stopwatch.GetTimestamp(),out pad,out _);
                await Until(Read, () => bus.Problem);
                Set(streams[Name("p")], """{"Axes":[4095,512],"Buttons":[]}""");
                Set(streams[Name("s")], """{"Axes":[80],"Buttons":[1,0]}""");
                await Until(() => Read() && pad.Throttle == 255 && pad.Brake == 128 && pad.Buttons == 80, () => bus.Problem ?? "combined");
                Set(streams[Name("s")], """{"Axes":[50],"Buttons":[0,0]}""");
                await Until(() => Read() && pad.Buttons == 64, () => "hysteresis hold");
                Set(streams[Name("s")], """{"Axes":[30],"Buttons":[0,0]}""");
                await Until(() => Read() && pad.Buttons == 0, () => "hysteresis release");
                var phone = new DriveSession(true);
                long t = Stopwatch.GetTimestamp();
                PhoneSample Imu(int i,double a) => new(i+1,i*100,a,default,new(9.81*Math.Cos(a*Math.PI/180),9.81*Math.Sin(a*Math.PI/180),0),t+i*Stopwatch.Frequency/10);
                for (int i = 0;i < 5;i++) phone.AcceptPhone(Imu(i,0));
                Require(phone.Center(true,default), "arm unrelated phone");
                phone.AcceptPhone(Imu(5,30));
                Require(phone.MaySend(true,default), "armed phone");
                Stop(streams[Name("p")]);
                await Until(() => !Read(), () => "lost peripheral still live");
                phone.Lost("外设断流");
                phone.AcceptPhone(Imu(6,30));
                Require(pad.Buttons == 0 && pad.Throttle == 0 && pad.Brake == 0 && !phone.MaySend(true,pad) &&
                    phone.Preview is double angle && Math.Abs(angle-30) < .1, "neutral without changing phone reference");
                Restart("p","pedals");
                bus.Retry();
                await Until(Read, () => bus.Problem);
                phone.AcceptPhone(Imu(7,30));
                Require(!phone.MaySend(true,pad) && Math.Abs(phone.Preview.Value - 30) < .1, "same device retry preserves preview, no re-arm");
                Stop(streams[Name("p")]);
            }
            using var replacement = Start("p","replacement");
            try
            {
                using (var stale = Open(p))
                {
                    stale.Open(default);
                    await Until(() => stale.Status.Contains("不匹配"), () => stale.Status);
                    Require(stale.Read(Stopwatch.GetTimestamp()) == null, "old identity must not reconnect");
                }
                Restart("p","replacement");
                var newer = await Identify("p");
                Restart("p","replacement");
                Restart("s","levers");
                var swapped = saved.Register([newer,s]).Route(Role.Pedals, new Binding(Role.Pedals,newer.Identity.Id,"gas",1),
                    new Binding(Role.Pedals,newer.Identity.Id,"brake",2));
                profiles.SaveDevices(swapped);
                using var bus = new ExtensionBus(new Profiles(dir).Devices.Hardware, null, Open);
                bus.Open(default);
                Pad pad = default; bool ambiguous = false;
                bool Read() { pad = default; return bus.Apply(Stopwatch.GetTimestamp(),ref pad,ref ambiguous); }
                await Until(Read, () => bus.Problem);
                Set(streams[Name("p")], """{"Axes":[1,0.2],"Buttons":[0]}""");
                await Until(() => Read() && pad.Brake == 255 && pad.Throttle == 51, () => bus.Problem ?? "replacement");
                var triggerMap = swapped.Add(Source.Pad).Route(Role.Auxiliary, new Binding(Role.Auxiliary,Binding.XInput,"LT",5),
                    new Binding(Role.Auxiliary,Binding.XInput,"RT",6));
                Require(triggerMap.Valid && !triggerMap.Assign(Role.Pedals,Source.Pad).Hardware.Triggers, "avoid trigger conflict");
                Require(!bus.Apply(Stopwatch.GetTimestamp()+Stopwatch.Frequency, ref pad,ref ambiguous) && pad.Throttle == 0, "stale safety");
            }
            finally { Stop(replacement); }
            Console.WriteLine("PASS: two independent bridge processes, mapped pedal + shift, hysteresis, held disconnect, phone reference, replacement without rebuild.");
        }
        finally { foreach (var proc in streams.Values) Stop(proc); if (Directory.Exists(dir)) Directory.Delete(dir,true); }
    }
}
