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
        bool Change(GameProfile game, string path, bool restore, Func<string,bool> check) =>
            GameConfig.Commit(GameConfig.Prepare(game,path,scratch,0,restore ? GameConfig.Backups(path,scratch).Single() : null),check);
        RequireThrows(() => Change(Profiles.Forza, forza, false, _ => true), "运行游戏时不写配置");
        Require(!GameConfig.HasBackup(forza) && originalForza.SequenceEqual(File.ReadAllBytes(forza)), "阻断时原文件和备份无写入");
        Require(Change(Profiles.Forza, forza, false, Closed), "FH4 实机样本可导入");
        Require(Change(Profiles.Truck, truck, false, Closed), "欧卡实机样本可导入");
        string importedForza = File.ReadAllText(forza);
        string importedTruck = File.ReadAllText(truck);
        const string wheel = """<RawGameControllerInputMappingProfile\b(?=[^>]*\bUserFacingName="IDS_CustomWheelProfile_1")[^>]*>[\s\S]*?</RawGameControllerInputMappingProfile>""";
        Require(Regex.Replace(importedForza, wheel, "") == Regex.Replace(Encoding.UTF8.GetString(originalForza), wheel, ""),
            "FH4 槽位以外逐字符不变");
        Require(importedForza.Contains("InnerDeadzone=\"0.000000\"") && importedForza.Contains("Context=\"15\""), "FH4 已导入正确转向和场景");
        Require(importedTruck.Contains("input j_throttle " + (char)96 + "joy.y") &&
            importedTruck.Contains("input j_brake " + (char)96 + "joy.z") && importedTruck.Contains("short_press(joy.b7?0)"), "欧卡三轴和菜单键");
        var baseline = Encoding.UTF8.GetString(originalTruck).Split('\n');
        var updated = importedTruck.Split('\n');
        Require(baseline.Length == updated.Length, "欧卡行数保留");
        var keyboard = new Regex(@"\b(?:keyboard|mouse)\.[a-zA-Z0-9_]+");
        for (int i = 0; i < baseline.Length; i++)
            Require(keyboard.Matches(baseline[i]).Select(m => m.Value).SequenceEqual(keyboard.Matches(updated[i]).Select(m => m.Value)),
                "欧卡键鼠映射保留，第 " + (i + 1) + " 行");
        Require(baseline.Single(l => l.Contains("device joy ")) == updated.Single(l => l.Contains("device joy ")), "欧卡本机设备串保留");
        Require(!Change(Profiles.Forza, forza, false, Closed) && !Change(Profiles.Truck, truck, false, Closed), "重复导入幂等");
        Require(originalForza.SequenceEqual(File.ReadAllBytes(GameConfig.Backups(forza,scratch).Single().File)) &&
            originalTruck.SequenceEqual(File.ReadAllBytes(GameConfig.Backups(truck,scratch).Single().File)), "备份为原始字节");
        File.WriteAllBytes(Path.Combine(scratch, "imported-fh4.Profiles"), File.ReadAllBytes(forza));
        File.WriteAllBytes(Path.Combine(scratch, "imported-ets2.sii"), File.ReadAllBytes(truck));
        Require(Change(Profiles.Forza, forza, true, Closed) && Change(Profiles.Truck, truck, true, Closed) &&
            originalForza.SequenceEqual(File.ReadAllBytes(forza)) && originalTruck.SequenceEqual(File.ReadAllBytes(truck)), "两款游戏原始文件原样恢复");
        RequireThrows(() => GameConfig.Rewrite(Profiles.Truck,
            Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(originalTruck).Replace("BEAD1234", "ABCD1234"))), "阻断错误欧卡设备");
        checks.Add("游戏文件：双实机样本的独立副本通过导入、游戏运行保护、首份备份、重复导入、字节级还原。欧卡设备号和键鼠表达式保留。");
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
        public HideRules Read() => Current;
        public void Active(bool active)
        {
            if (active && FailActivation) { FailActivation = false; throw new InvalidOperationException("模拟驱动开启失败"); }
            Current = Current with { Active = active };
        }
        public void Inverse(bool value) => Current = Current with { Inverse = value };
        public void Apps(string[] apps) => Current = Current with { Apps = apps };
        public void Devices(string[] devices) => Current = Current with { Devices = devices };
        public void Dispose() { }
    }

    private static void TestIsolation(string scratch, List<string> checks)
    {
        var original = new HideRules(false, false, [], []);
        var driver = new FakeHide(original);
        var integration = new InputIsolation(Path.Combine(scratch, "isolation"), () => driver);
        string[] receiver = [@"USB\VID_3537&PID_1004\test", @"USB\VID_045E&PID_02FF&IG_00\test", @"HID\VID_045E&PID_02FF&IG_00\test"];
        string fh4 = Path.Combine(scratch, Profiles.Forza.Process), ets2 = Path.Combine(scratch, Profiles.Truck.Process);
        File.WriteAllText(fh4, "模拟地平线程序");
        File.WriteAllText(ets2, "模拟欧卡程序");
        string Native(string file) => @"\Device\HarddiskVolume1\Test\" + Path.GetFileName(file);
        bool Closed(string _) => false;
        Require(!integration.HasExternalRules(), "没有启用规则时不显示外部防抢");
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
                    Require(Canvas.GetTop(gauge) + gauge.ActualHeight <= Canvas.GetTop(note), "盘面与底部状态说明不重叠");
                    var angle = canvas.Children.OfType<CutPanel>().SelectMany(p => ((Canvas)p.Child).Children.OfType<TextBlock>())
                        .Single(t => t.Text == "-450.0°");
                    var digits = new FormattedText(angle.Text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                        new Typeface(angle.FontFamily, angle.FontStyle, angle.FontWeight, angle.FontStretch),
                        angle.FontSize, angle.Foreground, dpi / 96.0);
                    Require(digits.WidthIncludingTrailingWhitespace < angle.ActualWidth, "满舵数字有间距");
                    Require(Math.Abs(Canvas.GetLeft(gauge)+gauge.ActualWidth/2-stage.ActualWidth/2)<0.1 &&
                        Math.Abs(Canvas.GetTop(gauge)+gauge.ActualHeight/2-stage.ActualHeight/2)<0.1,"原盘面轴心在面板正中");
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

