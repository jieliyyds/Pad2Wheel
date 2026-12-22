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
            Add(binding, Action("写入游戏配置…", () => OpenGameConfig(game), true), 24, 51, 231, 38);
            Add(binding, Text("保留本地快照 · 本版不覆盖式还原", 12, colors.Muted), 272, 62, 229, 25);
            Add(binding, Text("先预览，确认后才写入；只修改勾选的方向盘轴。", 13, colors.Muted), 24, 99, 480, 26);
        }
        else
        {
            Add(binding, Text("游戏配置", 22, strong: true), 24, 16, 460);
            Add(binding, Text(game.Guide switch
            {
                "fh5" => "FH5 · PC 参考，未实测。设置 → 控制，创建自定义方向盘配置。选中 vJoy 后逐轴绑定，补齐必填项再保存。不会写游戏文件。",
                "beam" => "BeamNG.drive · PC 参考，未实测。Options → Controls，按转向、油门、刹车逐项添加绑定，核对正反向。不会改写 .diff 文件。",
                _ => "在游戏里选择虚拟方向盘，并按下表手动绑定。"
            }, 14, colors.Muted), 24, 56, 468, 74);
        }

        Add(binding, new Border { Background = colors.Edge }, 24, 132, 479, 1);
        Add(binding, Text("防抢 · 仅 G7 Pro 2.4G", 17, strong: true), 24, 148, 263);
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
                    summary.Text = "HidHide 已有外部设置 · 请到原设置工具管理";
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
        Add(host, Text("防抢总闸", 14, strong: true), 20, 12, 170);
        var summary = Text(error is not null ? "防抢备份需要检查" : !state.HasGames ? "Pad2Wheel 尚未管理防抢" :
            state.Paused ? "已暂停 · 保留游戏名单" : "生效中", 12, error is null ? colors.Muted : colors.Warm);
        Add(host, summary, 20, 42, 206, 42);
        bool external = false;
        var toggle = Action(state.Paused ? "恢复" : "暂停", () =>
        {
            if (external) Banner(ExternalIsolationHelp);
            else ToggleIsolationMaster();
        }, tip: state.HasGames ? "暂停或恢复 Pad2Wheel 管理的游戏防抢" : "可在游戏页面开启 Pad2Wheel 防抢。");
        toggle.IsEnabled = state.HasGames && error is null;
        if (error is not null) toggle.ToolTip = error;
        ToolTipService.SetShowOnDisabled(toggle, true);
        Add(host, toggle, 219, 15, 85, 35);
        if (!verifying && error is null && !state.HasGames) host.Loaded += async (_, _) =>
        {
            try
            {
                external = await Task.Run(isolation.HasExternalRules);
                if (!external) return;
                summary.Text = "HidHide 已有外部设置";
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
            if (GameCatalog.ProcessNames(game).Any(GameConfig.Running)) return "请退出这款游戏，再切换防抢输入或选择程序。";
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
                    FileName = game.Process, Filter = $"游戏主程序|{string.Join(";",GameCatalog.ProcessNames(game))}", CheckFileExists = true,
                    InitialDirectory = GameExecutable.IsMatch(game, file) ? Path.GetDirectoryName(file) : ""
                };
                if (picker.ShowDialog(this) != true) return null;
                file = picker.FileName;
            }
            if (!GameExecutable.IsMatch(game, file))
                return "请选择这款游戏的主程序 " + GameCatalog.Names(game) + "。";
            if (reselect && !saved.Configured)
            {
                SaveExecutable(id, file);
                return "已记住这款游戏的主程序。";
            }
            if (await Task.Run(isolation.HasExternalRules)) return ExternalIsolationHelp;
            var devices = saved.Paused ? null : await Task.Run(isolation.InspectReceiver);
            string target = devices == null ? "总闸已暂停，仅更新名单。恢复后才会对已登记的接收器生效。" :
                "与防抢名单内其他游戏共用同一只接收器。以下是设备节点：\n" + string.Join("\n",devices);
            if (MessageBox.Show(this, file + "\n\n" + target, "确认游戏与 G7 Pro 2.4G 防抢范围",
                MessageBoxButton.OKCancel, MessageBoxImage.Information, MessageBoxResult.Cancel) != MessageBoxResult.OK) return null;
            string result = await Task.Run(() => WithIsolationLock(() =>
            {
                if (devices != null && !HideRules.SetEquals(devices,isolation.InspectReceiver()))
                    throw new InvalidOperationException("接收器已变化，请重新核对。");
                return isolation.Change(game, file, true, devices, requireStopped: ServiceAccess.RequireStopped);
            }));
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

    private async void OpenGameConfig(GameProfile game)
    {
        try
        {
            if (engine.Busy) { Banner("请先安全停止，再核对游戏文件。"); return; }
            if (GameConfig.Running(game.Process)) { Banner("请完全退出游戏，再导入配置。"); return; }
            var matches = await Task.Run(() => GameConfig.Discover(game));
            if (closing) return;
            var dialog = Dialog("导入方向盘轴", 660, 365);
            var body = (Canvas)dialog.Content;
            Add(body, Text("请核对账号与存档路径。下一步先预览，确认前不会写入。", 15),
                24, 66, 604, 35);
            var options = new ListBox { DisplayMemberPath = nameof(ConfigChoice.Label), FontSize = 14, ItemsSource = matches.Select(ConfigChoice.From).ToList() };
            ScrollViewer.SetHorizontalScrollBarVisibility(options, ScrollBarVisibility.Auto);
            Add(body, options, 24, 110, 612, 137);

            var note = Text(game.Id == "fh4" && matches.Length == 0
                ? "未找到方向盘配置。可手动选择；Xbox 商店版暂未真机验证，仅接受兼容 XML，不使用 LastUsedProfile 或 WGS。"
                : matches.Length == 0 ? "未自动找到文件，可以手动选择。" : "", 13, colors.Muted);
            Add(body, note, 24, 254, 612, 49);
            var apply = Action("下一步 · 预览", () =>
            {
                if (options.SelectedItem is not ConfigChoice entry) return;
                try
                {
                    if (!ReviewChange(dialog,game,entry.Path)) return;
                    dialog.Close();
                    Banner("已保存并复核勾选的轴。请进游戏确认方向与油刹。本地快照已保留。");
                }
                catch (Exception error) { note.Text = ConfigError(error); }
            }, true);
            apply.IsEnabled = options.SelectedItem is not null;
            options.SelectionChanged += (_, _) => apply.IsEnabled = options.SelectedItem is not null;
            Add(body, Action("手动选择文件", () =>
            {
                string fileName = GameConfig.FileName(game);
                var picker = new OpenFileDialog { FileName = fileName, Filter = GameConfig.FilePickerFilter(game), CheckFileExists = true };
                if (picker.ShowDialog(dialog) != true) return;
                if (!GameConfig.IsConfigurationFile(game,picker.FileName))
                {
                    note.Text = "请选择可识别的方向盘配置文件；不写入 WGS 存档或 LastUsedProfile。";
                    return;
                }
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
            $"{(GameConfig.IsStoreProfile(path) ? "Xbox 商店版 · 待真机验证  " : "")}{File.GetLastWriteTime(path):yyyy-MM-dd HH:mm}  {path}");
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

