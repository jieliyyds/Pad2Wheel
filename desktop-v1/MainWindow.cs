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
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;
using Microsoft.Win32;

namespace G7Pro;

internal sealed partial class MainWindow : Window
{
    private readonly Profiles store;
    private readonly Engine engine;
    private readonly InputReport inputReport;
    private readonly DispatcherTimer timer;
    private Colorset colors;
    private Canvas canvas;
    private readonly bool verifying;
    private Grid shell;
    private Border titleBar, navigation;
    private PitViewport workspace;
    private string page = "home";
    private string selected;
    private bool closing, clearing;
    private HwndSource hook;
    private bool hotkeyRegistered;
    private TextBlock outputState, liveNote, serviceNote, angle, inputRate, outputRate, throttle, brake;
    private TextBlock rangeInfo, deadzoneInfo, limitsInfo;
    private bool detailsOpen;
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

    private static ControlTemplate ButtonFrame => (ControlTemplate)Templates[nameof(ButtonFrame)];

    private static ControlTemplate ChecklistFrame => (ControlTemplate)Templates[nameof(ChecklistFrame)];
    internal MainWindow(Profiles profiles, bool forVerification = false)
    {
        verifying = forVerification;
        store = profiles;
        inputReport = new(profiles);
        engine = new(inputReport);
        isolation = new InputIsolation(store.Root);
        selected = store.Games.FirstOrDefault(g => g.Id == store.Settings.Selected)?.Id ?? "fh4";
        Width = Math.Min(1600, SystemParameters.WorkArea.Width);
        Height = Math.Min(900, SystemParameters.WorkArea.Height);
        MinWidth = Math.Min(900, SystemParameters.WorkArea.Width);
        MinHeight = Math.Min(570, SystemParameters.WorkArea.Height);
        Title = $"Pad2Wheel · v{UpdateCheck.InstalledVersion}";
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.CanResize;
        WindowChrome.SetWindowChrome(this, new WindowChrome { CaptionHeight = 58, ResizeBorderThickness = new Thickness(5), GlassFrameThickness = new Thickness(1), UseAeroCaptionButtons = false, CornerRadius = new CornerRadius(0) });
        FontFamily = new FontFamily("Microsoft YaHei UI");
        Icon = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/Assets/G7Pro.ico"));
        StateChanged += (_,_)=>{SyncChrome();if(WindowState==WindowState.Minimized)ClearInterfaceMotion();RefreshUpdateNotice();};
        SourceInitialized += (_,_)=>ApplyFrame(this,colors.Light);
        PreviewKeyDown += PitKeyDown;
        Deactivated += (_,_) => { CancelPointer(); StopCues(); CockpitPolish.CancelEntrance(canvas); ClearCockpitPulses(); ClearInterfaceMotion(); effects?.Clear(); HideUpdateNotice(); };
        Activated+=(_,_)=>RefreshUpdateNotice();
        Rebuild();
        Route();
        timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(33) };
        timer.Tick += (_, _) => Refresh();
        if (!forVerification)
        {
            timer.Start();
            Closing += InterceptClose;
        }
        // The isolated Windows pointer fixture uses the same real monitor sizing.
        // It never takes a global hotkey or starts the engine.
        SourceInitialized += (_, _) =>
        {
            hook = (HwndSource)PresentationSource.FromVisual(this);
            hook.AddHook(WindowMessage);
            if(!forVerification)Register();
        };
        Loaded += (_, _) =>
        {
            FitWorkingArea();
            // Actual normal startup (or explicit isolated fixture). No check
            // happens from page rebuilds or the per-frame input refresh.
            if(!verifying||verifyUpdateCheck!=null)_=CheckUpdatesAfterLaunch();
            if (!verifying)
            {
                var openingPage = canvas;
                _ = Dispatcher.InvokeAsync(() =>
                {
                    if (ReferenceEquals(canvas, openingPage))
                        CockpitPolish.Enter(openingPage, CanAnimateCockpit(), Snapshot?.Live == true);
                }, DispatcherPriority.Loaded);
            }
        };
        DpiChanged += (_, _) => Dispatcher.InvokeAsync(FitWorkingArea, DispatcherPriority.Loaded);
        Closed += (_, _) =>
        {
            timer.Stop();
            CloseUpdateUi();
            DisableMappedNotifications();
            ClearInterfaceMotion();
            SubscribeRendering(false);
            if (hook is not null)
            {
                if(hotkeyRegistered)UnregisterHotKey(hook.Handle, HotkeyId);
                hook.RemoveHook(WindowMessage);
            }
        };
    }

    internal (FrameworkElement TitleBar, FrameworkElement Navigation, TextBlock OutputState) VerifyShell =>
        (titleBar, navigation, outputState);

    internal FrameworkElement VerifyPage(string target, Telemetry picture)
    {
        showSample = true;
        sample = picture;
        sampleMap = target=="home-kp40-mapped"?DeviceMap.Kp40Trial:target is "devices-phone" or "home-phone" or "pairing"
            ? DeviceMap.Default.Add(Source.Phone).Assign(Role.Steering, Source.Phone).Assign(Role.Dashboard, Source.Phone)
            : target == "devices-empty" ? DeviceMap.Empty : store.Devices;
        draft = null;
        detailsOpen = false;
        pairingOpen = target == "pairing";
        page = target switch { "devices-phone" or "devices-empty" => "devices", "pairing" or "home-phone" or "home-kp40-mapped" => "home", _ => target };
        Rebuild();
        if (trace is not null&&!Map.IsKp40Trial)
        {
            for (int i = 0; i < 149; i++)
                trace.Add(70 * Math.Sin(i / 16.0) + 32 * Math.Sin(i / 7.0), i % 5 == 0 ? 0.85 : 0.15);
        }
        Refresh();
        return canvas;
    }

    private GameProfile Current => store.Games.First(g => g.Id == selected);
    private Telemetry Snapshot => showSample ? sample : engine.State;

    private void Route() => engine.SetRouting(new(store.Games.ToArray(), store.Settings.AutoSwitch, selected, store.Settings.GripFeedback));

    private void Rebuild()
    {
        CancelPointer();
        StopCues();
        CockpitPolish.CancelEntrance(canvas);
        ClearCockpitPulses();
        ClearInterfaceMotion();
        cockpitCeremony=draftReceiptInk=null;
        SubscribeRendering(false);
        if (page != "home") pairingOpen = false;
        else if (pairingOpen) detailsOpen=false;
        colors = new Colorset(store.Settings);
        // Existing WSS status carries the selected visual palette. No phone
        // restart, connection or input changes are needed for appearance.
        phoneHost?.SetTheme(colors.Palette.Key);
        trace?.Recolor(colors);
        Background = colors.Canvas;
        Foreground = colors.Ink;
        road = null;
        stageAtmosphere=null;
        effects = null;
        gauge = null;
        if (trace?.Parent is Canvas oldHost) oldHost.Children.Remove(trace);
        if (page != "home" || !Snapshot.Running) trace = null;
        matchLabel = null;
        drawnFrame = lastVisualTick = 0;
        reflow = null;
        canvas = new Canvas { Width=1600,Height=824,ClipToBounds=true };
        if (page == "home") Home();
        else if (page == "settings") Settings();
        else if (page == "devices") Devices();
        else if (page == "games") GameLanding();
        else if (page == "game-setup") GameTargetPage();
        else
        {
            var game = store.Games.FirstOrDefault(profile => profile.Id == page);
            if (game is null) { page = "home"; Home(); }
            else Profile(game);
        }
        Present();
        Refresh();
    }

    private void ToggleSize()
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        if (WindowState == WindowState.Normal) FitWorkingArea();
    }

    private void ChooseGame()
    {
        // A guide link can open the game chooser indirectly. Resolve the draft
        // before presenting it, instead of letting the chooser bypass the guard.
        if(draft?.Dirty==true)
        {
            if(!LeaveDraft())return;
            if(page=="devices")Rebuild();
        }
        GameChooser(true,true).ShowDialog();
    }

    internal string VerifyCurrentPage => page;

    internal Window GameChooser(bool existingOnly=false,bool showAdd=false)
    {
        var dialog=Dialog(existingOnly?"已有游戏配置":"选择游戏",544,487);
        var body=(Canvas)dialog.Content;
        var search=Input("","搜索游戏或程序名",90);
        Add(body,search,24,70,496,35);
        var stack=new StackPanel();
        void Filter()
        {
            stack.Children.Clear();
            foreach(var game in store.Games.Where(g=>(!existingOnly || store.HasSavedGame(g.Id)) && GameCatalog.Search(g,search.Text)))
            {
                string status=GameCatalog.Status(game)+(game.Allowed?" · 已启用":" · 已关闭");
                string dashboard="仪表："+GameCatalog.DashboardLabel(game);
                string tip=GameCatalog.Names(game)+"\n"+status+"\n"+dashboard;
                if(game.Executable!=null)tip+="\n已选路径："+game.Executable;
                var item=Action(game.Name,()=>{dialog.Close();if(existingOnly)Navigate(game.Id);else OpenGameTarget(game);},page==game.Id,nav:true,tip:tip);
                item.Height=55;item.Margin=new Thickness(0,0,0,6);
                var content=new StackPanel();
                content.Children.Add(Text(Short(game.Name,35),16,item.Foreground,strong:true));
                content.Children.Add(Text("控制："+status+"  |  "+dashboard,12,item.Foreground));
                item.Content=content;
                stack.Children.Add(item);
            }
            if(stack.Children.Count==0)stack.Children.Add(Text(existingOnly?"暂无已保存的游戏，或没有搜索结果。":"未找到匹配游戏，可添加自定义。",14,colors.Muted));
        }
        search.TextChanged+=(_,_)=>Filter();
        Filter();
        Add(body,Scroller(stack),24,115,496,285);
        if(!existingOnly||showAdd)
            Identify(PitAction(body,"＋ 添加新游戏",()=>{dialog.Close();Navigate("games");},340,420,180),"game-list-add");
        return dialog;
    }

    private bool Navigate(string target,Action prepare=null,bool temporaryPairing=false)
    {
        bool switched=target!=page;
        // Ordinary UI navigation never silently carries a dirty draft away.
        // The only exemption is the explicit existing temporary phone-pairing
        // workbench flow; returning to the device editor is not leaving it.
        if(switched && target!="devices" && draft?.Dirty==true && !temporaryPairing && !LeaveDraft())
            return false;
        if (page=="devices" && switched)
        {
            if(draft?.CanUndo != true && draft?.CanRedo != true) draft=null;
            inspectorOpen=false;
            wire=editingSource=null;
        }
        if(switched&&!temporaryPairing&&target!="devices")pairingFromDraft=false;
        prepare?.Invoke();
        if (switched) detailsOpen = false;
        if (store.Games.Any(g=>g.Id==target)) diagnosticsGameId=target;
        page = target;
        Rebuild();
        if(switched)CockpitPolish.Enter(canvas,CanAnimateCockpit(),Snapshot?.Live==true);
        try{store.RememberGameView(target);}
        catch(Exception error){Banner("未能记住上次查看的游戏："+ConfigError(error));}
        return true;
    }

    private Button Option(string title, Action choose, bool selectedOption)
    {
        var button = Action(title, choose);
        if (selectedOption)
        {
            button.Background = colors.Recess;
            button.Foreground = button.BorderBrush = colors.Accent;
            button.FontWeight = FontWeights.Bold;
            AutomationProperties.SetName(button, title + "  已选");
        }
        return button;
    }

    private void Setting(Canvas parent, string title, string explanation, int y, bool current, Action<bool> apply,int end=640)
    {
        Add(parent, Text(title, 14, strong: true), 25, y + 3, end-48);
        Add(parent, Text(explanation, 12, colors.Muted), 25, y + 29, end-48);
        var switcher = Action("", () => apply(!current), chrome: true, tip: title);
        switcher.Padding = new Thickness(0);
        switcher.Content = SwitchTrack(current);
        AutomationProperties.SetName(switcher, title + (current ? "，已开启" : "，已关闭"));
        Add(parent, switcher, end, y+4, 67, 35);
    }

    private FrameworkElement SwitchTrack(bool on)
    {
        var body = new Canvas { Width = 44, Height = 22 };
        Add(body, new Border
        {
            CornerRadius = new CornerRadius(11),
            Background = on ? colors.Solid : colors.Edge
        }, 0, 0, 44, 22);
        Add(body, new System.Windows.Shapes.Ellipse
            { Fill = on ? colors.SelectedInk : colors.Ink }, on ? 25 : 3, 3, 16, 16);
        return body;
    }

    private void Profile(GameProfile game)
    {
        bool forza = game.Id == "fh4";
        bool truck = game.Id == "ets2";
        PitTitle("03",Short(game.Name,22), GameCatalog.PlatformName(game.Platform)+"  /  "+game.Process);
        sessionCaption.Width=465;
        var chooser=PitAction(canvas,"列表",ChooseGame,696,35,55,43);
        chooser.ToolTip="切换已有游戏配置";
        Identify(chooser,"choose-game");
        Identify(PitAction(canvas,"添加新游戏",()=>Navigate("games"),753,35,94,43),"game-add-new");
        PitAction(canvas,"修改平台 / 路径",()=>OpenGameTarget(game,true),850,35,137,43);
        if (Profiles.IsCustom(game.Id))
        {
            Add(canvas, Action("修改名称与程序", () => EditGame(Find(game.Id))), 1040, 35, 182, 43);
            var remove = Action("删除配置", () => ConfirmRemoveGame(game.Id));
            remove.MouseEnter += (_, _) => { remove.Foreground = colors.Bad; remove.BorderBrush = colors.Bad; };
            remove.MouseLeave += (_, _) => { remove.Foreground = colors.Ink; remove.BorderBrush = colors.Edge; };
            Add(canvas, remove, 1234, 35, 125, 43);
        }
        if (GameCatalog.IsExpanded(game.Id) && game.Executable!=null)
            Add(canvas, Action("恢复按名称识别", () =>
            {
                if(engine.Busy || isolationBusy){Banner("请先安全停止，再调整游戏程序路径。");return;}
                try
                {
                    if(isolation.SavedFor(game.Id)){Banner("请先关闭本游戏的防抢，再清除主程序路径。");return;}
                    SaveGame(Find(game.Id) with {Executable=null});
                }
                catch(Exception error){Banner(ConfigError(error));}
            },tip:"清除已选路径，恢复内置的明确进程名称匹配。"),1040,35,182,43);
        Add(canvas, Action("导出 JSON 配置", () => Export(game)), 1371, 35, 187, 43);
        Canvas environment = Panel(canvas, 42, 112, 1516, 89);
        (string title, string value)[] statuses =
        [
            (game.Platform==GamePlatform.Steam ? "Steam 输入" : "游戏平台", game.Platform==GamePlatform.Steam ? game.SteamInputOff ? "已手动确认关闭" : "请核对仅本游戏关闭" : GameCatalog.PlatformName(game.Platform)),
            ("虚拟方向盘", diagnostics),
            ("方向帽与力回馈", hats),
            ("赛车控制器标记", racing),
            ("白名单", game.Allowed ? GameCatalog.Status(game)+" · 已启用" : "已关闭")
        ];
        for (int i = 0; i < statuses.Length; i++)
        {
            int x = 30 + 299 * i;
            if (i > 0) Add(environment, new Border { Background = colors.Edge }, x - 22, 17, 1, 55);
            Add(environment, Text(statuses[i].title, 15, strong: true), x, 12, 255);
            if (i == 0 && game.Platform==GamePlatform.Steam)
            {
                Add(environment, Action(game.SteamInputOff ? "已手动确认关闭" : "核对后确认已关闭",
                    () => SaveGame(Find(game.Id) with { SteamInputOff = !Find(game.Id).SteamInputOff }),
                    tip: "Steam 游戏属性 → 控制器 → 禁用 Steam 输入。这里只记录确认。"), x, 41, 190, 34);
                continue;
            }
            TextBlock status = Text(statuses[i].value, 13, colors.Muted);
            Add(environment, status, x, 45, 263, 42);
            if (i == 1) diagnosticLabel = status;
            else if (i == 2) hatsLabel = status;
            else if (i == 3) racingLabel = status;
            else if (i == 4) matchLabel = status;
        }
        Canvas tuning = Panel(canvas, 42, 217, 849, 585);
        StretchPanel(tuning);
        Add(tuning, Text("转向手感", 22, strong: true), 23, 22, 180);
        bool mappedCurve=Map.IsKp40Trial;
        Add(tuning, Text(mappedCurve?"官方映射比例：不使用物理行程，曲线正常生效":Map.PhoneHandheld ? "手机手持 ±90°满舵，保存的游戏行程不变" : "驾驶中改手感，摆正并松开输入后生效", 13, colors.Muted, align: TextAlignment.Right), 416, 69, 407);
        if(mappedCurve)Add(tuning,Text("本实验不启用握把震动",13,colors.Muted,align:TextAlignment.Center),282,26,198,30);
        else AddGripOverride(tuning, game);
        Add(tuning, Action("自检", CheckEnvironment), 497, 18, 71, 38);
        Add(tuning, Action(game.Allowed ? "白名单已开" : "加入白名单",
            () => SaveGame(Find(game.Id) with { Allowed = !Find(game.Id).Allowed }),
            tip: "允许此游戏作为前台时输出 vJoy；不能替代游戏内方向盘绑定，也不代表兼容已实测。"), 579, 18, 113, 38);
        Add(tuning, Option(selected == game.Id ? "已选为手动配置" : "设为手动配置",
            () => SelectGame(game.Id), selected == game.Id), 703, 18, 120, 38);
        Add(tuning, Text(mappedCurve?"物理行程 · 不参与":Map.PhoneHandheld ? "保存行程 · 实体轮" : "满舵角度", 16, colors.Muted, strong: true), 24, 68, 210);
        int[] ranges = [360, 540, 720, 900];
        for (int i = 0; i < ranges.Length; i++)
        {
            int range = ranges[i];
            var option=Option($"{range}°", () => SaveGame(Find(game.Id) with { Range = range }), game.Range == range);
            option.IsEnabled=!mappedCurve;
            Add(tuning,option,24 + 203 * i, 95, 192, 40);
        }

        Add(tuning, Text(mappedCurve?"映射中心区 · 由本轮确认":"中心死区", 16, colors.Muted, strong: true), 24, 152, 300);
        var deadzone = Text(mappedCurve?(Snapshot.MappedDeadzone>0?$"±{Snapshot.MappedDeadzone:P1}":"待确认"):$"±{game.Deadzone:F1}°", 22, colors.Accent, digits: true, align: TextAlignment.Right);
        Add(tuning, deadzone, 701, 148, 120);
        var slider = new Slider { Template=AdjustTemplate,Background=colors.Edge,Foreground=colors.Accent, Minimum = 0, Maximum = 8, Value = game.Deadzone, TickFrequency = 0.1, IsSnapToTickEnabled = true };
        slider.IsEnabled=!mappedCurve;
        AutomationProperties.SetName(slider, "中心死区");
        Add(tuning, slider, 24, 182, 800, 33);
        Add(tuning, Text(mappedCurve?"物理死区设置保留、不用于本实验":"0°", 13, colors.Muted, digits: true), 24, 214,mappedCurve?330:36);
        if(!mappedCurve)Add(tuning, Text("8°", 13, colors.Muted, digits: true), 800, 214, 27);
        Add(tuning, new Border { Background = colors.Edge }, 24, 243, 800, 1);
        Add(tuning, Text("转向曲线", 18, strong: true), 24, 261, 175);
        (string text, string key)[] curves = [(mappedCurve?"线性比例":"线性 1:1", "linear"), ("中心柔和", "soft"), ("快速响应", "quick")];
        for (int i = 0; i < curves.Length; i++)
        {
            var curve = curves[i];
            Add(tuning, Option(curve.text, () => SaveGame(Find(game.Id) with { Curve = curve.key }), game.Curve == curve.key),
                443 + 129 * i, 254, 123, 37);
        }
        Canvas area = Panel(tuning, 24, 304, 800, 209, darkInset: true);
        StretchPanel(area);
        Add(area, Text("方向盘输出", 12, colors.Muted), 15, 12, 145);
        Add(area, Text(mappedCurve?"映射输入比例":"输入转角", 12, colors.Muted, align: TextAlignment.Right), 657, 12, 125);
        Add(area, Text("+100%", 12, colors.Muted, digits: true), 12, 39, 48);
        Add(area, Text("−100%", 12, colors.Muted, digits: true), 12, 156, 48);
        int inputRange=Map.PhoneHandheld?GameProfile.PhoneHandheldRange:game.Range;
        var plot = new Plot(colors, true) { Profile = game with { Range=inputRange },MappedCurve=mappedCurve,MappedDeadzone=Snapshot.MappedDeadzone };
        Add(area, plot, 58, 39, 710, 128);
        Add(area, Text(mappedCurve?"−100%":$"−{inputRange / 2}°", 12, colors.Muted, digits: true), 42, 179, 70);
        Add(area, Text(mappedCurve?"0%":"0°", 12, colors.Muted, digits: true), 404, 179, 40);
        Add(area, Text(mappedCurve?"+100%":$"+{inputRange / 2}°", 12, colors.Muted, digits: true, align: TextAlignment.Right), 708, 179, 73);
        Grow(plot);
        Lower(area,156);
        slider.ValueChanged += (_, eventArgs) =>
        {
            deadzone.Text = $"±{eventArgs.NewValue:F1}°";
            plot.Profile = game with { Range=inputRange, Deadzone = eventArgs.NewValue };
            plot.InvalidateVisual();
            SaveGame(Find(game.Id) with { Deadzone = eventArgs.NewValue }, redraw: false);
        };

        Add(tuning, Text(game.OwnRate ? "本游戏输出频率：自动" : "输出频率沿用全局设置", 13, colors.Muted), 24, 539, 280);
        Add(tuning, Action(game.OwnRate ? "切换为沿用全局" : "本游戏固定自动", () => SaveGame(Find(game.Id) with { OwnRate = !Find(game.Id).OwnRate })),
            308, 529, 151, 38);
        Add(tuning, Text("当前仅支持随输入更新", 13, colors.Muted, align: TextAlignment.Right), 510, 539, 313, 27);

        Lower(tuning,529);
        Canvas setup = Panel(canvas, 909, 217, 649, 585);
        StretchPanel(setup);
        SetupActions(setup, game);
        foreach(FrameworkElement control in setup.Children)
        {
            double left=Canvas.GetLeft(control);
            if(left>240)Canvas.SetLeft(control,left+120);
            else if(control.Width>221 && Canvas.GetTop(control)!=148)control.Width+=120;
        }
        var share = Action("分享游戏配置…", () => OpenGuidedCommunityShare(game), tip: "勾选已实际玩通的游戏，逐款核对后投稿。");
        Identify(share, "share-game-profile");
        Add(setup, share, 427, 9, 197, 36);
        var locate=Action("查找配置位置…",()=>OpenConfigLocations(game),tip:"自动发现玩家输入文件和安装资源；未验证模板不会写入。");
        Identify(locate,"locate-game-config");
        Add(setup,locate,216,9,197,36);

        var rows = GuideRow.Build(Map, forza);
        var binding = new Canvas { Width = 623, Height = (game.Id=="acevo" ? 335 : 311) + rows.Length * 45 };
        var fallback = new ScrollViewer { Content = binding, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        Identify(fallback, "game-guide");
        Add(setup, fallback, 0, 252, 649, 317);
        Grow(fallback);
        Add(binding, Text("手动绑定参考 · 勾选仅作核对", 18, strong: true), 24, 9, 300);
        Identify(PitAction(binding,"手机仪表",()=>DashboardGuide(game).ShowDialog(),326,8,119,37),"dashboard-game-guide");
        Add(binding, Text("仪表："+GameCatalog.DashboardLabel(game), 12, colors.Muted), 24, 39, 424, 22);
        Add(binding, Text(forza ? "游戏内打开「设置 → 控制 → 方向盘」" : truck
            ? "进入控制设置，选择方向盘并分别绑定三条轴" :
            game.Id=="acevo" ? "保留 Xbox 原键位；优先只绑定 vJoy X 转向，油刹及换挡按需。" :
            "在游戏内选择虚拟方向盘并按顺序绑定", 13, colors.Muted),
            24, 63, 477);
        var count = Text("", 14, colors.Good, align: TextAlignment.Right);
        var progress = new ProgressBar { Minimum = 0, Maximum = rows.Length, Background = colors.Edge, Foreground = colors.Good, BorderThickness = new Thickness(0) };
        Add(binding, count, 457, 14, 143);
        Add(binding, progress, 25, 93, 580, 4);
        Add(binding, Text("游戏里的动作", 12, colors.Muted), 61, 117, 170);
        Add(binding, Text("vJoy · 当前来源", 12, colors.Muted, align: TextAlignment.Right), 462, 117, 139);
        void Count()
        {
            int done = rows.Count(r => r.Checked(Find(game.Id)));
            count.Text = $"已核对 {done} / {rows.Length}";
            progress.Value = done;
        }
        for (int i = 0; i < rows.Length; i++)
        {
            var row = rows[i];
            int y = 144 + 45 * i;
            var check = new CheckBox { IsChecked = row.Checked(game), IsEnabled = row.Output.Assigned, VerticalContentAlignment = VerticalAlignment.Center, Template = ChecklistFrame, Foreground = colors.Accent, Background = colors.Recess, BorderBrush = colors.Edge };
            AutomationProperties.SetName(check, rows[i].Action);
            Add(binding, check, 26, y + 12, 25, 25);
            Add(binding, Text($"{i + 1:00}", 13, colors.Muted, digits: true), 60, y + 14, 38);
            Add(binding, Text(rows[i].Action, 15), 100, y + 12, 133);
            var origin = Text(Short(row.Output.Display, 23), 14, row.Output.Assigned ? colors.Muted : colors.Warm, align: TextAlignment.Right);
            origin.ToolTip = row.Output.Display;
            Add(binding, origin, 235, y + 12, 366);
            Add(binding, new Border { Background = colors.Edge }, 25, y + 44, 580, 1);
            check.Click += (_, _) =>
            {
                var profile = Find(game.Id);
                if (SaveGame(row.Mark(profile, check.IsChecked == true), false))
                    Count();
                else check.IsChecked = row.Checked(profile);
            };
        }
        Count();
        int bottom = 154 + 45 * rows.Length;
        var help = game.Id=="acevo" ?
            "混合控制未实测：若 Xbox 摇杆抢转向，仅清除原转向绑定。油刹正常则保留，需要时再绑定 Y/Z 或换挡；游戏 Steering Lock 与本软件角度一致。不写游戏文件。" :
            rows.Any(r => !r.Output.Assigned) ? "有未分配项。若游戏要求必填，请添加来源或在游戏允许时保留键盘操作。" :
            forza ? "手动绑定后按键盘 X 保存；使用导入配置则按 Esc 返回。以游戏内自定义键位为准。" :
            "按游戏要求补齐其他按键。打勾仅代表手动核对，不会写入游戏。";
        int helpHeight=game.Id=="acevo" ? 76 : 52;
        Add(binding, Text(help, 14, colors.Muted), 25, bottom, 571, helpHeight);
        Add(binding, Text("GameInput 备用通道的菜单/返回顺序与 XInput 不同，请在游戏内按实际键确认。", 13, colors.Warm), 25, bottom+helpHeight+2, 571, 42);
        if (game.Done != 0) Add(binding, Text("旧版勾选已保留为历史，请按动作重新核对。", 13, colors.Muted), 25, bottom+helpHeight+44, 460);
    }

    internal Window DashboardGuide(GameProfile game)
    {
        bool integrated = GameCatalog.TelemetryRoute(game?.Id) == GameCatalog.DashboardRoute.Integrated;
        var dialog = Dialog("手机仪表与游戏配置", 610, integrated ? 430 : 340);
        var body = (Canvas)dialog.Content;
        Add(body, Text(game?.Name ?? "未选择游戏", 18, strong:true), 24, 66, 560, 36);
        Add(body, Text("控制："+(game == null ? "未选择游戏" : GameCatalog.Status(game))+"　·　仪表："+GameCatalog.DashboardLabel(game), 14, colors.Muted), 24, 106, 560, 42);
        Add(body, Text(GameCatalog.DashboardExplanation(game), 15), 24, 149, 560, 66);
        if (integrated)
        {
            Add(body, Text("游戏设置 → HUD 和游戏玩法 → Data Out（数据输出）开启。将下面的本机地址与端口填入游戏，不是手机的 IP。", 14, colors.Muted), 24, 218, 562, 55);
            Add(body, Text("IP　127.0.0.1", 16, strong:true), 24, 280, 188, 33);
            var address = Action("复制 IP",()=>CopyDashboardValue("127.0.0.1"));
            Identify(address,"dashboard-copy-ip");
            Add(body,address,175,273,104,37);
            Add(body, Text("端口　"+RaceFeed.Port, 16,strong:true), 300, 280, 170, 33);
            var port=Action("复制端口",()=>CopyDashboardValue(RaceFeed.Port.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            Identify(port,"dashboard-copy-port");
            Add(body,port,480,273,106,37);
            Add(body,Text("在手机配对页勾选接收实时仪表并扫码，在首页连接设备并启动，再切到地平线 4。实际收到数据才显示车速、挡位和转速。",14,colors.Muted),24,323,560,55);
        }
        else
            Add(body,Text("你仍可尝试手机转向和触控（需游戏接受虚拟方向盘）。未收到游戏数据时只显示输入，不显示虚构车速或挡位。本软件未自动修改游戏文件。",14,colors.Muted),24,219,560,70);
        Add(body,Action("关闭",dialog.Close,true),480,integrated?380:291,106,36);
        return dialog;
    }

    private void CopyDashboardValue(string value)
    {
        try { Clipboard.SetText(value); }
        catch (Exception error) { Banner("复制失败，请手动填写："+value+"。"+Engine.Friendly(error)); }
    }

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
        var dialog = new SaveFileDialog { Filter = "JSON 配置 (*.json)|*.json", FileName = $"Pad2Wheel-{game.Id}.json", AddExtension = true };
        if (dialog.ShowDialog(this) != true) return;
        try { File.WriteAllText(dialog.FileName, Profiles.Json(game with { Executable = null, Allowed = false, SteamInputOff = false, Done = 0, CheckedActions = null })); }
        catch (Exception error) { Banner(error.Message); }
    }

    private void Settings()
    {
        PitTitle("04","全局设置与安全","软件默认值   /   单个游戏可以单独指定反馈与输出设置");
        PitAction(canvas,"环境与安装指引  ›",()=>SetupChecklist(),1340,31,218,47);
        Canvas app = Panel(canvas, 42, 112, 750, 316);
        Add(app, Text("运行方式", 22, strong: true), 23, 22, 340);
        Setting(app, "白名单自动切换", "关闭自动切换后，只有选中的白名单游戏位于前台才输出", 69,
            store.Settings.AutoSwitch, value => UpdateSettings(store.Settings with { AutoSwitch = value }, true));
        Setting(app, "进游戏暂停画面刷新", "仪表画面暂停时，后台继续处理体感", 146,
            store.Settings.Freeze, value => UpdateSettings(store.Settings with { Freeze = value }, true));
        Add(app, Text("全局回中快捷键", 16, strong: true), 25, 215, 250);
        Add(app, Text("Ctrl + Alt +", 17, colors.Muted), 25, 257, 113);
        var key = hotkeyField = Input(store.Settings.Hotkey, "快捷键字母", 1);
        Identify(key, "hotkey-input");
        Add(app, key, 148, 248, 80, 39);
        Add(app, Action("保存", () =>
        {
            try
            {
                string letter = key.Text.Trim().ToUpperInvariant();
                if (!Profiles.ValidKey(letter)) { Banner("请填写 A 至 Z 的一个字母。"); return; }
                if (!TryHotkey(letter)) { Banner("这个快捷键已被占用，原设置保留。"); Register(); return; }
                UpdateSettings(store.Settings with { Hotkey = letter }, true, keepEntry: false);
            }
            catch (Exception error) { Register(); Banner(error.Message); }
        }), 242, 248, 92, 39);
        Add(app, Text("体感断流达到 250 毫秒时，方向回中、扳机松开。恢复数据后按提示回中。", 13, colors.Muted), 25, 288, 692, 27);

        Canvas appearance = Panel(canvas, 808, 112, 750, 150);
        Add(appearance, Text("外观", 22, strong: true), 23, 16, 210);
        Identify(PitAction(appearance, "界面动效 · " + MotionLook.Name(store.Settings.Motion) + "  ›", ChooseInterfaceMotion,
            238, 14, 210, 36), "interface-motion-settings");
        Identify(PitAction(appearance, "底座动效 · " + EffectLook.Name(store.Settings.Effect) + "  ›", ChooseEffects,
            462, 14, 265, 36), "effect-settings");
        AppearanceOptions(appearance, 59, ApplyAppearance);

        Canvas rates = Panel(canvas, 808, 278, 750, 150);
        Add(rates, Text("全局输出频率", 22, strong: true), 23, 22, 290);
        Add(rates, Text("自动  ·  随新输入更新", 17, colors.Ready, strong: true), 23, 67, 635, 32);
        Add(rates, Text("在底座的「波形与链路诊断」查看实际输出。手机采样率和画面帧率不是输出频率。", 14, colors.Muted), 23, 102, 702, 41);

        StretchPanel(app,.48);
        Lower(app,210,.38);
        foreach(FrameworkElement control in app.Children.OfType<FrameworkElement>().Where(c=>Canvas.GetTop(c) is >=146 and <210))
            AnchorY(control,.17);
        StretchPanel(appearance,.24);
        StretchPanel(rates,.24);
        AnchorY((FrameworkElement)rates.Parent,.24);
        Lower(appearance,59,.12);
        Lower(rates,59,.12);
        AddGlobalGrip();
        Canvas protection = Panel(canvas, 42, 579, 1516, 137);
        Add(protection, Text("安全与恢复", 22, strong: true), 23, 14, 390);
        Add(protection, Text("手柄按已核对的输入通道工作。切到桌面或其他游戏时，方向盘自动回中并释放输出。", 15),
            23, 45, 1074);
        Add(protection, Text("彻底卸载只移除本版本的手动采样服务及其运行文件。原厂驱动与 Windows 安全设置无须改动。", 14, colors.Muted),
            23, 69, 1074);
        var master = new Canvas();
        Add(protection,master,1159,19,323,95);
        Add(protection,new Border { Background=colors.Edge },1138,15,1,107);
        AddIsolationMaster(master);
        Add(protection, Action("恢复全局默认设置", ResetPreferences), 23, 97, 177, 34);
        Add(protection, Action("彻底卸载体感服务", RemoveService), 216, 97, 177, 34);
        Add(protection, Action("安全停止并退出", Close), 409, 97, 177, 34);
        if(G7CaptureStorage.Exists(Diagnostics.Root))
            Add(protection, Action("重新识别 G7 输入", () =>
            {
                if(engine.Busy || changingHost || clearing){Banner("请先安全停止，重新识别尚未开始。");return;}
                try{G7CaptureStorage.Clear(Diagnostics.Root);Rebuild();Banner("已清除本机 G7 输入识别。下次连接时重新识别。");}
                catch(Exception error){Banner(Engine.Friendly(error));}
            }),602,97,177,34);
        StretchPanel(protection,.33);
        AnchorY((FrameworkElement)protection.Parent,.67);
        Lower(protection,97,.25);
        AnchorY(master,.16);
        if (store.Skipped > 0)
            Add(protection, Text($"已保留并跳过 {store.Skipped} 个无法识别的配置文件。", 14, colors.Warm), 798, 99, 300, 31);
        AddUpdates();
    }

    private void UpdateSettings(Preferences preferences, bool redraw, bool keepEntry = true)
    {
        string unfinished = page == "settings" && preferences.Hotkey == store.Settings.Hotkey &&
            keepEntry ? hotkeyField?.Text : null;
        store.Save(preferences);
        Route();
        if (redraw) Rebuild();
        if (unfinished != null) hotkeyField.Text = unfinished;
    }

    private void ResetPreferences()
    {
        Window dialog = Dialog("恢复全局默认设置", 492, 210);
        Canvas body = (Canvas)dialog.Content;
        Add(body, Text("恢复主题、界面动效、白名单总开关、省电、快捷键和全局握把反馈。各游戏的单独设置不变。", 15), 24, 70, 441, 58);
        Add(body, Action("取消", dialog.Close), 255, 153, 90, 37);
        Add(body, Action("恢复", () =>
        {
            if (!TryHotkey("C")) { Register(); Banner("默认快捷键已被占用。"); return; }
            UpdateSettings(new Preferences(Selected: selected, SkipGameWelcome:store.Settings.SkipGameWelcome, LastViewedGame:store.Settings.LastViewedGame), true, keepEntry: false);
            dialog.Close();
        }, true), 354, 153, 112, 37);
        dialog.ShowDialog();
    }

    private bool mappedHomeArmPending;
    private long mappedHomeRequests,mappedHomeSubmittedAt;
    private void Calibrate()
    {
        if(Map.IsKp40Trial)
        {
            var view=Snapshot;
            if(mappedHomeArmPending||view.MappedArmed)return;
            if(view is {Running:true,Stage:4,MappedCanArm:true,MappedArmed:false}&&Current.Allowed)
            {
                mappedHomeArmPending=true;
                mappedHomeRequests=view.MappedProgress?.ArmRequests??0;
                mappedHomeSubmittedAt=Stopwatch.GetTimestamp();
                if(homeCalibrate!=null)homeCalibrate.IsEnabled=false;
                engine.Request("mapped-arm:"+Current.Id);
            }
            else OpenMappedCalibration();
            return;
        }
        if (!engine.Busy) { Banner("请先启动体感服务，等到手柄送来数据。"); return; }
        Window dialog = Dialog("60° 手持快速校准", 596, 338);
        Canvas body = (Canvas)dialog.Content;
        var stepMotion=AddCalibrationSteps(body);
        CockpitButton calibrationCue=null;
        var message = Text("", 14, colors.Accent);
        Add(body, message, 26, 199, 536, 56);
        bool sawCalibration = false;
        int seenStage=-1;
        Brush previousStage=CockpitPolish.Tint(colors.Accent,132);
        var stages=new Border[3];
        for(int i=0;i<stages.Length;i++)
        {
            stages[i]=new Border{Background=colors.Edge,CornerRadius=new CornerRadius(2),IsHitTestVisible=false};
            Add(body,stages[i],26+i*181,257,171,4);
        }
        var start = Action("开始校准", () => { sawCalibration = false;seenStage=-1;foreach(var bar in stages)bar.Background=colors.Edge;engine.Request("calibrate"); }, true);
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
            int shown=s.Running && s.Fresh && sawCalibration && s.Stage is >=1 and <=3 ? s.Stage : 0;
            if(shown!=seenStage)
            {
                seenStage=shown;
                for(int i=0;i<stages.Length;i++)
                    stages[i].Background=i+1==shown?colors.Accent:i+1<shown?previousStage:colors.Edge;
            }
            center.IsEnabled = s.Stage == 3 && s.Fresh;
            start.IsEnabled = s.Running && s.Stage is not (1 or 2);
            PaintCalibrationMotion(stepMotion,shown,dialog);
            PointCue(ref calibrationCue,center.IsEnabled?center:shown==0&&start.IsEnabled?start:null,
                InterfaceCueMode(dialog),colors.Accent);
            if (sawCalibration && s.Stage == 4) dialog.Close();
        };
        dialog.Deactivated+=(_,_)=>{foreach(var ink in stepMotion)ink.Clear();PointCue(ref calibrationCue,null,MotionLook.Off,null);};
        dialog.Closed += (_, _) => { updates.Stop(); engine.Request("cancel"); };
        dialog.Loaded += (_, _) => { message.Text = engine.State.Message; updates.Start(); };
        dialog.ShowDialog();
    }

    internal void BeginHardware(bool offerDashboard = false, HomeInputTicket chosen = null, bool checkedSavedRoles=false)
    {
        var inputRoute = InputReport.Route(Map.Steering);
        void Block(InputFault reason) => inputReport.Block(inputRoute, reason);
        void StartInput(PhoneInput phone)
        {
            try { engine.Start(true, Map.Bind(phone) with { HomeInput = chosen, CheckedSavedRoles=checkedSavedRoles }); }
            catch (Exception error)
            {
                Block(InputReport.Classify(error, InputPhase.StartGate));
                throw;
            }
        }
        if (isolationBusy) { Block(InputFault.BusyClosing); Banner("正在切换防抢输入，请稍候。"); return; }
        if (changingHost || clearing) { Block(InputFault.BusyClosing); return; }
        if (!portPreviewClosed.IsCompleted) { Block(InputFault.BusyClosing); Banner("外设预览仍在关闭。请稍等，再启动底座。"); return; }
        if (!Map.CanStart) { Block(InputFault.ChooseSource); Navigate("devices"); Banner("请先指定转向来源。"); return; }
        if (phoneSteering)
        {
            if (phoneHost?.Connected != true)
            {
                Block(InputFault.WaitingForPair);
                OpenPhonePanel();
                if (selectedLan != null && phoneHost == null) _ = StartPhone();
                return;
            }
            StartInput(phoneHost.Input);
            return;
        }
        void StartAndOfferDashboard()
        {
            StartInput(null);
            if (offerDashboard && Map.Dashboard == Source.Phone && phoneHost?.Connected != true)
                OpenPhonePanel();
        }
        if(Map.IsKp40Trial)
        {
            if(chosen?.Kind!=HomeInputKind.Kp40Mapped||!EnableMappedNotifications())
            { Block(InputFault.ChooseSource); Banner("需重新明确选择北通实验；设备通知未确认时不启动。");return; }
            StartInput(null);return;
        }
        if (Map.Steering == Source.External) { StartAndOfferDashboard(); return; }
        if (!ServiceAccess.Admin)
        {
            if(draft?.Dirty==true) { Block(InputFault.ChooseSource); Banner("提权会重启软件，请先保存或放弃设备草稿。"); return; }
            if (phoneHost != null || changingHost || RoutingCleanupUnconfirmed)
            { Block(InputFault.ChooseSource); Banner("请先安全停止并关闭手机配对，再切换至管理员窗口。"); return; }
            Block(InputFault.WaitingAdmin);
            try { ServiceAccess.RelaunchElevated("--start"); closing = true; Close(); }
            catch (Exception error) { Block(InputFault.AdminRejected); Banner(Engine.Friendly(error)); }
            return;
        }
        // Only a selected, elevated GameInput route may request capture. No motion
        // service or vJoy is opened until the mapping has been completed.
        if(chosen?.UsesGameInput==true && !PrepareG7Controls(chosen))return;
        StartAndOfferDashboard();
    }

    private void StartOrStop()
    {
        if (changingHost || clearing) return;
        if (engine.Busy) StopDialog(exit: false);
        else OpenHomeConnections();
    }

    private void InterceptClose(object sender, CancelEventArgs args)
    {
        if (closing) return;
        args.Cancel = true;
        if (isolationBusy || changingHost) return;
        Dispatcher.BeginInvoke(RequestExit);
    }

    private void RequestExit()
    {
        if(!LeaveDraft(exiting:true))return;
        if(page=="devices"&&draft==null)Rebuild();
        StopDialog(exit:true);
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
            Identify(dismiss,"safe-stop-cancel");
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
                    if (exit || phoneHost?.Steering == true)
                    {
                        try { await StopPhone(); pairingOpen = false; }
                        catch when (exit && report.Confirmed)
                        {
                            // This process can be exited after an explicitly acknowledged
                            // phone close failure; never report it as a confirmed cleanup/save.
                            message.Text = "输出已释放，但手机配对没有确认关闭。未保存设备分配。可手动退出后重新打开。";
                            finished = true;
                            run.Content = "仍然退出";
                            return;
                        }
                    }
                    Rebuild();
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
        if(mappedNotification!=0&&!engine.Busy)DisableMappedNotifications();
        RefreshDevices(s);
        RefreshPairing();
        if (page == "home")
        {
            homeStart.Content = s.Running ? "安全停止" : "连接设备";
            homeStart.IsEnabled = !changingHost && !clearing;
            homeCenter.IsEnabled = s.Fresh && s.Stage >= 3;
            if(Map.IsKp40Trial&&homeCalibrate!=null)
            {
                if(mappedHomeArmPending)
                {
                    if((s.MappedProgress?.ArmRequests??0)>mappedHomeRequests)
                        mappedHomeArmPending=false;
                    else if(!s.Running||!s.Fresh||(Stopwatch.GetTimestamp()-mappedHomeSubmittedAt)/(double)Stopwatch.Frequency>5)
                    {
                        mappedHomeArmPending=false;
                        if(s.Running&&!verifying)engine.InvalidateMapped(Kp40Mapped.Kp40InputFault.Cancelled);
                    }
                }
                homeCalibrate.Content=mappedHomeArmPending?"正在确认启用…":s.MappedArmed?"已启用 · 切回游戏":s.MappedSteering&&s.Stage==4?"启用方向盘":"校准方向盘";
                homeCalibrate.IsEnabled=!mappedHomeArmPending&&!s.MappedArmed;
            }
            else mappedHomeArmPending=false;
        }
        var (wheelState, wheelColor) = WheelStatus(s);
        Set(outputState, "● " + wheelState, wheelColor);
        RefreshCockpitHeader(wheelState,wheelColor,s.Running && s.Fresh);
        if (page=="home") Set(serviceNote, Map.IsKp40Trial||s.MappedSteering&&s.Running?s.Running?s.Fresh?"● 官方映射链路就绪":"● 等待映射输入":"● 映射已停止":s.Running ? s.Fresh ? "● 体感服务运行中" : "● 等待数据" : "● 服务已停止", s.Fresh ? colors.Good : colors.Muted);
        if (page=="home") RefreshPit(s, wheelState, wheelColor);
        if (matchLabel is not null && page != "home" && page != "settings")
            Set(matchLabel, s.Game == page ? "● 已命中前台" : Find(page).Allowed ? "已列入名单" : "未加入",
                s.Game == page ? colors.Good : colors.Muted);
        SubscribeRendering(Animate(s));
        if (gauge is null) return;
        if (store.Settings.Freeze && s.Live && !IsActive && !showSample)
        {
            road?.Sample(null,false,false);
            effects?.Clear();
            Set(liveNote,"按设置暂停画面刷新；方向盘仍在输出。",colors.Muted);
            return;
        }

        var displayed = store.Games.FirstOrDefault(item => item.Id == s.Game) ?? Current;
        int inputRange=Map.PhoneHandheld?GameProfile.PhoneHandheldRange:displayed.Range;
        if(Map.IsKp40Trial)
        {
            Set(rangeInfo,"官方映射 ±100%");Set(deadzoneInfo,s.MappedDeadzone>0?$"本轮中心区 ±{s.MappedDeadzone:P1}":"等待中心确认");
            Set(limitsInfo,"仅比例转向、油刹  /  非物理角度  /  原物理按键保留");
        }
        else
        {
            Set(rangeInfo, Map.PhoneHandheld ? $"手机手持 {inputRange}°" : $"{inputRange}° 满舵");
            Set(deadzoneInfo, $"死区 ±{displayed.Deadzone:F1}°");
            Set(limitsInfo, Map.PhoneHandheld ? $"vJoy 设备 1   /   手持左右各 {inputRange / 2}°   ·   游戏保存 {displayed.Range}° 不变" :
                $"输出目标   vJoy 设备 1    /    左右各 {inputRange / 2}°");
            gauge.Range=inputRange;
        }
        if (!renderAttached) DrawPose(s);
        if (detailsOpen) Timing(s);
        Set(inputRate, s.InputRate > 0 ? $"{s.InputRate:F1} Hz" : "—");
        Set(outputRate, s.OutputRate > 0 ? $"{s.OutputRate:F1} Hz" : "—");
        Set(brake, Map.Pedals == Source.None ? "关闭" : s.Fresh ? $"{s.Brake / 255.0:P0}  ·  {s.Brake}" : "—");
        Set(throttle, Map.Pedals == Source.None ? "关闭" : s.Fresh ? $"{s.Throttle / 255.0:P0}  ·  {s.Throttle}" : "—");
        bool showPedals = s.Fresh && Map.Pedals != Source.None;
        PedalValue(brakeBar, showPedals ? s.Brake : (byte)0);
        PedalValue(throttleBar, showPedals ? s.Throttle : (byte)0);
        string note = s.Message;
        if (s.Running && s.Ambiguous) note = "多个手柄或插槽已变更，已暂停。请只保留一只 XInput 手柄并重新启动。";
        else if (s.Running && s.ExternalIssue != null) note = s.ExternalIssue + "。请点外设连接与校准重连，恢复后手动回中。";
        else if (Map.UsesPad && s.Running && s.MotionReady && !s.PadReady && !s.Fresh)
            note = "缺少已分配的 XInput 手柄，已暂停。请检查手柄或在设备页关闭不需要的通道。";
        else if (!s.Running && !Map.CanStart) note = "点击「连接设备」，选择本次的转向来源。";
        else if (phoneSteering && !s.Running && s.Message is "体感服务未启动。" or "体感服务已停止。")
            note = phoneHost?.Connected == true ? "手机已连接。请启动，再将手机摆正停稳并回中。" : "先扫码连接手机，再启动、摆正、回中。";
        if (!s.MappedSteering && s.Running && s.Fresh && s.Stage == 4 && !s.Live && !s.ResumePending && s.Game.Length == 0)
            note = (note == "体感已恢复，方向盘已就绪。" ? "体感已恢复。" : "") +
                "当前没有白名单游戏在前台。切回游戏，松开已分配的输入即可续用。";
        if (s.Recenter && s.Fresh && phoneSteering && !s.Ambiguous && s.ExternalIssue == null)
            note = (s.Preview.HasValue ? "" : "基准已失效。") +
                (s.CenterHint switch
                {
                    "release" => "先松开扳机和按键，再点「一键回中」。",
                    "mount" => "请把手机立起，屏幕朝向自己，不要平放。",
                    "moving" => "摆正手机并保持静止半秒，再点「一键回中」。",
                    "ready" => "手机已停稳。现在可以点「一键回中」。",
                    _ => "等待有效输入。请查看设备状态。"
                });
        if (!s.MappedSteering && !s.Running && inputReport.Current is { Result: InputResult.Failed } failed &&
            failed.Fault != InputFault.Unknown)
            note = InputReport.FaultText(failed.Fault) + "  可点「查看并导出诊断」。";
        if (!s.MappedSteering && s.Live && s.ExternalIssue==null && !s.Ambiguous) note = "vJoy 设备 1 正在输出 · " + (store.Games.FirstOrDefault(g=>g.Id==s.Game)?.Name ?? s.Game);
        Set(liveNote, note, s.ResumePending || s.Recenter && !s.Fresh ? colors.Warm : colors.Muted);
        liveNote.ToolTip = note;
        long now = Stopwatch.GetTimestamp();
        if (!s.MappedSteering && now != lastVisualTick && s.Running && (!phoneSteering || s.Stage == 4 || s.Preview.HasValue))
        {
            trace.Add(s.DisplayAngle, s.Fresh && s.FrameAt != drawnFrame ? 0.75 : 0);
            lastVisualTick = now;
            drawnFrame = s.FrameAt;
        }
    }

    private (string, Brush) WheelStatus(Telemetry s)
    {
        if (!s.Running) return ("未启动", colors.Muted);
        if(s.MappedSteering)return (MappedRunUi.Status(s),s.Live?colors.Good:!s.Fresh?colors.Warm:s.Stage==4?colors.Ready:colors.Muted);
        if (s.Ambiguous) return ("手柄冲突 · 已暂停", colors.Warm);
        if (s.Recenter && !s.Fresh) return ("等待设备 · 暂停输出", colors.Warm);
        if (s.Recenter) return ("等待手动回中", colors.Warm);
        if (s.Live) return ("方向盘输出中", colors.Good);
        if (s.ResumePending || s.Stage == 4 && !s.Fresh) return ("保护暂停", colors.Warm);
        if (s.Stage != 4) return ("待校准", colors.Muted);
        if (s.Game.Length > 0) return (Map.Pedals == Source.Pad ? "待命 · 松开扳机开始" : "待命 · 松开输入开始", colors.Warm);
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
        MappedWindowMessage(msg,wParam);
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
        var body = new Canvas { Background = CockpitPolish.Finish(colors.Panel), Width = width, Height = height };
        // Fit all overlays (not only Add Game) to the owner's monitor. The
        // caller still receives the original design canvas, including in previews.
        var work = SystemParameters.WorkArea;
        if (hook != null && TryMonitor(hook.Handle, out var info))
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            work.Width = (info.Work.Right - info.Work.Left) / dpi.DpiScaleX;
            work.Height = (info.Work.Bottom - info.Work.Top) / dpi.DpiScaleY;
        }
        double scale = PitMetrics.DialogScale(work.Width, work.Height, width, height);
        if (scale < 1)
        {
            host.Width = width * scale;
            host.Height = height * scale;
            body.LayoutTransform = new ScaleTransform(scale, scale);
        }
        AttachStyles(host, colors);
        host.SourceInitialized += (_,_)=>ApplyFrame(host,colors.Light);
        host.Content = body;
        Add(body, Text(title, 21, strong: true), 23, 16, width - 70, 35);
        Add(body, Action("×", host.Close, chrome: true, tip: "关闭"), width - 50, 13, 33, 30);
        Add(body, new Border { Background = colors.Edge }, 0, 51, width, 1);
        host.PreviewKeyDown += (_, args) => { if (args.Key == Key.Escape) host.Close(); };
        if(!verifying)
        {
            host.Loaded+=(_,_)=>CockpitPolish.Enter(body,CanAnimateInterface(host));
            host.Deactivated+=(_,_)=>CockpitPolish.CancelEntrance(body);
            host.Closed+=(_,_)=>CockpitPolish.CancelEntrance(body);
        }
        return host;
    }

    private void Banner(string message)
    {
        var dialog = Dialog("Pad2Wheel", 522, 227);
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
        var button = new CockpitButton
        {
            PolishEnabled = MotionLook.Key(store.Settings.Motion)==MotionLook.Full && (!verifying || motionFixture) && !chrome && !nav,
            Content = title,
            FontFamily = FontFamily, FontWeight = primary ? FontWeights.Bold : FontWeights.SemiBold, FontSize = nav ? 15 : 13,
            Background = primary ? colors.Solid : nav || chrome ? Brushes.Transparent : colors.Panel,
            Foreground = primary ? colors.SelectedInk : colors.Ink,
            BorderBrush = nav || chrome ? Brushes.Transparent : colors.Edge, Padding = nav ? new Thickness(22, 0, 6, 0) : new Thickness(5, 0, 5, 0),
            HorizontalContentAlignment = nav ? HorizontalAlignment.Left : HorizontalAlignment.Center,
            Cursor = Cursors.Hand, Template = ButtonFrame, ToolTip = tip
        };
        if (tip is not null) AutomationProperties.SetName(button, tip);
        button.Click += (_, _) => { try { run(); } catch (Exception error) { if(verifying)throw; Banner(error.Message); } };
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
