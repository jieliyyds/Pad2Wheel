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
    // The production default is tested with a real RaceHub (including the
    // existing dashboard UDP listener), not a null hub or fake capability.
    private static async Task TestPhoneHapticsOff()
    {
        long Now()=>Stopwatch.GetTimestamp();
        Telemetry View()=>new("fixture",Stage:4,Running:true,Live:true,Fresh:true,
            Game:"fh4",Foreground:"ForzaHorizon4.exe",FrameAt:Now(),PadReady:true);
        foreach(bool steering in new[]{true,false})
        {
            var hub=new RaceHub(0,()=>-1,(_,_)=>throw new InvalidOperationException("no physical motor"),_=>null);
            using var worker=hub.Run(View,default,-1);
            var host=new PhoneHost(new("policy-test",IPAddress.Loopback,8),steering,View,_=>{},dashboard:true,raceHub:hub,
                pedalsMapped:true,touchPedals:steering,touchButtons:steering,handheld:steering);
            Require(!host.PhoneHapticsEnabled,"default cannot expose phone vibration, even in internal test build");
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var ct=deadline.Token;
            using var peer=new ClientWebSocket();
            peer.Options.Proxy=null;
            peer.Options.SetRequestHeader("Origin",host.Origin);
            peer.Options.RemoteCertificateValidationCallback=(_,cert,_,_)=>cert?.GetCertHashString(HashAlgorithmName.SHA256)==host.Fingerprint;
            long echo=0, seq=0, touchSeq=0;
            async Task Send(string json)=>await peer.SendAsync(Encoding.UTF8.GetBytes(json),WebSocketMessageType.Text,true,ct);
            async Task<JsonElement> Read()
            {
                using var stream=new MemoryStream();var buf=new byte[4096];
                while(true)
                {
                    var r=await peer.ReceiveAsync(buf.AsMemory(),ct);
                    Require(r.MessageType==WebSocketMessageType.Text,"default-off connection remains healthy");
                    stream.Write(buf,0,r.Count);if(r.EndOfMessage)break;
                }
                using var d=JsonDocument.Parse(stream.ToArray());var m=d.RootElement.Clone();
                if(m.TryGetProperty("echo",out var e))echo=e.GetInt64();return m;
            }
            async Task<JsonElement> Tick(int gas=0,bool touch=true)
            {
                var m=await Read();
                Require(m.GetProperty("haptics").ValueKind==JsonValueKind.Null,"shipping-like status exposes no experimental events or testAllowed");
                if(steering)
                {
                    long n=++seq;await Send($"[{echo},{n},{n*50},0,0,0,0,9.81,0,0,0]");
                    if(touch)await Send($"[{echo},2,{++touchSeq},{gas},0,0]");
                }
                else await Send($"[{echo},0]");
                return m;
            }
            async Task Attack(int n)
            {
                await Send($"[{echo},3,{n},1]"); // legacy explicit opt-in
                await Send($"[{echo},3,{n},2,{n},1,0,1,1,0,0,0,0]"); // fabricated accepted result
            }
            try
            {
                await host.StartAsync();
                await peer.ConnectAsync(new Uri(host.Origin.Replace("https:","wss:")+"/wheel"),ct);
                await Send(host.Link.Split('#')[1]);var auth=await Read();
                Require(!auth.GetProperty("haptics").GetBoolean()&&auth.GetProperty("dashboard").GetBoolean()&&auth.GetProperty("steering").GetBoolean()==steering,
                    "both authorized roles deny phone vibration capability, but keep dashboard/steering roles");
                await Tick();
                for(int i=1;i<=5;i++){await Attack(i);await Tick(steering?100:0);Require(hub.Endpoint==null,"fabricated enable cannot bind a UDP receiver");}
                Require(host.Connected,"ignored optional requests do not disconnect inputs");
                if(steering)
                {
                    Require(SpinWait.SpinUntil(()=>host.Input.ReadControls(Now()).Pad.Throttle==100,1000),"real ordinary touch still accepted");
                    for(int i=6;i<=13;i++){await Attack(i);await Tick(touch:false);}
                    var released=host.Input.ReadControls(Now());
                    Require(!released.Connected && released.Pad.Throttle==0,"optional packets with healthy IMU cannot renew the old touch lease");
                    await Tick(); // latest zero arms a new clean control snapshot
                }
                host.RaceEnabled=true;
                while(hub.Endpoint==null)await Tick();
                using var sender=new UdpClient(AddressFamily.InterNetwork);byte[] packet=new byte[324];
                packet[0]=1;BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(4),1);
                foreach(var (offset,value) in new (int,float)[]{(8,6000),(16,2000),(256,20),(180,.8f)})
                    BinaryPrimitives.WriteSingleLittleEndian(packet.AsSpan(offset),value);
                packet[319]=4;sender.Send(packet,packet.Length,hub.Endpoint);
                bool seen=false;
                for(int i=0;i<10&&!seen;i++)
                {
                    await Attack(20+i);var m=await Tick();var r=m.GetProperty("race");
                    seen=r.ValueKind==JsonValueKind.Object&&r.GetProperty("state").GetString()=="live"&&r.GetProperty("kmh").GetInt32()==72&&r.GetProperty("gear").GetInt32()==4;
                }
                Require(seen,"existing read-only instrument receives real FH4-format UDP after explicit dashboard enable");
                host.RaceEnabled=false;
                while(hub.Endpoint!=null){await Attack(50);await Tick();}
                for(int i=51;i<=54;i++){await Attack(i);await Tick();Require(hub.Endpoint==null,"dashboard disabled releases UDP even while old requests continue");}
                Require(!Diagnostics.HapticLines.Any(x=>x.Contains("FH4 phone haptics")),"disabled path writes no phone haptic diagnostics");
            }
            finally { await host.StopAsync(); }
        }
        Console.WriteLine("PASS: default-off true dashboard/full WSS; no capability, no UDP demand from forged old haptic requests, no lease renewal, ordinary touch + read-only real FH4 UDP unchanged.");
    }
}
