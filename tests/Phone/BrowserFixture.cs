using System.Diagnostics;
using System.Net;
using G7Probe;

namespace G7Pro;

internal static partial class Verification
{
    // Only for the browser integration test. The private pipe carries a fresh loopback
    // URL; no hardware, game profile, desktop controls or vJoy device is opened.
    private static async Task BrowserFixture()
    {
        var drive = new DriveSession(true);
        var mailbox = new CenterMailbox();
        Telemetry snapshot = new("fixture", 3, true);
        var host = new PhoneHost(new("test", IPAddress.Loopback, 8), true,
            () => Volatile.Read(ref snapshot), mailbox.Submit, pedalsMapped: true);
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(8));
        await host.StartAsync();
        try
        {
            Console.WriteLine(host.Link);
            var read = Task.Run(() => Console.ReadLine());
            Pad pad = default;
            while (!deadline.IsCancellationRequested)
            {
                if (read.IsCompleted)
                {
                    var cmd = await read;
                    if (cmd is null or "quit") break;
                    pad = new Pad { Buttons = cmd == "hold" ? 1u : 0u, Throttle = cmd == "accelerate" ? (byte)74 : (byte)0 };
                    read = Task.Run(() => Console.ReadLine());
                }
                if (!host.Input.Drain(_ => drive.AcceptPhone(host.Input.Current))) drive.PhoneInterrupted();
                long now = Stopwatch.GetTimestamp();
                bool fresh = drive.UpdateInput(now, true, false, pad);
                mailbox.Process(drive, now, fresh, pad);
                Volatile.Write(ref snapshot, new Telemetry("fixture", drive.Stage, true,
                    drive.MaySend(fresh, pad), fresh, drive.Angle, pad.Throttle, pad.Brake, FrameAt: drive.Latest.At, Preview: drive.Preview,
                    CenterHint: drive.CenterGate(fresh, pad), CenterEpoch: drive.CenterEpoch));
                await Task.Delay(2);
            }
        }
        finally { await host.StopAsync(); }
    }
}
