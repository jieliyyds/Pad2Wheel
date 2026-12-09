using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace G7Pro;

internal sealed partial class MainWindow
{
    private InputIsolation isolation;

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
        Add(binding, Text("防止手柄抢输入", 17, strong: true), 24, 148, 277);
        Add(binding, Text(isolation.SavedFor(game.Id) ? "已保存开启状态" : game.Id == "fh4" ? "已有实机验证" : "默认关闭，按需开启",
            12, colors.Muted), 24, 177, 260, 26);
        Add(binding, Action("查看 / 切换", () => OpenIsolation(game)), 326, 145, 177, 38);
        Add(binding, new Border { Background = colors.Edge }, 24, 210, 479, 1);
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

    private async void OpenIsolation(GameProfile game)
    {
        string status;
        try { status = await Task.Run(() => isolation.Status(game.Id)); }
        catch (Exception error) { status = ConfigError(error); }
        if (closing) return;
        var dialog = Dialog("防止手柄抢输入", 618, 322);
        var body = (Canvas)dialog.Content;
        Add(body, Text(game.Name, 18, strong: true), 24, 65, 558, 28);
        Add(body, Text(status, 14, colors.Accent), 24, 98, 563, 52);
        Add(body, Text("开启后，仅这款游戏看不到原手柄。切换前请退出游戏并停止体感。切换后请拔插原 USB 口。", 14, colors.Muted),
            24, 156, 563, 52);
        if (game.Id != "fh4")
            Add(body, Text("这款游戏的防抢输入还待实机验证。", 13, colors.Warm), 24, 212, 563, 25);
        async Task Change(bool enable)
        {
            if (engine.Busy) { Banner("请先停止体感服务，再切换防抢输入。"); return; }
            string executable = null;
            if (enable)
            {
                if (game.Process.Length == 0) { Banner("请先填写游戏的主程序文件名。"); return; }
                var picker = new OpenFileDialog { FileName = game.Process, Filter = $"游戏主程序|{game.Process}", CheckFileExists = true };
                if (picker.ShowDialog(dialog) != true) return;
                executable = picker.FileName;
            }
            dialog.IsEnabled = false;
            try
            {
                string result = await Task.Run(() => isolation.Change(game, executable, enable));
                dialog.Close();
                Rebuild();
                Banner(result);
            }
            catch (Exception error) { dialog.IsEnabled = true; Banner(ConfigError(error)); }
        }

        Add(body, Action("HidHide 官方页面", () => Process.Start(new ProcessStartInfo(InputIsolation.DownloadPage) { UseShellExecute = true })),
            24, 257, 156, 37);
        Add(body, Action("关闭并还原", async () => await Change(false)), 327, 257, 122, 37);
        Add(body, Action("选择程序并开启", async () => await Change(true), true), 460, 257, 132, 37);
        dialog.ShowDialog();
    }

    private static FrameworkElement FitPage(Canvas page) => new Grid
    {
        ClipToBounds = true,
        Background = page.Background,
        Children = { new Viewbox { Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, Child = page } }
    };

    private void FitWorkingArea()
    {
        if (hook is null || WindowState != WindowState.Normal) return;
        IntPtr monitor = MonitorFromWindow(hook.Handle, 2);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (monitor == IntPtr.Zero || !GetMonitorInfo(monitor, ref info)) return;
        var dpi = VisualTreeHelper.GetDpi(this);
        double width = (info.Work.Right - info.Work.Left) / dpi.DpiScaleX;
        double height = (info.Work.Bottom - info.Work.Top) / dpi.DpiScaleY;
        MinWidth = Math.Min(900, width);
        MinHeight = Math.Min(570, height);
        Width = Math.Clamp(Width, MinWidth, width);
        Height = Math.Clamp(Height, MinHeight, height);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PixelRect { internal int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo { internal int Size; internal PixelRect Monitor, Work; internal uint Flags; }
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
}

