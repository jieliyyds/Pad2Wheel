using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace G7Pro;

internal static partial class Verification
{
    // Synthetic packets on self-owned loopback. No hardware, game or motor.
    private static async Task TestPhoneHaptics()
    {
        // The independent writer must roll its own bounded file; no shared
        // Diagnostics.Write stub and no Windows/real user installation.
        System.IO.Directory.CreateDirectory(Diagnostics.Root);
        string summaryPath = System.IO.Path.Combine(Diagnostics.Root, PhoneHapticTrace.FileName);
        string oldSummary = new string('x',128*1024-5);
        System.IO.File.WriteAllText(summaryPath, oldSummary);
        // On Windows, every reader must allow delete sharing for a rename.
        // Hold an actual compatible reader through rollover, and only poll the
        // new file once the previous file exists. Never block the writer ourselves.
        using (var oldReader = new System.IO.FileStream(summaryPath,System.IO.FileMode.Open,
            System.IO.FileAccess.Read,System.IO.FileShare.ReadWrite | System.IO.FileShare.Delete))
        {
            PhoneHapticTrace.Write(0,"FH4 phone haptics fixture bounded rollover");
            Require(SpinWait.SpinUntil(()=>System.IO.File.Exists(summaryPath+".previous")&&
                Diagnostics.HapticLines.Any(x=>x.Contains("fixture bounded rollover")),1000)&&
                System.IO.File.ReadAllText(summaryPath+".previous")==oldSummary&&
                new System.IO.FileInfo(summaryPath).Length<=128*1024,
                "dedicated actual summary file rolls independently at 128KiB with a compatible open reader");
        }
        var sample = new RacePacket(1,new RaceStatus("live",80,2000,6000,3),20,1.3f);
        var kinds = new List<string>();
        var effect = new RumbleEffects((_,_)=>{}, kind=>kinds.Add(kind));
        effect.Prime(sample,0);
        effect.Feed(sample with { Timestamp=2 },20);
        Require(kinds.Count==0,"phone starts already-slipping with no replay");
        effect.Feed(sample with { Timestamp=3, Slip=.8f },40);
        effect.Feed(sample with { Timestamp=4, Slip=1.3f },60);
        Require(kinds.SequenceEqual(["slip"]),"real rising slip event");
        effect.Tick(180);
        effect.Feed(sample with { Timestamp=5, Status=sample.Status with { Gear=4 } },190);
        Require(kinds.SequenceEqual(["slip","shift"]),"same established gear event detector");
        effect.Feed(sample with { Timestamp=5, Status=sample.Status with { Gear=5 } },210);
        Require(kinds.Count==2,"duplicate packet no event");

        long Now() => Stopwatch.GetTimestamp();
        var valid = new Telemetry("fixture",Stage:4,Running:true,Live:true,Fresh:true,
            Game:"fh4",Foreground:"ForzaHorizon4.exe",FrameAt:Now(),PadReady:true);
        Require(RaceHub.PhoneHapticSafe(valid,Now())&&
            !RaceHub.PhoneHapticSafe(valid with { Live=false },Now())&&
            !RaceHub.PhoneHapticSafe(valid with { Game="fh5",Foreground="ForzaHorizon5.exe" },Now())&&
            !RaceHub.PhoneHapticSafe(valid with { PadReady=false },Now())&&
            !RaceHub.PhoneHapticSafe(valid with { Ambiguous=true },Now())&&
            !RaceHub.PhoneHapticSafe(valid with { ResumePending=true },Now())&&
            !RaceHub.PhoneHapticSafe(valid,Now()+Stopwatch.Frequency/4),
            "phone eligibility independent of physical motor but strictly live FH4");

        var hub=new RaceHub(0,()=>-1, (_,_)=>throw new InvalidOperationException("phone must never use XInput motor"),_=>null);
        Telemetry current=valid;
        Telemetry ReadView()=>Volatile.Read(ref current) with { FrameAt=Now() };
        using var worker=hub.Run(ReadView,default,-1);
        var host=new PhoneHost(new("haptic-test",IPAddress.Loopback,8),true,ReadView,_=>{},false,hub,
            true,true,true,true,experimentalPhoneHaptics:true);
        string key=host.Link.Split('#')[1];
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ct=deadline.Token;
        using var peer=new ClientWebSocket();
        peer.Options.Proxy=null;
        peer.Options.SetRequestHeader("Origin",host.Origin);
        peer.Options.RemoteCertificateValidationCallback=(_,cert,_,_)=>cert?.GetCertHashString(HashAlgorithmName.SHA256)==host.Fingerprint;
        using var sender=new UdpClient(AddressFamily.InterNetwork);
        byte[] data=new byte[324];
        void Packet(uint stamp,int gear,float slip,bool driving=true)
        {
            if(hub.Endpoint==null)throw new InvalidOperationException("FH4 endpoint not bound");
            data[0]=(byte)(driving?1:0);
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4),stamp);
            foreach(var (offset,value) in new (int,float)[]{(8,6000),(16,2000),(256,20),(180,slip)})
                BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(offset),value);
            data[319]=(byte)gear;
            sender.Send(data,data.Length,hub.Endpoint);
        }
        long echo=0, seq=0, touchSeq=0;
        async Task Send(string json)=>await peer.SendAsync(Encoding.UTF8.GetBytes(json),WebSocketMessageType.Text,true,ct);
        async Task<JsonElement> Read()
        {
            using var message=new MemoryStream();
            var bytes=new byte[4096];
            while(true)
            {
                var r=await peer.ReceiveAsync(bytes.AsMemory(),ct);
                Require(r.MessageType==WebSocketMessageType.Text,"live socket text");
                message.Write(bytes,0,r.Count);
                if(r.EndOfMessage)break;
            }
            using var doc=JsonDocument.Parse(message.ToArray());var root=doc.RootElement.Clone();
            if(root.TryGetProperty("echo",out var stamp))echo=stamp.GetInt64();
            return root;
        }
        async Task Motion(bool press=false)
        {
            long id=++seq;
            await Send($"[{echo},{id},{id*40},0,0,0,0,9.81,0,0,0]");
            await Send($"[{echo},2,{++touchSeq},{(press?100:0)},0,0]");
        }
        async Task<JsonElement> Status(Func<JsonElement,bool> wanted,bool input=true)
        {
            while(true)
            {
                var m=await Read();
                if(input)await Motion();
                var h=m.GetProperty("haptics");
                if(wanted(h))return h;
            }
        }
        static bool On(JsonElement h,long id)=>h.GetProperty("request").GetInt64()==id&&h.GetProperty("enabled").GetBoolean();
        static bool Ready(JsonElement h)=>h.GetProperty("ready").GetBoolean();
        static long EventId(JsonElement h)=>h.GetProperty("seq").ValueKind==JsonValueKind.Number?h.GetProperty("seq").GetInt64():0;
        try
        {
            await host.StartAsync();
            await peer.ConnectAsync(new Uri(host.Origin.Replace("https:","wss:")+"/wheel"),ct);
            await Send(key);
            var auth=await Read();
            Require(auth.GetProperty("haptics").GetBoolean()&&!auth.GetProperty("dashboard").GetBoolean(),
                "explicit capability in full phone without dashboard");
            var initial=await Read();
            Require(!initial.GetProperty("haptics").GetProperty("enabled").GetBoolean()&&hub.Endpoint==null,
                "default off no telemetry subscriber or packet");
            await Motion();
            await Motion(true);
            Require(SpinWait.SpinUntil(()=>host.Input.Diagnostic?.Sequence==seq,1000),"accepted real motion before haptics");
            long motionBefore=host.Input.Diagnostic.Value.Sequence;
            await Send($"[{echo},3,1,1]");
            var on=await Status(h=>On(h,1),input:false);
            Require(host.Input.Diagnostic?.Sequence==motionBefore,"optional toggle does not refresh motion");
            Require(!Ready(on)&&on.GetProperty("eligible").GetBoolean(),"valid actual live gate without received FH4 telemetry only waits");
            Require(SpinWait.SpinUntil(()=>hub.Endpoint!=null,1000),"haptics reuses one existing FH4 receiver despite no dashboard/physical pad");
            Packet(100,3,1.3f);
            var prime=await Status(h=>On(h,1)&&Ready(h));
            Require(EventId(prime)==0&&prime.GetProperty("source").GetString()=="live","FH4 received independently of dashboard; initial gear and already-active slip only prime");
            Packet(101,3,.8f);
            Packet(102,4,.8f);
            var shift=await Status(h=>On(h,1)&&EventId(h)>0);
            long eventId=EventId(shift);
            Require(shift.GetProperty("kind").GetString()=="shift"&&shift.GetProperty("ageMs").GetInt32()<100,"actual FH4 shift event, bounded age");
            // Actual authenticated optional diagnostic branch. It must not
            // renew either input lease, or be accepted from a different request.
            Require(SpinWait.SpinUntil(()=>host.Input.Diagnostic?.Sequence==seq,1000),"drain already queued ordinary motion before diagnostic lease check");
            long beforeDiag=host.Input.Diagnostic.Value.Sequence;
            await Send($"[{echo},3,1,2,1,4,2,2,2,0,1,1,0]");
            Require(SpinWait.SpinUntil(()=>Diagnostics.HapticLines.Any(x=>x.Contains("browser events=4 suppressed=2 calls=2 apiAccepted=2",StringComparison.Ordinal)),1000),
                "authenticated current-generation anonymous counters reach existing trace sink");
            Require(host.Input.Diagnostic.Value.Sequence==beforeDiag,"diagnostic report cannot renew IMU");
            int reports=Diagnostics.HapticLines.Count(x=>x.Contains("browser events="));
            await Send($"[{echo},3,2,2,2,4,0,4,4,0,0,0,0]"); // wrong request
            await Send($"[{echo},3,1,2,3,4,2,2,2,2,0,0,0]"); // invalid totals
            await Send($"[{echo},3,1,2,4,4,2,2,2,0,1,1,0]"); // rate limited
            // A separately throttled terminal rejection can be recorded
            // before the actual OFF even when the regular report just ran.
            await Send($"[{echo},3,1,2,5,5,2,3,2,1,1,1,1]");
            Require(SpinWait.SpinUntil(()=>Diagnostics.HapticLines.Any(x=>x.Contains("browser events=5 suppressed=2 calls=3 apiAccepted=2 apiRejected=1")),1000),
                "terminal API rejection is distinct from ordinary accepted pulses");
            Require(Diagnostics.HapticLines.Count(x=>x.Contains("browser events="))==reports+1,
                "wrong generation, malformed and rate-excess report ignored");
            Packet(102,5,.8f); // duplicate game timestamp; cannot create event
            for(int i=0;i<2;i++){var h=await Status(x=>true);Require(EventId(h)==0||EventId(h)==eventId,"duplicate FH4 frame ignored");}
            Volatile.Write(ref current,valid with {Live=false});
            var lost=await Status(h=>h.GetProperty("revoked").GetBoolean());
            Require(!Ready(lost)&&EventId(lost)==0&&lost.GetProperty("resumable").GetBoolean()&&!lost.GetProperty("eligible").GetBoolean(),"loss revokes this generation; only same owner may safely request a replacement");
            int beforeRevokedReport=Diagnostics.HapticLines.Count(x=>x.Contains("browser events="));
            await Send($"[{echo},3,1,2,6,6,2,4,3,1,1,1,1]");
            await Task.Delay(60,ct);
            Require(Diagnostics.HapticLines.Count(x=>x.Contains("browser events="))==beforeRevokedReport,
                "revoked generation cannot submit a diagnostic");

            Volatile.Write(ref current,valid);
            Packet(103,5,.8f);
            for(int i=0;i<2;i++){var h=await Status(x=>true);Require(!Ready(h)&&h.GetProperty("revoked").GetBoolean(),"no automatic revival");}

            // Stale optional request must not pause/resume or disconnect the
            // valid controller. No other status, motion or control seq changes.
            Require(SpinWait.SpinUntil(()=>host.Input.Diagnostic?.Sequence==seq,1000),"drain previous ordinary motion before independent toggle");
            motionBefore=host.Input.Diagnostic.Value.Sequence;
            await Send($"[{echo-1000},3,2,1]");
            var off=await Status(h=>h.GetProperty("request").GetInt64()==2,input:false);
            Require(!off.GetProperty("enabled").GetBoolean()&&host.Connected&&host.Input.Diagnostic?.Sequence==motionBefore,
                "stale optional haptic echo cannot alter current input lease or close connection");
            await Motion();
            await Send($"[{echo},3,3,1]");
            await Status(h=>On(h,3));
            Require(SpinWait.SpinUntil(()=>hub.Endpoint!=null,1000),"new explicit generation subscribes again");
            Packet(104,5,1.3f);
            var secondPrime=await Status(h=>On(h,3)&&Ready(h));
            Require(EventId(secondPrime)==0,"new generation cannot replay prior event or sustained slip");
            Packet(105,5,.8f);
            Packet(106,6,.8f);
            var second=await Status(h=>On(h,3)&&EventId(h)>eventId);
            Require(second.GetProperty("kind").GetString()=="shift","new events after explicit re-enable");
            // No UDP packets for 200ms, although input and WSS remain live.
            await Status(h=>h.GetProperty("revoked").GetBoolean());
            Require(host.Connected,"telemetry expiry not an input fault");
            // Toggle alone cannot keep the touch controls fresh.
            await Motion();
            await Motion(true);
            Require(SpinWait.SpinUntil(()=>host.Input.ReadControls(Now()).Pad.Throttle==100,1000),"nonzero touch state before lease test");
            await Send($"[{echo},3,3,2,6,5,2,3,2,1,1,1,1]");
            await Task.Delay(280,ct);
            Require(!host.Input.ReadControls(Now()).Connected&&host.Connected,"optional diagnostic report cannot extend touch lease");
            await Send($"[{echo},3,4,0]");
            Require(SpinWait.SpinUntil(()=>hub.Endpoint==null,1000),"accepted explicit off releases last FH4 UDP demand even while drive remains live");
            Console.WriteLine("PASS: real authenticated WSS/loopback FH4, no default demand/motor, stale/duplicate/revoked events, opt-in generation and untouched motion/touch leases.");
        }
        finally
        {
            peer.Abort();
            await host.StopAsync();
        }
        // Simulate late cleanup/re-entry of the old producer after a new
        // session explicitly enables. Only the new claim may observe events.
        using var older = hub.Dashboard();
        using var newer = hub.Dashboard();
        older.Read(false, true, 100);
        var oldScope=older.HapticReport;
        Require(oldScope!=null&&hub.IsCurrentReportScope(oldScope),"current immutable report scope is accepted");
        newer.Read(false, true, 200);
        Require(!hub.IsCurrentReportScope(oldScope),"late cached old-owner report rejected immediately without status refresh");
        var currentScope=newer.HapticReport;
        Require(currentScope!=null&&hub.IsCurrentReportScope(currentScope),"new owner owns independent scope");
        older.Read(false);
        Require(SpinWait.SpinUntil(()=>hub.Endpoint!=null,1000),"overlap keeps current subscription");
        Packet(200,2,.8f);
        Require(SpinWait.SpinUntil(()=>newer.Haptics(ReadView(),Now()).Ready,1000),"old disposal cannot revoke newer demand");
        older.Read(false,true,101);
        Require(older.Haptics(ReadView(),Now()).Revoked&&!older.Haptics(ReadView(),Now()).Resumable,"older demand cannot reclaim newer owner or request a recoverable generation");
        older.Read(false);
        Packet(201,3,.8f);
        Require(SpinWait.SpinUntil(()=>newer.Haptics(ReadView(),Now()).Event?.Kind=="shift",1000),"newer demand retains real event after late older cleanup");
        Volatile.Write(ref current,valid with {Live=false});
        Require(SpinWait.SpinUntil(()=>newer.Haptics(ReadView(),Now()).Revoked,1000),"worker revoked this generation");
        Require(!hub.IsCurrentReportScope(currentScope),"cached same-owner diagnostic scope rejected immediately on revocation");
        Console.WriteLine("PASS: independently owned subscription generations reject late old producer cleanup/reclaim and cached stale diagnostics.");
    }
}
