using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using G7Probe;
using Frame = G7Probe.Frame;

namespace G7Pro;

internal static partial class Verification
{
    internal static int Run(string folder, params string[] fixtures)
    {
        Directory.CreateDirectory(folder);
        string result = Path.Combine(folder, "本机验收.txt");
        var checks = new List<string>();
        try
        {
            string scratch = Path.Combine(folder, "local-test-" + Guid.NewGuid().ToString("N"));
            var store = new Profiles(scratch);
            TestProfiles(store, scratch, checks);
            TestGameFiles(scratch, fixtures, checks);
            TestIsolation(scratch, checks);
            TestMotion(checks);
            TestShutdown(checks);
            TestLibraryLifetime(scratch, checks);
            TestDiagnostics(scratch, checks);

            var demo = new Profiles(Path.Combine(scratch, "render"));
            var window = new MainWindow(demo, forVerification: true);
            var health = new Telemetry("已回中", 4, true, true, true, -450, 166, 64, 61.2, 61.2,
                "fh4", "forzahorizon4.exe", Stopwatch.GetTimestamp());
            var full = Render(window.VerifyPage("home", health), folder, "V1-实装-首页-满舵.png");
            TextBlock angle = full.Children.OfType<CutPanel>()
                .SelectMany(panel => ((Canvas)panel.Child).Children.OfType<TextBlock>()).First(x => x.Text == "-450.0°");
            Require(angle.ActualWidth >= 211 && angle.TextTrimming == TextTrimming.CharacterEllipsis, "满舵数字固定栏");
            var renderedText = new FormattedText(angle.Text, System.Globalization.CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight, new Typeface(angle.FontFamily, angle.FontStyle, angle.FontWeight, angle.FontStretch),
                angle.FontSize, angle.Foreground, 1);
            Require(renderedText.WidthIncludingTrailingWhitespace < angle.ActualWidth, "满舵角度排版无截断");
            Render(window.VerifyPage("fh4", health), folder, "V1-实装-地平线4.png");
            Render(window.VerifyPage("ets2", health), folder, "V1-实装-欧卡2.png");
            TestDpi(window, health, folder, checks);
            demo.Save(demo.Settings with { Light = true });
            Render(window.VerifyPage("settings", health), folder, "V1-实装-浅色设置.png");
            Render(window.VerifyPage("home", health with { Angle = 24.8 }), folder, "V1-实装-浅色首页.png");
            Require(MainWindow.BindingRows(true).Length == 10 && MainWindow.BindingRows(true)[6].Input == "手柄 X" &&
                MainWindow.BindingRows(false).Length == 3, "绑定清单与按键区分");
            checks.Add("界面：用真实 WPF 渲染五张校验图。-450.0° 用固定宽度，文字实测宽度小于预留列。图内角度与频率为验收输入。");
            var env = EnvironmentCheck.Run();
            checks.Add($"本机只读自检：{env.Axes}，{env.Hats}，{env.Racing}。");

            File.WriteAllLines(result, checks.Prepend("通过：Windows x64 本机验收"));
            return 0;
        }
        catch (Exception error)
        {
            File.WriteAllLines(result, checks.Append(error.ToString()).Prepend("失败：Windows x64 本机验收"));
            return 1;
        }
    }

    private static void TestProfiles(Profiles settings, string path, List<string> proof)
    {
        var extra = new GameProfile(Guid.NewGuid().ToString("N"), "本地验收", "local-test.exe", true, 540, 2, "soft", true, 3, false);
        settings.Save(extra);
        settings.Save(settings.Settings with { Selected = extra.Id, Hotkey = "K", AutoSwitch = false });
        var reload = new Profiles(path);
        Require(reload.Games.Single(g => g.Id == extra.Id) == extra && reload.Settings.Hotkey == "K", "独立配置重启读回");
        File.WriteAllText(Path.Combine(path, "game-invalid.json"), "{nonsense");
        Require(new Profiles(path).Skipped == 1, "损坏文件隔离");
        bool blocked = false;
        try { settings.Save(extra with { Process = @"C:\Other\Game.exe" }); }
        catch (InvalidOperationException) { blocked = true; }
        Require(blocked && reload.Games.Count == 3, "拒绝路径作为白名单进程名");
        var rules = new Routing([Profiles.Forza, Profiles.Truck, extra], true, extra.Id);
        Require(rules.Match("FORZAHORIZON4.EXE")?.Id == "fh4" && rules.Match("") is null &&
            rules.Match("unlisted.exe") is null && (rules with { Auto = false }).Match("forzahorizon4.exe") is null &&
            (rules with { Auto = false }).Match("local-test.exe")?.Id == extra.Id, "白名单自动和手动切换");
        Require(extra.Output(270) == 1 && extra.Output(-270) == -1 && extra.Output(1.7) == 0, "满舵和死区输出");
        proof.Add("配置：独立 JSON 写入和重读、损坏文件隔离、白名单拒绝路径、桌面/非名单阻断和满舵曲线通过。");
    }

    private static void TestMotion(List<string> proof)
    {
        var drive = new DriveSession();
        long start = Stopwatch.GetTimestamp();
        long At(double seconds) => start + (long)(Stopwatch.Frequency * seconds);
        Frame Motion(double seconds, double angle, double speed)
        {
            double r = angle * Math.PI / 180;
            return new Frame(At(seconds), new Vec(4 - 14 * speed, 1, -2), new Vec(7600 * Math.Cos(r), 7600 * Math.Sin(r), 800));
        }
        drive.Accept(Motion(0, 0, 0));
        drive.StartCalibration(At(0), true);
        for (int i = 1; i <= 157; i++) Require(drive.Accept(Motion(i / 125.0, 0, 0)), "125 Hz 样本逐帧进入");
        drive.CheckCalibration(At(1.26));
        Require(drive.Stage == 2, "静置阶段");
        for (int i = 158; i <= 410; i++)
        {
            double seconds = i / 125.0;
            double change = Math.Clamp((seconds - 1.26) * 60, 0, 60);
            drive.Accept(Motion(seconds, change, change is > 0 and < 60 ? 60 : 0));
            drive.CheckCalibration(At(seconds));
        }
        Require(drive.Stage == 3, "短转阶段 " + drive.Message);
        drive.Accept(Motion(3.32, 0, 0));
        drive.Center(true, new Pad { Throttle = 8 });
        Require(drive.Stage == 3, "扳机按下时禁止接通");
        drive.Center(true, new Pad());
        Require(drive.Stage == 4 && drive.MaySend(true, new Pad()), "回中与接通");
        Require(drive.UpdateInput(At(3.321), true, false, default), "按键稳定");
        Require(!drive.UpdateInput(At(3.35), false, false, default) && drive.ResumePending &&
            !drive.MaySend(false, default), "短暂按键失联时归中停发");
        drive.Accept(Motion(3.38, 0, 0));
        var pressed = new Pad { Throttle = 20 };
        Require(drive.UpdateInput(At(3.381), true, false, pressed) &&
            !drive.MaySend(true, pressed), "按键恢复时禁止带油门接通");
        Require(drive.UpdateInput(At(3.384), true, false, default) &&
            drive.MaySend(true, default) && !drive.ResumePending, "短暂中断后回到旧中心并松手自动恢复");
        Require(!drive.IsFresh(At(3.631)), "250 毫秒样本超时");
        drive.UpdateInput(At(3.631), true, false, default);
        Require(drive.Stage == 3 && !drive.MaySend(false, new Pad()), "掉线归中与再回中门槛");
        proof.Add("控制：125 Hz 模拟时间戳无 60 Hz 丢弃，完整短转校准、带油门禁止接入、250 ms 超时断开通过。");
    }

    private static void TestShutdown(List<string> proof)
    {
        var calls = new List<string>();
        var result = Engine.Shutdown(() => { calls.Add("neutral"); return true; },
            () => calls.Add("service"), () => calls.Add("release"));
        Require(result.Neutral && result.Service && result.Released &&
            calls.SequenceEqual(["neutral", "service", "release"]), "正常退出顺序");
        calls.Clear();
        result = Engine.Shutdown(() => { calls.Add("neutral"); return false; },
            () => { calls.Add("service"); throw new InvalidOperationException("模拟停服务失败"); },
            () => calls.Add("release"));
        Require(!result.Neutral && !result.Service && result.Released &&
            result.Detail.Contains("模拟停服务失败") && calls.SequenceEqual(["neutral", "service", "release"]),
            "停服务失败时仍释放，并如实显示");
        proof.Add("退出：模拟控制链路验证先回中、再停服务、最后释放。回中或停服务失败有独立结果，仍尝试释放。");
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern IntPtr GetModuleHandleW(string fileName);

    private static void TestLibraryLifetime(string scratch, List<string> proof)
    {
        string name = "G7ProModuleTest-" + Guid.NewGuid().ToString("N") + ".dll";
        string fixture = Path.Combine(scratch, name);
        File.Copy(Path.Combine(Environment.SystemDirectory, "version.dll"), fixture);

        IntPtr oldHandle = NativeLibrary.Load(fixture);
        NativeLibrary.Free(oldHandle);
        Require(GetModuleHandleW(name) == IntPtr.Zero, "对照：旧的加载后立即释放会卸载 DLL");

        int loads = 0;
        var retained = new DesktopVJoy(() =>
        {
            loads++;
            return NativeLibrary.Load(fixture);
        });
        try
        {
            Parallel.For(0, 12, _ =>
            {
                try { using var probe = retained.Open(false); }
                catch (UserIssue) { }
            });
            Require(loads == 1 && GetModuleHandleW(name) == retained.Module &&
                NativeLibrary.TryGetExport(retained.Module, "GetFileVersionInfoW", out _), "异常及多次访问后保留 DLL");
        }
        finally { NativeLibrary.Free(retained.Module); }

        int attempts = 0;
        var retry = new DesktopVJoy(() => ++attempts == 1 ? throw new UserIssue("模拟第一次加载失败") : new IntPtr(1));
        try { _ = retry.Module; }
        catch (UserIssue) { }
        Require(retry.Module == new IntPtr(1) && attempts == 2, "安装或修复后可重试加载");
        proof.Add("vJoy：真实 Windows 测试 DLL 对照确认旧模式卸载组件。新版并发探测仅加载一次，探测失败退出后 DLL 仍在，可在首次加载失败后重试。");
    }

    private static void TestDiagnostics(string scratch, List<string> proof)
    {
        Diagnostics.Write("verification phase", root: scratch);
        string xml = """
            <Event xmlns="http://schemas.microsoft.com/win/2004/08/events/event">
              <EventData>
                <Data Name="AppName">G7Pro.exe</Data><Data Name="ModuleName">vJoyInterface.dll</Data>
                <Data Name="ExceptionCode">c0000005</Data><Data Name="FaultingOffset">0123</Data>
                <Data Name="AppPath">C:\Users\test\G7Pro.exe</Data>
              </EventData>
            </Event>
            """;
        string report = Diagnostics.BuildReport(scratch);
        string fault = Diagnostics.FormatEvent(xml);
        Require(report.Contains("verification phase") && !report.Contains("读取 Windows 崩溃记录失败") &&
            fault.Contains("vJoyInterface.dll") && fault.Contains("c0000005") && !fault.Contains(@"C:\Users"), "只导出 G7 Pro 阶段与崩溃基本字段");
        proof.Add("诊断：实际读取 Windows 应用事件日志，解析模拟崩溃模块和异常码，输出排除事件中的应用路径。");
    }
    private static Canvas Render(FrameworkElement view, string folder, string name)
    {
        const int width = 1600, height = 1000;
        view.Measure(new Size(width, height));
        view.Arrange(new Rect(0, 0, width, height));
        view.UpdateLayout();
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(view);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(Path.Combine(folder, name));
        encoder.Save(file);
        return (Canvas)view;
    }

    private static void Require(bool condition, string label)
    {
        if (!condition) throw new InvalidOperationException("未通过：" + label);
    }
}
