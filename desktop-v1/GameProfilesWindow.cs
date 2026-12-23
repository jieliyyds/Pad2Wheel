using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using Microsoft.Win32;

namespace G7Pro;

internal sealed partial class MainWindow
{
    private void AddGame() => EditGame(null);

    private void EditGame(GameProfile current)
    {
        if (current is not null && (isolationBusy || engine.Busy))
        {
            Banner("请先停止体感服务，再修改游戏配置。");
            return;
        }
        var dialog = GameEditor(current);
        dialog.ShowDialog();
    }

    internal Window GameEditor(GameProfile current)
    {
        bool creating = current is null;
        Window dialog = Dialog(creating ? "添加新游戏" : "修改名称与程序", 628, 575);
        Canvas body = (Canvas)dialog.Content;
        var saved = creating ? null : isolation.Saved(current.Id);
        string originalExecutable = saved?.File ?? current?.Executable;
        string executable = originalExecutable;
        string lastSuggested = "";

        Add(body, Text("PC 发行平台", 15, strong:true),24,73,122);
        var platforms=new ComboBox { ItemsSource=new[]{GamePlatform.Steam,GamePlatform.Xbox,GamePlatform.Epic,GamePlatform.Other},
            SelectedItem=current?.Platform is GamePlatform value && value!=GamePlatform.Unknown ? (object)value : null, TabIndex=0 };
        Identify(platforms,"custom-game-platform");
        Add(body,platforms,152,69,450,35);
        Add(body, Text("正在运行的窗口", 14, strong: true), 24, 129, 122);
        var running = new ListBox { DisplayMemberPath = nameof(GameExecutable.RunningProgram.Label), FontSize = 14,
            Background = colors.Recess, Foreground = colors.Ink, BorderBrush = colors.Edge };
        ScrollViewer.SetHorizontalScrollBarVisibility(running, ScrollBarVisibility.Disabled);
        AutomationProperties.SetName(running, "正在运行的程序");
        var itemStyle = new Style(typeof(ListBoxItem));
        itemStyle.Setters.Add(new Setter(ToolTipProperty, new Binding(nameof(GameExecutable.RunningProgram.File))));
        itemStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(8, 5, 8, 5)));
        running.ItemContainerStyle = itemStyle;
        Add(body, running, 152, 124, 346, 103);
        running.TabIndex = 0;

        Add(body, Text("游戏主程序", 15, strong: true), 24, 246, 121);
        var path = Text(executable ?? "请选择游戏的 .exe 文件", 13, colors.Muted);
        path.TextWrapping = TextWrapping.NoWrap;
        path.ToolTip = executable;
        Add(body, path, 152, 246, 346, 24);
        var hint = Text("先打开游戏再从列表选择，或直接浏览游戏安装目录。", 12, colors.Muted);
        Add(body, hint, 152, 280, 446, 38);

        Add(body, Text("游戏名称", 15, strong: true), 24, 327, 121);
        var name = Input(current?.Name ?? "", "游戏名称", 48);
        name.TabIndex = 3;
        Add(body, name, 152, 322, 450, 33);
        Add(body, Text("程序文件名", 15, strong: true), 24, 371, 121);
        var process = Input(current?.Process ?? "", "程序文件名", 255);
        process.TabIndex = 4;
        Add(body, process, 152, 366, 450, 33);
        var preset = new ComboBox
        {
            ItemsSource = creating ? new[] { "竞速街机 · 540°", "拟真卡车 · 900°", "空白自定义", "FH5 · PC 参考 · 540°", "BeamNG.drive · PC 参考 · 900°" }
                : new[] { "通用 · 保留手感", "FH5 · PC 参考 · 保留手感", "BeamNG.drive · PC 参考 · 保留手感" },
            SelectedIndex = current?.Guide switch { "fh5"=>1, "beam"=>2, _=>0 },
            TabIndex = 5
        };
        Add(body, Text(creating ? "软件预设" : "绑定向导", 15, strong:true),24,414,121);
        Add(body, preset, 152,407,450,37);
        var allowed = new CheckBox { Content = "加入白名单自动切换", IsChecked = current?.Allowed == true,
            Foreground = colors.Ink, TabIndex = 8 };
        Add(body, allowed, 152, 457, 450, 28);

        var errorText = Text("", 12, colors.Bad);
        Add(body, errorText, 24, 487, 578, 33);
        var cancel = Action("取消", dialog.Close);
        cancel.TabIndex = 9;
        Add(body, cancel, 386, 522, 92, 36);
        var save = Action(creating ? "添加游戏" : "保存修改", () =>
        {
            try
            {
                string processName = process.Text.Trim();
                if(platforms.SelectedItem is not GamePlatform selectedPlatform)throw new InvalidOperationException("请先选择游戏平台。");
                if (!GameExecutable.ValidFileName(processName) && (creating || processName.Length > 0 || allowed.IsChecked == true))
                    throw new InvalidOperationException("请选择游戏主程序，或填写正确的 .exe 文件名。");
                int template = preset.SelectedIndex;
                string guide = (creating ? template - 2 : template) switch { 1 => "fh5", 2 => "beam", _ => null };
                var next = current ?? new GameProfile(Guid.NewGuid().ToString("N"), "", "", false,
                    template is 0 or 3 ? 540 : 900, template == 2 ? 0 : 1.5, "linear", false, 0, false);
                next = next with { Name = name.Text.Trim(), Process = processName, Allowed = allowed.IsChecked == true };
                string file = GameExecutable.IsMatch(next, executable) ? executable : null;
                if (!creating && saved.Configured && (!string.Equals(file, originalExecutable, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(processName, current.Process, StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidOperationException("请先回到游戏页关闭这款游戏的防抢，再换程序。新路径会自动带到防抢开关。");
                if (guide != null && allowed.IsChecked == true && file == null)
                    throw new InvalidOperationException("请先选定实际游戏程序，再为参考预设开启白名单。");
                next = next with { Executable = file, Guide = guide, Platform=selectedPlatform, SteamInputOff=next.Platform==selectedPlatform && next.SteamInputOff };
                if (current != null && (!string.Equals(current.Process,processName,StringComparison.OrdinalIgnoreCase) || current.Guide != guide))
                    next = next with { CheckedActions = null };
                store.Save(next);
                Route();
                dialog.Close();
                Navigate(next.Id);
            }
            catch (Exception error) { errorText.Text = ConfigError(error); }
        }, true);
        save.IsEnabled = !creating && platforms.SelectedItem is GamePlatform;
        save.IsDefault = true;
        save.TabIndex = 10;
        Add(body, save, 488, 522, 114, 36);
        Button refresh = null;
        refresh = Action("刷新列表", () => _ = LoadRunning());
        refresh.TabIndex = 1;
        Add(body, refresh, 508, 124, 94, 34);
        var browse = Action("浏览文件…", Browse, tip: "选游戏程序或桌面快捷方式");
        browse.TabIndex = 2;
        Add(body, browse, 508, 239, 94, 35);

        async Task LoadRunning()
        {
            refresh.IsEnabled = running.IsEnabled = false;
            try
            {
                var items = await Task.Run(GameExecutable.VisiblePrograms);
                if (!dialog.IsVisible) return;
                running.ItemsSource = items;
                running.IsEnabled = items.Length > 0;
                UpdateProgramHint();
            }
            catch (Exception error) { if (dialog.IsVisible) errorText.Text = ConfigError(error); }
            finally { refresh.IsEnabled = true; }
        }

        void Choose(string file, string title = null)
        {
            try
            {
                string fullPath = GameExecutable.SelectFileOrShortcut(file);
                string suggestion = SuggestedName(title ?? Path.GetFileNameWithoutExtension(fullPath));
                if (string.IsNullOrWhiteSpace(name.Text) || (creating && name.Text == lastSuggested))
                    name.Text = suggestion;
                lastSuggested = suggestion;
                executable = fullPath;
                process.Text = Path.GetFileName(fullPath);
                UpdateProgramHint();
                errorText.Text = "";
            }
            catch (Exception error) { errorText.Text = ConfigError(error); }
        }

        void Browse()
        {
            var picker = new OpenFileDialog { Title = "选择游戏程序或桌面快捷方式",
                Filter = "游戏程序或快捷方式 (*.exe;*.lnk)|*.exe;*.lnk|所有文件 (*.*)|*.*",
                InitialDirectory = executable is not null ? Path.GetDirectoryName(executable) : "",
                CheckFileExists = true, DereferenceLinks = false };
            if (picker.ShowDialog(dialog) == true)
            {
                running.SelectedIndex = -1;
                Choose(picker.FileName);
            }
        }
        running.SelectionChanged += (_, _) =>
        {
            if (running.SelectedItem is GameExecutable.RunningProgram program) Choose(program.File, program.Name);
        };
        process.TextChanged += (_, _) => UpdateProgramHint();
        platforms.SelectionChanged += (_,_) => UpdateProgramHint();

        void UpdateProgramHint()
        {
            string value = process.Text.Trim();
            bool hasPath = executable is not null &&
                string.Equals(value, Path.GetFileName(executable), StringComparison.OrdinalIgnoreCase);
            path.Text = hasPath ? executable : value.Length == 0 ? "请选择游戏的 .exe 文件" : "当前仅填写程序文件名";
            path.ToolTip = hasPath ? executable : null;
            hint.Text = value.Contains("launcher", StringComparison.OrdinalIgnoreCase) ?
                "如果这是启动器，可进游戏后从正在运行的窗口重选游戏本体。" :
                "从列表选择游戏窗口，也可以浏览游戏程序或桌面快捷方式。";
            save.IsEnabled = platforms.SelectedItem is GamePlatform && (!creating || GameExecutable.ValidFileName(value));
        }

        dialog.Loaded += async (_, _) =>
        {
            await LoadRunning();
            if (dialog.IsVisible && !dialog.IsKeyboardFocusWithin)
            {
                if (running.IsEnabled) running.Focus();
                else browse.Focus();
            }
        };
        return dialog;
    }

    private static string SuggestedName(string name)
    {
        name = name.Trim();
        int length = Math.Min(name.Length, 48);
        if (length > 0 && char.IsHighSurrogate(name[length - 1])) length--;
        return name[..length];
    }

    private void ConfirmRemoveGame(string id)
    {
        if (isolationBusy || engine.Busy) { Banner("请先停止体感服务，再删除游戏配置。"); return; }
        RemoveGameDialog(Find(id)).ShowDialog();
    }

    internal Window RemoveGameDialog(GameProfile game)
    {
        Window dialog = Dialog("删除游戏配置", 522, 249);
        var body = (Canvas)dialog.Content;
        Add(body, Text($"从 Pad2Wheel 移除「{game.Name}」和对应的防抢规则。软件会留一份配置备份。", 15),
            24, 75, 474, 65);
        var errorText = Text("", 13, colors.Bad);
        Add(body, errorText, 24, 141, 474, 47);
        var cancel = Action("取消", dialog.Close);
        cancel.IsDefault = true;
        Add(body, cancel, 272, 191, 100, 38);
        var remove = Action("删除配置", () =>
        {
            try
            {
                WithIsolationLock(() =>
                {
                    store.RemoveCustom(game, () =>
                    {
                        if (isolation.SavedFor(game.Id))
                            isolation.Change(game, null, false, requireStopped: ServiceAccess.RequireStopped);
                    });
                    return "";
                });
                selected = store.Settings.Selected;
                Route();
                dialog.Close();
                Navigate("home");
            }
            catch (Exception error) { errorText.Text = ConfigError(error); }
        });
        remove.Foreground = colors.Bad;
        Add(body, remove, 384, 191, 114, 38);
        dialog.Loaded += (_, _) => cancel.Focus();
        return dialog;
    }
}
