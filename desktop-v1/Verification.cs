using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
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
            TestPaths(scratch, checks);
            TestMotion(checks);
            TestChannels(checks);
            TestShutdown(checks);
            TestLibraryLifetime(scratch, checks);
            TestDiagnostics(scratch, checks);

            var demo = new Profiles(Path.Combine(scratch, "render"));
            var window = new MainWindow(demo, forVerification: true);
            var health = new Telemetry("已回中", 4, true, true, true, -450, 166, 64, 61.2, 61.2,
                "fh4", "forzahorizon4.exe", Stopwatch.GetTimestamp());
            TestGameEditor(window, demo, health, folder, checks);
            var full = (Canvas)window.VerifyPage("home", health);
            Render((FrameworkElement)window.Content, folder, "V1.2-实装-首页-满舵.png");
            TextBlock angle = full.Children.OfType<CutPanel>()
                .SelectMany(panel => ((Canvas)panel.Child).Children.OfType<TextBlock>()).First(x => x.Text == "-450.0°");
            Require(angle.ActualWidth >= 211 && angle.TextTrimming == TextTrimming.CharacterEllipsis, "满舵数字固定栏");
            var renderedText = new FormattedText(angle.Text, System.Globalization.CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight, new Typeface(angle.FontFamily, angle.FontStyle, angle.FontWeight, angle.FontStretch),
                angle.FontSize, angle.Foreground, 1);
            Require(renderedText.WidthIncludingTrailingWhitespace < angle.ActualWidth, "满舵角度排版无截断");
            window.VerifyPage("fh4", health);
            Render((FrameworkElement)window.Content, folder, "V1.2-实装-地平线4.png");
            window.VerifyPage("ets2", health);
            Render((FrameworkElement)window.Content, folder, "V1.2-实装-欧卡2.png");
            TestDpi(window, health, folder, checks);
            demo.Save(demo.Settings with { Light = true });
            window.VerifyPage("settings", health);
            Render((FrameworkElement)window.Content, folder, "V1.2-实装-浅色设置.png");
            window.VerifyPage("home", health with { Angle = 24.8 });
            Render((FrameworkElement)window.Content, folder, "V1.2-实装-浅色首页.png");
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

    private static void TestGameEditor(MainWindow window, Profiles profiles, Telemetry health, string folder, List<string> checks)
    {
        string file = Path.Combine(profiles.Root, "测试 游戏.exe");
        Directory.CreateDirectory(profiles.Root);
        File.WriteAllText(file, "程序测试夹具");
        string lnk = Path.Combine(profiles.Root, "游戏快捷方式.lnk");
        CreateShortcut(lnk, file);
        Require(GameExecutable.SelectFileOrShortcut(lnk) == file, "真实 Windows 快捷方式指向游戏程序");
        string badLink = Path.Combine(profiles.Root, "无效快捷方式.lnk");
        CreateShortcut(badLink, Path.Combine(profiles.Root, "missing.exe"));
        RequireThrows(() => GameExecutable.SelectFileOrShortcut(badLink), "无效快捷方式可提示其它选择方式");
        RequireThrows(() => GameExecutable.SelectFileOrShortcut(Path.Combine(profiles.Root, "Steam.url")), "Steam 链接给出替代提示");

        bool closed = false;
        var editor = window.GameEditor(null);
        var form = (Canvas)editor.Content;
        var running = form.Children.OfType<ListBox>().Single(box => AutomationProperties.GetName(box) == "正在运行的程序");
        var add = form.Children.OfType<Button>().Single(button => Equals(button.Content, "添加游戏"));
        Require(!add.IsEnabled && form.Children.OfType<Button>().Any(button => Equals(button.Content, "浏览文件…")),
            "添加前必须选择主程序，浏览入口可见");
        running.ItemsSource = new[] { new GameExecutable.RunningProgram("测试窗口", file) };
        running.SelectedIndex = 0;
        Require(add.IsEnabled && form.Children.OfType<TextBox>().Any(input => input.Text == "测试窗口") &&
            form.Children.OfType<TextBox>().Any(input => input.Text == "测试 游戏.exe"), "选中窗口自动填标题和程序名");
        form.Children.OfType<Button>().Single(button => Equals(button.Content, "拟真卡车 · 900°"))
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Require(form.Children.OfType<TextBlock>().Any(label => Equals(label.ToolTip, file)), "完整程序路径可查看");
        RenderGameDialog(editor, folder, "V1.3-深色-添加游戏");
        editor.Closed += (_, _) => closed = true;
        add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var added = new Profiles(profiles.Root).Games.Single(game => Profiles.IsCustom(game.Id));
        Require(closed && added.Allowed && added.Executable == file && added.Range == 900, "添加按钮保存后重开路径、白名单和模板");

        var edit = window.GameEditor(added);
        var editForm = (Canvas)edit.Content;
        var second = Path.Combine(profiles.Root, "游戏 换盘.exe");
        File.WriteAllText(second, "程序测试夹具");
        var list = editForm.Children.OfType<ListBox>().Single();
        list.ItemsSource = new[] { new GameExecutable.RunningProgram("换盘后窗口", second) };
        list.SelectedIndex = 0;
        editForm.Children.OfType<TextBox>().Single(input => AutomationProperties.GetName(input) == "游戏名称").Text = "换盘后游戏";
        editForm.Children.OfType<Button>().Single(button => Equals(button.Content, "保存修改")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        added = new Profiles(profiles.Root).Games.Single(game => Profiles.IsCustom(game.Id));
        Require(added.Executable == second && added.Name == "换盘后游戏" && added.Range == 900, "修改名称和程序时沿用原设置");

        var gamePage = (Canvas)window.VerifyPage(added.Id, health);
        var upperActions = gamePage.Children.OfType<Button>().Where(button => Canvas.GetTop(button) == 42).OrderBy(Canvas.GetLeft).ToArray();
        Require(upperActions.Select(button => button.Content).SequenceEqual(new[] { "修改名称与程序", "删除配置", "导出 JSON 配置" }) &&
            upperActions.Zip(upperActions.Skip(1)).All(pair => Canvas.GetLeft(pair.First) + pair.First.Width < Canvas.GetLeft(pair.Second)),
            "游戏页修改、删除、导出入口不重叠");
        Require(gamePage.Children.OfType<CutPanel>().SelectMany(panel => ((Canvas)panel.Child).Children.OfType<TextBlock>())
            .Any(block => block.Text == "已记住主程序：游戏 换盘.exe"), "保存后防抢区直接带入主程序");
        var cancelDialog = window.RemoveGameDialog(added);
        var cancelForm = (Canvas)cancelDialog.Content;
        cancelForm.Children.OfType<Button>().Single(button => Equals(button.Content, "取消"))
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Require(new Profiles(profiles.Root).Games.Contains(added), "取消删除保留配置");

        var removeDialog = window.RemoveGameDialog(added);
        var removeForm = (Canvas)removeDialog.Content;
        RenderGameDialog(removeDialog, folder, "V1.3-深色-删除配置");
        removeForm.Children.OfType<Button>().Single(button => Equals(button.Content, "删除配置"))
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Require(new Profiles(profiles.Root).Games.Count == 2, "删除按钮移除自建游戏，重开保留内置游戏");
        bool theme = profiles.Settings.Light;
        profiles.Save(profiles.Settings with { Light = true });
        window.VerifyPage("home", health);
        var lightEditor = window.GameEditor(null);
        RenderGameDialog(lightEditor, folder, "V1.3-浅色-添加游戏");
        lightEditor.Close();
        profiles.Save(profiles.Settings with { Light = theme });
        checks.Add("游戏管理：模拟选择窗口并添加、修改名称和程序、确认与取消删除，回读配置和防抢路径。真实 .lnk 及无效快捷方式检查通过。");
    }

    private static void CreateShortcut(string location, string target)
    {
        object shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", throwOnError: true));
        try
        {
            object shortcut = ((dynamic)shell).CreateShortcut(location);
            try
            {
                ((dynamic)shortcut).TargetPath = target;
                ((dynamic)shortcut).Save();
            }
            finally { Marshal.FinalReleaseComObject(shortcut); }
        }
        finally { Marshal.FinalReleaseComObject(shell); }
    }

    private static void RenderGameDialog(Window dialog, string folder, string name)
    {
        var body = (Canvas)dialog.Content;
        body.Width = dialog.Width;
        body.Height = dialog.Height;
        var size = new Size(dialog.Width, dialog.Height);
        body.Measure(size);
        body.Arrange(new Rect(size));
        body.UpdateLayout();
        foreach (double dpi in new[] { 96.0, 120.0, 144.0 })
        {
            Require(body.Children.OfType<FrameworkElement>().All(control =>
                Canvas.GetLeft(control) + control.ActualWidth <= body.Width + 0.01 &&
                Canvas.GetTop(control) + control.ActualHeight <= body.Height + 0.01), "游戏管理弹窗控件在可用范围内");
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(size.Width * dpi / 96), (int)Math.Ceiling(size.Height * dpi / 96), dpi, dpi, PixelFormats.Pbgra32);
            bitmap.Render(body);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var output = File.Create(Path.Combine(folder, $"{name}-{dpi / 96:P0}.png"));
            encoder.Save(output);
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
        var localized = extra with { Id = Guid.NewGuid().ToString("N"), Process = "测试 赛车.exe",
            Executable = Path.Combine(path, "测试 赛车.exe") };
        var blank = localized with { Process = "", Executable = null, Allowed = false };
        settings.Save(blank);
        Require(new Profiles(path).Games.Contains(blank), "旧版空配置仍可打开");
        RequireThrows(() => GameExecutable.SelectFile(localized.Executable), "阻止选择不存在的程序");
        File.WriteAllText(localized.Executable, "程序测试夹具");
        Require(GameExecutable.SelectFile(localized.Executable) == localized.Executable, "可选择中文和空格路径");
        string otherPad2Wheel = Path.Combine(path, "G7Pro.exe");
        File.WriteAllText(otherPad2Wheel, "另一个安装目录的 Pad2Wheel");
        RequireThrows(() => GameExecutable.SelectFile(otherPad2Wheel), "排除其他目录中的 Pad2Wheel");
        settings.Save(localized);
        Require(new Profiles(path).Games.Contains(localized), "中文和空格的主程序可保存并重读");
        var updated = rules with { Games = [.. rules.Games, localized] };
        Require(updated.Match(localized.Process, () => localized.Executable) == localized &&
            updated.Match(localized.Process, () => Path.Combine(path, "同名异目录", localized.Process)) is null &&
            updated.Match(localized.Process) is null, "新配置只匹配选中的程序路径");
        RequireThrows(() => settings.Save(localized with { Id = Guid.NewGuid().ToString("N") }), "拒绝重复添加");
        settings.Save(settings.Settings with { Selected = localized.Id });
        RequireThrows(() => settings.RemoveCustom(Profiles.Forza, () => { }), "内置配置不允许删除");
        RequireThrows(() => settings.RemoveCustom(localized, () => throw new InvalidOperationException()), "防抢撤回失败时停止删除");
        Require(new Profiles(path).Games.Contains(localized), "撤回失败保留游戏配置");
        settings.RemoveCustom(localized, () => { });
        var afterRemoval = new Profiles(path);
        Require(settings.Settings.Selected == Profiles.Forza.Id && afterRemoval.Settings.Selected == Profiles.Forza.Id &&
            !afterRemoval.Games.Contains(localized) && afterRemoval.Games.Contains(extra) && File.Exists(localized.Executable) &&
            File.ReadAllText(Directory.GetFiles(path, $"removed-{localized.Id}-*.json").Single()) == Profiles.Json(localized),
            "删除后重启仍移除、自动选择有效配置、原程序和其他配置保留");
        proof.Add("添加与删除：中文程序路径、同名异路径阻断、旧空配置补选、防抢失败保留和删除后重读通过。");
        proof.Add("配置：独立 JSON 写入和重读、损坏文件隔离、白名单拒绝路径、桌面/非名单阻断和满舵曲线通过。");
    }

    private static void TestMotion(List<string> proof)
    {
        long start = Stopwatch.GetTimestamp();
        long At(double seconds) => start + (long)(Stopwatch.Frequency * seconds);
        Frame Motion(double seconds, double angle, double speed)
        {
            double r = angle * Math.PI / 180;
            return new Frame(At(seconds), new Vec(4 - 14 * speed, 1, -2), new Vec(7600 * Math.Cos(r), 7600 * Math.Sin(r), 800));
        }
        DriveSession Calibrated()
        {
            var drive = new DriveSession();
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
            return drive;
        }

        var drive = Calibrated();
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
        var standby = Calibrated();
        standby.UpdateInput(At(3.321), true, false, default, wasLive: false);
        Require(!standby.UpdateInput(At(3.57), true, false, default, wasLive: false) &&
            standby.ResumePending && !standby.Recenter && !standby.MaySend(false, default), "待机 250 毫秒只停输出");
        standby.Accept(Motion(4.60, 15, 0), wasLive: false);
        Require(standby.UpdateInput(At(4.601), true, false, default, wasLive: false) &&
            !standby.MaySend(true, default), "短断流后手柄偏转禁止输出");
        standby.Accept(Motion(4.62, 0, 0), wasLive: false);
        foreach (var held in new[] { new Pad { Brake = 50 }, new Pad { Throttle = 50 }, new Pad { Buttons = 1 } })
        {
            Require(standby.UpdateInput(At(4.621), true, false, held, wasLive: false) &&
                !standby.MaySend(true, held), "短断流后按键或扳机按住禁止输出");
        }
        Require(standby.UpdateInput(At(4.623), true, false, default, wasLive: false) &&
            standby.MaySend(true, default) && !standby.ResumePending, "1.28 秒后回正松手自动就绪");

        var exact = Calibrated();
        exact.Accept(Motion(4.82, 0, 0), wasLive: false);
        Require(exact.UpdateInput(At(4.821), true, false, default, wasLive: false) &&
            exact.MaySend(true, default), "待机恰好 1.5 秒可复位");

        var longGap = Calibrated();
        longGap.Accept(Motion(4.821, 0, 0), wasLive: false);
        Require(longGap.UpdateInput(At(4.822), true, false, default, wasLive: false) &&
            longGap.Recenter && !longGap.MaySend(true, default), "待机超过 1.5 秒即使新帧到达仍手动回中");

        var live = Calibrated();
        live.Accept(Motion(3.57, 0, 0), wasLive: true);
        Require(live.UpdateInput(At(3.571), true, false, default) && live.Recenter &&
            !live.MaySend(true, default), "输出中 250 毫秒先恢复到新帧也必须手动回中");
        proof.Add("断流对比：输出中 250 毫秒即要求手动回中；待机短暂停发，回正、松开按钮和扳机可续用；超过 1.5 秒需手动回中。");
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
    private static void Render(FrameworkElement view, string folder, string name)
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
    }

    private static void Require(bool condition, string label)
    {
        if (!condition) throw new InvalidOperationException("未通过：" + label);
    }
}
