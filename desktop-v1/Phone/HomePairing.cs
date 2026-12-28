using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using QRCoder;

namespace G7Pro;

internal sealed partial class MainWindow
{
    private bool raceEnabled;
    private bool changingHost, pairingOpen, expanded, closeOnPair, pairingFromDraft;
    private PhoneHost phoneHost;
    private LanAdapter selectedLan;
    private TextBlock rawValues, phoneStatus, dashValue, qrPending, pairCode;
    private Button phoneOpen, phoneClose, refreshLan, details, phoneLink;
    private ComboBox lanPicker;
    private Canvas pairingDetails, simpleGuide;
    private Border qrArea;
    private Image codeImage;
    private string pairingError;

    internal static BitmapImage MakeCode(string url)
    {
        using var generator = new QRCodeGenerator();
        using var matrix = generator.CreateQrCode(url, QRCodeGenerator.ECCLevel.Q);
        using var qr = new PngByteQRCode(matrix);
        using var stream = new MemoryStream(qr.GetGraphic(8));
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();
        return image;
    }

    private void OpenPhonePanel() => OpenPhonePanel(false);
    private void OpenPhonePanelForDraft() => OpenPhonePanel(true);

    private void OpenPhonePanel(bool forDraft)
    {
        if (!Map.UsesPhone || changingHost || clearing) return;
        Navigate("home",()=>
        {
            closeOnPair = !forDraft && phoneHost?.Connected != true;
            pairingFromDraft = forDraft;
            pairingOpen = true;
        },temporaryPairing:forDraft);
    }

    private void PairingPanel()
    {
        var cover = new Canvas { Background = new SolidColorBrush(Color.FromArgb(165, 0, 0, 0)) };
        Add(canvas, cover, 0, 0, canvas.Width, canvas.Height);
        var pairing = Panel(cover, (canvas.Width-1335)/2, (canvas.Height-428)/2, 1335, 428, true);
        Grow(cover);
        AnchorY((FrameworkElement)pairing.Parent,.5);
        Add(pairing, Text(Map.UsesPhoneControls ? "手机全控驾驶" : phoneSteering ? Map.Dashboard == Source.Phone ? "手机转向与仪表" : "手机转向" : "手机仪表盘", 23, strong:true), 24, 20, 337);
        dashValue = Text("", 17, colors.Ready, strong: true);
        Add(pairing, dashValue, 374, 24, 500, 36);
        phoneStatus = Text("", 16, colors.Muted);
        Add(pairing, phoneStatus, 25, 75, 705, 58);
        phoneOpen = Action(phoneSteering ? "扫码连接手机" : "扫码开启仪表盘", async () => await StartPhone(), true);
        Add(pairing, phoneOpen, 24, 137, 215, 50);
        Identify(phoneOpen, "phone-pair-start");
        var copy = Action("复制配对链接", () => { if (phoneHost != null) Clipboard.SetText(phoneHost.Link); });
        copy.IsEnabled = phoneHost != null;
        Add(pairing, copy, 252, 137, 181, 50);
        phoneClose = Action("关闭配对", async () => await StopPhoneAndRefresh());
        Add(pairing, phoneClose, 446, 137, 150, 50);
        Identify(phoneClose, "phone-pair-stop");
        details = Action(expanded ? "收起网络设置" : "网络与证书", () =>
        {
            expanded = !expanded;
            pairingDetails.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
            simpleGuide.Visibility = expanded ? Visibility.Collapsed : Visibility.Visible;
            details.Content = expanded ? "收起网络设置" : "网络与证书";
        });
        Add(pairing, details, 610, 137, 191, 50);
        simpleGuide = new Canvas { Visibility = expanded ? Visibility.Collapsed : Visibility.Visible };
        Add(pairing, simpleGuide, 24, 207, 800, 156);
        Add(simpleGuide, Text(Map.PhoneHandheld ? "双手横持手机，屏幕朝自己，像方向盘一样自然握稳。" : phoneSteering ? "手机平贴在转盘轴心，屏幕朝自己，锁定屏幕方向。" : "独立仪表盘  /  不读取手机运动传感器。", 17, strong:true), 0, 3, 806, 36);
        Add(simpleGuide, Text(Map.PhoneHandheld ? "手机连电脑同一路由器的 Wi-Fi，扫码后允许运动权限。横屏停稳半秒，松开油刹和按键，按提示「回中」。从启动流程扫码会自动继续；单独配对请返回首页开始。" : phoneSteering ? "电脑可以插网线。手机连同一路由器的 Wi-Fi，扫码后允许运动权限。若从启动流程扫码，配对后会继续；单独配对请到首页开始。摆正静止半秒，松开已分配的输入，点「回中」。" : "手机与电脑在同一局域网即可扫码，不用先启动手柄。若电脑端因管理员授权重开软件，请重新扫码。", 16, colors.Muted), 0, 45, 803, 63);
        Add(simpleGuide, Text("证书告警请先核对指纹。防火墙仅允许专用网络。连接失败请查看「网络与证书」。", 14, colors.Warm), 0, 115, 806, 40);
        pairingDetails = new Canvas { Visibility = expanded ? Visibility.Visible : Visibility.Collapsed };
        Add(pairing, pairingDetails, 24, 204, 828, 166);
        LanAdapter[] choices = [];
        try { if (!verifying) choices = LanAdapter.Discover(); }
        catch (Exception error) { pairingError = Engine.Friendly(error); }
        selectedLan = phoneHost?.Adapter ?? choices.FirstOrDefault(n => n == selectedLan) ?? choices.FirstOrDefault();
        if (phoneHost != null && !choices.Contains(selectedLan)) choices = [selectedLan, ..choices];
        lanPicker = new ComboBox { ItemsSource = choices, SelectedItem = selectedLan, FontSize = 16,
            VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(9, 0, 0, 0) };
        System.Windows.Automation.AutomationProperties.SetName(lanPicker, "局域网地址");
        lanPicker.SelectionChanged += (_, _) => { if (phoneHost == null) selectedLan = lanPicker.SelectedItem as LanAdapter; };
        Add(pairingDetails, lanPicker, 0, 0, 620, 40);
        refreshLan = Action("刷新网卡", () => { pairingError = null; Rebuild(); });
        Add(pairingDetails, refreshLan, 632, 0, 145, 40);
        Add(pairingDetails, Text(phoneHost?.Fingerprint is { Length: 64 } fingerprint ?
            "证书 SHA-256   " + fingerprint[..32] + "   " + fingerprint[32..] :
            "选择真实 Wi-Fi 或有线网卡，再扫码。切换前请安全停止并关闭配对。", 15, colors.Muted), 0, 49, 817, 50);
        Add(pairingDetails, Text("首次连接可能显示自签告警，请核对地址与指纹再继续，无需安装根证书。只允许专用网络防火墙；连不上请检查路由器客户端隔离、网卡与端口 38671。", 14, colors.Warm), 0, 103, 815, 59);
        rawValues = Text("", 13, colors.Ready, digits: true);
        Add(pairingDetails, rawValues, 0, 79, 807, 24);
        codeImage = new Image { Stretch = Stretch.Uniform };
        RenderOptions.SetBitmapScalingMode(codeImage, BitmapScalingMode.NearestNeighbor);
        if (phoneHost != null) codeImage.Source = MakeCode(phoneHost.Link);
        qrPending = Text("开启配对后\n在这里扫码", 19, colors.Muted, align: TextAlignment.Center);
        qrPending.VerticalAlignment = VerticalAlignment.Center;
        qrArea = new Border { Background = colors.Recess, Child = phoneHost == null ? qrPending : codeImage };
        Add(pairing, qrArea, 955, 21, 250, 250);
        Add(pairing, Text(phoneHost?.Origin ?? "仅限同一局域网", 16, colors.Muted, align: TextAlignment.Center), 867, 281, 426, 33);
        pairCode = Text("", 17, colors.Accent, strong: true, align: TextAlignment.Center);
        Add(pairing, pairCode, 864, 320, 430, 47);
        if (Map.Dashboard == Source.Phone)
        {
            var fh4 = new CheckBox
            {
                Content = "接收地平线 4 实时仪表（当前仅此游戏）",
                IsChecked = raceEnabled, Foreground = colors.Ink, FontSize = 15,
                VerticalContentAlignment = VerticalAlignment.Center
            };
            fh4.Click += (_, _) =>
            {
                raceEnabled = fh4.IsChecked == true;
                if (phoneHost != null) phoneHost.RaceEnabled = raceEnabled;
            };
            Add(pairing, fh4, 25, 374, 410, 38);
            var configuredGame=store.Games.FirstOrDefault(g=>g.Id==selected);
            Add(pairing,Text("所选配置："+GameCatalog.DashboardLabel(configuredGame),14,colors.Muted),445,382,293,28);
            Identify(PitAction(pairing,"游戏仪表设置",()=>DashboardGuide(configuredGame).ShowDialog(),750,374,178,38),"phone-dashboard-guide");
        }
        var back = Action(pairingFromDraft ? "返回设备分配" : "返回底座", () =>
        {
            pairingOpen = false;
            resumeAfterPhonePair = null;
            if (pairingFromDraft) { pairingFromDraft = false; Navigate("devices"); }
            else Rebuild();
        });
        Identify(back, "phone-pair-return");
        Add(pairing, back, 1097, 373, 192, 40);
    }

    private async Task StartPhone()
    {
        if (!Map.UsesPhone || selectedLan == null || phoneHost != null || changingHost || clearing) return;
        changingHost = true;
        pairingError = null;
        var next = new PhoneHost(selectedLan, phoneSteering, () => engine.State, engine.RequestCenter, Map.Dashboard == Source.Phone, engine.Race, Map.Pedals != Source.None, Map.PhonePedals, Map.PhoneButtons, Map.PhoneHandheld);
        next.SetTheme(colors.Palette.Key);
        try
        {
            if (!LanAdapter.Discover().Contains(selectedLan)) throw new InvalidOperationException("网卡已变化，请刷新后重新选择。");
            await Task.Run(next.StartAsync);
            next.RaceEnabled = raceEnabled;
            phoneHost = next;
        }
        catch (Exception e)
        {
            try { await next.StopAsync(); } catch { routingCleanupFailed = true; }
            pairingError = "启动失败，请检查地址和端口 " + PhoneHost.Port + "。 " + Engine.Friendly(e);
        }
        finally { changingHost = false; Rebuild(); }
    }

    private async Task StopPhoneAndRefresh()
    {
        if (changingHost || phoneHost == null || (phoneSteering && engine.Busy)) return;
        try { await StopPhone(); }
        catch (Exception error) { pairingError = "关闭失败：" + Engine.Friendly(error); }
        Rebuild();
    }

    private async Task StopPhone()
    {
        resumeAfterPhonePair = null;
        if (phoneHost == null) return;
        changingHost = true;
        var old = phoneHost;
        try
        {
            await old.StopAsync();
            if (ReferenceEquals(phoneHost,old)) phoneHost = null;
            raceEnabled = false;
        }
        catch { routingCleanupFailed = true; throw; }
        finally { changingHost = false; }
    }

    private void RefreshPairing()
    {
        if (page != "home" || !Map.UsesPhone) return;
        bool paired = phoneHost?.Connected == true;
        bool active = phoneHost != null;
        bool ready = !changingHost && !clearing;
        bool reconnect = active && phoneHost.HasPaired && !paired;
        phoneLink.IsEnabled = ready;
        phoneLink.Content = phoneSteering
            ? paired ? "手机已连接 · 管理" : reconnect ? "手机已断开 · 重连" : active ? "手机配对 · 扫码" : "手机网络与配对"
            : paired ? "手机仪表 · 已连接" : reconnect ? "手机仪表 · 重连" :
                active ? "手机仪表 · 扫码" : "连接手机仪表";
        phoneLink.Foreground = paired ? colors.Good : reconnect ? colors.Warm : colors.Ink;
        phoneLink.ToolTip = phoneSteering ? "手机转向与网络配对" : "独立仪表位于同一局域网，不要求先启动或校准转向设备。";
        if (!pairingOpen || phoneOpen == null) return;
        if (closeOnPair && paired && ready)
        {
            pairingOpen = closeOnPair = false;
            Rebuild();
            if (resumeAfterPhonePair != null && phoneHost?.Steering == true)
                Dispatcher.BeginInvoke(() =>
                {
                    try { OpenHomeConnections(); }
                    finally { resumeAfterPhonePair = null; }
                });
            return;
        }
        lanPicker.IsEnabled = refreshLan.IsEnabled = ready && !active;
        phoneOpen.IsEnabled = ready && !active && selectedLan != null;
        phoneClose.IsEnabled = ready && active && !(phoneSteering && engine.Busy);
        if (expanded)
        {
            var data = phoneHost?.Input.Diagnostic;
            Set(rawValues, data is { } f ? $"#{f.Sequence}   ω (°/s)  {f.Gyro.X:F1}  {f.Gyro.Y:F1}  {f.Gyro.Z:F1}    a (m/s²)  {f.Gravity.X:F1}  {f.Gravity.Y:F1}  {f.Gravity.Z:F1}" : "");
        }
        Set(dashValue, paired ? phoneHost.Ping < 0 ? "建立连接…" : $"已连接  ·  往返 {phoneHost.Ping} ms" : active ? reconnect ? "已断开 · 可重连" : "等待扫码" : "未开启");
        if (active && paired && qrArea.Child != qrPending)
        {
            qrPending.Text = "✓  已连接\n" + (phoneSteering ? "等待启动或回中" : "仪表数据同步中");
            qrArea.Child = qrPending;
        }
        else if (active && !paired && qrArea.Child != codeImage) qrArea.Child = codeImage;
        Set(phoneStatus, changingHost ? "正在切换连接…" : pairingError ?? (paired ? phoneSteering ? "已配对  /  断开后需重新回中" : "独立仪表盘已连接  /  转向来源不变" :
            active ? phoneHost.HasPaired ? $"手机已断开 · {phoneHost.LastDisconnect}。请重新连接。" : "等待手机  /  扫码或在浏览器输入右侧地址和配对码" : selectedLan == null ? "未发现可用的局域网实体网卡，请连接 Wi-Fi 或网线后刷新。" : "未开启  /  无网络监听"));
        Set(pairCode, !active || paired ? "" : phoneHost.PinAvailable ? $"手输配对码    {phoneHost.PairCode}" : "请使用二维码重新连接");
    }
}
