using System.Diagnostics;
using System.Buffers.Binary;
using System.Net.Sockets;
using System.Net;
using G7Probe;

namespace G7Pro;

internal static partial class Verification
{
    // Only for the browser integration test. The private pipe carries a fresh loopback
    // URL; no hardware, game profile, desktop controls or vJoy device is opened.
    private static async Task BrowserFixture(bool dashboard = true, bool touch = false, bool haptics = false, bool experimentalPhoneHaptics = false, bool steering = true)
    {
        var drive = new DriveSession(true);
        var mailbox = new CenterMailbox();
        Telemetry snapshot = new("fixture", 3, true);
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(8));
        var raceHub = haptics ? new RaceHub(0, () => -1, (_, _) => throw new Exception("no hardware motor"), _ => null) : null;
        using var raceWorker = raceHub?.Run(() => Volatile.Read(ref snapshot), deadline.Token, -1);
        using var udp = haptics ? new UdpClient(AddressFamily.InterNetwork) : null;
        bool gameLive = true, dataEnabled = false;
        uint dataStamp = 0;
        int gear = 3;
        var bytes = new byte[324];
        long packetAt = 0;
        var host = new PhoneHost(new("test", IPAddress.Loopback, 8), steering,
            () => Volatile.Read(ref snapshot), mailbox.Submit, dashboard: dashboard, pedalsMapped: true,
            touchPedals: touch, touchButtons: touch, handheld: touch, raceHub: raceHub,
            experimentalPhoneHaptics:haptics && experimentalPhoneHaptics);
        host.RaceEnabled = dashboard && haptics;
        await host.StartAsync();
        try
        {
            Console.WriteLine(host.Link);
            if (!dashboard) Console.WriteLine(host.Fingerprint);
            var read = Task.Run(() => Console.ReadLine());
            Pad pad = default;
            while (!deadline.IsCancellationRequested)
            {
                bool localCenter = false;
                if (read.IsCompleted)
                {
                    var cmd = await read;
                    if (cmd is null or "quit") break;
                    if (cmd == "pc-center") localCenter = true;
                    else if (cmd.StartsWith("theme ", StringComparison.Ordinal)) host.SetTheme(cmd[6..]);
                    else if (haptics && cmd == "game-pause") gameLive = false;
                    else if (haptics && cmd == "game-play") gameLive = true;
                    else if (haptics && cmd == "data-on") dataEnabled = true;
                    else if (haptics && cmd == "data-off") dataEnabled = false;
                    else if (haptics && cmd.StartsWith("gear ", StringComparison.Ordinal)) gear = int.Parse(cmd[5..]);
                    else pad = new Pad { Buttons = cmd == "hold" ? 1u : 0u, Throttle = cmd == "accelerate" ? (byte)74 : (byte)0 };
                    read = Task.Run(() => Console.ReadLine());
                }
                if (!host.Input.Drain(_ => drive.AcceptPhone(host.Input.Current))) drive.PhoneInterrupted();
                long now = Stopwatch.GetTimestamp();
                bool fresh = drive.UpdateInput(now, true, false, pad);
                // Same coordinator call as the desktop's "center" request; only the WPF click is a fixture.
                if (localCenter) Console.WriteLine(drive.Center(fresh, pad) ? "pc-center accepted" : "pc-center rejected");
                mailbox.Process(drive, now, fresh, pad);
                Volatile.Write(ref snapshot, new Telemetry("fixture", drive.Stage, true,
                    drive.MaySend(fresh, pad) && (!haptics || gameLive), fresh, drive.Angle, pad.Throttle, pad.Brake, FrameAt: drive.Latest.At, Preview: drive.Preview,
                    Game: haptics ? "fh4" : null, Foreground: haptics && gameLive ? "ForzaHorizon4.exe" : null, PadReady: haptics,
                    CenterHint: drive.CenterGate(fresh, pad), CenterEpoch: drive.CenterEpoch, Recenter: haptics && drive.Recenter, ResumePending: haptics && drive.ResumePending));
                if (haptics && dataEnabled && raceHub.Endpoint is { } endpoint &&
                    Frame.Seconds(now, packetAt) >= .033)
                {
                    packetAt = now;
                    bytes[0] = (byte)(gameLive ? 1 : 0);
                    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), ++dataStamp);
                    foreach (var (offset,value) in new (int,float)[]{(8,6000),(16,2000),(256,20),(180,.8f)})
                        BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(offset), value);
                    bytes[319] = (byte)gear;
                    udp.Send(bytes, bytes.Length, endpoint);
                }
                await Task.Delay(2);
            }
        }
        finally { await host.StopAsync(); }
    }
}
