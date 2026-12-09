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
        RequireThrows(() => GameConfig.Change(Profiles.Forza, forza, false, _ => true), "运行游戏时不写配置");
        Require(!GameConfig.HasBackup(forza) && originalForza.SequenceEqual(File.ReadAllBytes(forza)), "阻断时原文件和备份无写入");
        Require(GameConfig.Change(Profiles.Forza, forza, false, Closed), "FH4 实机样本可导入");
        Require(GameConfig.Change(Profiles.Truck, truck, false, Closed), "欧卡实机样本可导入");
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
        Require(!GameConfig.Change(Profiles.Forza, forza, false, Closed) && !GameConfig.Change(Profiles.Truck, truck, false, Closed), "重复导入幂等");
        Require(originalForza.SequenceEqual(File.ReadAllBytes(forza + ".g7pro.bak")) &&
            originalTruck.SequenceEqual(File.ReadAllBytes(truck + ".g7pro.bak")), "备份为原始字节");
        File.WriteAllBytes(Path.Combine(scratch, "imported-fh4.Profiles"), File.ReadAllBytes(forza));
        File.WriteAllBytes(Path.Combine(scratch, "imported-ets2.sii"), File.ReadAllBytes(truck));
        Require(GameConfig.Change(Profiles.Forza, forza, true, Closed) && GameConfig.Change(Profiles.Truck, truck, true, Closed) &&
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
        var original = new HideRules(false, false, [@"\Device\HarddiskVolume1\Tools\Client.exe"], [@"HID\VID_0000&PID_0001\original"]);
        var driver = new FakeHide(original);
        var integration = new InputIsolation(Path.Combine(scratch, "isolation"), () => driver);
        string[] receiver = [@"USB\VID_3537&PID_1004\test", @"USB\VID_045E&PID_02FF&IG_00\test", @"HID\VID_045E&PID_02FF&IG_00\test"];
        string fh4 = Path.Combine(scratch, Profiles.Forza.Process), ets2 = Path.Combine(scratch, Profiles.Truck.Process);
        string Native(string file) => @"\Device\HarddiskVolume1\Test\" + Path.GetFileName(file);
        bool Closed(string _) => false;
        RequireThrows(() => integration.Change(Profiles.Forza, fh4, true, receiver, Native, _ => true), "运行时禁止改隔离");
        RequireThrows(() => integration.Change(Profiles.Forza, fh4, true, [receiver[0]], Native, Closed), "阻断设备集合不完整");
        driver.FailActivation = true;
        RequireThrows(() => integration.Change(Profiles.Forza, fh4, true, receiver, Native, Closed), "模拟开启失败");
        Require(driver.Current.Same(original), "失败后恢复原有信息");
        integration.Change(Profiles.Forza, fh4, true, receiver, Native, Closed);
        Require(driver.Current.Active && driver.Current.Inverse && driver.Current.Apps.SequenceEqual([Native(fh4)]) &&
            HideRules.SetEquals(receiver, driver.Current.Devices), "FH4 只写精确游戏和同一个接收器");
        integration.Change(Profiles.Truck, ets2, true, receiver, Native, Closed);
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
        Require(HidHide.NativePath(Environment.ProcessPath).EndsWith("G7Pro.exe", StringComparison.OrdinalIgnoreCase), "Windows 真实程序路径解析");
        checks.Add("防抢输入：模拟设备规则通过单独启停、失败回滚、外部改动保护、关闭最后一款回到原规则。真实 Windows 路径解析通过，实际驱动和接收器待目标机。");
    }

    private static void TestDpi(MainWindow window, Telemetry sample, string folder, List<string> checks)
    {
        foreach (int dpi in new[] { 96, 120, 144 })
        {
            foreach (string page in new[] { "home", "fh4", "ets2", "settings", "home-narrow" })
            {
                int width = page == "home-narrow" ? 1380 : 1920;
                int height = page == "home-narrow" ? 860 : 1040;
                var view = window.VerifyPage(page == "home-narrow" ? "home" : page, sample);
                var canvas = (Canvas)view;
                var viewport = (FrameworkElement)window.Content;
                var dip = new Size(width * 96.0 / dpi, height * 96.0 / dpi);
                viewport.Measure(dip);
                viewport.Arrange(new Rect(dip));
                viewport.UpdateLayout();
                var bounds = canvas.TransformToAncestor(viewport).TransformBounds(new Rect(canvas.RenderSize));
                Require(bounds.Left >= -0.01 && bounds.Top >= -0.01 && bounds.Right <= dip.Width + 0.01 &&
                    bounds.Bottom <= dip.Height + 0.01, "完整页面可见 " + page + "/" + dpi);
                if (page.StartsWith("home", StringComparison.Ordinal))
                {
                    var right = canvas.Children.OfType<CutPanel>()
                        .Where(p => Canvas.GetLeft(p) >= 1263).ToArray();
                    Require(right.Length == 3, "首页右栏三个面板");
                    foreach (var panel in right)
                    {
                        var inner = (Canvas)panel.Child;
                        foreach (FrameworkElement element in inner.Children)
                        {
                            Require(Canvas.GetLeft(element) + element.ActualWidth <= panel.ActualWidth + 0.01, "右栏控件未越界");
                            Require(Canvas.GetTop(element) + element.ActualHeight <= panel.ActualHeight + 0.01, "右栏控件高度");
                        }
                    }
                    var angle = canvas.Children.OfType<CutPanel>().SelectMany(p => ((Canvas)p.Child).Children.OfType<TextBlock>())
                        .Single(t => t.Text == "-450.0°");
                    var digits = new FormattedText(angle.Text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                        new Typeface(angle.FontFamily, angle.FontStyle, angle.FontWeight, angle.FontStretch),
                        angle.FontSize, angle.Foreground, dpi / 96.0);
                    Require(Canvas.GetLeft(angle) + digits.WidthIncludingTrailingWhitespace < 215, "满舵数字与刻度有间距");
                }
                var bitmap = new RenderTargetBitmap(width, height, dpi, dpi, PixelFormats.Pbgra32);
                bitmap.Render(viewport);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using var file = File.Create(Path.Combine(folder, $"V1.1-{dpi * 100 / 96}-{page}.png"));
                encoder.Save(file);
            }
        }
        checks.Add("界面：真实 WPF 生成 100/125/150% 共 15 张渲染图（含窄窗）。检查整页边界、右栏控件边界和 -450.0° 数字间距。");
    }
}

