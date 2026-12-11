using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;
using Microsoft.Win32;

namespace G7Pro;

internal sealed partial class MainWindow : Window
{
    private readonly Profiles store;
    private readonly Engine engine = new();
    private readonly DispatcherTimer timer;
    private Colorset colors;
    private Canvas canvas;
    private readonly bool verifying;
    private Grid shell;
    private Border titleBar, navigation;
    private Viewbox workspace;
    private string page = "home";
    private string selected;
    private bool closing, clearing;
    private HwndSource hook;
    private bool hotkeyRegistered;
    private TextBlock connected, outputState, liveNote, serviceNote, angle, inputRate, outputRate, throttle, brake;
    private TextBlock rangeInfo, deadzoneInfo, limitsInfo;
    private Button serviceButton;
    private Gauge gauge;
    private Plot trace;
    private Segments throttleBar, brakeBar;
    private bool showSample;
    private Telemetry sample;
    private string diagnostics = "待检查";
    private string hats = "待检查";
    private string racing = "待检查";
    private TextBlock diagnosticLabel, hatsLabel, racingLabel, matchLabel;
    private long drawnFrame, lastVisualTick;
    private const int HotkeyId = 0x1F61;
    private static readonly FontFamily Digits = new("Bahnschrift");

    private static readonly ControlTemplate ButtonFrame = (ControlTemplate)XamlReader.Parse("""
        <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" TargetType="Button">
          <Grid>
            <Path Name="Shape" Stretch="Fill" SnapsToDevicePixels="True" Fill="{TemplateBinding Background}"
                  Stroke="{TemplateBinding BorderBrush}" StrokeThickness="1" Data="M 0 0 H 92 L 100 22 V 100 H 0 Z"/>
            <ContentPresenter Margin="{TemplateBinding Padding}" HorizontalAlignment="{TemplateBinding HorizontalContentAlignment}" VerticalAlignment="Center"/>
          </Grid>
          <ControlTemplate.Triggers>
            <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Shape" Property="StrokeThickness" Value="2"/></Trigger>
            <Trigger Property="IsKeyboardFocused" Value="True"><Setter TargetName="Shape" Property="StrokeThickness" Value="2"/><Setter TargetName="Shape" Property="Stroke" Value="#5499CD"/></Trigger>
            <Trigger Property="IsEnabled" Value="False"><Setter Property="Opacity" Value="0.55"/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
        """);

    private static readonly ControlTemplate ChecklistFrame = (ControlTemplate)XamlReader.Parse("""
        <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" TargetType="CheckBox">
          <Grid Background="Transparent">
            <Border Name="Box" Width="17" Height="17" CornerRadius="2" HorizontalAlignment="Left"
                    Background="{TemplateBinding Background}" BorderBrush="{TemplateBinding BorderBrush}" BorderThickness="1"/>
            <Path Name="Tick" Visibility="Hidden" HorizontalAlignment="Left" Width="11" Height="10" Margin="3,0,0,0"
                  Stretch="Uniform" Stroke="White" StrokeThickness="2" Data="M 1 5 L 4 8 L 10 1"/>
          </Grid>
          <ControlTemplate.Triggers>
            <Trigger Property="IsChecked" Value="True">
              <Setter TargetName="Tick" Property="Visibility" Value="Visible"/>
              <Setter TargetName="Tick" Property="Stroke" Value="{Binding RelativeSource={RelativeSource TemplatedParent},Path=Foreground}"/>
              <Setter TargetName="Box" Property="BorderBrush" Value="{Binding RelativeSource={RelativeSource TemplatedParent},Path=Foreground}"/>
            </Trigger>
            <Trigger Property="IsKeyboardFocused" Value="True">
              <Setter TargetName="Box" Property="BorderBrush" Value="#5499CD"/>
              <Setter TargetName="Box" Property="BorderThickness" Value="2"/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
        """);
    internal MainWindow(Profiles profiles, bool forVerification = false)
    {
        verifying = forVerification;
        store = profiles;
        isolation = new InputIsolation(store.Root);
        selected = store.Games.FirstOrDefault(g => g.Id == store.Settings.Selected)?.Id ?? "fh4";
        Width = Math.Min(1600, SystemParameters.WorkArea.Width);
        Height = Math.Min(1000, SystemParameters.WorkArea.Height);
        MinWidth = Math.Min(900, SystemParameters.WorkArea.Width);
        MinHeight = Math.Min(570, SystemParameters.WorkArea.Height);
        Title = "G7 PRO 无线虚拟方向盘";
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.CanResize;
        WindowChrome.SetWindowChrome(this, new WindowChrome { CaptionHeight = 0, ResizeBorderThickness = new Thickness(6), GlassFrameThickness = new Thickness(0), CornerRadius = new CornerRadius(0) });
        FontFamily = new FontFamily("Microsoft YaHei UI");
        Icon = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/Assets/G7Pro.ico"));
        Rebuild();
        Route();
        timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(33) };
        timer.Tick += (_, _) => Refresh();
        if (!forVerification)
        {
            timer.Start();
            SourceInitialized += (_, _) =>
            {
                hook = (HwndSource)PresentationSource.FromVisual(this);
                hook.AddHook(WindowMessage);
                Register();
            };
            Loaded += (_, _) => FitWorkingArea();
            DpiChanged += (_, _) => Dispatcher.InvokeAsync(FitWorkingArea, DispatcherPriority.Loaded);
            Closing += InterceptClose;
            Closed += (_, _) =>
            {
                timer.Stop();
                if (hook is not null)
                {
                    UnregisterHotKey(hook.Handle, HotkeyId);
                    hook.RemoveHook(WindowMessage);
                }
            };
        }
    }

    internal (FrameworkElement TitleBar, FrameworkElement Navigation, TextBlock OutputState) VerifyShell =>
        (titleBar, navigation, outputState);

    internal FrameworkElement VerifyPage(string target, Telemetry picture)
    {
        showSample = true;
        sample = picture;
        page = target;
        Rebuild();
        if (trace is not null)
        {
            for (int i = 0; i < 149; i++)
                trace.Add(70 * Math.Sin(i / 16.0) + 32 * Math.Sin(i / 7.0), i % 5 == 0 ? 0.85 : 0.15);
        }
        Refresh();
        return canvas;
    }

    private GameProfile Current => store.Games.First(g => g.Id == selected);
    private Telemetry Snapshot => showSample ? sample : engine.State;

    private void Route() => engine.SetRouting(new(store.Games.ToArray(), store.Settings.AutoSwitch, selected));

    private void Rebuild()
    {
        colors = new Colorset(store.Settings.Light);
        Background = colors.Canvas;
        Foreground = colors.Ink;
        gauge = null;
        trace = null;
        matchLabel = null;
        drawnFrame = lastVisualTick = 0;
        canvas = new Canvas { Width = 1384, Height = 946, ClipToBounds = true };
        workspace = new Viewbox
        {
            Stretch = Stretch.Uniform,
            VerticalAlignment = VerticalAlignment.Top, Child = canvas
        };
        shell = new Grid { Background = colors.Canvas, ClipToBounds = true };
        shell.RowDefinitions.Add(new RowDefinition { Height = new GridLength(54) });
        shell.RowDefinitions.Add(new RowDefinition());
        shell.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(216) });
        shell.ColumnDefinitions.Add(new ColumnDefinition());
        titleBar = Header();
        navigation = Sidebar();
        Grid.SetColumnSpan(titleBar, 2);
        Grid.SetRow(navigation, 1);
        Grid.SetRow(workspace, 1);
        Grid.SetColumn(workspace, 1);
        shell.Children.Add(titleBar);
        shell.Children.Add(navigation);
        shell.Children.Add(workspace);
        Content = shell;
        if (page == "home") Home();
        else if (page == "settings") Settings();
        else
        {
            var game = store.Games.FirstOrDefault(profile => profile.Id == page);
            if (game is null) { page = "home"; Home(); }
            else Profile(game);
        }
        Refresh();
    }

    private Border Header()
    {
        var header = new DockPanel { Background = colors.Panel };
        header.MouseLeftButtonDown += (_, args) =>
        {
            if (args.ClickCount == 2) ToggleSize();
            else if (args.ButtonState == MouseButtonState.Pressed)
            {
                try { DragMove(); }
                catch (InvalidOperationException) { }
            }
        };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 14, 0) };
        DockPanel.SetDock(actions, Dock.Right);
        header.Children.Add(actions);
        connected = Text("", 13, colors.Muted);
        outputState = Text("", 13, colors.Muted);
        foreach (var status in new[] { connected, outputState })
        {
            status.VerticalAlignment = VerticalAlignment.Center;
            status.TextWrapping = TextWrapping.NoWrap;
            status.Width = status == connected ? 126 : 185;
            actions.Children.Add(status);
        }
        void AddControl(string label, string tip, Action run)
        {
            var button = Action(label, run, chrome: true, tip: tip);
            button.Width = 40;
            button.Height = 34;
            button.Margin = new Thickness(2, 0, 0, 0);
            actions.Children.Add(button);
        }
        AddControl("◐", "切换深浅主题", () => UpdateSettings(store.Settings with { Light = !store.Settings.Light }, true));
        AddControl("−", "最小化", () => WindowState = WindowState.Minimized);
        AddControl("□", "最大化或还原", ToggleSize);
        AddControl("×", "安全退出", Close);

        var branding = new DockPanel { Margin = new Thickness(19, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
        branding.Children.Add(new PathIcon(colors.Accent, "M 0,15 L 9,2 H 16 L 7,15 Z M 10,15 L 19,2 H 26 L 17,15 Z M 20,15 L 29,2 H 36 L 27,15 Z")
            { Width = 35, Height = 15, Margin = new Thickness(0, 0, 10, 0) });
        var brand = Text("G7 PRO", 27, digits: true, strong: true);
        brand.TextWrapping = TextWrapping.NoWrap;
        brand.Margin = new Thickness(0, 0, 14, 0);
        branding.Children.Add(brand);
        var description = Text("无线虚拟方向盘", 13, colors.Muted);
        description.VerticalAlignment = VerticalAlignment.Center;
        description.TextWrapping = TextWrapping.NoWrap;
        branding.Children.Add(description);
        header.Children.Add(branding);
        return new Border { BorderBrush = colors.Edge, BorderThickness = new Thickness(0, 0, 0, 1), Child = header };
    }

    private void ToggleSize()
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        if (WindowState == WindowState.Normal) FitWorkingArea();
    }

    private Border Sidebar()
    {
        var dock = new DockPanel();
        var footer = new Canvas { Height = 166 };
        DockPanel.SetDock(footer, Dock.Bottom);
        dock.Children.Add(footer);
        Add(footer, new Border { Background = colors.Edge }, 22, 4, 169, 1);
        Add(footer, Text("体感服务", 15, strong: true), 22, 27, 96);
        serviceButton = Action("启动", StartOrStop, tip: "启动或停止本地体感读取");
        Add(footer, serviceButton, 119, 20, 75, 33);
        serviceNote = Text("", 12, colors.Muted);
        Add(footer, serviceNote, 22, 64, 170, 35);
        Add(footer, Action("安全停止并退出", Close), 20, 113, 176, 44);

        var menu = new StackPanel { Margin = new Thickness(0, 25, 0, 12) };
        var console = Text("控制台", 12, colors.Muted);
        console.Margin = new Thickness(22, 6, 0, 10);
        menu.Children.Add(console);
        var home = Action("通用体感底座", () => Navigate("home"), page == "home", nav: true);
        AutomationProperties.SetName(home, "通用体感底座");
        var homeLabel = new StackPanel { Orientation = Orientation.Horizontal };
        homeLabel.Children.Add(new WheelIcon(page == "home" ? colors.SelectedInk : colors.Muted)
            { Width = 21, Height = 21, Margin = new Thickness(0, 0, 9, 0) });
        homeLabel.Children.Add(Text("通用体感底座", 15, page == "home" ? colors.SelectedInk : colors.Ink, strong: true));
        home.Content = homeLabel;
        home.Height = 48;
        menu.Children.Add(home);
        var games = Text("游戏配置", 12, colors.Muted);
        games.Margin = new Thickness(22, 24, 0, 8);
        menu.Children.Add(games);
        foreach (GameProfile game in store.Games)
        {
            string label = game.Id == "fh4" ? "⚑   地平线 4" : game.Id == "ets2" ? "▤   欧卡 2" : "◇   " + game.Name;
            var item = Action(label, () => Navigate(game.Id), page == game.Id, nav: true, tip: game.Name);
            item.Content = Text(label, 15, item.Foreground, strong: true);
            ((TextBlock)item.Content).TextWrapping = TextWrapping.NoWrap;
            item.Height = 56;
            menu.Children.Add(item);
        }
        var add = Action("＋   添加新游戏", AddGame, nav: true);
        add.Height = 56;
        menu.Children.Add(add);
        menu.Children.Add(new Border { Background = colors.Edge, Height = 1, Margin = new Thickness(22, 9, 24, 12) });
        var settings = Action("◇   全局设置与安全", () => Navigate("settings"), page == "settings", nav: true);
        settings.Height = 48;
        menu.Children.Add(settings);
        dock.Children.Add(new ScrollViewer { Content = menu, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        return new Border { Background = colors.Recess, BorderBrush = colors.Edge, BorderThickness = new Thickness(0, 0, 1, 0), Child = dock };
    }

    private void Navigate(string target)
    {
        page = target;
        Rebuild();
    }

    private void TitleAt(string title, string description)
    {
        Add(canvas, Text(title, 34, strong: true), 25, 20, 900, 48);
        Add(canvas, Text(description, 13, colors.Muted), 28, 70, 1080, 22);
    }

    private void Home()
    {
        TitleAt("通用体感底座", "监看转向、扳机和无线连接");
        Canvas stage = Panel(canvas, 25, 101, 1006, 587, true);
        Add(stage, Text("实时转向", 19, strong: true), 23, 23, 200);
        var profile = store.Games.FirstOrDefault(g => g.Id == Snapshot?.Game) ?? Current;
        rangeInfo = Text("", 15, colors.Muted, digits: true, align: TextAlignment.Right); Add(stage, rangeInfo, 856, 24, 120);
        gauge = new Gauge(colors) { Range = profile.Range };
        Add(stage, gauge, 243, 0, 520, 520);
        Add(stage, Text("当前角度", 15, colors.Muted, strong: true), 23, 203, 190);
        angle = Text("—", 58, colors.Ink, digits: true, strong: true);
        angle.TextWrapping = TextWrapping.NoWrap;
        Add(stage, angle, 20, 221, 213, 82);
        Add(stage, new Border { Background = colors.Edge }, 24, 316, 128, 1);
        Add(stage, Text("中心死区", 13, colors.Muted), 24, 338, 154);
        deadzoneInfo = Text("", 25, digits: true); Add(stage, deadzoneInfo, 23, 358, 180);
        limitsInfo = Text("", 14, colors.Muted); Add(stage, limitsInfo, 24, 425, 165);
        liveNote = Text("", 12, colors.Muted);
        Add(stage, liveNote, 229, 523, 585, 52);
        Add(stage, Action("60° 手持快速校准", Calibrate), 24, 524, 186, 38);
        Add(stage, Text($"Ctrl + Alt + {store.Settings.Hotkey}", 12, colors.Muted, digits: true), 861, 497, 120);
        Add(stage, Action("一键回中", () => engine.Request("center"), true), 837, 524, 141, 38);

        Canvas wave = Panel(canvas, 25, 703, 1006, 217);
        Add(wave, Text("实时波形", 19, strong: true), 23, 21, 195);
        Add(wave, Text("近 5 秒", 12, colors.Muted), 939, 28, 60);
        Add(wave, Text("● 转向角度", 14, colors.Accent), 23, 90, 115);
        Add(wave, Text("● 无线心跳", 14, colors.Good), 23, 159, 115);
        trace = new Plot(colors, false);
        Add(wave, trace, 146, 65, 835, 130);

        Canvas pedals = Panel(canvas, 1047, 101, 313, 263, true);
        Add(pedals, Text("扳机行程", 19, strong: true), 20, 22, 180);
        brake = Pedal(pedals, true, 70);
        throttle = Pedal(pedals, false, 157);
        Canvas rates = Panel(canvas, 1047, 377, 313, 273);
        Add(rates, Text("体感与输出频率", 19, strong: true), 20, 22, 245);
        inputRate = Text("—", 30, digits: true);
        outputRate = Text("—", 30, colors.Accent, digits: true);
        var readouts = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2 };
        foreach (var (caption, readout) in new[] { ("手柄实测回传", inputRate), ("方向盘实际输出", outputRate) })
        {
            var column = new StackPanel { Margin = new Thickness(0, 0, 8, 0) };
            column.Children.Add(Text(caption, 13, colors.Muted));
            column.Children.Add(readout);
            readouts.Children.Add(column);
        }
        Add(rates, readouts, 20, 66, 274);
        Add(rates, Text("输出上限", 12, colors.Muted), 20, 150, 273);
        var choices = new System.Windows.Controls.Primitives.UniformGrid { Columns = 3 };
        foreach (var choice in new[] { Action("自动", () => Banner("自动随新样本和真实按键变化输出。"), true),
            Candidate("120 Hz"), Candidate("250 Hz") })
        {
            choice.Margin = new Thickness(0, 0, 5, 0);
            choice.Content = Text((string)choice.Content, 13, choice.Foreground, align: TextAlignment.Center);
            choices.Children.Add(choice);
        }
        Add(rates, choices, 20, 174, 278, 38);
        Add(rates, Text("120 / 250 Hz 与不设上限待实机测稳", 12, colors.Muted), 20, 222, 270, 39);

        Canvas energy = Panel(canvas, 1047, 666, 313, 254);
        Add(energy, Text("省电与自动切换", 19, strong: true), 20, 22, 251);
        Setting(energy, "进游戏暂停画面刷新", "体感与方向盘照常运行", 57, store.Settings.Freeze,
            value => UpdateSettings(store.Settings with { Freeze = value }, false));
        Setting(energy, "白名单自动切换", "只有名单里的前台游戏可以输出", 116, store.Settings.AutoSwitch,
            value => UpdateSettings(store.Settings with { AutoSwitch = value }, false));
        AddIsolationMaster(energy);
    }

    private TextBlock Pedal(Canvas host, bool isBrake, int y)
    {
        Add(host, Text(isBrake ? "左刹车   LT" : "右油门   RT", 15, strong: true), 21, y + 6, 153);
        var value = Text("—", 24, isBrake ? colors.Bad : colors.Good, digits: true, align: TextAlignment.Right);
        value.TextWrapping = TextWrapping.NoWrap;
        Add(host, value, 143, y, 148, 34);
        var leds = new Segments(colors, isBrake);
        Add(host, leds, 22, y + 37, 267, 24);
        if (isBrake) brakeBar = leds;
        else throttleBar = leds;
        return value;
    }

    private Button Candidate(string text)
    {
        var button = Action(text, () => { }, tip: "待目标机测稳后开放");
        button.IsEnabled = false;
        ToolTipService.SetShowOnDisabled(button, true);
        return button;
    }

    private void Setting(Canvas parent, string title, string explanation, int y, bool current, Action<bool> apply)
    {
        Add(parent, Text(title, 14, strong: true), 20, y + 3, 232);
        Add(parent, Text(explanation, 12, colors.Muted), 20, y + 28, 265);
        bool state = current;
        var switcher = Action(current ? "开" : "关", () => { }, current, tip: title);
        switcher.Click += (_, _) =>
        {
            bool next = !state;
            try
            {
                apply(next);
                state = next;
                switcher.Content = state ? "开" : "关";
                switcher.Background = state ? colors.Accent : colors.Recess;
                switcher.Foreground = state ? colors.SelectedInk : colors.Ink;
            }
            catch (Exception error) { Banner(error.Message); }
        };
        Add(parent, switcher, 240, y, 51, 30);
    }

    private void Profile(GameProfile game)
    {
        bool forza = game.Id == "fh4";
        bool truck = game.Id == "ets2";
        TitleAt(game.Name, forza ? "Steam 版  /  ForzaHorizon4.exe" : truck
            ? "eurotrucks2.exe  /  待目标机首次绑定验收" : game.Process.Length > 0 ? game.Process : "请在游戏配置里选择主程序");
        if (Profiles.IsCustom(game.Id))
        {
            Add(canvas, Action("修改名称与程序", () => EditGame(Find(game.Id))), 933, 42, 138, 43);
            var remove = Action("删除配置", () => ConfirmRemoveGame(game.Id));
            remove.MouseEnter += (_, _) => { remove.Foreground = colors.Bad; remove.BorderBrush = colors.Bad; };
            remove.MouseLeave += (_, _) => { remove.Foreground = colors.Ink; remove.BorderBrush = colors.Edge; };
            Add(canvas, remove, 1081, 42, 108, 43);
        }
        Add(canvas, Action("导出 JSON 配置", () => Export(game)), 1199, 42, 162, 43);
        Canvas environment = Panel(canvas, 25, 101, 1336, 98);
        (string title, string value)[] statuses =
        [
            ("Steam 输入", forza ? game.SteamInputOff ? "已手动确认关闭" : "请核对仅本游戏关闭" : "按各游戏设置"),
            ("虚拟方向盘", diagnostics),
            ("方向帽与力回馈", hats),
            ("赛车控制器标记", racing),
            ("白名单", game.Allowed ? "已列入名单" : "未加入")
        ];
        for (int i = 0; i < statuses.Length; i++)
        {
            int x = 24 + 262 * i;
            if (i > 0) Add(environment, new Border { Background = colors.Edge }, x - 21, 20, 1, 60);
            Add(environment, Text(statuses[i].title, 15, strong: true), x, 20, 236);
            if (i == 0 && forza)
            {
                Add(environment, Action(game.SteamInputOff ? "已手动确认关闭" : "核对后确认已关闭",
                    () => SaveGame(Find(game.Id) with { SteamInputOff = !Find(game.Id).SteamInputOff }),
                    tip: "Steam 游戏属性 → 控制器 → 禁用 Steam 输入。这里只记录确认。"), x, 49, 171, 32);
                continue;
            }
            TextBlock status = Text(statuses[i].value, 13, colors.Muted);
            Add(environment, status, x, 54, 236);
            if (i == 1) diagnosticLabel = status;
            else if (i == 2) hatsLabel = status;
            else if (i == 3) racingLabel = status;
            else if (i == 4) matchLabel = status;
        }
        Canvas tuning = Panel(canvas, 25, 214, 793, 706, true);
        Add(tuning, Text("转向手感", 22, strong: true), 23, 22, 180);
        Add(tuning, Action("自检", CheckEnvironment), 494, 20, 64, 35);
        Add(tuning, Action(game.Allowed ? "白名单已开" : "加入白名单",
            () => SaveGame(Find(game.Id) with { Allowed = !Find(game.Id).Allowed })), 568, 20, 95, 35);
        Add(tuning, Action(selected == game.Id ? "已选为手动配置" : "设为手动配置",
            () => SelectGame(game.Id), selected == game.Id), 673, 20, 97, 35);
        Add(tuning, Text("满舵角度", 16, colors.Muted, strong: true), 24, 68, 210);
        int[] ranges = [360, 540, 720, 900];
        for (int i = 0; i < ranges.Length; i++)
        {
            int range = ranges[i];
            Add(tuning, Action($"{range}°", () => SaveGame(Find(game.Id) with { Range = range }), game.Range == range),
                24 + 187 * i, 101, 174, 41);
        }

        Add(tuning, Text("中心死区", 16, colors.Muted, strong: true), 24, 166, 235);
        var deadzone = Text($"±{game.Deadzone:F1}°", 22, colors.Accent, digits: true, align: TextAlignment.Right);
        Add(tuning, deadzone, 641, 162, 120);
        var slider = new Slider { Minimum = 0, Maximum = 8, Value = game.Deadzone, TickFrequency = 0.1, IsSnapToTickEnabled = true };
        AutomationProperties.SetName(slider, "中心死区");
        Add(tuning, slider, 24, 203, 742, 33);
        Add(tuning, Text("0°", 13, colors.Muted, digits: true), 24, 235, 36);
        Add(tuning, Text("8°", 13, colors.Muted, digits: true), 740, 235, 31);
        Add(tuning, new Border { Background = colors.Edge }, 24, 268, 742, 1);
        Add(tuning, Text("转向曲线", 18, strong: true), 24, 297, 175);
        (string text, string key)[] curves = [("线性 1:1", "linear"), ("中心柔和", "soft"), ("快速响应", "quick")];
        for (int i = 0; i < curves.Length; i++)
        {
            var curve = curves[i];
            Add(tuning, Action(curve.text, () => SaveGame(Find(game.Id) with { Curve = curve.key }), game.Curve == curve.key),
                416 + 117 * i, 283, 112, 39);
        }
        Canvas area = Panel(tuning, 24, 344, 742, 309, darkInset: true);
        Add(area, Text("方向盘输出", 12, colors.Muted), 15, 12, 145);
        Add(area, Text("手柄转向", 12, colors.Muted, align: TextAlignment.Right), 601, 12, 125);
        Add(area, Text("+100%", 12, colors.Muted, digits: true), 12, 39, 48);
        Add(area, Text("−100%", 12, colors.Muted, digits: true), 12, 256, 48);
        var plot = new Plot(colors, true) { Profile = game };
        Add(area, plot, 58, 44, 652, 221);
        Add(area, Text($"−{game.Range / 2}°", 12, colors.Muted, digits: true), 42, 279, 70);
        Add(area, Text("0°", 12, colors.Muted, digits: true), 375, 279, 40);
        Add(area, Text($"+{game.Range / 2}°", 12, colors.Muted, digits: true, align: TextAlignment.Right), 653, 279, 73);
        slider.ValueChanged += (_, eventArgs) =>
        {
            deadzone.Text = $"±{eventArgs.NewValue:F1}°";
            plot.Profile = game with { Deadzone = eventArgs.NewValue };
            plot.InvalidateVisual();
            SaveGame(Find(game.Id) with { Deadzone = eventArgs.NewValue }, redraw: false);
        };

        Add(tuning, Text(game.OwnRate ? "本游戏输出为自动，高频档待实机" : "输出频率沿用全局设置", 13, colors.Muted), 24, 671, 280);
        Add(tuning, Action(game.OwnRate ? "切换为沿用全局" : "单独指定", () => SaveGame(Find(game.Id) with { OwnRate = !Find(game.Id).OwnRate })),
            308, 662, 125, 33);
        if (game.OwnRate)
        {
            Add(tuning, Action("自动", () => Banner("本游戏采用自动输出。"), true), 446, 662, 70, 33);
            Add(tuning, Candidate("120 Hz"), 522, 662, 72, 33);
            Add(tuning, Candidate("250 Hz"), 600, 662, 72, 33);
        }

        Canvas setup = Panel(canvas, 832, 214, 529, 706);
        SetupActions(setup, game);
        var binding = new Canvas { Width = 509, Height = forza ? 680 : 420 };
        var fallback = new ScrollViewer { Content = binding, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        Add(setup, fallback, 0, 252, 529, 440);
        Add(binding, Text("手动绑定参考", 18, strong: true), 24, 9, 285);
        Add(binding, Text(forza ? "游戏内打开「设置 → 控制 → 方向盘」" : truck
            ? "进入控制设置，选择方向盘并分别绑定三条轴" : "在游戏内选择虚拟方向盘并按顺序绑定", 13, colors.Muted),
            24, 63, 477);
        var rows = BindingRows(forza);
        var count = Text("", 14, colors.Good, align: TextAlignment.Right);
        var progress = new ProgressBar { Minimum = 0, Maximum = rows.Length, Background = colors.Edge, Foreground = colors.Good, BorderThickness = new Thickness(0) };
        Add(binding, count, 372, 26, 131);
        Add(binding, progress, 25, 93, 477, 4);
        Add(binding, Text("游戏里的动作", 12, colors.Muted), 61, 117, 170);
        Add(binding, Text("G7 Pro 操作", 12, colors.Muted, align: TextAlignment.Right), 370, 117, 123);
        void Count()
        {
            int done = System.Numerics.BitOperations.PopCount((uint)Find(game.Id).Done & ((1u << rows.Length) - 1));
            count.Text = $"已完成 {done} / {rows.Length}";
            progress.Value = done;
        }
        for (int i = 0; i < rows.Length; i++)
        {
            int bit = 1 << i;
            int y = 144 + 45 * i;
            var check = new CheckBox { IsChecked = (game.Done & bit) != 0, VerticalContentAlignment = VerticalAlignment.Center, Template = ChecklistFrame, Foreground = colors.Accent, Background = colors.Recess, BorderBrush = colors.Edge };
            AutomationProperties.SetName(check, rows[i].Action);
            Add(binding, check, 26, y + 12, 25, 25);
            Add(binding, Text($"{i + 1:00}", 13, colors.Muted, digits: true), 60, y + 14, 38);
            Add(binding, Text(rows[i].Action, 15), 100, y + 12, 231);
            Add(binding, Text(rows[i].Input, 14, colors.Muted, align: TextAlignment.Right), 318, y + 12, 175);
            Add(binding, new Border { Background = colors.Edge }, 25, y + 44, 478, 1);
            check.Click += (_, _) =>
            {
                var profile = Find(game.Id);
                if (SaveGame(profile with { Done = check.IsChecked == true ? profile.Done | bit : profile.Done & ~bit }, false))
                    Count();
                else check.IsChecked = (profile.Done & bit) != 0;
            };
        }
        Count();
        if (forza)
        {
            Canvas hint = Panel(binding, 25, 618, 477, 61, darkInset: true);
            Add(hint, Text("完成绑定后，用键盘 X 保存。", 15, colors.Accent, strong: true), 15, 9, 447);
            Add(hint, Text("按手柄默认布局，B 升挡、X 降挡。使用导入配置时按 Esc 返回。", 12, colors.Muted), 15, 35, 450);
        }
        else
            Add(binding, Text(truck ? "独立 X/Y/Z 三轴，首次实机绑定待确认。" : "先绑定三轴，再按游戏提示补齐其他按键。",
                14, colors.Muted), 26, 324, 466, 67);
    }

    internal static (string Action, string Input)[] BindingRows(bool forza) => forza
        ? [("转向", "左右转动手柄"), ("加速", "RT 右扳机"), ("刹车", "LT 左扳机"), ("手刹", "A"),
            ("切换视角", "RB"), ("下一个广播", "十字键右"), ("启动", "手柄 X"), ("倒转", "Y"),
            ("暂停", "菜单键"), ("启动 Anna", "十字键下")]
        : [("转向", "左右转动手柄"), ("油门", "RT 右扳机"), ("刹车", "LT 左扳机")];

    private GameProfile Find(string id) => store.Games.First(g => g.Id == id);

    private bool SaveGame(GameProfile game, bool redraw = true)
    {
        try { store.Save(game); Route(); if (redraw) Rebuild(); return true; }
        catch (Exception error) { Banner(error.Message); return false; }
    }

    private void SelectGame(string id)
    {
        try
        {
            store.Save(store.Settings with { Selected = id });
            selected = id;
            Route();
            Rebuild();
        }
        catch (Exception error) { Banner(error.Message); }
    }

    private void Export(GameProfile game)
    {
        var dialog = new SaveFileDialog { Filter = "JSON 配置 (*.json)|*.json", FileName = $"G7Pro-{game.Id}.json", AddExtension = true };
        if (dialog.ShowDialog(this) != true) return;
        try { File.WriteAllText(dialog.FileName, Profiles.Json(game)); }
        catch (Exception error) { Banner(error.Message); }
    }

    private void Settings()
    {
        TitleAt("全局设置与安全", "控制前台白名单、回中快捷键和体感服务");
        Canvas app = Panel(canvas, 25, 101, 643, 378, true);
        Add(app, Text("运行方式", 22, strong: true), 23, 22, 340);
        Setting(app, "白名单自动切换", "关闭自动切换后，只有选中的白名单游戏位于前台才输出", 69,
            store.Settings.AutoSwitch, value => UpdateSettings(store.Settings with { AutoSwitch = value }, true));
        Setting(app, "进游戏暂停画面刷新", "仪表画面暂停时，后台继续处理体感", 146,
            store.Settings.Freeze, value => UpdateSettings(store.Settings with { Freeze = value }, true));
        Add(app, Text("全局回中快捷键", 16, strong: true), 20, 230, 250);
        Add(app, Text("Ctrl + Alt +", 17, colors.Muted), 20, 277, 113);
        var key = Input(store.Settings.Hotkey, "快捷键字母", 1);
        Add(app, key, 130, 270, 75, 35);
        Add(app, Action("保存", () =>
        {
            try
            {
                string letter = key.Text.Trim().ToUpperInvariant();
                if (!Profiles.ValidKey(letter)) { Banner("请填写 A 至 Z 的一个字母。"); return; }
                if (!TryHotkey(letter)) { Banner("这个快捷键已被占用，原设置保留。"); Register(); return; }
                UpdateSettings(store.Settings with { Hotkey = letter }, true);
            }
            catch (Exception error) { Register(); Banner(error.Message); }
        }), 217, 270, 70, 35);
        Add(app, Text("体感断流达到 250 毫秒时，方向回中、扳机松开。恢复数据后按提示回中。", 13, colors.Muted), 20, 324, 582, 42);

        Canvas appearance = Panel(canvas, 685, 101, 676, 183);
        Add(appearance, Text("外观", 22, strong: true), 23, 22, 270);
        Add(appearance, Action("深色 · 赛车座舱", () => UpdateSettings(store.Settings with { Light = false }, true), !store.Settings.Light),
            23, 64, 178, 39);
        Add(appearance, Action("浅色 · 冷银工作台", () => UpdateSettings(store.Settings with { Light = true }, true), store.Settings.Light),
            212, 64, 184, 39);
        Add(appearance, Text("两种配色共用同一个盘面、布局与按键。", 13, colors.Muted), 23, 124, 600);

        Canvas rates = Panel(canvas, 685, 299, 676, 180);
        Add(rates, Text("全局输出频率", 22, strong: true), 23, 22, 290);
        Add(rates, Action("自动", () => Banner("自动随实际输入更新。"), true), 23, 64, 106, 39);
        Add(rates, Candidate("120 Hz"), 140, 64, 106, 39);
        Add(rates, Candidate("250 Hz"), 257, 64, 106, 39);
        Add(rates, Candidate("不设上限"), 374, 64, 110, 39);
        Add(rates, Text("候选档位待实机。真实手柄回传频率通过实际采样计数。", 13, colors.Muted), 23, 125, 625);

        Canvas protection = Panel(canvas, 25, 494, 1336, 272);
        Add(protection, Text("安全与恢复", 22, strong: true), 23, 21, 390);
        Add(protection, Text("读取使用微软原厂 Xbox 驱动。切到桌面或其他游戏时，方向盘自动回中并释放输出。", 15),
            23, 63, 1270);
        Add(protection, Text("彻底卸载只移除本版本的手动采样服务及其运行文件。原厂驱动与 Windows 安全设置无须改动。", 14, colors.Muted),
            23, 98, 1260);
        Add(protection, Action("恢复全局默认设置", ResetPreferences), 23, 149, 174, 39);
        Add(protection, Action("彻底卸载体感服务", RemoveService), 209, 149, 174, 39);
        Add(protection, Action("安全停止并退出", Close), 395, 149, 174, 39);
        if (store.Skipped > 0)
            Add(protection, Text($"已保留并跳过 {store.Skipped} 个无法识别的配置文件。", 14, colors.Warm), 23, 211, 1160);
    }

    private void UpdateSettings(Preferences preferences, bool redraw)
    {
        store.Save(preferences); Route(); if (redraw) Rebuild();
    }

    private void ResetPreferences()
    {
        Window dialog = Dialog("恢复全局默认设置", 492, 210);
        Canvas body = (Canvas)dialog.Content;
        Add(body, Text("恢复主题、白名单总开关、省电和快捷键。", 15), 24, 70, 441, 58);
        Add(body, Action("取消", dialog.Close), 255, 153, 90, 37);
        Add(body, Action("恢复", () =>
        {
            if (!TryHotkey("C")) { Register(); Banner("默认快捷键已被占用。"); return; }
            UpdateSettings(new Preferences(Selected: selected), true);
            dialog.Close();
        }, true), 354, 153, 112, 37);
        dialog.ShowDialog();
    }

    private void Calibrate()
    {
        if (!engine.Busy) { Banner("请先启动体感服务，等到手柄送来数据。"); return; }
        Window dialog = Dialog("60° 手持快速校准", 596, 338);
        Canvas body = (Canvas)dialog.Content;
        Add(body, Text("1   竖握手柄，正中稳住一秒，松开扳机", 16), 26, 66, 525);
        Add(body, Text("2   向右转约 60°，在右边停稳", 16), 26, 109, 525);
        Add(body, Text("3   转回正中并松开扳机，再点回中", 16), 26, 152, 525);
        var message = Text("", 14, colors.Accent);
        Add(body, message, 26, 199, 536, 56);
        bool sawCalibration = false;
        var start = Action("开始校准", () => { sawCalibration = false; engine.Request("calibrate"); }, true);
        var center = Action("完成并回中", () => engine.Request("center"));
        center.IsEnabled = false;
        Add(body, Action("取消", dialog.Close), 247, 269, 86, 38);
        Add(body, start, 344, 269, 112, 38);
        Add(body, center, 466, 269, 105, 38);
        var updates = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(90) };
        updates.Tick += (_, _) =>
        {
            Telemetry s = engine.State;
            message.Text = s.Message;
            if (s.Stage is 1 or 2 or 3) sawCalibration = true;
            center.IsEnabled = s.Stage == 3 && s.Fresh;
            start.IsEnabled = s.Running && s.Stage is not (1 or 2);
            if (sawCalibration && s.Stage == 4) dialog.Close();
        };
        dialog.Closed += (_, _) => { updates.Stop(); engine.Request("cancel"); };
        dialog.Loaded += (_, _) => { message.Text = engine.State.Message; updates.Start(); };
        dialog.ShowDialog();
    }

    internal void BeginHardware()
    {
        if (isolationBusy) { Banner("正在切换防抢输入，请稍候。"); return; }
        if (!ServiceAccess.Admin)
        {
            try { ServiceAccess.RelaunchElevated("--start"); closing = true; Close(); }
            catch (Exception error) { Banner(Engine.Friendly(error)); }
            return;
        }
        engine.Start(wireless: true);
    }

    private void StartOrStop()
    {
        if (engine.Busy) StopDialog(exit: false);
        else BeginHardware();
    }

    private void InterceptClose(object sender, CancelEventArgs args)
    {
        if (closing) return;
        args.Cancel = true;
        if (isolationBusy) return;
        Dispatcher.BeginInvoke(() => StopDialog(exit: true));
    }

    private void StopDialog(bool exit)
    {
        if (clearing) return;
        clearing = true;
        try
        {
            Window dialog = Dialog(exit ? "安全停止并退出" : "安全停止", 539, 302);
            Canvas body = (Canvas)dialog.Content;
            var message = Text("将依次回中并松开扳机、停止体感服务、释放虚拟方向盘。", 16);
            Add(body, message, 23, 67, 490, 147);
            var dismiss = Action("取消", dialog.Close);
            Add(body, dismiss, 301, 235, 87, 40);
            Button run = null;
            bool running = false;
            bool finished = false;
            dialog.Closing += (_, args) => args.Cancel = running;
            run = Action("安全停止", async () =>
            {
                if (finished) { dialog.Close(); return; }
                running = true;
                run.IsEnabled = dismiss.IsEnabled = false;
                message.Text = "正在安全停止…";
                try
                {
                    var report = await engine.Stop();
                    message.Text = report.Summary + (report.Detail.Length > 0 ? "\n" + report.Detail : "");
                    finished = true;
                    dismiss.Visibility = Visibility.Collapsed;
                    run.Content = exit ? "关闭软件" : "完成";
                }
                catch (Exception error)
                { message.Text = Engine.Friendly(error); dismiss.IsEnabled = true; }
                finally { running = false; run.IsEnabled = true; }
            }, true);
            Add(body, run, 401, 235, 112, 40);
            dialog.ShowDialog();
            if (exit && finished) { closing = true; Close(); }
        }
        finally { clearing = false; }
    }

    private void RemoveService()
    {
        if (isolationBusy) { Banner("正在切换防抢输入，请稍候。"); return; }
        if (engine.Busy) { Banner("先用安全停止，再彻底卸载。"); return; }
        Window dialog = Dialog("彻底卸载体感服务", 516, 223);
        Canvas body = (Canvas)dialog.Content;
        Add(body, Text("只清理当前版本的体感服务和它的运行文件。", 15), 23, 67, 462, 71);
        Add(body, Action("取消", dialog.Close), 271, 161, 91, 36);
        Add(body, Action("卸载", async () =>
        {
            dialog.Close();
            try
            {
                using var exclusive = new Mutex(false, @"Global\OpenBot.G7ProWheelM1.Control");
                if (ServiceAccess.Admin && !TryTake(exclusive))
                {
                    Banner("请先关闭正在运行的方向盘程序。");
                    return;
                }
                if (!ServiceAccess.Admin) { ServiceAccess.RelaunchElevated("--remove"); return; }
                try { Banner(await Task.Run(() => ServiceAccess.Run("remove"))); }
                finally { exclusive.ReleaseMutex(); }
            }
            catch (Exception error) { Banner(Engine.Friendly(error)); }
        }, true), 376, 161, 115, 36);
        dialog.ShowDialog();
    }

    internal static bool TryTake(Mutex mutex)
    {
        try { return mutex.WaitOne(0); }
        catch (AbandonedMutexException) { return true; }
    }

    private async void CheckEnvironment()
    {
        if (engine.Busy) { Banner("安全停止后再做离线配置自检。"); return; }
        try
        {
            (diagnostics, hats, racing) = await Task.Run(EnvironmentCheck.Run);
            if (matchLabel is not null) Rebuild();
        }
        catch (Exception error) { Banner(Engine.Friendly(error)); }
    }

    private void Refresh()
    {
        var s = Snapshot;
        if (s is null) return;
        Set(connected, s.Fresh ? "● 2.4G 已连接" : s.Running ? "● 等待手柄回传" : "● 未读取手柄", s.Fresh ? colors.Good : colors.Muted);
        var (wheelState, wheelColor) = WheelStatus(s);
        Set(outputState, "● " + wheelState, wheelColor);
        Set(serviceNote, s.Running ? s.Fresh ? "● 运行中" : "● 等待数据" : "● 已停止", s.Fresh ? colors.Good : colors.Muted);
        string action = s.Running ? "停止" : "启动";
        if (!Equals(serviceButton.Content, action)) serviceButton.Content = action;
        if (matchLabel is not null && page != "home" && page != "settings")
            Set(matchLabel, s.Game == page ? "● 已命中前台" : Find(page).Allowed ? "已列入名单" : "未加入",
                s.Game == page ? colors.Good : colors.Muted);
        if (gauge is null || (store.Settings.Freeze && s.Live && !IsActive && !showSample)) return;

        var displayed = store.Games.FirstOrDefault(item => item.Id == s.Game) ?? Current;
        Set(rangeInfo, $"{displayed.Range}° 满舵");
        Set(deadzoneInfo, $"±{displayed.Deadzone:F1}°");
        Set(limitsInfo, $"左右各 {displayed.Range / 2}°");
        if (gauge.Angle != s.Angle || gauge.Range != displayed.Range)
        {
            gauge.Angle = s.Angle;
            gauge.Range = displayed.Range;
            gauge.InvalidateVisual();
        }
        string display = s.Fresh && s.Stage == 4 ? s.Angle.ToString("+0.0;-0.0;0.0", CultureInfo.InvariantCulture) + "°" : "—";
        Set(angle, display);
        Set(inputRate, s.InputRate > 0 ? $"{s.InputRate:F1} Hz" : "—");
        Set(outputRate, s.OutputRate > 0 ? $"{s.OutputRate:F1} Hz" : "—");
        Set(brake, s.Fresh ? $"{s.Brake / 255.0:P0}  ·  {s.Brake}" : "—");
        Set(throttle, s.Fresh ? $"{s.Throttle / 255.0:P0}  ·  {s.Throttle}" : "—");
        PedalValue(brakeBar, s.Brake);
        PedalValue(throttleBar, s.Throttle);
        string note = s.Message;
        if (s.Recenter && s.Fresh)
            note += $"\n摆正手柄、松开扳机，点「一键回中」或按 Ctrl + Alt + {store.Settings.Hotkey}。";
        else if (s.Running && s.Fresh && s.Stage == 4 && !s.Live && !s.ResumePending && s.Game.Length == 0)
            note = (note == "体感已恢复，方向盘已就绪。" ? "体感已恢复。" : "") +
                "当前没有白名单游戏在前台。切回游戏，松开扳机即可续用。";
        Set(liveNote, note == "体感服务未启动。" ? "" : note, s.Recenter || s.ResumePending ? colors.Warm : colors.Muted);
        long now = Stopwatch.GetTimestamp();
        if (now != lastVisualTick && s.Running)
        {
            trace.Add(s.Angle, s.Fresh && s.FrameAt != drawnFrame ? 0.75 : 0);
            lastVisualTick = now;
            drawnFrame = s.FrameAt;
        }
    }

    private (string, Brush) WheelStatus(Telemetry s)
    {
        if (!s.Running) return ("未启动", colors.Muted);
        if (s.Recenter) return ("等待手动回中", colors.Warm);
        if (s.Live) return ("方向盘输出中", colors.Good);
        if (s.ResumePending || s.Stage == 4 && !s.Fresh) return ("保护暂停", colors.Warm);
        if (s.Stage != 4) return ("待校准", colors.Muted);
        if (s.Game.Length > 0) return ("待命 · 松开扳机开始", colors.Warm);
        return ("已就绪 · 切进游戏输出", colors.Ready);
    }

    private static void Set(TextBlock block, string text, Brush color = null)
    {
        if (block is null) return;
        if (block.Text != text) block.Text = text;
        if (color is SolidColorBrush next && (block.Foreground is not SolidColorBrush old || old.Color != next.Color))
            block.Foreground = color;
    }

    private static void PedalValue(Segments bar, byte value)
    {
        if (bar.Value == value) return;
        bar.Value = value;
        bar.InvalidateVisual();
    }

    private void Register()
    {
        if (hook is null) return;
        if (!TryHotkey(store.Settings.Hotkey)) Banner("回中快捷键被占用，可在全局设置更换。");
    }

    private bool TryHotkey(string letter)
    {
        if (hook is null) return true;
        if (hotkeyRegistered) UnregisterHotKey(hook.Handle, HotkeyId);
        hotkeyRegistered = RegisterHotKey(hook.Handle, HotkeyId, 0x4003, letter[0]);
        return hotkeyRegistered;
    }

    private IntPtr WindowMessage(IntPtr handle, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == 0x0024)
            handled = SetMaximizedBounds(handle, lParam);
        else if (msg == 0x0312 && wParam.ToInt32() == HotkeyId)
        {
            engine.Request("center");
            handled = true;
        }
        return IntPtr.Zero;
    }

    [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hwnd, int id);

    private Window Dialog(string title, int width, int height)
    {
        var host = new Window
        {
            Width = width, Height = height, Title = title, Owner = verifying ? null : this, FontFamily = FontFamily,
            ResizeMode = ResizeMode.NoResize, SizeToContent = SizeToContent.Manual, ShowInTaskbar = false,
            WindowStyle = WindowStyle.None, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = colors.Canvas, Foreground = colors.Ink
        };
        var body = new Canvas { Background = colors.Panel };
        host.Content = body;
        Add(body, Text(title, 21, strong: true), 23, 16, width - 70, 35);
        Add(body, Action("×", host.Close, chrome: true, tip: "关闭"), width - 50, 13, 33, 30);
        Add(body, new Border { Background = colors.Edge }, 0, 51, width, 1);
        host.PreviewKeyDown += (_, args) => { if (args.Key == Key.Escape) host.Close(); };
        return host;
    }

    private void Banner(string message)
    {
        var dialog = Dialog("G7 PRO", 522, 227);
        var body = (Canvas)dialog.Content;
        Add(body, Text(message, 15), 23, 69, 475, 105);
        Button ok = Action("确定", dialog.Close, true);
        ok.IsDefault = true;
        Add(body, ok, 385, 173, 111, 38);
        dialog.ShowDialog();
    }

    private TextBox Input(string initial, string label, int length)
    {
        var input = new TextBox { Text = initial, VerticalContentAlignment = VerticalAlignment.Center, MaxLength = length,
            Background = colors.Recess, Foreground = colors.Ink, BorderBrush = colors.Edge, Padding = new Thickness(9, 0, 9, 0), FontSize = 15 };
        AutomationProperties.SetName(input, label);
        return input;
    }

    private TextBlock Text(string value, double size, Brush color = null, bool digits = false, bool strong = false,
        TextAlignment align = TextAlignment.Left) => new()
    {
        Text = value, FontSize = size, Foreground = color ?? colors.Ink,
        FontFamily = digits ? Digits : FontFamily, FontWeight = strong ? FontWeights.SemiBold : FontWeights.Normal,
        TextAlignment = align, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis
    };

    private Button Action(string title, Action run, bool primary = false, bool nav = false, bool chrome = false, string tip = null)
    {
        var button = new Button
        {
            Content = title,
            FontFamily = FontFamily, FontWeight = primary ? FontWeights.Bold : FontWeights.SemiBold, FontSize = nav ? 15 : 13,
            Background = primary ? colors.Accent : nav || chrome ? Brushes.Transparent : colors.Panel,
            Foreground = primary ? colors.SelectedInk : colors.Ink,
            BorderBrush = nav || chrome ? Brushes.Transparent : colors.Edge, Padding = nav ? new Thickness(22, 0, 6, 0) : new Thickness(5, 0, 5, 0),
            HorizontalContentAlignment = nav ? HorizontalAlignment.Left : HorizontalAlignment.Center,
            Cursor = Cursors.Hand, Template = ButtonFrame, ToolTip = tip
        };
        if (tip is not null) AutomationProperties.SetName(button, tip);
        button.Click += (_, _) => { try { run(); } catch (Exception error) { Banner(error.Message); } };
        return button;
    }

    private Canvas Panel(Canvas parent, double x, double y, double width, double height, bool highlight = false, bool darkInset = false)
    {
        var inner = new Canvas();
        var panel = new CutPanel
        { Fill = darkInset ? colors.Recess : colors.Panel, Line = colors.Edge, Highlight = highlight ? colors.Accent : null, Child = inner };
        Add(parent, panel, x, y, width, height);
        return inner;
    }

    private static void Add(Canvas canvas, FrameworkElement control, double x, double y, double width, double height = double.NaN)
    {
        control.Width = width;
        if (!double.IsNaN(height)) control.Height = height;
        Canvas.SetLeft(control, x);
        Canvas.SetTop(control, y);
        canvas.Children.Add(control);
    }

    private sealed class WheelIcon(Brush color) : FrameworkElement
    {
        protected override void OnRender(DrawingContext dc)
        {
            var pen = new Pen(color, 1.8);
            dc.DrawEllipse(null, pen, new Point(10.5, 10.5), 8, 8);
            dc.DrawLine(pen, new Point(3, 7), new Point(10.5, 10.5));
            dc.DrawLine(pen, new Point(18, 7), new Point(10.5, 10.5));
            dc.DrawLine(pen, new Point(10.5, 10.5), new Point(10.5, 18.5));
        }
    }
    private sealed class PathIcon(Brush brush, string data) : FrameworkElement
    {
        protected override void OnRender(DrawingContext dc) => dc.DrawGeometry(brush, null, Geometry.Parse(data));
    }
}
