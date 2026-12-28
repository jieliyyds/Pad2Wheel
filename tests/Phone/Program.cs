using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Security.Cryptography;
using G7Probe;
using G7Pro.Extensions;

namespace G7Probe
{
    internal static class Install { public static string Root => throw new NotSupportedException(); }
}
namespace G7Pro
{
    // Never call Windows hardware or modify a real installation in these tests.

    internal static class ServiceAccess { internal static void Run(params string[] args) => throw new NotSupportedException(); }
    internal static class Diagnostics
    {
        internal static readonly string Root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "Pad2Wheel-haptic-test-"+Guid.NewGuid().ToString("N"));
        static Diagnostics()
        {
            AppDomain.CurrentDomain.ProcessExit += (_,_) => { try { if (System.IO.Directory.Exists(Root)) System.IO.Directory.Delete(Root,true); } catch { } };
        }
        // Actual dedicated diagnostic file (read concurrently without blocking
        // its independent background writer), never the user's real files.
        internal static string[] HapticLines
        {
            get
            {
                try
                {
                    using var file = new System.IO.FileStream(System.IO.Path.Combine(Root,PhoneHapticTrace.FileName),
                        System.IO.FileMode.Open,System.IO.FileAccess.Read,System.IO.FileShare.ReadWrite | System.IO.FileShare.Delete);
                    using var reader = new System.IO.StreamReader(file);
                    return reader.ReadToEnd().Split(Environment.NewLine,StringSplitOptions.RemoveEmptyEntries);
                }
                catch { return []; }
            }
        }
        internal static void Write(string text, Exception error = null, string root = null) { }
    }

    internal static partial class Verification
    {
        private static void Require(bool ok, string label)
        {
            if (!ok) throw new InvalidOperationException(label);
        }
        static void TestProviderContract()
        {
            var axes = new Dictionary<string, double> { ["turn"] = -1, ["RT"] = 1 };
            var buttons = new Dictionary<string, byte> { ["A"] = 1, ["B"] = 0 };
            var clock = new SampleClock(300, 7, 42.5);
            var sample = new ProviderSample(clock, SourceHealth.Ready, axes, buttons, new RawMotion(new Frame(300, default, default), 450));
            axes["RT"] = 0;
            buttons["A"] = 0;
            Require(sample.Axes["RT"] == 1 && sample.Buttons["A"] == 1 && sample.Clock == clock &&
                sample.Motion?.CumulativeDegrees == 450 && default(ShifterHandbrakeBinding).Source == AuxiliarySource.FollowMainController,
                "reserved provider snapshots preserve clocks and motion without changing defaults");
            foreach (var invalid in new[] { -1.1, 1.01, double.NaN, double.PositiveInfinity, 0 })
            {
                axes["RT"] = invalid;
                if (invalid == 0) buttons["B"] = 2;
                try { _ = new ProviderSample(clock, SourceHealth.Ready, axes, buttons); }
                catch (ArgumentOutOfRangeException) { continue; }
                throw new InvalidOperationException("invalid provider input accepted");
            }
        }

        // Windows-only real process fixture, entirely own isolated children.
        // No controller, vJoy, real game, window activation or external process action.
        private static async Task TestMappedActualHiddenProcess()
        {
            if(!OperatingSystem.IsWindows())return;
            string exe=Environment.ProcessPath!;
            Require(Path.GetFileNameWithoutExtension(exe).Equals("PhoneTests",StringComparison.OrdinalIgnoreCase),
                "native hidden fixture requires the dedicated PhoneTests apphost");
            async Task<System.Diagnostics.Process> StartOwn()
            {
                var settings=new System.Diagnostics.ProcessStartInfo(exe){
                    UseShellExecute=false,CreateNoWindow=true,WindowStyle=System.Diagnostics.ProcessWindowStyle.Hidden,
                    RedirectStandardInput=true,RedirectStandardOutput=true};
                settings.ArgumentList.Add("--kp40-foreground-fixture-child");
                var child=System.Diagnostics.Process.Start(settings)??throw new InvalidOperationException("own hidden child not started");
                try
                {
                    Require(await child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5))=="READY","own child ready");
                    child.Refresh();Require(child.MainWindowHandle==0,"actual Windows child has no MainWindowHandle");
                    return child;
                }
                catch{await CloseOwn(child);throw;}
            }
            static async Task CloseOwn(System.Diagnostics.Process child)
            {
                try
                {
                    if(!child.HasExited)
                    {
                        await child.StandardInput.WriteLineAsync("stop");
                        try{await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(3));}catch{if(!child.HasExited)child.Kill();}
                    }
                }
                finally{child.Dispose();}
            }
            var game=Profiles.Forza with{Id="custom-kp40-fixture",Process=Path.GetFileName(exe),Executable=exe,Allowed=true,Platform=GamePlatform.Other};
            var routing=new Routing([game],false,game.Id);
            var one=await StartOwn();System.Diagnostics.Process two=null;
            try
            {
                using(var observer=new Kp40MappedForeground(game.Id,()=>routing))
                {
                    observer.Open(CancellationToken.None);
                    var until=System.Diagnostics.Stopwatch.StartNew();
                    Kp40ForegroundView view;
                    do
                    {
                        view=observer.Current(routing);if(view.Target!=null||view.Revoked)break;
                        await Task.Delay(20);
                    }while(until.ElapsedMilliseconds<3000);
                    Require(!view.Revoked&&view.Target?.Pid==one.Id&&!view.Matched&&!view.TargetForeground,
                        "actual unique exact hidden process is discoverable but no actual foreground HWND never authorizes");
                    await observer.Stop().WaitAsync(TimeSpan.FromSeconds(3));
                }
                // An exact executable name does not waive the explicitly selected file.
                var wrong=game with{Executable=Path.Combine(Path.GetDirectoryName(exe)!,"wrong-fixture-directory",game.Process)};
                var wrongRules=new Routing([wrong],false,wrong.Id);
                using(var mismatch=new Kp40MappedForeground(wrong.Id,()=>wrongRules))
                {
                    mismatch.Open(CancellationToken.None);
                    var until=System.Diagnostics.Stopwatch.StartNew();
                    Kp40ForegroundView view;
                    do
                    {
                        view=mismatch.Current(wrongRules);if(view.Revoked)break;
                        await Task.Delay(20);
                    }while(until.ElapsedMilliseconds<3000);
                    Require(view.Revoked&&view.Code==MappedTargetCode.RuleMismatch&&!view.Matched,
                        "actual same-name process does not waive a different selected executable path");
                    await mismatch.Stop().WaitAsync(TimeSpan.FromSeconds(3));
                }
                two=await StartOwn();
                using(var ambiguous=new Kp40MappedForeground(game.Id,()=>routing))
                {
                    ambiguous.Open(CancellationToken.None);
                    var until=System.Diagnostics.Stopwatch.StartNew();
                    Kp40ForegroundView view;
                    do
                    {
                        view=ambiguous.Current(routing);if(view.Revoked)break;
                        await Task.Delay(20);
                    }while(until.ElapsedMilliseconds<3000);
                    Require(view.Revoked&&view.Code==MappedTargetCode.Ambiguous&&!view.Matched,
                        "two real own same-name processes with exact path still fail closed, not a foreground selection");
                    await ambiguous.Stop().WaitAsync(TimeSpan.FromSeconds(3));
                }
            }
            finally
            {
                if(two!=null)await CloseOwn(two);
                await CloseOwn(one);
            }
            Console.WriteLine("PASS: actual Windows hidden no-main-window exact process discovery, no foreground lease, ambiguity denied; only own child processes, no controller, vJoy or game.");
        }

        static void TestGameShare()
        {
            string root=Path.Combine(Path.GetTempPath(),"p2w-game-share-"+Guid.NewGuid().ToString("N"));
            try { GameShareChecks.Run(root,Require); Console.WriteLine("PASS: local game input sharing, exact files, privacy rejection and frozen ZIP."); }
            finally { if(Directory.Exists(root))Directory.Delete(root,true); }
        }

        static async Task Main(string[] args)
        {
            if (args is ["--browser-fixture" or "--browser-fixture-steering-only" or "--browser-fixture-theme-touch"])
            {
                await BrowserFixture(dashboard: args[0] == "--browser-fixture", touch: args[0] == "--browser-fixture-theme-touch");
                return;
            }
            if (args is ["--browser-fixture-haptics"]) { await BrowserFixture(dashboard:false,touch:true,haptics:true,experimentalPhoneHaptics:true); return; }
            if (args is ["--browser-fixture-phone-haptics-off-full"]) { await BrowserFixture(dashboard:true,touch:true,haptics:true,experimentalPhoneHaptics:false); return; }
            if (args is ["--browser-fixture-phone-haptics-off-dashboard"]) { await BrowserFixture(dashboard:true,touch:false,haptics:true,experimentalPhoneHaptics:false,steering:false); return; }
            if (args is ["--phone-haptics"]) { await TestPhoneHapticsOff(); await TestPhoneHaptics(); return; }
            if(args is ["--kp40-driver-watch"]){TestMappedDriverWatch();return;}
            if(args is ["--kp40-foreground-fixture-child"])
            {
                Console.WriteLine("READY");Console.Out.Flush();
                await Console.In.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(20));
                return;
            }
            if(args is ["--kp40-mapped-core"]){List<string> checks=[];TestKp40MappedCore(checks);await TestMappedActualHiddenProcess();foreach(string item in checks)Console.WriteLine("PASS: "+item);return;}
            if (args is ["--phone-wss-race"]) { await TestWssRace(); return; }
            if (args is ["--phone-full-controls"]) { TestPhoneControls([]); await TestFullPhoneWss(); return; }
            if (args is ["--phone-steering-only"])
            {
                List<string> phoneProof = [];
                TestPhone(phoneProof);
                foreach (string line in phoneProof) Console.WriteLine(line);
                await Handshake(true, false);
                Console.WriteLine("PASS: tested phone centering gates and steering-only HTTPS/WSS state");
                return;
            }
            if (args is ["--shipping", var dll, var example]) { await ShippingProbe(Path.GetFullPath(dll),Path.GetFullPath(example)); return; }
            if (args is ["--bridges", var folder]) { TestPorts(); await TestBridges(Path.GetFullPath(folder)); return; }
            if (args is ["--matrix-bridge" or "--matrix-pipe"]) { await TestMatrixBridge(args[0] == "--matrix-pipe"); return; }
            if (args is ["--entry-name"])
            {
                foreach (string app in new[] { "Pad2Wheel.EXE", "G7Pro.exe", "G7Pro.Motion.exe", "Pad2Wheel.Matrix.exe" })
                {
                    var attempted = Profiles.Forza with { Process = app };
                    Require(GameExecutable.IsManagedLaunch(app) && new Routing([attempted], true, attempted.Id).Match(app) == null,
                        "our program or companion must not qualify as a game");
                }
                Require(new Routing([Profiles.Forza], true, Profiles.Forza.Id).Match("ForzaHorizon4.exe") != null,
                    "real approved game remains eligible");
                Console.WriteLine("PASS: old and new application and companion names not eligible for vJoy output; ordinary approved game unchanged.");
                return;
            }
            if (args is ["--update-check"]) {await TestUpdateCheck(); return;}
            if (args is ["--game-profile-share"]) { TestGameShare(); return; }
            if (args is ["--game-axes"]) {TestChanges(); return;}
            if (args is ["--game-catalog"]) {TestGameCatalog(); TestDashboardCatalog(); return;}
            if (args is ["--g7-input"]) { TestG7Input(); return; }
            if (args is ["--lifecycle"]) { await TestLifecycle(); return; }
            TestPorts();
            List<string> proof = [];
            TestDraft();
            TestPit();
            TestPalette();
            TestEffects();
            TestDrivingReport();
            TestGameOutputEvidence();
            await VJoyFirstSetupChecks.Run(Require);
            TestChanges();
            TestGameShare();
            TestGameCatalog();
            TestDashboardCatalog();
            await TestUpdateCheck();
            Require(InputDiagnosticInventory.VerifyFixtures(), "Unknown controller VID/PID, PnP topology and privacy diagnostic fixtures");
            TestProviderContract();
            TestG7Input();
            TestRace();
            TestMotion(proof);
            TestShutdown(proof);
            TestChannels(proof);
            TestKp40MappedCore(proof);
            TestMappedDriverWatch();
            TestPhone(proof);
            foreach (var line in proof) Console.WriteLine(line);
            await Handshake(true);
            await Handshake(false);
            await Handshake(true, false);
            await TestFullPhoneWss();
            Console.WriteLine("PASS: HTTPS, WSS, same-origin, pairing, replay/timeout, steering and independent dashboard.");
        }

        static void TestDashboardCatalog()
        {
            var games = new[] { Profiles.Forza, Profiles.Truck }.Concat(GameCatalog.Entries.Select(e=>e.Profile)).ToArray();
            var routes=games.GroupBy(g=>GameCatalog.TelemetryRoute(g.Id)).ToDictionary(g=>g.Key,g=>g.Count());
            Require(games.Length==44 && games.Select(g=>g.Id).Distinct().Count()==44,"44 unique dashboard guide rows");
            Require(routes[GameCatalog.DashboardRoute.Integrated]==1 && GameCatalog.TelemetryRoute("fh4")==GameCatalog.DashboardRoute.Integrated,"only FH4 integrated");
            Require(routes[GameCatalog.DashboardRoute.NativeUdp]+routes[GameCatalog.DashboardRoute.NativeMemory]+routes[GameCatalog.DashboardRoute.NativeUdpCommunity]+routes[GameCatalog.DashboardRoute.NativeMemoryCommunity]==24,"24 native routes, not integrated");
            Require(routes[GameCatalog.DashboardRoute.Plugin]==3 && routes[GameCatalog.DashboardRoute.Investigate]+routes[GameCatalog.DashboardRoute.ExternalOnly]==16,"plugin and further-investigation groups");
            Require(GameCatalog.DashboardLabel(null).Contains("未接入") && GameCatalog.TelemetryRoute("user-local")==GameCatalog.DashboardRoute.Investigate,"custom game defaults to unknown, never integrated");
            Require(games.Where(g=>g.Id!="fh4").All(g=>GameCatalog.DashboardLabel(g).Contains("未接入")),"no game integration overclaim");
        }

        static void TestGameOutputEvidence()
        {
            var report = new InputReport(null);
            report.Begin(InputRunRoute.G7);
            report.OpenedMotion();
            report.MatchedGame("fh5");
            Require(report.Preview(InputRunRoute.G7,new Telemetry("")).Contains("最近一次白名单游戏匹配：FH5") &&
                report.Preview(InputRunRoute.G7,null).Contains("未记录成功写入"),"foreground alone is not a write");
            report.WroteGameOutput();
            Require(report.Preview(InputRunRoute.G7,new Telemetry("", Fresh:true)).Contains("成功（仅驱动接口接受，不能证明游戏已读取）"),
                "successful driver write remains in diagnostic after switching away");
            report.MatchedGame("custom-private-secret");
            string preview=report.Preview(InputRunRoute.G7,null);
            Require(!preview.Contains("custom-private-secret") && preview.Contains("Other") && preview.Contains("未记录成功写入"),
                "next matched target resets evidence and custom identity stays private");
            report.WroteGameOutput();
            report.Finish(InputPhase.Shutdown);
            Require(InputReport.Valid(InputReport.Read(InputReport.Store(report.Current))) &&
                report.Current.LastMatchedGameWrite, "write evidence survives stop and serialization");
            report.Begin(InputRunRoute.G7);
            Require(report.Current.LastMatchedGame == ReportGame.None && !report.Current.LastMatchedGameWrite,
                "new attempt never inherits old successful write");
        }

        static async Task Handshake(bool steering, bool showDashboard = true)
        {
            Require(PhoneHost.SteeringStatus(new Telemetry("", 4, true, Fresh: true)) == "centered" &&
                PhoneHost.SteeringStatus(new Telemetry("", 3, true, Fresh: true, CenterHint: "mount")) == "mount" &&
                PhoneHost.SteeringStatus(new Telemetry("", 4, true, Fresh: false)) == "input" &&
                PhoneHost.SteeringStatus(new Telemetry("stopped")) == "stopped", "steering-only calibration is derived from engine state");
            int centered = 0;
            long fakeFrame = 0;
            int dashboardRunning = steering ? 1 : 0;
            var host = new PhoneHost(new("test", IPAddress.Loopback, 8), steering,
                () => Volatile.Read(ref dashboardRunning) == 0 ? new Telemetry("unstarted") :
                    new Telemetry("fixture", 4, true, true, true, -450, 200, 15, 61, FrameAt: Volatile.Read(ref fakeFrame)), press => { Interlocked.Increment(ref centered); press.Cancel("release"); }, showDashboard, pedalsMapped: true);
            using var deadline = new CancellationTokenSource(12000);
            var ct = deadline.Token;
            await host.StartAsync();
            try
            {
                using var http = new HttpClient(new HttpClientHandler
                {
                    UseProxy = false, ServerCertificateCustomValidationCallback = (_, c, _, _) =>
                        c.GetCertHashString(HashAlgorithmName.SHA256) == host.Fingerprint
                });
                var page = await http.GetStringAsync(host.Origin, ct);
                Require(page.Contains(steering ? "const needsMotion=true;" : "const needsMotion=false;"), "only steering requests motion access");
                Require(page.Contains("devicemotion") && !page.Contains(host.PairCode) &&
                    !page.Contains(host.Link.Split('#')[1]), "unauthenticated document contains no key");
                async Task<ClientWebSocket> Connect(string code, bool correct = true)
                {
                    var socket = new ClientWebSocket();
                    socket.Options.Proxy = null;
                    socket.Options.SetRequestHeader("Origin", correct ? host.Origin : "https://example.invalid");
                    socket.Options.RemoteCertificateValidationCallback = (_, c, _, _) =>
                        c.GetCertHashString(HashAlgorithmName.SHA256) == host.Fingerprint;
                    await socket.ConnectAsync(new Uri(host.Origin.Replace("https:", "wss:") + "/wheel"), ct);
                    await socket.SendAsync(Encoding.UTF8.GetBytes(code), WebSocketMessageType.Text, true, ct);
                    return socket;
                }
                async Task<string> Read(ClientWebSocket s)
                {
                    byte[] buf = new byte[2048];
                    var frame = await s.ReceiveAsync(buf.AsMemory(), ct);
                    return frame.MessageType == WebSocketMessageType.Close ? "" : Encoding.UTF8.GetString(buf, 0, frame.Count);
                }
                bool refused = false;
                try { using var foreign = await Connect(host.PairCode, false); }
                catch (WebSocketException) { refused = true; }
                Require(refused, "foreign origin refused");
                using (var wrong = await Connect("invalid")) Require(await Read(wrong) == "", "wrong secret refused");
                using var conn = await Connect(host.PairCode);
                var auth = JsonDocument.Parse(await Read(conn)).RootElement;
                string key = auth.GetProperty("key").GetString();
                Require(auth.GetProperty("steering").GetBoolean() == steering && !host.PinAvailable, "paired role");
                using (var other = await Connect(key)) Require(await Read(other) == "", "second simultaneous client refused");
                var dashboard = JsonDocument.Parse(await Read(conn)).RootElement;
                Require(auth.GetProperty("dashboard").GetBoolean() == showDashboard, "independent dashboard capability");
                Require(auth.GetProperty("theme").GetString()=="apex-dark"&&dashboard.GetProperty("theme").GetString()=="apex-dark",
                    "auth and initial status carry the actual default visual palette, including the legacy modes");
                if (!steering)
                {
                    Require(host.Connected && !dashboard.GetProperty("running").GetBoolean() &&
                        !dashboard.GetProperty("ready").GetBoolean() && !dashboard.GetProperty("fxPedals").GetBoolean(),
                        "real dashboard-only socket pairs with no steering engine, hand controller or calibration");
                    Volatile.Write(ref dashboardRunning, 1);
                    do {
                        await conn.SendAsync(Encoding.UTF8.GetBytes($"[{dashboard.GetProperty("echo").GetInt64()},0]"),
                            WebSocketMessageType.Text, true, ct);
                        dashboard = JsonDocument.Parse(await Read(conn)).RootElement;
                    } while (!dashboard.GetProperty("running").GetBoolean());
                }
                if (showDashboard && steering)
                {
                    Require(!dashboard.GetProperty("ready").GetBoolean() && !dashboard.GetProperty("fresh").GetBoolean() &&
                        dashboard.GetProperty("angle").GetDouble() == 0 && !dashboard.GetProperty("fxPedals").GetBoolean(), "hide the last session's stale stage and angle");
                    Volatile.Write(ref fakeFrame, System.Diagnostics.Stopwatch.GetTimestamp());
                    do { dashboard = JsonDocument.Parse(await Read(conn)).RootElement; }
                    while (!dashboard.GetProperty("fresh").GetBoolean());
                }
                if (showDashboard)
                    Require(dashboard.GetProperty("angle").GetDouble() == -450 && dashboard.GetProperty("gas").GetInt32() == 200 && dashboard.GetProperty("fxPedals").GetBoolean(),
                        "dashboard telemetry");
                else Require(!dashboard.TryGetProperty("angle", out _) && !dashboard.TryGetProperty("gas", out _) && !dashboard.TryGetProperty("fxPedals", out _),
                    "steering-only link sends no dashboard values");
                if (!showDashboard && steering)
                {
                    Require(dashboard.GetProperty("steeringState").GetString() == "input",
                        "new steering-only client never sees the old session's centered state");
                    Volatile.Write(ref fakeFrame, System.Diagnostics.Stopwatch.GetTimestamp());
                    do {
                        await conn.SendAsync(Encoding.UTF8.GetBytes($"[{dashboard.GetProperty("echo").GetInt64()},0]"),
                            WebSocketMessageType.Text, true, ct);
                        dashboard = JsonDocument.Parse(await Read(conn)).RootElement;
                    } while (dashboard.GetProperty("steeringState").GetString() != "centered");
                    Require(dashboard.EnumerateObject().Select(x=>x.Name).Order().SequenceEqual(new[]{"echo","running","steeringState","theme"}) &&
                        dashboard.GetProperty("running").GetBoolean(),
                        "current-session recenter and fixed palette visible without leaking dashboard telemetry");
                }
                long stamp = dashboard.GetProperty("echo").GetInt64();
                async Task Send(string text) => await conn.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, ct);
                // A WebSocket message can span multiple receive calls, even below 1 KiB.
                await conn.SendAsync(Encoding.UTF8.GetBytes($"[{stamp},"), WebSocketMessageType.Text, false, ct);
                await conn.SendAsync(Encoding.UTF8.GetBytes("0]"), WebSocketMessageType.Text, true, ct);
                var nextState = await Read(conn);
                Require(!string.IsNullOrEmpty(nextState) && host.Connected, "fragmented heartbeat retains the authenticated socket");
                stamp = JsonDocument.Parse(nextState).RootElement.GetProperty("echo").GetInt64();
                if (steering)
                {
                    Require(!host.Input.Drain(_ => { }), "new connection reset");
                    await Send($"[{stamp},1,100,31,0,0,0,9.81,0,0,0]");
                    bool received = false;
                    while (!received)
                    {
                        host.Input.Drain(_ => received = true);
                        if (!received) await Task.Delay(2, ct);
                    }
                    Require(host.Input.Current.Angle == 31, "raw packet processed");
                }
                await Send($"[{stamp},1]");
                if (showDashboard)
                {
                    while (Volatile.Read(ref centered) == 0) await Task.Delay(2, ct);
                    JsonElement ack;
                    do { ack = JsonDocument.Parse(await Read(conn)).RootElement; }
                    while (ack.GetProperty("centerId").ValueKind == JsonValueKind.Null || ack.GetProperty("centerState").GetString() == "queued");
                    Require(ack.GetProperty("centerState").GetString() == "release", "specific rejection reaches caller");
                    stamp = ack.GetProperty("echo").GetInt64();
                    await Send($"[{stamp},1,1]");
                    await Send($"[{stamp},1,2]");
                    do { ack = JsonDocument.Parse(await Read(conn)).RootElement; }
                    while (ack.GetProperty("centerId").GetInt64() != 2 || ack.GetProperty("centerState").GetString() == "queued");
                    Require(ack.GetProperty("centerState").GetString() == "cooldown" && Volatile.Read(ref centered) == 1,
                        "repeated ID ignored and next rapid press acknowledged without triggering again");
                    stamp = ack.GetProperty("echo").GetInt64();
                }
                else
                {
                    // Acknowledged by the following valid frame, not an arbitrary sleep.
                    await Send($"[{stamp},2,116,32,0,0,0,9.81,0,0,4]");
                    while (host.Input.Diagnostic?.Sequence != 2) await Task.Delay(2, ct);
                    Require(centered == 0, "no remote center without dashboard assignment");
                }
                await Send(steering ? $"[{stamp},1,101,40,0,0,0,9.81,0,0,0]" : $"[{stamp},2,101,40,0,0,0,9.81,0,0,0]");
                while (host.Connected) await Task.Delay(2, ct);
                if (steering) Require(!host.Input.Drain(_=>{}), "replay disconnect");
                using (var badPin = await Connect(host.PairCode)) Require(await Read(badPin) == "", "single-use manual code");
                using var again = await Connect(key);
                Require((await Read(again)).Contains("steering"), "same session re-pair");
                await again.SendAsync(Encoding.UTF8.GetBytes("[0,0]"), WebSocketMessageType.Text, true, ct);
                while (host.Connected) await Task.Delay(2, ct);
                Require(host.LastDisconnect.Contains("4101"), "stale echo reason exposed without peer data");
                while ((await Read(again)).Length > 0) { }
                Require((int?)again.CloseStatus == 4101, "stale echo reason reaches the browser");
                if (steering && showDashboard)
                {
                    async Task<ClientWebSocket> Pair()
                    {
                        var peer = await Connect(key);
                        Require((await Read(peer)).Contains("steering"), "reconnected for framing check");
                        await Read(peer);
                        return peer;
                    }
                    async Task Expect(int reason)
                    {
                        while (host.Connected) await Task.Delay(2, ct);
                        Require(host.LastDisconnect.Contains(reason.ToString()) && !host.LastDisconnect.Contains(key),
                            $"expected {reason}, got {host.LastDisconnect}");
                    }
                    // Hold a previously valid echo while fresh IMU events continue. Reproduce
                    // 4101 without pausing the socket reader or the phone's sampling clock.
                    using var delayed = await Pair();
                    Require(!host.Input.Drain(_ => { }), "repaired steering requires manual center");
                    async Task<JsonElement> Status(ClientWebSocket peer) => JsonDocument.Parse(await Read(peer)).RootElement;
                    async Task Write(ClientWebSocket peer, string text) =>
                        await peer.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, ct);
                    long heldEcho = (await Status(delayed)).GetProperty("echo").GetInt64();
                    for (int i = 1; i <= 19; i++)
                    {
                        await Write(delayed, $"[{heldEcho},{i},{17*i},0,0,0,0,0,0,9.81,0]");
                        await Task.Delay(17, ct);
                    }
                    JsonElement probe;
                    do { probe = await Status(delayed); } while (!probe.TryGetProperty("sync", out _));
                    Require(host.Connected && host.Input.Diagnostic == null && !host.Input.Drain(_ => { }),
                        "expired feedback interrupts steering immediately but preserves pairing");
                    long probeEcho = probe.GetProperty("echo").GetInt64();
                    await Write(delayed, $"[{probeEcho},1,1]");
                    await Write(delayed, $"[{probeEcho},0]");
                    // A slow test runner can have an old sync echo queued. Like the real phone
                    // page, acknowledge each recovery heartbeat until a fresh round trip resumes.
                    while (true)
                    {
                        probe = await Status(delayed);
                        if (!probe.TryGetProperty("sync", out _)) break;
                        await Write(delayed, $"[{probe.GetProperty("echo").GetInt64()},0]");
                    }
                    Require(host.Input.Diagnostic == null && Volatile.Read(ref centered) == 1 &&
                        !probe.GetProperty("ready").GetBoolean(), "no center or old pose from recovery heartbeat");
                    long resume = probe.GetProperty("echo").GetInt64();
                    await Write(delayed, $"[{resume},20,340,0,0,0,0,0,0,9.81,0]");
                    while (host.Input.Diagnostic?.Sequence != 20) await Task.Delay(2, ct);
                    Require(host.Connected, "first fresh sample after new round trip");
                    await delayed.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", ct);
                    await Expect(1000);

                    using var stale = await Pair();
                    long stuck = (await Status(stale)).GetProperty("echo").GetInt64();
                    await Write(stale, $"[{stuck},0]");
                    await Task.Delay(270, ct);
                    await Write(stale, $"[{stuck},0]");
                    // Keep stale traffic coming well past the initial echo expiry, but
                    // don't schedule a client write at the exact 2 s server cutoff:
                    // racing the reset can throw before Expect checks the actual code.
                    for (int i = 0; i < 8 && host.Connected; i++)
                    {
                        await Task.Delay(200, ct);
                        if (host.Connected) await Write(stale, $"[{stuck},0]");
                    }
                    await Expect(4101);
                    Console.WriteLine("PASS: 17ms stationary IMU with expired echo, paired pause, rejected center, fresh probe and bounded disconnect");
                    using var large = await Pair();
                    await large.SendAsync(new byte[1024], WebSocketMessageType.Text, false, ct);
                    await Expect(4107);
                    using var background = await Pair();
                    await background.CloseOutputAsync((WebSocketCloseStatus)4201, "ignored", ct);
                    await Expect(4201);
                    using var incomplete = await Pair();
                    await incomplete.SendAsync(Encoding.UTF8.GetBytes("["), WebSocketMessageType.Text, false, ct);
                    await Expect(4108);
                    Console.WriteLine("PASS: fragmented messages, bounded size, stale echo, background close and incomplete-frame timeout");
                }
            }
            finally { await host.StopAsync(); }
        }
    }
}
