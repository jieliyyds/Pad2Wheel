using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Logging;
using G7Probe;

namespace G7Pro;

internal sealed class PhoneHost(LanAdapter adapter, bool steering, Func<Telemetry> snapshot, Action<RemoteCenter> dashboardCenter, bool dashboard = true, RaceHub raceHub = null, bool pedalsMapped = false, bool touchPedals = false, bool touchButtons = false, bool handheld = false, bool experimentalPhoneHaptics = false)
{
    // Physical phone vibration could not be proven on the supported user device.
    // Keep the experiment only in the isolated test build; no runtime option,
    // settings migration, old client packet or production constructor can opt in.
#if P2W_INTERNAL_PHONE_HAPTICS_TEST
    internal bool PhoneHapticsEnabled => experimentalPhoneHaptics && steering && raceHub != null;
#else
    internal bool PhoneHapticsEnabled { get { _ = experimentalPhoneHaptics; return false; } }
#endif
    internal const int Port = 38671;
    private volatile bool raceEnabled;
    // Presentation only: a fixed palette key, published by the desktop UI.
    // The WSS worker never reads WPF or settings storage and does not restart.
    private volatile string themeKey = "apex-dark";
    internal string Theme => themeKey;
    internal void SetTheme(string key)
    {
        if (key is "apex-dark" or "mono-dark" or "classic-dark" or "apex-light" or "mono-light" or "classic-light")
            themeKey = key;
    }
    internal bool RaceEnabled { get => dashboard && raceEnabled; set => raceEnabled = dashboard && value; }
    internal string Origin => $"https://{adapter.Address}:{Port}";
    private readonly string key = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
    internal string Link => Origin + "/#" + key;
    internal string PairCode { get; } = RandomNumberGenerator.GetInt32(10000000, 100000000).ToString();
    internal string Fingerprint { get; private set; }
    internal PhoneInput Input { get; } = new(steering && touchPedals, steering && touchButtons);
    internal bool TouchPedals => Input.TouchPedals;
    internal bool TouchButtons => Input.TouchButtons;
    internal bool TouchControls => TouchPedals || TouchButtons;
    internal int HandheldRange => handheld && TouchPedals && TouchButtons ? GameProfile.PhoneHandheldRange : 0;
    internal bool Steering => steering;
    internal LanAdapter Adapter => adapter;
    internal bool HasPaired => Volatile.Read(ref pinUsed) != 0;
    internal bool PinAvailable => Volatile.Read(ref pinUsed) == 0 && Volatile.Read(ref attempts) < 5;
    internal bool Connected => Volatile.Read(ref occupied) == 1;
    internal int Ping => Volatile.Read(ref ping);
    private int occupied, attempts, pinUsed, ping = -1;
    private WebApplication app;
    private X509Certificate2 cert;
    private readonly CancellationTokenSource lifetime = new();
    private readonly object stopGate = new();
    private Task stopTask;
    private static readonly byte[] Html = ReadPage();
    private static readonly byte[] Dashboard = System.Text.Encoding.UTF8.GetBytes(
        System.Text.Encoding.UTF8.GetString(Html).Replace("const needsMotion=true;", "const needsMotion=false;"));

    private static byte[] ReadPage()
    {
        using var stream = typeof(PhoneHost).Assembly.GetManifestResourceStream("G7Pro.Phone.html");
        using var page = new MemoryStream();
        stream.CopyTo(page);
        return page.ToArray();
    }

    internal async Task StartAsync()
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=Pad2Wheel", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddIpAddress(adapter.Address);
        request.CertificateExtensions.Add(san.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, true));
        using var generated = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(7));
        // Windows Schannel needs an accessible key container, not an ephemeral RSA handle.
        // No root install, no PFX file and no PersistKeySet: release it with this host.
        var pfx = generated.Export(X509ContentType.Pfx);
        try { cert = X509CertificateLoader.LoadPkcs12(pfx, null, X509KeyStorageFlags.DefaultKeySet); }
        finally { CryptographicOperations.ZeroMemory(pfx); }
        Fingerprint = cert.GetCertHashString(HashAlgorithmName.SHA256);

        // No ambient appsettings/command line configuration, no extra interfaces, no public discovery.
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { Args = [] });
        builder.Configuration.Sources.Clear();
        builder.Logging.ClearProviders();
        builder.WebHost.UseSockets(o => o.NoDelay = true);
        builder.WebHost.ConfigureKestrel(o =>
        {
            o.AddServerHeader = false;
            o.Limits.MaxConcurrentConnections = 16;
            o.Limits.MaxConcurrentUpgradedConnections = 8;
            o.Limits.MaxRequestBodySize = 0;
            o.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(5);
            o.Listen(adapter.Address, Port, listener =>
            {
                listener.Protocols = HttpProtocols.Http1;
                listener.UseHttps(cert);
            });
        });
        app = builder.Build();
        app.UseWebSockets();
        app.Run(Serve);
        await app.StartAsync(lifetime.Token).ConfigureAwait(false);
    }

    // Preserve the outcome of the only close attempt. A second caller must
    // never touch a disposed CTS or reinterpret a failed close as success.
    internal Task StopAsync()
    {
        lock (stopGate) return stopTask ??= Task.Run(StopCoreAsync);
    }

    private async Task StopCoreAsync()
    {
        try { lifetime.Cancel(); }
        finally
        {
            try
            {
                Input.Interrupt();
                if (app != null)
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                    try { await app.StopAsync(timeout.Token).ConfigureAwait(false); }
                    finally { await app.DisposeAsync().ConfigureAwait(false); }
                }
            }
            finally { cert?.Dispose(); lifetime.Dispose(); }
        }
    }

#if P2W_HOME_CONNECTION_VERIFY
    internal static bool VerifySingleStopAttempt()
    {
        var host = new PhoneHost(null,false,null,null);
        using var fault = host.lifetime.Token.Register(()=>throw new InvalidOperationException("fixture"));
        var first = host.StopAsync();
        try { first.GetAwaiter().GetResult(); }
        catch (AggregateException) { }
        return first.IsFaulted && ReferenceEquals(first,host.StopAsync());
    }
#endif

    private volatile string lastDisconnect;
    internal string LastDisconnect => lastDisconnect;

    // ReceiveAsync returns a chunk, not necessarily a full WebSocket message. Reassemble
    // only within the existing byte limit and the caller's original absolute deadline.
    private static async ValueTask<ValueWebSocketReceiveResult> ReadMessage(WebSocket socket, byte[] data, CancellationToken token)
    {
        int used = 0;
        while (true)
        {
            var part = await socket.ReceiveAsync(data.AsMemory(used), token);
            if (part.MessageType != WebSocketMessageType.Text) return part;
            used += part.Count;
            if (part.EndOfMessage || used == data.Length)
                return new ValueWebSocketReceiveResult(used, part.MessageType, part.EndOfMessage);
        }
    }

    // Private WebSocket close codes only; never relay or log arbitrary peer messages.
    private static string Describe(int code) => code switch
    {
        4101 => "回执超过 250 毫秒",
        4102 => "回执顺序或时间异常",
        4103 => "传感器事件积压",
        4104 => "六轴数值或顺序异常",
        4105 => "六轴采样中断",
        4106 => "转角跳变",
        4107 => "消息格式或长度异常",
        4108 => "两秒未收到完整消息",
        4109 => "电脑已停止配对",
        4201 => "手机网页切到后台",
        4202 => "手机页面离开",
        4203 => "手机未及时收到电脑数据",
        4204 => "手机未收到六轴数据",
        4205 => "手机六轴事件停发",
        4206 => "手机六轴事件积压",
        4207 => "手机未获运动权限",
        4210 => "手机方向或控制区改变",
        4211 => "手机触控发送暂停",
        1000 => "手机关闭连接",
        _ => "连接意外中断"
    };

    // One authenticated socket. A round-trip timestamp is shared by several motion
    // packets; its age is NOT the age of those samples. Never use an expired packet
    // for control, even when the IMU appears healthy. Keep only the pairing alive
    // during a short resynchronization, not the previous steering state.
    private sealed record HapticRequest(long Id, bool Enabled);
    private sealed class Feedback
    {
        private volatile HapticRequest haptic = new(0, false);
        internal HapticRequest Haptic => haptic;
        internal void SetHaptic(long id, bool enabled) => haptic = new(id, enabled);
        internal void StopHaptic() => haptic = new(haptic.Id, false);
        internal long SentMs, HoldAt, ResumeAfter, ProbeMs;
        internal PhoneHapticReportScope HapticReportScope;
        internal long LastSent => Volatile.Read(ref SentMs);
        internal long Hold => Volatile.Read(ref HoldAt);
        internal long Gate => Volatile.Read(ref ResumeAfter);
        internal static long Millis(long at) => (long)(at * (1000.0 / Stopwatch.Frequency));
    }

    private static int PeerCause(WebSocket socket)
    {
        int peer = (int)(socket.CloseStatus ?? WebSocketCloseStatus.Empty);
        return peer is 1000 or >= 4201 and <= 4207 or 4210 or 4211 ? peer : 1006;
    }

    // The browser may identify a private close reason, but arbitrary peer text
    // is never copied into the UI/log. Only these exact finite protocol values
    // can survive; old clients/unknown strings remain unspecified.
    private static (string Key, string Label) PeerDetail(WebSocket socket, int code)
    {
        var detail = socket.CloseStatusDescription;
        return code switch
        {
            4210 => detail switch
            {
                "screen-orientation" => ("screen-orientation", "屏幕方向改变"),
                "layout-unusable" => ("layout-unusable", "横屏驾驶区不可用"),
                _ => ("unspecified", "")
            },
            4211 => detail switch
            {
                "queue-timeout" => ("queue-timeout", "发送排队超时"),
                "queue-limit" => ("queue-limit", "发送队列已满"),
                "release-blocked" => ("release-blocked", "无法及时发送松手归零"),
                "socket-not-open" => ("socket-not-open", "连接已关闭"),
                "sequence-invalid" => ("sequence-invalid", "触控编号异常"),
                "queue-invalid" => ("queue-invalid", "发送队列状态异常"),
                "send-error" => ("send-error", "发送异常"),
                "lease-expired" => ("lease-expired", "触控续租已超时"),
                _ => ("unspecified", "")
            },
            _ => ("none", "")
        };
    }
    private static bool TransportFailure(Exception e) =>
        e is WebSocketException or IOException or OperationCanceledException or InvalidOperationException;

    // Reads may still be pending when a protocol deadline expires. .NET permits
    // CloseOutputAsync during a receive, but cancelling the receive would abort
    // the entire WebSocket, preventing transmission of our close code.
    private static void ObserveFault(Task task)
    {
        if (task != null)
            _ = task.ContinueWith(t => { _ = t.Exception; }, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    private async Task Serve(HttpContext context)
    {
        var r = context.Request;
        var response = context.Response;
        if (!adapter.LocalPeer(context.Connection.RemoteIpAddress) || !HttpMethods.IsGet(r.Method) ||
            r.Host.Value != $"{adapter.Address}:{Port}" || r.QueryString.HasValue)
        { response.StatusCode = 403; return; }
        response.Headers.CacheControl = "no-store";
        response.Headers["Referrer-Policy"] = "no-referrer";
        response.Headers["X-Content-Type-Options"] = "nosniff";
        response.Headers["Content-Security-Policy"] = $"default-src 'none'; script-src 'unsafe-inline'; style-src 'unsafe-inline'; connect-src wss://{adapter.Address}:{Port}; frame-ancestors 'none'; base-uri 'none'; form-action 'none'";
        if (r.Path == "/")
        {
            response.ContentType = "text/html; charset=utf-8";
            await response.Body.WriteAsync(steering ? Html : Dashboard, context.RequestAborted);
            return;
        }
        if (r.Path != "/wheel" || !context.WebSockets.IsWebSocketRequest || r.Headers.Origin != Origin)
        { response.StatusCode = 403; return; }

        using var socket = await context.WebSockets.AcceptWebSocketAsync();
        using var token = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, context.RequestAborted);
        using var producerStop = new CancellationTokenSource();
        bool owns = false;
        long pairedAt = 0, lastRx = 0, lastMotion = 0;
        Task send = null;
        Task<ValueWebSocketReceiveResult> receive = null;
        RemoteCenter press = null;
        int cause = 1006;
        double echoAge = -1, sensorGap = -1;
        try
        {
            var data = new byte[1024];
            // Only an unauthenticated handshake may abort its own socket on timeout.
            // After pairing, the protocol deadline must not cancel a WebSocket operation.
            using (var authDeadline = CancellationTokenSource.CreateLinkedTokenSource(token.Token))
            {
                authDeadline.CancelAfter(5000);
                var hello = await ReadMessage(socket, data, authDeadline.Token);
                if (!hello.EndOfMessage || hello.MessageType != WebSocketMessageType.Text) return;
                string supplied = System.Text.Encoding.UTF8.GetString(data, 0, hello.Count);
                bool byPin = supplied.Length == 8 && Volatile.Read(ref pinUsed) == 0 &&
                    Interlocked.Increment(ref attempts) <= 5 && supplied == PairCode;
                if (!(supplied == key || byPin) || Interlocked.CompareExchange(ref occupied, 1, 0) != 0)
                {
                    await socket.CloseOutputAsync(WebSocketCloseStatus.PolicyViolation, "pairing", authDeadline.Token);
                    return;
                }
                owns = true;
                Interlocked.Exchange(ref pinUsed, 1);
                pairedAt = Stopwatch.GetTimestamp();
                if (steering) Input.Interrupt();
                // A client cannot grant itself a control channel. Only the PC's
                // selected mapping sets these extra capabilities.
                string theme = Theme;
                var auth = TouchControls
                    ? JsonSerializer.SerializeToUtf8Bytes(new { key, steering, dashboard, touch = true, touchPedals = TouchPedals, touchButtons = TouchButtons, handheldRange = HandheldRange, haptics = PhoneHapticsEnabled, theme })
                    : JsonSerializer.SerializeToUtf8Bytes(new { key, steering, dashboard, haptics = PhoneHapticsEnabled, theme });
                await socket.SendAsync(auth, WebSocketMessageType.Text, true, authDeadline.Token);
            }

            var feedback = new Feedback { ResumeAfter = pairedAt };
            send = SendDashboard(socket, producerStop.Token, feedback, () => Volatile.Read(ref press));
            long lastSeq = 0, lastControlSeq = 0;
            double lastTime = -1, lastAngle = 0;
            long lastCenter = 0, lastEcho = 0, lastId = 0, lastHapticId = 0, lastHapticEnable = 0, lastHapticReport = 0, lastHapticReportAt = 0, lastTerminalHapticRequest = 0, lastTerminalReportAt = 0;
            while (socket.State == WebSocketState.Open)
            {
                token.Token.ThrowIfCancellationRequested();
                long waitingSince = Stopwatch.GetTimestamp();
                long waitingForSync = feedback.Hold;
                double remaining = waitingForSync == 0 ? 2000 : 2000 - Frame.Seconds(waitingSince, waitingForSync) * 1000;
                if (remaining <= 0) { cause = 4101; break; }

                // One receive, including all fragments, with an application-level
                // deadline. A completed peer close / transport fault is not a timeout.
                receive = ReadMessage(socket, data, CancellationToken.None).AsTask();
                try
                {
                    await Task.WhenAny(receive, send).WaitAsync(TimeSpan.FromMilliseconds(Math.Ceiling(remaining)), token.Token);
                }
                catch (TimeoutException)
                {
                    token.Token.ThrowIfCancellationRequested();
                    if (!receive.IsCompleted && !send.IsCompleted && socket.State == WebSocketState.Open)
                    { cause = waitingForSync == 0 ? 4108 : 4101; break; }
                }
                if (!receive.IsCompleted) { cause = PeerCause(socket); break; }
                var msg = await receive;
                receive = null;
                long now = Stopwatch.GetTimestamp();
                if (msg.MessageType == WebSocketMessageType.Close)
                { cause = PeerCause(socket); break; }
                token.Token.ThrowIfCancellationRequested();
                if (send.IsCompleted) { cause = PeerCause(socket); break; }
                if (Frame.Seconds(now, waitingForSync == 0 ? waitingSince : waitingForSync) >= 2)
                { cause = waitingForSync == 0 ? 4108 : 4101; break; }
                if (!msg.EndOfMessage || msg.MessageType != WebSocketMessageType.Text)
                { cause = 4107; break; }
                var packet = JsonSerializer.Deserialize<double[]>(data.AsSpan(0, msg.Count));
                if (packet == null || packet.Length < 2 || !double.IsFinite(packet[0]) || packet[0] < 0 ||
                    packet[0] > 9007199254740991L) { cause = 4107; break; }
                long echo = (long)packet[0];
                double ahead = now * (1000.0 / Stopwatch.Frequency) - echo;
                // Optional local phone vibration request: one user click.
                // Its echo and sequence are independently validated and
                // cannot refresh input, cause sync, or break healthy driving.
                // An 11-field IMU packet may legitimately have sequence 3.
                if (packet[1] == 3 && packet.Length != 11)
                {
                    if (!PhoneHapticsEnabled) continue; // no demand, diagnostics or input lease
                    // Optional bounded diagnostic totals, never an input or
                    // keepalive. Invalid diagnostics do not change haptics.
                    if (packet.Length >= 4 && packet[3] == 2)
                    {
                        var hr = feedback.Haptic;
                        var reportScope = Volatile.Read(ref feedback.HapticReportScope);
                        if (steering && raceHub != null && hr.Enabled &&
                            packet.Length == 13 && Integer(packet[0], 1, 9007199254740991L) && Integer(packet[2], 1, 9007199254740991L) && packet[2] == hr.Id &&
                            hr.Id == reportScope?.Request &&
                            Integer(packet[4], 1, 9007199254740991L) && packet[4] > lastHapticReport &&
                            Enumerable.Range(5, 7).All(i => Integer(packet[i], 0, 1000000)) &&
                            packet[5] == packet[6] + packet[7] && packet[7] == packet[8] + packet[9] && packet[11] <= packet[10] && Integer(packet[12], 0, 1) &&
                            feedback.Hold == 0 && echo > 0 && echo >= lastEcho && ahead >= -1 && ahead < 250 && echo <= feedback.LastSent &&
                            (packet[12] == 0
                                ? lastHapticReportAt == 0 || Frame.Seconds(now, lastHapticReportAt) >= 4.5
                                : packet[9] > 0 && hr.Id != lastTerminalHapticRequest &&
                                  (lastTerminalReportAt == 0 || Frame.Seconds(now, lastTerminalReportAt) >= .35)) &&
                            raceHub.IsCurrentReportScope(reportScope))
                        {
                            lastHapticReport = (long)packet[4]; lastHapticReportAt = now;
                            if (packet[12] == 1) { lastTerminalHapticRequest = hr.Id; lastTerminalReportAt = now; }
                            PhoneHapticTrace.Write(1, $"FH4 phone haptics browser events={(long)packet[5]} suppressed={(long)packet[6]} calls={(long)packet[7]} " +
                                $"apiAccepted={(long)packet[8]} apiRejected={(long)packet[9]} trialCalls={(long)packet[10]} trialApiAccepted={(long)packet[11]}");
                        }
                        continue;
                    }
                    if (!steering || raceHub == null || packet.Length != 4 ||
                        !Integer(packet[2], 1, 9007199254740991L) || !Integer(packet[3], 0, 1))
                    { feedback.StopHaptic(); continue; }
                    if (lastHapticId >= (long)packet[2]) continue;
                    lastHapticId = (long)packet[2];
                    bool enabled = packet[3] == 1 && echo > 0 && echo >= lastEcho && ahead >= -1 && ahead < 250 &&
                        echo <= feedback.LastSent && feedback.Hold == 0 &&
                        (lastHapticEnable == 0 || Frame.Seconds(now, lastHapticEnable) >= .25);
                    if (enabled) lastHapticEnable = now;
                    feedback.SetHaptic(lastHapticId, enabled);
                    continue;
                }
                lastRx = now;
                echoAge = ahead;
                if (echo == 0 || (lastEcho == 0 && ahead >= 250)) { cause = 4101; break; }
                if (echo < lastEcho || ahead < -1 || echo > feedback.LastSent) { cause = 4102; break; }
                long hold = feedback.Hold;
                if (hold != 0 && Frame.Seconds(now, hold) >= 2) { cause = 4101; break; }
                bool clientPaused = packet.Length == 2 && packet[1] == -1;
                if ((clientPaused || ahead >= 250) && hold == 0)
                {
                    hold = now;
                    Volatile.Write(ref feedback.ProbeMs, 0);
                    Volatile.Write(ref feedback.HoldAt, hold);
                    feedback.StopHaptic();
                    press?.Cancel();
                    if (steering) Input.Interrupt();
                    Volatile.Write(ref ping, -1);
                    long sent = feedback.LastSent;
                    long motionAge = lastMotion == 0 ? -1 : Feedback.Millis(now - lastMotion);
                    Diagnostics.Write($"phone paused code={(clientPaused ? 4203 : 4101)} echoAgeMs={ahead:F0} reused={lastEcho == echo} " +
                        $"lastMotionMs={motionAge} sensorGapMs={sensorGap:F0} lastSendMs={Feedback.Millis(now) - sent} " +
                        $"newerStatusMs={sent - echo} packetFields={packet.Length}");
                }
                // Require a new round trip generated AFTER the pause. Frames still in
                // flight cannot resume the old state, and a center command is not a probe.
                if (clientPaused) continue;
                bool centerPacket = packet.Length is 2 or 3 && packet[1] == 1;
                bool blocked = hold != 0;
                long probe = Volatile.Read(ref feedback.ProbeMs);
                if (blocked && !centerPacket && ahead < 250 && probe > Feedback.Millis(hold) && echo >= probe)
                {
                    Volatile.Write(ref feedback.ResumeAfter, now);
                    Volatile.Write(ref feedback.HoldAt, 0);
                    blocked = false;
                    Diagnostics.Write($"phone synchronized afterMs={Feedback.Millis(now - hold)} steering={steering}");
                }
                if (!blocked && echo != lastEcho)
                {
                    Volatile.Write(ref ping, Math.Max(0, (int)Math.Round(ahead)));
                    lastEcho = echo;
                }
                if (packet.Length == 2 && packet[1] == 0) continue;
                if (centerPacket)
                {
                    if (!dashboard && !TouchControls) continue;
                    // Accept the previous page's two-field press. New pages correlate
                    // each result and never replay an unacknowledged request.
                    double raw = packet.Length == 2 ? lastId + 1 : packet[2];
                    if (!double.IsFinite(raw) || raw != Math.Truncate(raw) || raw < 1 || raw > 9007199254740991L) { cause = 4107; break; }
                    if (raw <= lastId) continue;
                    lastId = (long)raw;
                    if (blocked) continue;
                    var view = snapshot();
                    var next = new RemoteCenter(lastId, now, token.Token, view.CenterEpoch);
                    Interlocked.Exchange(ref press, next)?.Cancel();
                    if (lastCenter != 0 && Frame.Seconds(now, lastCenter) < .4) next.Cancel("cooldown");
                    else if (!view.Running) next.Cancel("stopped");
                    else if (!view.Fresh || steering && (view.FrameAt < feedback.Gate || Input.Diagnostic == null)) next.Cancel("input");
                    else
                    {
                        lastCenter = now;
                        dashboardCenter(next);
                    }
                    continue;
                }
                if (packet.Length == 6 && packet[1] == 2)
                {
                    // [echo, 2, sequence, gas, brake, keys], a bounded full state.
                    // Neither these packets nor heartbeats refresh the motion watchdog.
                    if (!TouchControls || !Integer(packet[2], 1, 9007199254740991L) ||
                        !Integer(packet[3], 0, 255) || !Integer(packet[4], 0, 255) ||
                        !Integer(packet[5], 0, PhoneInput.TouchKeyMask) ||
                        (lastControlSeq >= (long)packet[2]) ||
                        ((uint)packet[5] & ~PhoneInput.TouchKeyMask) != 0 ||
                        (!TouchPedals && (packet[3] != 0 || packet[4] != 0)) ||
                        (!TouchButtons && packet[5] != 0))
                    { cause = 4107; break; }
                    lastControlSeq = (long)packet[2];
                    if (!blocked)
                    {
                        token.Token.ThrowIfCancellationRequested();
                        Input.OfferControls(now, (byte)packet[3], (byte)packet[4], (uint)packet[5]);
                    }
                    continue;
                }
                if (!steering || packet.Length != 11 || packet[1] != Math.Truncate(packet[1])) { cause = 4107; break; }
                var frame = new PhoneSample((long)packet[1], packet[2], packet[3],
                    new(packet[4], packet[5], packet[6]), new(packet[7], packet[8], packet[9]), now, packet[10], pairedAt);
                if (!double.IsFinite(frame.DispatchMs) || frame.DispatchMs is < -1 or >= 250) { cause = 4103; break; }
                if (!frame.Valid || frame.Sequence <= lastSeq || frame.Time <= lastTime) { cause = 4104; break; }
                if (lastSeq > 0)
                {
                    double dt = frame.Time - lastTime;
                    sensorGap = dt;
                    if (dt >= 250) { cause = 4105; break; }
                    if (Math.Abs(frame.Angle - lastAngle) > 3 + 2.5 * dt) { cause = 4106; break; }
                }
                // Validate sequence and motion continuity even while blocked, without
                // feeding stale samples or refreshing the motor watchdog.
                lastSeq = frame.Sequence;
                lastTime = frame.Time;
                lastAngle = frame.Angle;
                if (blocked) continue;
                token.Token.ThrowIfCancellationRequested();
                lastMotion = now;
                Input.Offer(frame);
            }
        }
        catch (JsonException) { cause = 4107; }
        catch (OperationCanceledException)
        { cause = lifetime.IsCancellationRequested ? 4109 : PeerCause(socket); }
        catch (Exception error) when (TransportFailure(error))
        { cause = PeerCause(socket); }
        finally
        {
            if (owns)
            {
                // No more packets can reach Input.Offer after this point. Revoke
                // input and pending center before waiting for a congested sender,
                // sending a close frame, or touching diagnostic storage.
                if (steering) Input.Interrupt();
                press?.Cancel();
                long now = Stopwatch.GetTimestamp();
                long Age(long at) => at == 0 ? -1 : (long)(Frame.Seconds(now, at) * 1000);
                if (cause == 1006 && lifetime.IsCancellationRequested) cause = 4109;
                var detail = PeerDetail(socket, cause);
                lastDisconnect = $"{Describe(cause)}（{cause}）" + (detail.Label.Length == 0 ? "" : " · " + detail.Label);
                Volatile.Write(ref ping, -1);
                Volatile.Write(ref occupied, 0);
                token.Cancel();
                producerStop.Cancel();

                // Cancel the dashboard timer, not its WebSocket I/O. Never let
                // the sender's cleanup exception replace a chosen close reason.
                bool drained = true, closeSent = false;
                if (send != null)
                {
                    try { await send.WaitAsync(TimeSpan.FromMilliseconds(250)); }
                    catch (TimeoutException) { drained = send.IsCompleted; }
                    catch (Exception) { } // Await observes the producer fault.
                }
                if (drained && cause != 1006 && (socket.State is WebSocketState.Open or WebSocketState.CloseReceived))
                {
                    using var limit = new CancellationTokenSource(250);
                    var status = cause is >= 4101 and <= 4109 ? (WebSocketCloseStatus)cause : WebSocketCloseStatus.NormalClosure;
                    try { await socket.CloseOutputAsync(status, "", limit.Token); closeSent = true; }
                    catch (Exception error) when (TransportFailure(error)) { }
                }
                // Give an already outstanding read a brief chance to finish
                // the peer close handshake. It is never consumed as input.
                if (closeSent && receive != null)
                {
                    try { await receive.WaitAsync(TimeSpan.FromMilliseconds(250)); }
                    catch (Exception error) when (TransportFailure(error) || error is TimeoutException) { }
                }
                if (!drained || receive is { IsCompleted: false }) socket.Abort();
                ObserveFault(send);
                ObserveFault(receive);
                Diagnostics.Write($"phone closed code={cause} steering={steering} durationMs={Age(pairedAt)} " +
                    $"lastRxMs={Age(lastRx)} lastMotionMs={Age(lastMotion)} echoAgeMs={echoAge:F0} sensorGapMs={sensorGap:F0} " +
                    $"closeOutputSent={closeSent} peerDetail={detail.Key}");
            }
        }
    }

    // A steering-only client must see the outcome of the PC button, not dashboard telemetry.
    internal static string SteeringStatus(Telemetry view) => view switch
    {
        { Running: false } => "stopped",
        { Fresh: false } => "input",
        { Stage: 4, ResumePending: true } => "paused",
        { Stage: 4, Recenter: false } => "centered",
        { CenterHint: "ready" or "moving" or "mount" or "release" or "calibrate" } => view.CenterHint,
        _ => "input"
    };

    private static bool Integer(double value, double min, double max) =>
        double.IsFinite(value) && value == Math.Truncate(value) && value >= min && value <= max;

    private async Task SendDashboard(WebSocket socket, CancellationToken token, Feedback feedback, Func<RemoteCenter> latestCenter)
    {
        using var demand = raceHub?.Dashboard();
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(50));
        long lastHapticSent = 0, hapticSentCount = 0, lastHapticTrace = 0;
        do
        {
            token.ThrowIfCancellationRequested();
            var view = snapshot();
            // The engine snapshot can still belong to the previous socket on the first tick.
            // Never show that angle or enable the button until this connection supplies a frame.
            if (steering && view.Running && view.FrameAt < feedback.Gate)
                view = new Telemetry("等待当前连接的转向数据", 3, true, CenterHint: "input");
            var center = latestCenter();
            var haptic = feedback.Haptic;
            long hold = feedback.Hold;
            bool wantsHaptic = PhoneHapticsEnabled && haptic.Enabled && hold == 0;
            var race = demand?.Read(RaceEnabled, wantsHaptic, haptic.Id);
            long now = Stopwatch.GetTimestamp();
            var phoneMotion = PhoneHapticsEnabled ? Input.Diagnostic : null;
            bool phoneMotionFresh = phoneMotion is { } current && current.At >= feedback.Gate &&
                Frame.Seconds(now, current.At) is >= 0 and < .20;
            bool phoneEligible = hold == 0 && phoneMotionFresh && RaceHub.PhoneHapticSafe(view, now);
            // Stage 3/recenter is a hard output gate that only an explicit
            // successful center can leave. A temporarily paused Stage 4 is
            // NOT test-eligible. Browser adds continuous stillness/no contact.
            bool testAllowed = hold == 0 && phoneMotionFresh && phoneMotion is { } rest && rest.Gyro.Length < 5 &&
                rest.Gravity.Length is >= 8.4 and <= 11.3 && view.Running && view.Stage == 3 && view.Recenter &&
                !view.ResumePending && !view.Live && view.Fresh && view.PadReady && view.CenterHint == "ready" &&
                !view.Ambiguous && view.FrameAt > 0 && Frame.Seconds(now, view.FrameAt) is >= 0 and < .20 &&
                view.Throttle == 0 && view.Brake == 0 && view.Buttons == 0;
            Volatile.Write(ref feedback.HapticReportScope, wantsHaptic ? demand?.HapticReport : null);
            var phoneEffect = wantsHaptic && phoneMotionFresh ? demand?.Haptics(view, now) ?? default : default;
            var haptics = PhoneHapticsEnabled ? new
            {
                request = haptic.Id, enabled = wantsHaptic, eligible = phoneEligible, testAllowed, source = demand?.HapticSource ?? "off",
                ready = phoneEligible && wantsHaptic && phoneEffect.Ready, revoked = phoneEffect.Revoked, resumable = phoneEffect.Resumable,
                seq = phoneEffect.Event?.Sequence, kind = phoneEffect.Event?.Kind,
                ageMs = phoneEffect.Event != null ? (int?)phoneEffect.AgeMs : null
            } : null;
            long echo = Feedback.Millis(now);
            Volatile.Write(ref feedback.SentMs, echo);
            if (hold != 0 && echo > Feedback.Millis(hold))
                Interlocked.CompareExchange(ref feedback.ProbeMs, echo, 0);
            string theme = Theme;
            var bytes = hold != 0 ? JsonSerializer.SerializeToUtf8Bytes(new { echo, sync = true, theme }) :
                !dashboard && !TouchControls ? haptics == null
                    ? JsonSerializer.SerializeToUtf8Bytes(new { echo, running = view.Running, steeringState = SteeringStatus(view), theme })
                    : JsonSerializer.SerializeToUtf8Bytes(new { echo, running = view.Running, steeringState = SteeringStatus(view), ping = Ping, haptics, theme }) :
                JsonSerializer.SerializeToUtf8Bytes(new {
                echo, theme,
                centerHint = view.CenterHint, centerId = center?.Id, centerState = center?.State,
                angle = Math.Round(view.Angle, 1), gas = view.Throttle, brake = view.Brake,
                fxPedals = pedalsMapped && view.Fresh,
                preview = view.Preview.HasValue ? Math.Round(view.Preview.Value, 1) : (double?)null,
                haptics,
                race = race == null ? null : new { state = race.State, kmh = race.Kmh, rpm = race.Rpm, limit = race.Limit, gear = race.Gear },
                hz = Math.Round(view.InputRate), ping = Ping, ready = view.Fresh && view.Stage == 4,
                running = view.Running, live = view.Live, stage = view.Stage, fresh = view.Fresh
            });
            token.ThrowIfCancellationRequested();
            // Cancelling a pending SendAsync also aborts the socket in .NET.
            // The owner bounds the drain and aborts only if it cannot finish.
            await socket.SendAsync(bytes, WebSocketMessageType.Text, true, CancellationToken.None);
            if (wantsHaptic && phoneEligible && phoneEffect.Ready && phoneEffect.Event is { } sentEffect && sentEffect.Sequence > lastHapticSent)
            {
                lastHapticSent = sentEffect.Sequence; hapticSentCount++;
            }
            if (wantsHaptic && (lastHapticTrace == 0 || Frame.Seconds(now, lastHapticTrace) >= 5))
            {
                lastHapticTrace = now;
                PhoneHapticTrace.Write(2, $"FH4 phone haptics WSS sentUnique={hapticSentCount} eligible={phoneEligible} ready={phoneEffect.Ready} source={demand?.HapticSource ?? "off"}");
            }
        } while (await timer.WaitForNextTickAsync(token));
    }
}
