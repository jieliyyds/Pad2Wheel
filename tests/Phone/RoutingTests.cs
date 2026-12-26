using G7Pro.Extensions;
using Link=G7Pro.Extensions.Binding;
using Pin=G7Pro.RoutingDraft.Pin;
namespace G7Pro;

internal static partial class Verification
{
    private static void TestDraft()
    {
        string dir=Path.Combine(Path.GetTempPath(),"pit-validation-"+Guid.NewGuid().ToString("N"));
        void Reject(Action operation,string message)
        {
            try{ operation(); }
            catch(InvalidOperationException){ return; }
            throw new Exception("unexpected success: "+message);
        }
        try
        {
            var profile=new Profiles(dir);
            var original=DeviceMap.Default.Add(Source.Phone).Register([
                new Port("pipe","a",new Descriptor(1,"unitA",[new("gas",0,1),new("brake",0,1)],["one"])),
                new Port("pipe","b",new Descriptor(1,"unitB",[new("slider",-1,1,0)],["up","down"]))]);
            profile.SaveDevices(original);
            var file=Path.Combine(dir,"devices.json");
            var initial=File.ReadAllBytes(file);
            var d=new RoutingDraft(profile.Devices);
            var pins=RoutingDraft.Pins(d.Value).ToArray();
            Pin P(string key)=>pins.Single(x=>x.Input==key);
            var phone=new Pin(Source.Phone);
            var sockets=RoutingDraft.Sockets;
            Require(sockets.Length==6 && sockets.Count(s=>s.IsOutput)==5 && sockets.Select(s=>(s.Role,s.Slot)).Distinct().Count()==6,"fixed use nodes and single display branch");
            var controller=DeviceMap.Default;
            Require(sockets.Count(s=>s.Origins(controller).Contains("@Pad"))==3,"one XInput splits to gas/brake/buttons");
            Require(sockets.All(s=>s.Origins(DeviceMap.Empty).Length==0),"no registered hardware = no fake wires");
            Reject(()=>d.Stage(original.Add(Source.Phone)),"no duplicate registration");
            var defaults=RoutingDraft.Preset(DeviceMap.Empty,Source.G7,true);
            Require(defaults==DeviceMap.Default,"G7 quick path");
            Reject(()=>RoutingDraft.Preset(DeviceMap.Default,Source.Phone,false),"no virtual pedals invented");
            Require(RoutingDraft.Preset(DeviceMap.Default,Source.Phone,true).UsesPad,"phone and controller preset");
            d.Stage(d.Connect(phone,Role.Steering));
            var single=d.Value;
            d.Stage(d.Connect(new Pin(Source.G7),Role.Steering));
            Require(!d.Dirty && d.CanUndo && d.Value == original,"manual restore clears dirty but retains undo");
            d.Undo();
            Require(d.Dirty && d.CanRedo && d.Value == single, "undo manual restoration");
            d.Stage(d.Connect(phone,Role.Steering));
            Require(d.CanRedo,"no-op must not destroy redo");
            d.Redo(); Require(!d.Dirty && !d.CanRedo,"redo manual restore");
            d.Reset();
            d.Stage(single);
            d.Undo();
            Require(!d.Dirty&&d.CanRedo&&d.Value==original,"undo link to clean");
            d.Diagram=true;
            d.Redo();
            Require(ReferenceEquals(single,d.Value)&&!d.CanRedo,"restore across views");
            d.Stage(d.Unwire(Role.Steering,0));
            Require(d.Value.Steering==Source.None,"disconnect selected cable");
            d.Undo();
            Require(d.CanRedo && d.Value.Steering==Source.Phone,"undo explicit disconnect");
            Reject(()=>d.Stage(d.Connect(P("one"),Role.Steering)),"invalid edit");
            Require(d.CanRedo,"invalid edit preserves history");
            d.Stage(d.Connect(phone,Role.Dashboard));
            Require(!d.CanRedo,"new action clears stale redo");
            Require(d.Value.UsesPhone && d.Value.Steering==Source.Phone && d.Value.Dashboard==Source.Phone && d.Dirty,"phone fan-out");
            Require(sockets.Count(s=>s.IsOutput&&s.Origins(d.Value).Contains("@Phone"))==1,"dashboard is not vJoy output");
            Require(RoutingDraft.Replaced(original,d.Value).Single().StartsWith("X "),"manual steering replacement disclosure");
            d.Diagram=true;
            d.Stage(d.Connect(P("gas"),Role.Pedals,1));
            Require(d.Error!=null&&!d.Value.Valid,"incomplete pedal pair stays a draft");
            Reject(()=>d.Commit(profile,false),"saving partial");
            var noPedals = d.Value.Assign(Role.Pedals,Source.None);
            Require(sockets.Single(s=>s.Changed(noPedals,d.Value)).Label=="油门","unconnected brake must not be marked changed");
            Require(sockets.Count(s=>s.Changed(original,original.Assign(Role.Pedals,Source.None)))==2,"paired triggers change together");
            Require(P("gas").Available(d.Value,Role.Pedals,1)&&!P("gas").Available(d.Value,Role.Pedals,2)&&
                !P("gas").Available(d.Value,Role.Buttons,0)&&P("brake").Available(d.Value,Role.Pedals,2),"eligible actual endpoints only");
            Reject(()=>d.Stage(d.Connect(P("gas"),Role.Pedals,2)),"duplicate axis");
            Reject(()=>d.Stage(d.Connect(P("one"),Role.Steering)),"button steering");
            Reject(()=>d.Stage(d.Connect(P("brake"),Role.Dashboard)),"USB dashboard");
            Reject(()=>new RoutingDraft(original).Connect(phone,Role.Pedals,1),"phone pedals require phone steering");
            var touchDraft=new RoutingDraft(d.Value);
            var changedToPhone=touchDraft.Connect(phone,Role.Pedals,1);
            Require(changedToPhone.Valid && changedToPhone.PhonePedals && changedToPhone.Hardware.Routes.All(r=>r.Role!=Role.Pedals),
                "phone touch replaces both pedal sockets without inventing external routes");
            Reject(()=>d.Stage(d.Connect(new Pin(Source.External,"ghost","ghost",true),Role.Steering)),"spoofed device");
            d.Diagram=false;
            d.Stage(d.Connect(P("slider"),Role.Pedals,2));
            Require(d.Value.Valid&&d.Value.Hardware.Used.Count()==2,"different source split");
            d.Undo();
            d.Stage(d.Connect(P("brake"),Role.Pedals,2));
            Require(sockets.Count(s=>s.Origins(d.Value).Contains("unitA"))==2,"pedal fan-out");
            Require(d.Value.Valid&&d.Value.Hardware.Used.Count()==1,"single pedal set");
            var throttle=d.Value.Hardware.Routes.Single(b=>b.Input=="gas");
            d.Stage(d.Replace(throttle with {Reverse=true,Low=.1,High=.98}));
            d.Stage(d.Connect(P("gas"),Role.Pedals,1));
            Require(d.Value.Hardware.Routes.Any(b=>b.Low==.1&&b.Reverse),"do not reset calibration when reselecting");
            d.Stage(d.Connect(new Pin(Source.External,Link.XInput,"LT",true),Role.Auxiliary,3));
            var quick=RoutingDraft.Preset(d.Value,Source.Phone,false);
            Require(quick.Valid&&quick.Has(Source.Pad)&&!quick.UsesPad&&quick.Hardware.Routes.Any(r=>r.Low==.1)&&
                quick.Dashboard==Source.Phone,"no-controller preset keeps calibration, inventory and display");
            var toPad=d.Connect(new Pin(Source.Pad),Role.Pedals);
            Require(!toPad.Hardware.Triggers&&RoutingDraft.Changes(d.Value,toPad).Any(t=>t.Contains("LT")),"LT removal disclosed");
            Reject(()=>d.Stage(d.Replace(d.Value.Hardware.Routes.Single(b=>b.Device==Link.XInput) with {Release=.8,Press=.65})),"inverted latch");
            d.Stage(d.Value.Remove(Source.Pad));
            Require(!d.Value.UsesPad&&d.Value.CanStart&&d.Value.Buttons==Source.None,"independent pedals + phone, no controller");
            d.Stage(d.Connect(P("one"),Role.Buttons,1));
            Reject(()=>d.Stage(d.Connect(P("up"),Role.Auxiliary,1)),"duplicate key");
            d.Stage(d.Connect(P("up"),Role.Auxiliary,2));
            d.Stage(d.Unwire(Role.Buttons,1));
            Require(d.Value.Buttons==Source.None && d.Value[Role.Auxiliary]==Source.External,"unwire last button only");
            d.Stage(d.Unwire(Role.Auxiliary,2));
            Require(!d.Value.UsesPad&&d.Value.Valid,"no-controller after auxiliary removed");
            d.Stage(d.Unwire(Role.Pedals,2));
            Require(!d.Value.Valid && d.Error!=null,"removing single pedal cannot arm");
            d.Undo();
            Require(ReferenceEquals(profile.Devices,original)&&initial.SequenceEqual(File.ReadAllBytes(file)),"no write during edits");
            Reject(()=>d.Commit(profile,true),"locked");
            var ready=d.Value;
            d.Reset();
            Require(!d.Dirty&&!d.CanRedo&&ReferenceEquals(d.Value,original),"cancel across views");
            d.Stage(ready);
            d.Commit(profile,false);
            Reject(()=>d.Commit(profile,false),"stale editor");
            var persisted=new Profiles(dir).Devices;
            Require(persisted.Valid&&!persisted.UsesPad&&persisted.UsesPhone&&persisted.Hardware.Routes.Any(r=>r.Reverse&&r.Low==.1),"persist and reopen");
            var relink=new RoutingDraft(persisted);
            relink.Stage(relink.Unwire(Role.Pedals,1));
            relink.Stage(relink.Connect(P("gas"),Role.Pedals,1));
            Require(relink.Value.Valid && relink.Value.Hardware.Routes.Any(r=>r.Low==.1 && r.High==.98 && r.Reverse),"relink preserves original calibration");
            Require(!relink.Dirty && relink.CanUndo && ReferenceEquals(relink.Value, persisted),
                "relink returns to saved state despite route order");
            var s=new Telemetry("test",Running:true,MotionReady:true,ExternalIssue:"lost");
            Require(RoutingDraft.State(persisted,Role.Pedals,s,true,true).Tone=="warn"&&
                RoutingDraft.State(persisted,Role.Steering,s,false,true).Label=="已断连"&&
                RoutingDraft.State(persisted,Role.Buttons,s,false,true).Label=="可选"&&
                RoutingDraft.State(DeviceMap.Empty,Role.Steering,s,false,true).Tone=="bad","failure vs optional vs offline");
            var simple = DeviceMap.Default.Add(Source.Phone).Assign(Role.Dashboard, Source.Phone);
            var unstarted = new Telemetry("service stopped");
            Require(RoutingDraft.State(simple, Role.Dashboard, unstarted, false, false).Label == "未开启" &&
                RoutingDraft.State(simple, Role.Dashboard, unstarted, false, false, true).Label == "等待扫码" &&
                RoutingDraft.State(simple, Role.Dashboard, unstarted, true, true, true).Label == "已连接" &&
                RoutingDraft.State(simple, Role.Dashboard, unstarted, false, true, true).Label == "已断开",
                "dashboard transport state is separate from wheel, even with no driver service");
            var g7 = new Pin(Source.G7);
            var padCapability = new Pin(Source.Pad);
            Require(RoutingDraft.GroupController(simple) && !RoutingDraft.GroupController(simple.Remove(Source.Pad)) &&
                 g7.Supports(simple, Role.Steering) && !g7.Supports(simple, Role.Pedals) &&
                 padCapability.Supports(simple, Role.Pedals) && !padCapability.Supports(simple, Role.Steering) &&
                 RoutingDraft.Sockets.Single(x => x.Role == Role.Steering).Origins(simple).Single() == "@G7" &&
                 RoutingDraft.Sockets.Single(x => x.Role == Role.Buttons).Origins(simple).Single() == "@Pad",
                 "controller card shares layout only; routing origins, restricted targets and identities do not merge");
            Console.WriteLine("PASS: editable paths, phone fan-out, hardware split, undo, cross-view, conflict, draft/persistence, lock, disconnect and missing-source status.");
        }
        finally{if(Directory.Exists(dir))Directory.Delete(dir,true);}
    }
}
