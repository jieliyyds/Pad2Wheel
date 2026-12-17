using System.Diagnostics;
using System.Linq.Expressions;
using System.Reflection;
using System.Security.Cryptography;
using G7Pro.Extensions;

namespace G7Pro;

// Load the unchanged Windows application assembly (not WPF or any driver).
// Only substitute each child process's stdout for the Windows pipe handle.
internal static partial class Verification
{
    private static async Task ShippingProbe(string binary, string folder)
    {
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
        var dll = Assembly.LoadFrom(binary);
        Type TypeOf(string name) => dll.GetType("G7Pro."+name,true);
        object Make(string name,params object[] args) => Activator.CreateInstance(TypeOf(name),all,null,args,null);
        object Get(object obj,string name) => obj.GetType().GetProperty(name,all).GetValue(obj);
        object Call(object obj,string name,params object[] args) => obj.GetType().GetMethod(name,all).Invoke(obj,args);
        byte[] Digest() => SHA256.HashData(File.ReadAllBytes(binary));
        var hash = Digest();
        var scratch = Path.Combine(Path.GetTempPath(),"P2W-"+Guid.NewGuid().ToString("N"));
        var factory = TypeOf("Channels").GetMethod("Create",all);
        var parameter = Expression.Parameter(TypeOf("Extensions.Port"));
        var serial = TypeOf("Extensions.SerialProtocolProvider").GetConstructors(all).Single(c=>!c.IsStatic);
        var inputs = new Dictionary<string,Stream>();
        var lookup = Expression.Property(Expression.Constant(inputs),"Item",Expression.Property(parameter, "Address"));
        var adapter = Expression.Lambda(factory.GetParameters()[3].ParameterType,Expression.New(serial,parameter,lookup),parameter).Compile();
        var pedals = new Port("pipe","foot",new(1,"workbench-pedals",[new("travel",0,4095),new("load",0,1023)],[]));
        var levers = new Port("pipe","shift",new(1,"spare-levers",[new("pull",0,100)],["down","up"]));
        var exchanged = new Port("pipe","foot",new(1,"new-pedals",[new("brake",0,1),new("gas",0,1)],["mode"]));
        Process Start(string key,string json)
        {
            var info = new ProcessStartInfo("dotnet") { RedirectStandardInput = true, RedirectStandardOutput = true, UseShellExecute = false };
            info.ArgumentList.Add(Path.Combine(folder,"bin/Debug/net10.0/Bridge.dll"));
            info.ArgumentList.Add("stdout");
            info.ArgumentList.Add(Path.Combine(folder,json+".json"));
            var process = Process.Start(info);
            inputs[key] = process.StandardOutput.BaseStream;
            return process;
        }
        try
        {
            foreach (bool changed in new[] {false,true})
            {
                var p = changed ? exchanged : pedals;
                // Drive the same draft and pin methods as both desktop editors, from the
                // actual published Windows assembly. Don't preload the final mapping.
                var map = DeviceMap.Empty.Add(Source.Phone).Register([p,levers]);
                new Profiles(scratch).SaveDevices(map);
                var store = Make("Profiles",scratch);
                var start = Get(store,"Devices");
                var editor = Make("RoutingDraft",start);
                var pins = ((System.Collections.IEnumerable)TypeOf("RoutingDraft")
                    .GetMethod("Pins",all).Invoke(null,[start])).Cast<object>().ToArray();
                void Wire(string id,string key,string role,int output)
                {
                    var pin=pins.Single(item=>(string)Get(item,"Device")==id && (string)Get(item,"Input")==key);
                    var next=Call(editor,"Connect",pin,Enum.Parse(TypeOf("Role"),role),output);
                    Call(editor,"Stage",next);
                }
                Wire("","","Steering",0);
                Call(editor,"Undo");
                Require((bool)Get(editor,"CanRedo") && !((bool)Get(editor,"Dirty")),"shipping editor undo");
                Call(editor,"Redo");
                Require(Get(Get(editor,"Value"),"Steering").ToString()=="Phone","shipping editor redo");
                Wire("","","Dashboard",0);
                Wire(p.Identity.Id,changed?"gas":"travel","Pedals",1);
                Require(Get(editor,"Error")!=null,"shipping draft missing second pedal");
                editor.GetType().GetProperty("Diagram",all).SetValue(editor,true);
                Wire(p.Identity.Id,changed?"brake":"load","Pedals",2);
                Wire(levers.Identity.Id,"down","Auxiliary",3);
                Require(ReferenceEquals(Get(store,"Devices"),start) && Get(editor,"Error")==null,"shipping draft isolation");
                Call(editor,"Commit",store,false);
                var loaded = Get(Make("Profiles",scratch),"Devices");
                Require((bool)Get(loaded,"Valid") && !(bool)Get(loaded,"UsesPad") && (bool)Get(loaded,"UsesPhone"),
                    "persisted no-controller shipping config");
                var binding = Call(loaded,"Bind",Make("PhoneInput"));
                using var pedal = Start("foot",changed?"replacement":"pedals");
                using var shifter = Start("shift","levers");
                try
                {
                    var pair = factory.Invoke(null,[binding,true,null,adapter]);
                    var mixer = pair.GetType().GetField("Item2").GetValue(pair);
                    using var bus = (IDisposable)Get(mixer,"Bus");
                    Call(bus,"Open",CancellationToken.None);
                    async Task Wait(bool connected, int gas, uint keys)
                    {
                        var watch = Stopwatch.StartNew();
                        while (watch.ElapsedMilliseconds < 4000)
                        {
                            object[] args = [Stopwatch.GetTimestamp(),null,null];
                            bool online = (bool)Call(mixer,"Read",args);
                            var pad = args[1];
                            if (online == connected && (byte)pad.GetType().GetField("Throttle",all).GetValue(pad)==gas &&
                                (uint)pad.GetType().GetField("Buttons",all).GetValue(pad)==keys) return;
                            await Task.Delay(8);
                        }
                        throw new Exception("Shipping mixer failed: "+Get(bus,"Problem"));
                    }
                    await Wait(true,0,0);
                    pedal.StandardInput.WriteLine(changed ? """{"Axes":[0,1],"Buttons":[0]}""" : """{"Axes":[4095,0],"Buttons":[]}""");
                    shifter.StandardInput.WriteLine("""{"Axes":[0],"Buttons":[1,0]}""");
                    await Wait(true,255,4);
                    pedal.Kill();
                    await Wait(false,0,0);
                }
                finally { if (!pedal.HasExited) pedal.Kill(); if (!shifter.HasExited) shifter.Kill(); }
            }
        }
        finally { if (Directory.Exists(scratch)) Directory.Delete(scratch,true); }
        Require(Digest().SequenceEqual(hash),"binary changed");
        Console.WriteLine("PASS: unchanged shipping Pad2Wheel.dll / real draft, persisted profiles + two processes + held disconnect + swapped hardware contract. SHA256 "+Convert.ToHexString(hash));
    }
}
