using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace G7Pro;

internal sealed partial class MainWindow
{
    private readonly InputIsolation isolation;
    private bool isolationBusy;
    private const string ExternalIsolationHelp =
        "HidHide 当前使用外部设置。请在原设置工具查看或关闭规则，Pad2Wheel 的开关只控制从本软件开启的防抢。";

    private void SetupActions(Canvas binding, GameProfile game)
    {
        if (game.Id is "fh4" or "ets2")
        {
            Add(binding, Text("游戏配置", 22, strong: true), 24, 16, 460);
            Add(binding, Action("一键导入配置", () => OpenGameConfig(game, false), true), 24, 51, 231, 38);
            Add(binding, Action("一键还原备份", () => OpenGameConfig(game, true)), 270, 51, 233, 38);
            Add(binding, Text("沿用原版手柄键位，首次修改会备份原配置。", 13, colors.Muted), 24, 99, 480, 26);
        }
        else
        {
            Add(binding, Text("游戏配置", 22, strong: true), 24, 16, 460);
            Add(binding, Text("在游戏里选择虚拟方向盘，并按下表手动绑定。", 13, colors.Muted), 24, 62, 468, 48);
        }

        Add(binding, new Border { Background = colors.Edge }, 24, 132, 479, 1);
        Add(binding, Text("防止手柄抢输入", 17, strong: true), 24, 148, 263);
        var state = IsolationState(game.Id, out string error);
        var summary = Text(error ?? (state.Paused && state.Configured ? "已配置 · 总闸已暂停" :
            state.Configured ? "已配置" : "关闭 · 按需开启"), 12, error is null ? colors.Muted : colors.Warm);
        Add(binding, summary, 24, 173, 380, 32);
        string executable = state.File ?? game.Executable;
        var path = Text(executable is null ? "未选择主程序" : "已记住主程序：" + Path.GetFileName(executable), 13, colors.Muted);
        path.TextWrapping = TextWrapping.NoWrap;
        path.ToolTip = executable;
        Add(binding, path, 24, 212, 246, 25);
        bool external = false;
        var toggle = Action(state.Configured ? "关闭" : "开启", () =>
        {
            if (external) Banner(ExternalIsolationHelp);
            else ChangeIsolation(game.Id, false);
        }, state.Configured, tip: state.Configured ? "关闭这款游戏的防抢输入" : "开启这款游戏的防抢输入");
        toggle.IsEnabled = error is null && game.Process.Length > 0;
        if (!toggle.IsEnabled) toggle.ToolTip = error ?? "请先为这款游戏选择主程序。";
        ToolTipService.SetShowOnDisabled(toggle, true);
        Add(binding, toggle, 423, 145, 80, 38);
        if (!verifying && error is null) binding.Loaded += async (_, _) =>
        {
            try
            {
                external = await Task.Run(isolation.HasExternalRules);
                if (external)
                {
                    summary.Text = "HidHide 外部规则开启 · 请到原设置工具管理";
                    summary.ToolTip = ExternalIsolationHelp;
                    summary.Foreground = colors.Warm;
                    toggle.Content = "说明";
                    toggle.ToolTip = ExternalIsolationHelp;
                    AutomationProperties.SetName(toggle, "查看外部防抢规则说明");
                    toggle.IsEnabled = true;
                }
            }
            catch (Exception failure)
            {
                summary.Text = ConfigError(failure);
                summary.ToolTip = summary.Text;
                summary.Foreground = colors.Warm;
            }
            try
            {
                if (executable is null && await Task.Run(() => GameExecutable.Discover(game)) is { } found)
                {
                    path.Text = Path.GetFileName(found) + " · 自动找到";
                    path.ToolTip = found;
                }
            }
            catch (Exception failure) { path.ToolTip = ConfigError(failure); }
        };
        var choose = Action(executable is null ? "选择程序" : "重选程序", () =>
        {
            if (Profiles.IsCustom(game.Id) && !isolation.SavedFor(game.Id))
            {
                if (isolationBusy || engine.Busy) { Banner("请先停止体感服务，再选择主程序。"); return; }
                EditGame(Find(game.Id));
            }
            else ChangeIsolation(game.Id, true);
        });
        choose.IsEnabled = error is null;
        Add(binding, choose, 271, 206, 91, 31);
        Add(binding, Action("HidHide 官方页面", () =>
            Process.Start(new ProcessStartInfo(InputIsolation.DownloadPage) { UseShellExecute = true })), 370, 206, 133, 31);
        Add(binding, new Border { Background = colors.Edge }, 24, 242, 479, 1);
    }

    private InputIsolation.SwitchState IsolationState(string gameId, out string error)
    {
        try
        {
            error = null;
            return isolation.Saved(gameId);
        }
        catch (Exception failure)
        {
            error = ConfigError(failure);
            return new(false, false, null, false);
        }
    }

    private void AddIsolationMaster(Canvas host)
    {
        var state = IsolationState(null, out string error);
        Add(host, Text("防抢总闸", 14, strong: true), 20, 179, 170);
        var summary = Text(error is not null ? "防抢备份需要检查" : !state.HasGames ? "Pad2Wheel 尚未管理防抢" :
            state.Paused ? "已暂停 · 保留游戏名单" : "生效中", 12, error is null ? colors.Muted : colors.Warm);
        Add(host, summary, 20, 205, 206, 34);
        bool external = false;
        var toggle = Action(state.Paused ? "恢复" : "暂停", () =>
        {
            if (external) Banner(ExternalIsolationHelp);
            else ToggleIsolationMaster();
        }, tip: state.HasGames ? "暂停或恢复 Pad2Wheel 管理的游戏防抢" : "可在游戏页面开启 Pad2Wheel 防抢。");
        toggle.IsEnabled = state.HasGames && error is null;
        if (error is not null) toggle.ToolTip = error;
        ToolTipService.SetShowOnDisabled(toggle, true);
        Add(host, toggle, 219, 180, 72, 32);
        if (!verifying && error is null && !state.HasGames) host.Loaded += async (_, _) =>
        {
            try
            {
                external = await Task.Run(isolation.HasExternalRules);
                if (!external) return;
                summary.Text = "HidHide 外部规则开启";
                summary.Foreground = colors.Warm;
                toggle.Content = "说明";
                toggle.ToolTip = ExternalIsolationHelp;
                AutomationProperties.SetName(toggle, "查看外部防抢规则说明");
                toggle.IsEnabled = true;
            }
            catch (Exception failure)
            {
                summary.ToolTip = ConfigError(failure);
                toggle.ToolTip = summary.ToolTip;
            }
        };
    }

    private async void ToggleIsolationMaster()
    {
        await RunIsolation(async () =>
        {
            return await Task.Run(() => WithIsolationLock(() =>
                isolation.Pause(!isolation.Saved(null).Paused, requireStopped: ServiceAccess.RequireStopped)));
        });
    }

    private async void ChangeIsolation(string id, bool reselect)
    {
        await RunIsolation(async () =>
        {
            var game = Find(id);
            var saved = isolation.Saved(id);
            if (GameConfig.Running(game.Process)) return "请退出这款游戏，再切换防抢输入或选择程序。";
            string file = saved.File ?? game.Executable;
            if (!reselect && saved.Configured)
            {
                if (GameExecutable.IsMatch(game, file)) SaveExecutable(id, file);
                return await Task.Run(() => WithIsolationLock(() =>
                    isolation.Change(game, null, false, requireStopped: ServiceAccess.RequireStopped)));
            }

            if (!reselect && (!GameExecutable.IsMatch(game, file) || !File.Exists(file)))
                file = await Task.Run(() => GameExecutable.Discover(game));
            if (reselect || file is null)
            {
                var picker = new OpenFileDialog
                {
                    FileName = game.Process, Filter = $"游戏主程序|{game.Process}", CheckFileExists = true,
                    InitialDirectory = GameExecutable.IsMatch(game, file) ? Path.GetDirectoryName(file) : ""
                };
                if (picker.ShowDialog(this) != true) return null;
                file = picker.FileName;
            }
            if (!GameExecutable.IsMatch(game, file))
                return "请选择这款游戏的主程序 " + game.Process + "。";
            if (reselect && !saved.Configured)
            {
                SaveExecutable(id, file);
                return "已记住这款游戏的主程序。";
            }
            string result = await Task.Run(() => WithIsolationLock(() =>
                isolation.Change(game, file, true, requireStopped: ServiceAccess.RequireStopped)));
            try { SaveExecutable(id, file); }
            catch (Exception failure) { result += "\n防抢名单已记住路径。另存到游戏配置时遇到问题：" + ConfigError(failure); }
            return result;
        });
    }

    private static string WithIsolationLock(Func<string> change)
    {
        // Same lock as the virtual wheel and service shutdown, including other app instances.
        using var lockout = new Mutex(false, @"Global\OpenBot.G7ProWheelM1.Control");
        if (!TryTake(lockout))
            throw new InvalidOperationException("请停止正在运行的方向盘或等待防抢操作完成，再切换。");
        try { return change(); }
        finally { lockout.ReleaseMutex(); }
    }

    private void SaveExecutable(string id, string file)
    {
        var game = Find(id);
        if (game.Executable != file)
        {
            store.Save(game with { Executable = file });
            Route();
        }
    }

    private async Task RunIsolation(Func<Task<string>> change)
    {
        if (isolationBusy) return;
        if (engine.Busy) { Banner("请先停止体感服务，再切换防抢输入。"); return; }
        isolationBusy = true;
        string message;
        try { message = await change(); }
        catch (Exception error) { message = ConfigError(error); }
        finally { isolationBusy = false; }
        if (closing || message is null) return;
        Rebuild();
        Banner(message);
    }

    private async void OpenGameConfig(GameProfile game, bool restore)
    {
        try
        {
            if (GameConfig.Running(game.Process)) { Banner("请完全退出游戏，再导入或还原配置。"); return; }
            var matches = await Task.Run(() => GameConfig.Discover(game));
            if (closing) return;
            var dialog = Dialog(restore ? "还原游戏配置" : "导入游戏配置", 660, 365);
            var body = (Canvas)dialog.Content;
            Add(body, Text(restore ? "选择要还原的游戏存档。原始备份会继续保留。" : "选择要更新的游戏存档。首次修改会保存原配置。", 15),
                24, 66, 604, 35);
            var options = new ListBox { DisplayMemberPath = nameof(ConfigChoice.Label), FontSize = 14, ItemsSource = matches.Select(ConfigChoice.From).ToList() };
            ScrollViewer.SetHorizontalScrollBarVisibility(options, ScrollBarVisibility.Auto);
            Add(body, options, 24, 110, 612, 137);
            if (matches.Length == 1) options.SelectedIndex = 0;
            var note = Text(matches.Length == 0 ? "未自动找到文件，可以手动选择。" : "", 13, colors.Muted);
            Add(body, note, 24, 254, 612, 49);
            Button apply = Action(restore ? "还原选中配置" : "导入到选中配置", async () =>
            {
                if (options.SelectedItem is not ConfigChoice entry) return;
                dialog.IsEnabled = false;
                try
                {
                    bool changed = await Task.Run(() => GameConfig.Change(game, entry.Path, restore));
                    dialog.Close();
                    string help = restore ? "原始备份已还原。" : game.Id == "fh4"
                        ? "打开游戏里的「设置 → 控制 → 方向盘」，选「自定义方向盘配置文件 1」，按 Esc 返回驾驶。请勿在这页按 X 重新保存。"
                        : "进游戏检查油门和刹车。松开时黄条应为空，踩满时应全亮。若方向反了，切换对应轴的「正常 / 反向」。";
                    Banner((!changed ? "配置已是所选状态。\n" : "") + help);
                }
                catch (Exception error) { note.Text = ConfigError(error); dialog.IsEnabled = true; }
            }, true);
            apply.IsEnabled = options.SelectedItem is not null;
            options.SelectionChanged += (_, _) => apply.IsEnabled = options.SelectedItem is not null;
            Add(body, Action("手动选择文件", () =>
            {
                string fileName = GameConfig.FileName(game);
                var picker = new OpenFileDialog { FileName = fileName, Filter = $"游戏配置|{fileName}", CheckFileExists = true };
                if (picker.ShowDialog(dialog) != true) return;
                var choices = ((IEnumerable<ConfigChoice>)options.ItemsSource).ToList();
                var selectedFile = choices.FirstOrDefault(c => c.Path.Equals(picker.FileName, StringComparison.OrdinalIgnoreCase));
                if (selectedFile is null) { selectedFile = ConfigChoice.From(picker.FileName); choices.Add(selectedFile); }
                options.ItemsSource = choices;
                options.SelectedItem = selectedFile;
                note.Text = "";
            }), 24, 307, 143, 38);
            Add(body, apply, 471, 307, 165, 38);
            dialog.ShowDialog();
        }
        catch (Exception error) { Banner(ConfigError(error)); }
    }

    private sealed record ConfigChoice(string Path, string Label)
    {
        internal static ConfigChoice From(string path) => new(path,
            $"{File.GetLastWriteTime(path):yyyy-MM-dd HH:mm}  {path}" + (GameConfig.HasBackup(path) ? "  · 有备份" : ""));
    }

    private static string ConfigError(Exception error) => error switch
    {
        InvalidOperationException => error.Message,
        UnauthorizedAccessException => "Windows 拒绝访问这个文件，请检查文件权限。",
        IOException => "文件正在被占用或无法保存。请确认游戏和相关设置窗口已关闭。",
        System.Xml.XmlException or System.Text.DecoderFallbackException => "配置文件格式不受支持，原文件已保留。",
        _ => Engine.Friendly(error)
    };

    private void FitWorkingArea()
    {
        if (hook is null || WindowState != WindowState.Normal) return;
        if (!TryMonitor(hook.Handle, out var info)) return;
        var dpi = VisualTreeHelper.GetDpi(this);
        double width = (info.Work.Right - info.Work.Left) / dpi.DpiScaleX;
        double height = (info.Work.Bottom - info.Work.Top) / dpi.DpiScaleY;
        MinWidth = Math.Min(900, width);
        MinHeight = Math.Min(570, height);
        Width = Math.Clamp(Width, MinWidth, width);
        Height = Math.Clamp(Height, MinHeight, height);
    }

    // WindowChrome clips drawing to the monitor work area when maximized.
    // Give WPF that same area for layout so controls above the taskbar remain reachable.
    private bool SetMaximizedBounds(IntPtr window, IntPtr layout)
    {
        if (layout == IntPtr.Zero || !TryMonitor(window, out var info)) return false;
        var sizes = Marshal.PtrToStructure<MinMaxInfo>(layout);
        var dpi = VisualTreeHelper.GetDpi(this);
        sizes.MaxPosition = new PixelPoint(info.Work.Left - info.Monitor.Left, info.Work.Top - info.Monitor.Top);
        sizes.MaxSize = new PixelPoint(info.Work.Right - info.Work.Left, info.Work.Bottom - info.Work.Top);
        sizes.MinTrack = new PixelPoint(
            (int)Math.Ceiling(MinWidth * dpi.DpiScaleX), (int)Math.Ceiling(MinHeight * dpi.DpiScaleY));
        Marshal.StructureToPtr(sizes, layout, false);
        return true;
    }

    private static bool TryMonitor(IntPtr window, out MonitorInfo info)
    {
        IntPtr monitor = MonitorFromWindow(window, 2);
        info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        return monitor != IntPtr.Zero && GetMonitorInfo(monitor, ref info);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PixelPoint(int x, int y) { internal int X = x, Y = y; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo { internal PixelPoint Reserved, MaxSize, MaxPosition, MinTrack, MaxTrack; }
    [StructLayout(LayoutKind.Sequential)]
    private struct PixelRect { internal int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo { internal int Size; internal PixelRect Monitor, Work; internal uint Flags; }
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
}

