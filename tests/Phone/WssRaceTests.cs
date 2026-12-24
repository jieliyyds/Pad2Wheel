using System.Diagnostics;
using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace G7Pro;

internal static partial class Verification
{
    // Real loopback Kestrel TLS + ClientWebSocket; no real device, no external network.
    // Assert the server's causal diagnostic separately from the client's wire close status.
    private static async Task TestWssRace()
    {
        int slow = 0;
        using var gate = new ManualResetEventSlim(true);
        using var entered = new ManualResetEventSlim(false);
        var host = new PhoneHost(new("wss-race", IPAddress.Loopback, 8), true, () =>
        {
            if (Volatile.Read(ref slow) != 0)
            {
                entered.Set();
                if (!gate.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException("fixture dashboard was not released");
            }
            return new Telemetry("fixture", 4, true, true, true);
        }, _ => {});
        string key = host.Link.Split('#')[1];
        var failures = new List<string>();
        async Task<ClientWebSocket> Connect(CancellationToken ct)
        {
            var peer = new ClientWebSocket();
            try
            {
                peer.Options.Proxy = null;
                peer.Options.SetRequestHeader("Origin", host.Origin);
                peer.Options.RemoteCertificateValidationCallback = (_, cert, _, _) =>
                    cert.GetCertHashString(HashAlgorithmName.SHA256) == host.Fingerprint;
                await peer.ConnectAsync(new Uri(host.Origin.Replace("https:", "wss:") + "/wheel"), ct);
                await peer.SendAsync(Encoding.UTF8.GetBytes(key), WebSocketMessageType.Text, true, ct);
                return peer;
            }
            catch { peer.Dispose(); throw; }
        }
        async Task<long> Echo(ClientWebSocket peer, CancellationToken ct)
        {
            byte[] buffer = new byte[4096];
            using var message = new MemoryStream();
            do
            {
                var read = await peer.ReceiveAsync(buffer.AsMemory(), ct);
                Require(read.MessageType == WebSocketMessageType.Text, "pairing expected a text frame");
                message.Write(buffer, 0, read.Count);
                if (!read.EndOfMessage) continue;
                using var doc = JsonDocument.Parse(message.ToArray());
                if (doc.RootElement.TryGetProperty("echo", out var time)) return time.GetInt64();
                message.SetLength(0);
            } while (true);
        }
        async Task<int> CloseCode(ClientWebSocket peer, CancellationToken ct)
        {
            byte[] buffer = new byte[4096];
            try
            {
                while ((await peer.ReceiveAsync(buffer.AsMemory(), ct)).MessageType != WebSocketMessageType.Close) {}
            }
            catch (WebSocketException) { return 1006; }
            int code = (int)(peer.CloseStatus ?? WebSocketCloseStatus.Empty);
            // A failed acknowledgement after receiving the server frame does not
            // erase what was received on the wire.
            if (peer.State == WebSocketState.CloseReceived)
            {
                try { await peer.CloseOutputAsync((WebSocketCloseStatus)code, "", ct); }
                catch (Exception e) when (e is WebSocketException or OperationCanceledException) {}
            }
            return code; // 1006 is never a legal wire frame; abrupt loss is mapped above.
        }
        async Task WaitDisconnected(CancellationToken ct)
        {
            while (host.Connected) await Task.Delay(2, ct);
            Require(host.Input.Diagnostic == null && !host.Input.Drain(_ => throw new Exception("stale input consumed")),
                "disconnect neutralizes queued input before releasing ownership");
        }
        await host.StartAsync();
        try
        {
            for (int i = 0; i < 32; i++)
            {
                int scenario = i % 4, expected = scenario == 1 ? 1006 : scenario == 2 ? 4201 : 4108;
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                var ct = deadline.Token;
                try
                {
                    using var peer = await Connect(ct);
                    long echo = await Echo(peer, ct);
                    Require(host.Connected && !host.Input.Drain(_ => {}), "new pairing resets the previous pose");
                    await peer.SendAsync(Encoding.UTF8.GetBytes($"[{echo},1,100,15,0,0,0,9.81,0,0,0]"), WebSocketMessageType.Text, true, ct);
                    while (host.Input.Diagnostic?.Sequence != 1)
                        await Task.Delay(2, ct);
                    // Keep the server inside the message reassembler, not between sessions.
                    await peer.SendAsync(Encoding.UTF8.GetBytes("["), WebSocketMessageType.Text, false, ct);
                    if (scenario == 3)
                    {
                        entered.Reset(); gate.Reset(); Volatile.Write(ref slow, 1);
                        Require(await Task.Run(() => entered.Wait(TimeSpan.FromSeconds(2)), ct), "dashboard load gate entered");
                    }
                    if (scenario == 1) { await Task.Delay(40 + (i % 5) * 7, ct); peer.Abort(); }
                    else if (scenario == 2)
                    {
                        await Task.Delay(40 + (i % 5) * 7, ct);
                        await peer.CloseOutputAsync((WebSocketCloseStatus)4201, "fixture", ct);
                    }
                    var wireTask = scenario == 1 ? null : CloseCode(peer, ct);
                    // Even if the dashboard producer is blocked, input must be revoked
                    // before waiting for its completion. Never unblock it just to pass.
                    if (scenario == 3)
                    {
                        using var neutral = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        neutral.CancelAfter(3500);
                        try { await WaitDisconnected(neutral.Token); }
                        finally { Volatile.Write(ref slow, 0); gate.Set(); }
                    }
                    else await WaitDisconnected(ct);
                    string local = host.LastDisconnect;
                    int wire = wireTask != null ? await wireTask : -1;
                    Console.WriteLine($"WSS race {i + 1:D2}/32 scenario={scenario} local={local} wire={wire}");
                    Require(local.Contains($"（{expected}）") && !local.Contains(key), $"expected local {expected}, got {local}");
                    int expectedWire = scenario == 2 ? 1000 : expected;
                    if (wireTask != null) Require(wire == expectedWire, $"expected wire {expectedWire}, got {wire}");
                }
                catch (Exception e) { failures.Add($"round {i + 1}: {e.Message}"); Console.WriteLine("FAIL " + failures[^1]); }
                finally
                {
                    Volatile.Write(ref slow, 0); gate.Set();
                    // Dispose/abort in the failed test's scope; wait for the owner to exit
                    // before pairing again so a failure doesn't contaminate the next trial.
                    using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(7));
                    while (host.Connected) await Task.Delay(5, cleanup.Token);
                }
            }

            // Explicit host stop while an incomplete message is pending is not a
            // protocol timeout or transport fault. Validate both the local and wire cause.
            using var stopDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var stopCt = stopDeadline.Token;
            using var stopping = await Connect(stopCt);
            long stamp = await Echo(stopping, stopCt);
            Require(!host.Input.Drain(_ => {}), "host stop fixture starts with a reset pose");
            await stopping.SendAsync(Encoding.UTF8.GetBytes($"[{stamp},1,100,30,0,0,0,9.81,0,0,0]"), WebSocketMessageType.Text, true, stopCt);
            while (host.Input.Diagnostic?.Sequence != 1) await Task.Delay(2, stopCt);
            await stopping.SendAsync(Encoding.UTF8.GetBytes("["), WebSocketMessageType.Text, false, stopCt);
            Task<int> stopWire = CloseCode(stopping, stopCt);
            Task stop = host.StopAsync();
            await WaitDisconnected(stopCt);
            Require(host.LastDisconnect.Contains("（4109）"), "host stop must report 4109, not timeout");
            Require(await stopWire == 4109, "host stop close code reaches peer");
            await stop;
            Console.WriteLine("PASS: explicit host stop with an incomplete message revokes input and emits 4109.");
        }
        finally { Volatile.Write(ref slow, 0); gate.Set(); await host.StopAsync(); }
        Require(failures.Count == 0, $"{failures.Count}/32 WSS race scenarios failed: {string.Join("; ", failures)}");
        Console.WriteLine("PASS: 32 real loopback WSS trials (8 incomplete, 8 abrupt transport, 8 private close, 8 loaded dashboard).");
    }
}
