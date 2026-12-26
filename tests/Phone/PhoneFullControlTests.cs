using System.Diagnostics;
using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace G7Pro;

internal static partial class Verification
{
    // The real HTTPS/WSS endpoint and production PhoneInput/Mixer are exercised
    // on loopback. No physical controller, virtual driver or game is opened.
    private static async Task TestFullPhoneWss()
    {
        foreach (var (pedals,buttons) in new[] {(false,false),(true,false),(false,true),(true,true)})
        {
            bool full=pedals&&buttons, touch=pedals||buttons;
            var host = new PhoneHost(new("touch-test", IPAddress.Loopback, 8), true, () => new Telemetry("fixture"),
                _ => throw new Exception("unexpected center request"), dashboard:false,
                pedalsMapped:pedals, touchPedals:pedals, touchButtons:buttons, handheld:full);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
            var ct = timeout.Token;
            await host.StartAsync();
            try
            {
                async Task<(ClientWebSocket Socket,long Echo)> Pair()
                {
                    var socket=new ClientWebSocket();
                    socket.Options.Proxy=null;
                    socket.Options.SetRequestHeader("Origin",host.Origin);
                    socket.Options.RemoteCertificateValidationCallback=(_,cert,_,_)=>
                        cert.GetCertHashString(HashAlgorithmName.SHA256)==host.Fingerprint;
                    await socket.ConnectAsync(new Uri(host.Origin.Replace("https:","wss:")+"/wheel"),ct);
                    await Write(socket,host.Link.Split('#')[1]);
                    var auth=await Read(socket);
                    Require(auth.GetProperty("steering").GetBoolean()&&!auth.GetProperty("dashboard").GetBoolean(),
                        "steering-only vs optional instrument role");
                    Require(touch ? auth.GetProperty("touch").GetBoolean()&&auth.GetProperty("touchPedals").GetBoolean()==pedals&&
                        auth.GetProperty("touchButtons").GetBoolean()==buttons&&auth.GetProperty("handheldRange").GetInt32()==(full?180:0) : !auth.TryGetProperty("touch",out _),
                        "handshake only grants requested PC touch capability");
                    var state=await Read(socket);
                    if(touch) Require(state.TryGetProperty("fresh",out _)&&state.TryGetProperty("centerHint",out _),
                        "touch cockpit receives safety/center state without extra instrument permission");
                    return(socket,state.GetProperty("echo").GetInt64());
                }
                Task Write(ClientWebSocket s,string text)=>s.SendAsync(Encoding.UTF8.GetBytes(text).AsMemory(),WebSocketMessageType.Text,true,ct).AsTask();
                async Task<JsonElement> Read(ClientWebSocket s)
                {
                    var data=new byte[4096];
                    using var buffer=new MemoryStream();
                    ValueWebSocketReceiveResult frame;
                    do
                    {
                        frame=await s.ReceiveAsync(data.AsMemory(),ct);
                        Require(frame.MessageType==WebSocketMessageType.Text,"expected phone JSON status");
                        buffer.Write(data,0,frame.Count);
                    }while(!frame.EndOfMessage);
                    using var doc=JsonDocument.Parse(buffer.ToArray());
                    return doc.RootElement.Clone();
                }
                async Task WaitFor(Func<bool> predicate,string why)
                {
                    var deadline=Stopwatch.StartNew();
                    while(!predicate())
                    {
                        Require(deadline.ElapsedMilliseconds<1500,why);
                        await Task.Delay(2,ct);
                    }
                }
                async Task Disconnected(int code)
                {
                    await WaitFor(()=>!host.Connected,"connection did not close");
                    Require(host.LastDisconnect.Contains($"（{code}）"),"expected close "+code+", got "+host.LastDisconnect);
                    var (connected,pad)=host.Input.ReadControls(Stopwatch.GetTimestamp());
                    Require(!connected&&pad.Throttle==0&&pad.Brake==0&&pad.Buttons==0,"disconnected touch state is neutral");
                }
                bool Controls(byte gas,byte brake,uint buttons)
                {
                    var (online,pad)=host.Input.ReadControls(Stopwatch.GetTimestamp());
                    return online&&pad.Throttle==gas&&pad.Brake==brake&&pad.Buttons==buttons;
                }
                async Task<long> NextEcho(ClientWebSocket s,long old)
                {
                    long echo;
                    do { echo=(await Read(s)).GetProperty("echo").GetInt64(); } while(echo<=old);
                    return echo;
                }
                // Invalid packets on an unprivileged connection must never become controls.
                if(!full)
                {
                    var (peer,echo)=await Pair();
                    using(peer)
                    {
                        long seq=0;
                        if(touch)
                        {
                            await Write(peer,$"[{echo},2,{++seq},0,0,0]");
                            await WaitFor(()=>Controls(0,0,0),"partial capability neutral");
                            await Write(peer,$"[{echo},2,{++seq},{(pedals?144:0)},{(pedals?18:0)},{(buttons?4:0)}]");
                            await WaitFor(()=>Controls((byte)(pedals?144:0),(byte)(pedals?18:0),buttons?4u:0u),"only assigned mobile controls");
                        }
                        await Write(peer,$"[{echo},2,{++seq},255,255,7]");
                        await Disconnected(4107);
                    }
                    continue;
                }
                {
                    var (peer,echo)=await Pair();
                    using(peer)
                    {
                        // A press before the first neutral is ignored; an ensuing valid motion
                        // packet proves the server processed the previous packet in order.
                        await Write(peer,$"[{echo},2,1,255,42,7]");
                        await Write(peer,$"[{echo},1,100,0,0,0,0,9.81,0,0,0]");
                        await WaitFor(()=>host.Input.Diagnostic?.Sequence==1,"first motion");
                        Require(!host.Input.ReadControls(Stopwatch.GetTimestamp()).Connected,"new stream cannot replay held input");
                        echo=await NextEcho(peer,echo);
                        await Write(peer,$"[{echo},2,2,0,0,0]");
                        await WaitFor(()=>Controls(0,0,0),"fresh released state");
                        await Write(peer,$"[{echo},2,3,135,84,71]");
                        await WaitFor(()=>Controls(135,84,71),"full concurrent control state");
                        await Write(peer,$"[{echo},2,4,0,0,0]");
                        await WaitFor(()=>Controls(0,0,0),"release");
                        await Write(peer,$"[{echo},2,5,255,22,2]");
                        await WaitFor(()=>Controls(255,22,2),"press before timeout");
                        // Keep actual IMU/roundtrip traffic healthy but stop control state.
                        // A heartbeat may not extend the controls watchdog.
                        long motion=1;
                        for(int i=1;i<=7;i++)
                        {
                            echo=await NextEcho(peer,echo);
                            await Write(peer,$"[{echo},{++motion},{100+i*50},0,0,0,0,9.81,0,0,0]");
                            await Write(peer,$"[{echo},0]");
                        }
                        await WaitFor(()=>!host.Input.ReadControls(Stopwatch.GetTimestamp()).Connected,"touch expiry despite motion and heartbeat");
                        Require(host.Connected,"touch timeout neutralizes without auto-pairing a different device");
                        echo=await NextEcho(peer,echo);
                        await Write(peer,$"[{echo},2,6,255,22,2]");
                        await Write(peer,$"[{echo},{++motion},{100+8*50},0,0,0,0,9.81,0,0,0]");
                        await WaitFor(()=>host.Input.Diagnostic?.Sequence==motion,"fresh motion after gap");
                        Require(!host.Input.ReadControls(Stopwatch.GetTimestamp()).Connected,"post-gap press is not accepted until release");
                        await Write(peer,$"[{echo},2,7,0,0,0]");
                        await WaitFor(()=>Controls(0,0,0),"fresh neutral re-arms input source (manual wheel center still separate)");
                        await Write(peer,$"[{echo},2,8,255,255,4]");
                        await WaitFor(()=>Controls(255,255,4),"new touch after release");
                        await Write(peer,$"[{echo},-1]");
                        await WaitFor(()=>!host.Input.ReadControls(Stopwatch.GetTimestamp()).Connected,"explicit sync pause revokes held controls");
                        Require(host.Connected,"sync pause retains authenticated socket");
                        JsonElement probe;
                        do { probe=await Read(peer); } while(!probe.TryGetProperty("sync",out _));
                        await Write(peer,$"[{probe.GetProperty("echo").GetInt64()},0]");
                        do
                        {
                            probe=await Read(peer);
                            if(probe.TryGetProperty("sync",out _))
                                await Write(peer,$"[{probe.GetProperty("echo").GetInt64()},0]");
                            else break;
                        }while(true);
                        echo=probe.GetProperty("echo").GetInt64();
                        await Write(peer,$"[{echo},2,9,0,0,0]");
                        await WaitFor(()=>Controls(0,0,0),"post-probe zero");
                        await Write(peer,$"[{echo},2,10,200,17,1]");
                        await WaitFor(()=>Controls(200,17,1),"post-probe input");
                        // Duplicate sequence (even neutral) is never accepted.
                        await Write(peer,$"[{echo},2,10,0,0,0]");
                        await Disconnected(4107);
                    }
                }
                // Reconnect may start its sequence at 1, but not its old held controls.
                foreach(string invalid in new[]{"1,2,3","1,-1,0,0","1,256,0,0","1,2.5,0,0","1,0,0,8","0,0,0,0","9007199254740992,0,0,0"})
                {
                    var (peer,echo)=await Pair();
                    using(peer)
                    {
                        Require(!host.Input.ReadControls(Stopwatch.GetTimestamp()).Connected,"reconnect has no previous controls");
                        await Write(peer,$"[{echo},2,{invalid}]");
                        await Disconnected(4107);
                    }
                }
                foreach(var (closeCode,detail,label) in new[]{(1000,"",""),(4201,"",""),(4210,"screen-orientation","屏幕方向改变"),
                    (4210,"layout-unusable","横屏驾驶区不可用"),(4211,"queue-timeout","发送排队超时"),
                    (4211,"release-blocked","无法及时发送松手归零"),(4211,"queue-limit","发送队列已满"),
                    (4211,"send-error","发送异常"),(4211,"lease-expired","触控续租已超时"),(4211,"PRIVATE-MUST-NOT-LEAK","")})
                {
                    var (peer,echo)=await Pair();
                    using(peer)
                    {
                        await Write(peer,$"[{echo},2,1,0,0,0]");
                        await WaitFor(()=>Controls(0,0,0),"new per-socket sequence");
                        await Write(peer,$"[{echo},2,2,17,31,64]");
                        await WaitFor(()=>Controls(17,31,64),"new session controls");
                        await peer.CloseOutputAsync((WebSocketCloseStatus)closeCode,detail,ct);
                        await Disconnected(closeCode);
                        Require((label.Length==0||host.LastDisconnect.Contains(label))&&
                            !host.LastDisconnect.Contains("PRIVATE-MUST-NOT-LEAK"),"bounded close reason, no arbitrary peer text");
                    }
                }
            }
            finally { await host.StopAsync(); }
        }
        Console.WriteLine("PASS: real WSS touch capability, bounded atomic snapshots, sequence/replay rejection, partial and old-mode privilege isolation, neutral-first/new stream, timeout with healthy IMU, sync pause, release and disconnect. No real hardware.");
    }
}
