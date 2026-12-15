using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using G7Probe;
using G7Pro.Extensions;

namespace G7Pro;

internal static partial class Verification
{
    private static async Task TestLifecycle()
    {
        for (int i = 0; i < 12; i++) await TestPortRetirement();
        for (int i = 0; i < 12; i++) await TestPairingRetirement(i % 2 == 0);
        Console.WriteLine("PASS: 12 external provider stop/retry cycles and 12 real HTTPS/WSS bind/pair/stop/rebind cycles (no Windows drivers).");
    }

    private static async Task UntilReady(Func<bool> ready, string why)
    {
        using var timeout = new CancellationTokenSource(5000);
        try { while (!ready()) await Task.Delay(5, timeout.Token); }
        catch (OperationCanceledException) { throw new InvalidOperationException(why); }
    }

    // Model a still-exclusive serial handle during asynchronous close; no hardware
    // or timing guess. The test controls exactly when the first handle is released.
    private sealed class PortLease
    {
        internal int Open, Attempts;
        internal readonly TaskCompletionSource ReleaseFirst = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource StopRequested = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
    private sealed class SlowClose(Port port, PortLease lease) : LiveProvider(port)
    {
        protected override async Task Pump(CancellationToken ct)
        {
            int attempt = Interlocked.Increment(ref lease.Attempts);
            if (Interlocked.Exchange(ref lease.Open, 1) == 1) throw new IOException("fixture port is still held");
            try
            {
                Announce(Connection.Identity);
                for (int i = 1; !ct.IsCancellationRequested; i++)
                {
                    Publish(new Report(i, [0, 0], []));
                    try { await Task.Delay(18, ct); }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
                }
            }
            finally
            {
                if (attempt == 1)
                {
                    lease.StopRequested.TrySetResult();
                    await lease.ReleaseFirst.Task;
                }
                Volatile.Write(ref lease.Open, 0);
            }
        }
    }
    private static async Task TestPortRetirement()
    {
        var lease = new PortLease();
        int created = 0;
        var ped = new Port("com", "COM3", new Descriptor(1, "pedals", [new("gas", 0, 1), new("brake", 0, 1)], []));
        var rack = new Rack([ped], [new(Role.Pedals, "pedals", "gas", 1), new(Role.Pedals, "pedals", "brake", 2)]);
        using var bus = new ExtensionBus(rack, null, p => { created++; return new SlowClose(p, lease); });
        try
        {
            bus.Open(default);
            bool Read(long now)
            {
                Pad pad = default;
                bool ambiguous = false;
                return bus.Apply(now, ref pad, ref ambiguous);
            }
            await UntilReady(() => Read(Stopwatch.GetTimestamp()), "fixture never became ready");
            Require(!Read(Stopwatch.GetTimestamp() + Stopwatch.Frequency), "a stale provider must stop output");
            await lease.StopRequested.Task.WaitAsync(TimeSpan.FromSeconds(5));
            bus.Retry();
            Require(!Read(Stopwatch.GetTimestamp()) && created == 1 && Volatile.Read(ref lease.Open) == 1,
                "retry must not open a replacement while the old handle remains open");
            lease.ReleaseFirst.TrySetResult();
            await UntilReady(() => Read(Stopwatch.GetTimestamp()), "new instance never opened after old handle released");
            Require(created == 2 && Volatile.Read(ref lease.Attempts) == 2, "duplicate replacement");
        }
        finally { lease.ReleaseFirst.TrySetResult(); await bus.CloseAsync().WaitAsync(TimeSpan.FromSeconds(5)); }
        await UntilReady(() => Volatile.Read(ref lease.Open) == 0, "provider did not release its last handle");
    }

    private static async Task TestPairingRetirement(bool steering)
    {
        var host = new PhoneHost(new("test", IPAddress.Loopback, 8), steering, () => new Telemetry("stopped"),
            press => press.Cancel(), raceHub: new RaceHub());
        host.RaceEnabled = true;
        using var timeout = new CancellationTokenSource(10000);
        using var active = new ClientWebSocket();
        using var idle = new ClientWebSocket();
        active.Options.Proxy = idle.Options.Proxy = null;
        try
        {
            await host.StartAsync();
            async Task Open(ClientWebSocket connection)
            {
                connection.Options.SetRequestHeader("Origin", host.Origin);
                connection.Options.RemoteCertificateValidationCallback = (_, cert, _, _) =>
                    cert.GetCertHashString(HashAlgorithmName.SHA256) == host.Fingerprint;
                await connection.ConnectAsync(new Uri(host.Origin.Replace("https:", "wss:") + "/wheel"), timeout.Token);
            }
            await Open(active);
            await active.SendAsync(Encoding.UTF8.GetBytes(host.PairCode), WebSocketMessageType.Text, true, timeout.Token);
            byte[] data = new byte[1024];
            for (int i = 0; i < 2; i++) // pairing ACK then dashboard timer's first status
                Require((await active.ReceiveAsync(data.AsMemory(), timeout.Token)).MessageType == WebSocketMessageType.Text, "socket not producing");
            await Open(idle); // cancel an incomplete handshake as well as the active dashboard
            Require(host.Connected, "test host failed to pair");
        }
        finally { await host.StopAsync().WaitAsync(TimeSpan.FromSeconds(5)); }
        Require(!host.Connected && host.Input.Diagnostic == null, "stopped dashboard kept live pairing or input");
    }
}
