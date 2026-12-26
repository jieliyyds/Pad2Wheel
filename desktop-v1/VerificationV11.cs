using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace G7Pro;

internal static partial class Verification
{
    private static void TestGameFiles(string scratch, string[] fixtures, List<string> checks)
    {
        GameWriteChecks.Run(Path.Combine(scratch,"synthetic-game-axes"),Require);
        checks.Add("游戏文件：合成 FH4 / ETS2 验证只写勾选轴、键鼠和其他自定义值逐字节保留，错误槽位和无 vJoy 拒写。");
        if (fixtures.Length == 0)
        {
            checks.Add("游戏文件：未提供实机样本，跳过实机文件副本验收。");
            return;
        }

        byte[] originalForza = File.ReadAllBytes(fixtures[0]);
        byte[] originalTruck = File.ReadAllBytes(fixtures[1]);
        string forza = Path.Combine(scratch, GameConfig.FileName(Profiles.Forza));
        string truck = Path.Combine(scratch, GameConfig.FileName(Profiles.Truck));
        File.WriteAllBytes(forza, originalForza);
        File.WriteAllBytes(truck, originalTruck);
        bool Closed(string _) => false;
        bool Change(GameProfile game, string path, Func<string,bool> check) =>
            GameConfig.Commit(GameConfig.Prepare(game,path,scratch,7),check);
        RequireThrows(() => Change(Profiles.Forza, forza, _ => true), "运行游戏时不写配置");
        Require(!GameConfig.HasBackup(forza) && originalForza.SequenceEqual(File.ReadAllBytes(forza)), "阻断时原文件和备份无写入");
        Require(Change(Profiles.Forza, forza, Closed), "FH4 实机样本可导入");
        Require(Change(Profiles.Truck, truck, Closed), "欧卡实机样本可导入");
        string importedForza = File.ReadAllText(forza);
        string importedTruck = File.ReadAllText(truck);
        const string wheel = """<RawGameControllerInputMappingProfile\b(?=[^>]*\bUserFacingName="IDS_CustomWheelProfile_1")[^>]*>[\s\S]*?</RawGameControllerInputMappingProfile>""";
        Require(Regex.Replace(importedForza, wheel, "") == Regex.Replace(Encoding.UTF8.GetString(originalForza), wheel, ""),
            "FH4 槽位以外逐字符不变");
        Require(importedForza.Contains("InnerDeadzone=\"0.000000\""), "FH4 已导入目标转向轴");
        Require(importedTruck.Contains("input j_throttle " + (char)96 + "joy.y") &&
            importedTruck.Contains("input j_brake " + (char)96 + "joy.z"), "欧卡三轴");
        var baseline = Encoding.UTF8.GetString(originalTruck).Split('\n');
        var updated = importedTruck.Split('\n');
        Require(baseline.Length == updated.Length, "欧卡行数保留");
        var keyboard = new Regex(@"\b(?:keyboard|mouse)\.[a-zA-Z0-9_]+");
        for (int i = 0; i < baseline.Length; i++)
            Require(keyboard.Matches(baseline[i]).Select(m => m.Value).SequenceEqual(keyboard.Matches(updated[i]).Select(m => m.Value)),
                "欧卡键鼠映射保留，第 " + (i + 1) + " 行");
        Require(baseline.Single(l => l.Contains("device joy ")) == updated.Single(l => l.Contains("device joy ")), "欧卡本机设备串保留");
        Require(!Change(Profiles.Forza, forza, Closed) && !Change(Profiles.Truck, truck, Closed), "重复导入幂等");
        Require(originalForza.SequenceEqual(File.ReadAllBytes(GameConfig.Backups(forza,scratch).Single().File)) &&
            originalTruck.SequenceEqual(File.ReadAllBytes(GameConfig.Backups(truck,scratch).Single().File)), "备份为原始字节");
        File.WriteAllBytes(Path.Combine(scratch, "imported-fh4.Profiles"), File.ReadAllBytes(forza));
        File.WriteAllBytes(Path.Combine(scratch, "imported-ets2.sii"), File.ReadAllBytes(truck));
        RequireThrows(() => GameConfig.Prepare(Profiles.Forza,forza,scratch,0,GameConfig.Backups(forza,scratch).Single()), "禁用历史整文件还原");
        Require(File.ReadAllText(forza)==importedForza && File.ReadAllText(truck)==importedTruck,"拒绝还原也保留当前配置");
        RequireThrows(() => GameConfig.Rewrite(Profiles.Truck,
            Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(originalTruck).Replace("BEAD1234", "ABCD1234")),7), "阻断错误欧卡设备");
        checks.Add("游戏文件：双实机样本的独立副本通过导入、游戏运行保护、首份备份及重复导入；历史整文件还原被阻断。欧卡设备号和键鼠表达式保留。");
    }

    private static void RequireThrows(Action action, string label)
    {
        try { action(); }
        catch (InvalidOperationException) { return; }
        Require(false, label);
    }

    private sealed class FakeHide(HideRules initial) : IHideRules
    {
        internal HideRules Current = initial;
        internal bool FailActivation;
        internal int Writes;
        public HideRules Read() => Current;
        public void Active(bool active)
        {
            if (active && FailActivation) { FailActivation = false; throw new InvalidOperationException("模拟驱动开启失败"); }
            Writes++;
            Current = Current with { Active = active };
        }
        public void Inverse(bool value) { Writes++; Current = Current with { Inverse = value }; }
        public void Apps(string[] apps) { Writes++; Current = Current with { Apps = apps }; }
        public void Devices(string[] devices) { Writes++; Current = Current with { Devices = devices }; }
        public void Dispose() { }
    }

    private static void TestIsolation(string scratch, List<string> checks)
    {
        Require(MainWindow.EligibleIsolationSource(DeviceMap.Default) &&
            MainWindow.EligibleIsolationSource(DeviceMap.Default with { Steering = Source.Phone, PadPlan = "g7" }) &&
            !MainWindow.EligibleIsolationSource(DeviceMap.Empty) &&
            !MainWindow.EligibleIsolationSource(DeviceMap.Default with { Steering = Source.Phone, PadPlan = "xbox" }) &&
            !MainWindow.EligibleIsolationSource(DeviceMap.Default with { Steering = Source.External }) &&
            !MainWindow.EligibleIsolationSource(DeviceMap.Default with { Steering = Source.Phone, PadPlan = null }),
            "自动防抢不选择空来源、其他外设或归属未知的手柄");
        var original = new HideRules(false, false, [], []);
        var driver = new FakeHide(original);
        var integration = new InputIsolation(Path.Combine(scratch, "isolation"), () => driver);
        string[] receiver = [@"USB\VID_3537&PID_1004\test", @"USB\VID_045E&PID_02FF&IG_00\test", @"HID\VID_045E&PID_02FF&IG_00\test"];
        string fh4 = Path.Combine(scratch, Profiles.Forza.Process), ets2 = Path.Combine(scratch, Profiles.Truck.Process);
        File.WriteAllText(fh4, "模拟地平线程序");
        File.WriteAllText(ets2, "模拟欧卡程序");
        string Native(string file) => @"\Device\HarddiskVolume1\Test\" + Path.GetFileName(file);
        bool Closed(string _) => false;
        var explicitProfiles = new Profiles(Path.Combine(scratch, "isolation-source"));
        string fingerprint = G7Probe.TargetIdentity.Fingerprint(receiver[0]);
        var verified = new HomeInputTicket(HomeInputKind.G7, fingerprint, 0x1004, 0);
        RequireThrows(() => MainWindow.RequireIsolationSource(explicitProfiles, null, null),
            "首次使用没有角色文件：即使默认角色是 G7 也不能作为防抢身份依据");
        RequireThrows(() => MainWindow.RequireIsolationSource(explicitProfiles, DeviceMap.Default, null),
            "本次没有真正选择的手柄，不能借用模拟分配");
        Require(MainWindow.RequireIsolationSource(explicitProfiles, DeviceMap.Default, verified) == fingerprint,
            "本次首页确认的 1004 保留接收器身份");
        explicitProfiles.SaveDevices(DeviceMap.Default);
        Require(MainWindow.RequireIsolationSource(explicitProfiles, null, null) is null,
            "确实保存过的 G7 角色才可继续核对现场实物");
        RequireThrows(() => MainWindow.RequireIsolationSource(explicitProfiles, DeviceMap.Default, verified with { Product = 0x109C }),
            "已有 G7 角色不能盖过本次选中 109C 的证据");
        RequireThrows(() => integration.Change(Profiles.Forza, fh4, true, receiver, Native, Closed,
            requiredRoot: G7Probe.TargetIdentity.Fingerprint(receiver[0]+"-changed")), "切换了接收器不能继续应用");
        Require(driver.Writes == 0, "身份不明确时不会写驱动");
        Require(!integration.HasExternalRules(), "没有启用规则时不显示外部防抢");
        string bang = Path.Combine(scratch, "Games!", Profiles.Forza.Process);
        Directory.CreateDirectory(Path.GetDirectoryName(bang));
        File.WriteAllText(bang, "模拟合法目录含感叹号");
        RequireThrows(() => integration.Change(Profiles.Forza, bang, true, receiver, _ => @"C:\Alias\"+Profiles.Forza.Process, Closed),
            "不接受非驱动认可的本地原生路径");
        Require(driver.Writes==0, "路径格式不匹配不下发驱动规则");
        integration.Change(Profiles.Forza, bang, true, receiver, _=>@"\Device\HarddiskVolume1\Games!\"+Profiles.Forza.Process, Closed);
        Require(integration.Saved("fh4").Configured, "正常目录中含感叹号可写可读");
        integration.Change(Profiles.Forza, null, false, running:Closed);
        Require(driver.Current.Same(original), "正常目录中含感叹号仍可关闭并完整还原");
        var dormant = original with { Apps = [@"\Device\HarddiskVolume1\Tools\Client.exe"] };
        driver.Current = dormant;
        Require(integration.HasExternalRules(), "未启用的外部名单也禁止接管");
        RequireThrows(() => integration.Change(Profiles.Forza, fh4, true, receiver, Native, Closed), "阻断覆盖外部名单");
        Require(driver.Current.Same(dormant), "未启用的外部名单完整保留");
        var external = new HideRules(true, true, [Native(fh4)], receiver);
        driver.Current = external;
        Require(integration.HasExternalRules() && !integration.Saved("fh4").HasGames, "识别外部防抢并与软件名单区分");
        RequireThrows(() => integration.Change(Profiles.Forza, fh4, true, receiver, Native, Closed), "外部防抢启用时拒绝接管");
        Require(driver.Current.Same(external), "读取和拦截均保留外部防抢设置");
        driver.Current = original;
        RequireThrows(() => integration.Change(Profiles.Forza, fh4, true, receiver, Native, _ => true), "运行时禁止改隔离");
        RequireThrows(() => integration.Change(Profiles.Forza, fh4, true, [receiver[0]], Native, Closed), "阻断设备集合不完整");
        driver.FailActivation = true;
        RequireThrows(() => integration.Change(Profiles.Forza, fh4, true, receiver, Native, Closed), "模拟开启失败");
        Require(driver.Current.Same(original), "失败后恢复原有信息");
        integration.Change(Profiles.Forza, fh4, true, receiver, Native, Closed);
        Require(driver.Current.Active && driver.Current.Inverse && driver.Current.Apps.SequenceEqual([Native(fh4)]) &&
            HideRules.SetEquals(receiver, driver.Current.Devices), "FH4 只写精确游戏和同一个接收器");
        Require(!integration.HasExternalRules(), "软件已管理的规则不显示为外部规则");
        // Treat a real V1.1 journal as the starting state for the upgrade.
        string journal = Path.Combine(scratch, "isolation", "input-isolation-v1.json");
        var legacy = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(journal)).AsObject();
        legacy.Remove("Paused");
        legacy.Remove("Receiver");
        File.WriteAllText(journal, legacy.ToJsonString());
        Require(integration.Saved("fh4").File == fh4, "迁移旧版已开启游戏的路径");
        RequireThrows(() => integration.Pause(true, running: _ => true), "运行中禁止切防抢总闸");
        RequireThrows(() => integration.Pause(true, running: Closed,
            requireStopped: () => throw new InvalidOperationException()), "体感服务未停禁止切总闸");
        integration.Change(Profiles.Truck, ets2, true, receiver, Native, Closed);
        var activeBoth = driver.Current;
        integration.Pause(true, running: Closed);
        var restarted = new InputIsolation(Path.Combine(scratch, "isolation"), () => driver);
        Require(restarted.Saved("fh4") is { Paused: true, Configured: true } && restarted.Saved("ets2").File == ets2 &&
            driver.Current.Same(original), "暂停恢复原始规则，重开保留名单和路径");
        string movedTruck = Path.Combine(scratch, "模拟换盘", Profiles.Truck.Process);
        Directory.CreateDirectory(Path.GetDirectoryName(movedTruck));
        File.Move(ets2, movedTruck);
        RequireThrows(() => restarted.Pause(false, receiver, Native, Closed), "恢复时拒绝失效路径");
        Require(driver.Current.Same(original) && restarted.Saved("ets2").Paused, "恢复失败保持暂停");
        restarted.Change(Profiles.Truck, movedTruck, true, native: Native, running: Closed);
        Require(driver.Current.Same(original) && restarted.Saved("ets2").File == movedTruck, "暂停中能换路径且不写驱动");
        RequireThrows(() => restarted.Pause(false, receiver.Select(x => x + "2").ToArray(), Native, Closed), "暂停后拒绝另一只接收器");
        driver.FailActivation = true;
        RequireThrows(() => restarted.Pause(false, receiver, Native, Closed), "模拟总闸恢复失败");
        Require(driver.Current.Same(original) && restarted.Saved("fh4").Paused, "总闸恢复失败回滚");
        var outsidePaused = original with { Inverse = !original.Inverse };
        driver.Current = outsidePaused;
        RequireThrows(() => restarted.Pause(false, receiver, Native, Closed), "暂停期间外部改动禁止覆盖");
        Require(driver.Current.Same(outsidePaused), "暂停期间保留外部规则");
        driver.Current = original;
        restarted.Pause(false, receiver, Native, Closed);
        Require(driver.Current.Same(activeBoth) && !restarted.Saved("ets2").Paused, "恢复总闸写回精确名单");
        Require(integration.SavedFor("ets2") && driver.Current.Apps.Length == 2, "按游戏独立开启");
        integration.Change(Profiles.Forza, null, false, running: Closed);
        Require(driver.Current.Apps.SequenceEqual([Native(ets2)]) && driver.Current.Active, "关闭 FH4 不影响欧卡规则");
        var expected = driver.Current;
        driver.Current = expected with { Apps = [.. expected.Apps, @"\Device\HarddiskVolume1\external.exe"] };
        var outside = driver.Current;
        RequireThrows(() => integration.Change(Profiles.Truck, null, false, running: Closed), "外部改动后保留规则");
        Require(driver.Current.Same(outside), "保留外部规则");
        driver.Current = expected;
        integration.Change(Profiles.Truck, null, false, running: Closed);
        Require(driver.Current.Same(original) && !integration.SavedFor("ets2"), "关闭最后一项后恢复完整原规则");

        var gameStore = new Profiles(Path.Combine(scratch, "removal"));
        var extra = Profiles.Forza with { Id = Guid.NewGuid().ToString("N"), Process = "custom-wheel-game.exe",
            Name = "自建游戏", Executable = Path.Combine(scratch, "custom-wheel-game.exe") };
        File.WriteAllText(extra.Executable, "模拟自建游戏");
        gameStore.Save(extra);
        integration.Change(Profiles.Forza, fh4, true, receiver, Native, Closed);
        integration.Change(extra, extra.Executable, true, receiver, Native, Closed);
        integration.Pause(true, running: Closed);
        RequireThrows(() => gameStore.RemoveCustom(extra, () => integration.Change(extra, null, false, running: _ => true)),
            "防抢名单内有游戏运行时拒绝删除配置");
        Require(gameStore.Games.Contains(extra) && integration.SavedFor(extra.Id), "拒绝删除后保留防抢条目与配置");
        gameStore.RemoveCustom(extra, () => integration.Change(extra, null, false, running: Closed));
        Require(!integration.SavedFor(extra.Id) && integration.Saved("fh4").Paused && driver.Current.Same(original),
            "暂停中删除自建防抢条目，保留其他游戏及总闸");
        integration.Pause(false, receiver, Native, Closed);
        Require(driver.Current.Apps.SequenceEqual([Native(fh4)]), "恢复总闸时不重新加回已删游戏");
        integration.Change(Profiles.Forza, null, false, running: Closed);
        Require(driver.Current.Same(original), "关闭最后一项后完整恢复原规则");
        // Simulate an interruption before the first game was persisted. No real
        // driver calls; the recovery UI must stay available even with zero games.
        var interruptedRoot = Path.Combine(scratch, "isolation-interrupted");
        Directory.CreateDirectory(interruptedRoot);
        var interruptedJournal = Path.Combine(interruptedRoot, "input-isolation-v1.json");
        void WriteJournal(HideRules before, HideRules next)
        {
            File.WriteAllText(interruptedJournal, System.Text.Json.JsonSerializer.Serialize(new
                { Original = before, Current = original, Games = Array.Empty<object>(), Pending = next }));
        }
        var repair = new InputIsolation(interruptedRoot, () => driver);
        var partial = external with { Active = false };
        driver.Current = partial;
        var writeCount = driver.Writes;
        foreach(var invalid in new[]{
            (original with { Apps = [Native(ets2)] }, external),
            (original with { Devices = null }, external),
            (original, external with { Devices = [@"HID\FOREIGN"] }),
            (original, external with { Apps = [@"\Device\HarddiskVolume1\Pad2Wheel.exe"] }),
            (original, external with { Inverse = false }) })
        {
            WriteJournal(invalid.Item1, invalid.Item2);
            string stale = File.ReadAllText(interruptedJournal);
            RequireThrows(() => repair.RecoverInterrupted(Closed), "无效/非本软件恢复记录拒绝恢复");
            Require(driver.Writes==writeCount && File.ReadAllText(interruptedJournal)==stale && driver.Current.Same(partial),
                "损坏/不属于本软件的原状态、目标或设备零写入，保留记录");
        }
        WriteJournal(original, external);
        Require(repair.Saved("fh4") is { Interrupted: true, HasGames: false } && driver.Current.Same(partial),
            "首次开启中断：显示恢复，不会在读取时改变驱动");
        RequireThrows(() => repair.RecoverInterrupted(_ => true), "游戏未退出不能恢复");
        var drift = partial with { Apps = ["foreign"] };
        driver.Current = drift;
        RequireThrows(() => repair.RecoverInterrupted(Closed), "中断后外部变更不得覆盖");
        Require(driver.Current.Same(drift) && File.Exists(interruptedJournal), "外部规则与恢复记录保留");
        driver.Current = partial;
        repair.RecoverInterrupted(Closed);
        Require(driver.Current.Same(original) && !File.Exists(interruptedJournal), "无接收器也能确认回退本次中断");
        Require(HidHide.NativePath(Environment.ProcessPath).EndsWith("Pad2Wheel.exe", StringComparison.OrdinalIgnoreCase), "Windows 真实程序路径解析");
        checks.Add("防抢输入：模拟设备规则通过单独启停、失败回滚、外部改动保护、关闭最后一款回到原规则。真实 Windows 路径解析通过，实际驱动和接收器待目标机。");
    }

    private static void TestPaths(string scratch, List<string> checks)
    {
        string steam = Path.Combine(scratch, "Steam");
        string library = Path.Combine(scratch, "另一个 Steam 库");
        string common = Path.Combine(library, "steamapps", "common");
        string folder = Path.Combine(common, "European Truck", "bin", "win_x64");
        Directory.CreateDirectory(folder);
        Directory.CreateDirectory(Path.Combine(steam, "steamapps"));
        string expected = Path.Combine(folder, Profiles.Truck.Process);
        File.WriteAllText(expected, "");
        string vdf = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
        string escaped = library.Replace(@"\", @"\\");
        File.WriteAllText(vdf, $"\"libraryfolders\"\n{{\n  \"1\"\n  {{\n   \"path\" \"{escaped}\"\n  }}\n}}");
        Require(GameExecutable.Discover(Profiles.Truck, [steam]) == expected, "读取 VDF 异盘、中文、空格路径");
        File.WriteAllText(vdf, $"\"LibraryFolders\"\n{{\n   \"1\" \"{escaped}\"\n}}");
        Require(GameExecutable.Discover(Profiles.Truck, [steam]) == expected, "读取旧版 VDF");
        var profile = Profiles.Truck with { Executable = expected };
        string profiles = Path.Combine(scratch, "paths");
        new Profiles(profiles).Save(profile);
        Require(new Profiles(profiles).Games.First(g => g.Id == profile.Id).Executable == expected, "程序路径重开仍保留");
        string extraDir = Path.Combine(common, "另一份副本");
        Directory.CreateDirectory(extraDir);
        File.WriteAllText(Path.Combine(extraDir, profile.Process), "");
        Require(GameExecutable.Discover(profile, [steam]) is null, "同名程序有多个结果时交给用户选择");
        checks.Add("防抢快捷开关：旧规则迁移、Steam 新旧库表与中文路径、路径持久化、暂停保留名单、恢复、外部改动与错误回滚通过模拟。");
    }

    private static void TestDpi(MainWindow window, Telemetry sample, string folder, List<string> checks)
    {
        var profiles = new Profiles(Path.Combine(folder, "dpi-profiles"));
        window = new MainWindow(profiles, forVerification: true);
        foreach (bool light in new[] { false, true })
        foreach (int dpi in new[] { 96, 120, 144 })
        {
            profiles.Save(profiles.Settings with { Light = light });
            foreach (string page in new[] { "home", "fh4", "ets2", "settings", "devices", "devices-phone", "devices-empty", "home-phone", "pairing", "home-narrow", "home-16x10" })
            {
                int width = page == "home-narrow" ? 1380 : page == "home-16x10" ? 1600 : 1920;
                int height = page == "home-narrow" ? 1140 : page == "home-16x10" ? 1000 : 1080;
                var state = sample with { Live = false, Game = "", OutputRate = 0 };
                var view = window.VerifyPage(page is "home-narrow" or "home-16x10" ? "home" : page, state);
                var canvas = (Canvas)view;
                var viewport = (FrameworkElement)window.Content;
                var dip = new Size(width * 96.0 / dpi, height * 96.0 / dpi);
                viewport.Measure(dip);
                viewport.Arrange(new Rect(dip));
                viewport.UpdateLayout();
                var bounds = canvas.TransformToAncestor(viewport).TransformBounds(new Rect(canvas.RenderSize));
                Require(bounds.Left >= -0.01 && bounds.Top >= -0.01 && bounds.Right <= dip.Width + 0.01 &&
                    bounds.Bottom <= dip.Height + 0.01, "完整页面可见 " + page + "/" + dpi);
                var (header, sidebar, status) = window.VerifyShell;
                Rect headerBounds = header.TransformToAncestor(viewport).TransformBounds(new Rect(header.RenderSize));
                Rect sidebarBounds = sidebar.TransformToAncestor(viewport).TransformBounds(new Rect(sidebar.RenderSize));
                Require(headerBounds == new Rect(0, 0, dip.Width, 64) &&
                    sidebarBounds.Width>0 && sidebarBounds.Bottom<=64 && sidebarBounds.Right<=dip.Width, "顶栏导航可见 " + page + "/" + dpi);
                Require(bounds.Left >= -0.01 && bounds.Top >= 63.99, "工作区与导航和标题无重叠");
                var statusBounds = status.TransformToAncestor(viewport).TransformBounds(new Rect(status.RenderSize));
                var statusText = new FormattedText(status.Text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    new Typeface(status.FontFamily, status.FontStyle, status.FontWeight, status.FontStretch),
                    status.FontSize, status.Foreground, dpi / 96.0);
                Require(status.Text == "● 已就绪 · 切进游戏输出" && statusText.WidthIncludingTrailingWhitespace < status.ActualWidth &&
                    statusBounds.Left >= 0 && statusBounds.Right <= dip.Width, "待机文案完整显示");
                if (page.StartsWith("home", StringComparison.Ordinal))
                {
                    var right = canvas.Children.OfType<CutPanel>()
                        .Where(p => Canvas.GetLeft(p) >= 500).ToArray();
                    Require(right.Length == 1, "首页右侧方向检查");
                    foreach (var panel in right)
                    {
                        var inner = (Canvas)panel.Child;
                        foreach (FrameworkElement element in inner.Children)
                        {
                            Require(Canvas.GetLeft(element) + element.ActualWidth <= panel.ActualWidth + 0.01, "右栏控件未越界");
                            Require(Canvas.GetTop(element) + element.ActualHeight <= panel.ActualHeight + 0.01, "右栏控件高度");
                        }
                    }
                    var stage = canvas.Children.OfType<CutPanel>().Select(panel => (Canvas)panel.Child)
                        .Single(panel => panel.Children.OfType<Gauge>().Any());
                    var gauge = stage.Children.OfType<Gauge>().Single();
                    var note = stage.Children.OfType<TextBlock>().Single(t => t.Text.StartsWith("当前没有白名单游戏"));
                    Require(Canvas.GetTop(gauge)+gauge.ActualHeight/2+PitMetrics.WheelInkRadius(gauge.ActualHeight)+11 <= Canvas.GetTop(note), "真实轮体任意角度均与底部状态说明留白");
                    var angle = canvas.Children.OfType<CutPanel>().SelectMany(p => ((Canvas)p.Child).Children.OfType<TextBlock>())
                        .Single(t => t.Text == "-450.0°");
                    var digits = new FormattedText(angle.Text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                        new Typeface(angle.FontFamily, angle.FontStyle, angle.FontWeight, angle.FontStretch),
                        angle.FontSize, angle.Foreground, dpi / 96.0);
                    Require(digits.WidthIncludingTrailingWhitespace < angle.ActualWidth, "满舵数字有间距");
                    Require(Math.Abs(Canvas.GetLeft(gauge)+gauge.ActualWidth/2-stage.ActualWidth/2)<0.1 &&
                        Math.Abs(Canvas.GetTop(gauge)+gauge.ActualHeight/2-PitMetrics.DialCenter(stage.ActualHeight-690))<0.1,"盘面光学轴心在固定居中轨道");
                }
                var bitmap = new RenderTargetBitmap(width, height, dpi, dpi, PixelFormats.Pbgra32);
                bitmap.Render(viewport);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using var file = File.Create(Path.Combine(folder, $"V1.2-{(light ? "light" : "dark")}-{dpi * 100 / 96}-{page}.png"));
                encoder.Save(file);
            }
        }
        foreach (var (state, expected) in new (Telemetry, string)[]
        {
            (new("未启动"), "未启动"),
            (sample with { Stage = 0, Live = false, Fresh = false }, "待校准"),
            (sample with { Live = false }, "待命 · 松开扳机开始"),
            (sample, "方向盘输出中"),
            (sample with { Live = false, ResumePending = true }, "保护暂停"),
            (sample with { Live = false, Recenter = true }, "等待手动回中")
        })
        {
            window.VerifyPage("home", state);
            Require(window.VerifyShell.OutputState.Text == "● " + expected, "标题栏状态：" + expected);
        }
        checks.Add("界面：真实 WPF 生成 100/125/150% 深浅两主题共 66 张渲染图（含 16:9、16:10 和窄窗）。检查贴边、状态文字、右栏控件边界和 -450.0° 数字间距。");
    }
}

