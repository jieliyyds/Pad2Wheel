using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace G7Pro;

internal sealed partial class MainWindow
{
    private const string VJoyRelease = "https://github.com/BrunnerInnovation/vJoy/releases/tag/v2.2.2.0";
    private bool offeredFirstRun;

    internal void FirstRun()
    {
        if (offeredFirstRun) return;
        offeredFirstRun = true;
        if (store.NeedsSetupGuide()) SetupChecklist(true);
    }

    private bool autoVJoyAttempted;
    internal void SetupChecklist(bool first = false, Func<string> readAxes = null,
        Func<GuideDrivers.Card> readHide = null, Action openGameChooser = null, int initialStep = 0,
        Func<VJoyFirstSetup.Snapshot> readFirstSetup = null,
        Func<Task<VJoyFirstSetup.Result>> applyFirstSetup = null, Func<bool> confirmFirstSetup = null)
    {
        var dialog = new Window
        {
            Owner = IsVisible ? this : null,
            Title = "Pad2Wheel · 首次使用指南", Width = 756, Height = 580, FontFamily = FontFamily,
            ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, WindowStyle = WindowStyle.None,
            WindowStartupLocation = IsVisible ? WindowStartupLocation.Manual : WindowStartupLocation.CenterScreen,
            Background = colors.Panel, Foreground = colors.Ink, UseLayoutRounding = true, SnapsToDevicePixels = true
        };
        AttachStyles(dialog, colors);
        var shell = new Grid { Margin = new Thickness(30, 0, 30, 0) };
        foreach (var h in new[] { new GridLength(61), new GridLength(37), new GridLength(1, GridUnitType.Star), new GridLength(70) })
            shell.RowDefinitions.Add(new RowDefinition { Height = h });
        dialog.Content = shell;
        var header = new DockPanel { LastChildFill = true };
        var close = Action("×", dialog.Close, chrome:true, tip:"关闭指引");
        close.Height = 34; close.Width = 38; DockPanel.SetDock(close, Dock.Right);
        header.Children.Add(close);
        var wordmark = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        wordmark.Children.Add(GuideIcon("brand",colors.Accent,24));
        wordmark.Children.Add(new TextBlock { Text = "Pad2Wheel", Margin = new Thickness(10,0,0,0),
            FontFamily = Digits, FontSize = 21, FontWeight = FontWeights.SemiBold, Foreground = colors.Ink });
        var divider = Text(first ? "首次使用" : "使用指引",13,colors.Muted);
        divider.Margin = new Thickness(14,3,0,0);
        if (SystemParameters.HighContrast) divider.Foreground = SystemColors.WindowTextBrush;
        wordmark.Children.Add(divider);
        header.Children.Add(wordmark); shell.Children.Add(header);

        var progress = new UniformGrid { Rows = 1, Columns = 4 };
        Grid.SetRow(progress,1); shell.Children.Add(progress);
        var scroller = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, PanningMode = PanningMode.VerticalOnly,
            Focusable = false };
        Grid.SetRow(scroller,2); shell.Children.Add(scroller);
        var content = new StackPanel { Margin = new Thickness(0,12,11,10) };
        scroller.Content = content;

        var footer = new DockPanel { LastChildFill = false, VerticalAlignment = VerticalAlignment.Center };
        var foot = new Border { BorderBrush=colors.Edge, BorderThickness=new Thickness(0,1,0,0), Child=footer };
        Grid.SetRow(foot,3); shell.Children.Add(foot);

        var rotation = new RotateTransform();
        string[] names = ["准备", "连接", "校准", "试车"];
        string[] titles = ["先让游戏认出方向盘", "选好你的设备组合", "把转向校准到正中", "第一次进游戏"];
        string[] subtitles = ["应用解压即用，下面只读检查。", "设备与通道 → 选角色 → 保存分配。",
            "只校准负责转向的设备。", "校准完成，不代表游戏已经绑好方向盘。"];
        int step = Math.Clamp(initialStep, 0, 3), variant = Map.Steering == Source.Phone ? 1 : 0;
        bool alive = true, checking = false, narrow = false, visitGameSettings = false, configuringVJoy = false;
        VJoyFirstSetup.Snapshot firstSetup = null;
        string firstSetupResult = null;
        bool SetupBusy() => engine.Busy || isolationBusy || changingHost || clearing || RoutingCleanupUnconfirmed;
        Action follow = null;
        GuideDrivers.Card joy = null, hide = null;
        StackPanel driverStage = null;
        TextBlock observedText = null;
        var progressBars = new List<Border>();
        Button back = null, next = null, guideFollow=null, guideDiagnostic=null;
        CockpitButton guideCue=null;
        OnboardingProgress Evidence() => OnboardingProgress.Read(Snapshot,inputReport.Current,Current,
            joy?.Tone == GuideDrivers.State.Ready,RoutingCleanupUnconfirmed);
        void RefreshEvidence()
        {
            var state = Evidence();
            for(int i=0;i<progressBars.Count;i++)
            {
                bool done = i switch {0=>state.DriverReady,1=>state.InputReady,2=>state.CenterReady,3=>state.Live,_=>false};
                progressBars[i].Background=i==step?colors.Accent:done?colors.Good:colors.Edge;
            }
            if(observedText!=null)Set(observedText,state.Detail(step));
            Button target=OnboardingCue(step,state,checking||configuringVJoy,SetupBusy()) switch
            {
                GuideCue.Action=>guideFollow,GuideCue.Diagnostic=>guideDiagnostic,GuideCue.Advance=>next,_=>null
            };
            PointCue(ref guideCue,target,InterfaceCueMode(dialog),target==next?target?.Foreground??colors.Accent:colors.Accent);
        }

        Button Follow(string label, Action perform)
        {
            if (verifying) return null;
            var button = Button(label, () => { follow = perform; dialog.Close(); });
            button.HorizontalAlignment = HorizontalAlignment.Left;
            button.Margin = new Thickness(0,0,0,9);
            content.Children.Add(button);
            return button;
        }

        void BrowseOfficial(string url)
        {
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
            catch { MessageBox.Show(dialog, "未能打开默认浏览器。可手动访问：\n" + url, "官方发布页"); }
        }

        Button Button(string label, Action run, bool primary = false, double width = double.NaN)
        {
            var element = Action(label,run,primary);
            element.Padding = new Thickness(13,0,13,0);
            element.Width = width; element.Height = 37;
            AutomationProperties.SetName(element,label);
            return element;
        }

        TextBlock hint = null;
        back = Button("‹  上一步",()=>{if(!configuringVJoy && step>0){step--;ShowStep();}},false,102);
        next = Button("下一步  ›",()=>{if(configuringVJoy)return;if(step==3)dialog.Close();else{step++;ShowStep();}},true,116);
        var skip = Button("跳过",dialog.Close,false,67);
        ToolTipService.SetToolTip(skip,"关闭后不再自动弹出；可从全局设置重新打开。");
        DockPanel.SetDock(next,Dock.Right); footer.Children.Add(next);
        back.Margin = new Thickness(0,0,10,0); DockPanel.SetDock(back,Dock.Right); footer.Children.Add(back);
        DockPanel.SetDock(skip,Dock.Left); footer.Children.Add(skip);
        hint = Text("全局设置中可重看",12,colors.Muted);
        hint.Margin = new Thickness(12,0,0,0); hint.VerticalAlignment = VerticalAlignment.Center;
        footer.Children.Add(hint);

        Brush Tone(GuideDrivers.Card result) => result?.Tone switch {
            GuideDrivers.State.Ready => colors.Good, GuideDrivers.State.Advice => colors.Warm, _ => colors.Muted };

        Border Card(UIElement inside, Thickness padding) => new()
        {
            Background = colors.Recess, BorderBrush = colors.Edge, BorderThickness = new Thickness(1),
            Padding = padding, CornerRadius = new CornerRadius(12), Child = inside
        };

        FrameworkElement Driver(string title, string purpose, string icon, GuideDrivers.Card state, string url)
        {
            var col = new StackPanel();
            var row = new DockPanel { LastChildFill = true, Margin = new Thickness(0,0,0,9) };
            var glyph = GuideIcon(icon,colors.Accent,28);
            glyph.Margin = new Thickness(0,0,9,0);
            DockPanel.SetDock(glyph,Dock.Left); row.Children.Add(glyph);
            var titleGroup = new StackPanel();
            titleGroup.Children.Add(Text(title,17,strong:true));
            titleGroup.Children.Add(Text(purpose,12,colors.Muted));
            row.Children.Add(titleGroup); col.Children.Add(row);
            var status = Text(state?.Status ?? "正在检测…",15,Tone(state),strong:true);
            col.Children.Add(status);
            col.Children.Add(new TextBlock {
                Text = state?.Detail ?? (state is null && !checking ? "正在读取 Windows 状态。" : "只读检查，不改变设置。"),
                FontSize = 12.5, Foreground = colors.Muted, TextWrapping = TextWrapping.Wrap,
                MinHeight = narrow ? 18 : 41, Margin = new Thickness(0,3,0,0)
            });
            var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0,8,0,0) };
            if (state?.OfferDownload == true)
            {
                var go = Button("打开官方下载  ↗",()=>BrowseOfficial(url));
                go.Margin = new Thickness(0,0,6,4);
                buttons.Children.Add(go);
                if(title=="vJoy"&&state.Tone!=GuideDrivers.State.Ready)guideFollow=go;
            }
            var help = Button("设置方法",()=>ShowDriverHelp(title));
            AutomationProperties.SetName(help,title + " 设置方法");
            help.Margin = new Thickness(0,0,0,4);
            buttons.Children.Add(help);
            if(title=="vJoy"&&state?.Tone!=GuideDrivers.State.Ready)guideFollow??=help;
            col.Children.Add(buttons);
            return Card(col,new Thickness(14,12,14,12));
        }

        void ShowDriverHelp(string driver)
        {
            bool vjoy = driver == "vJoy";
            var help = new Window {
                Owner=dialog, Title=driver + " · 设置方法", ShowInTaskbar=false, ResizeMode=ResizeMode.NoResize,
                WindowStartupLocation=WindowStartupLocation.CenterOwner,
                Width=Math.Min(650,dialog.ActualWidth), Height=Math.Min(530,dialog.ActualHeight),
                FontFamily=FontFamily, Foreground=colors.Ink, Background=colors.Panel
            };
            AttachStyles(help,colors);
            var layout = new DockPanel { Margin=new Thickness(20,14,20,16) };
            var done = Button("返回引导",help.Close);
            done.IsCancel = true; done.HorizontalAlignment = HorizontalAlignment.Right;
            done.Margin = new Thickness(0,10,0,0); DockPanel.SetDock(done,Dock.Bottom);
            layout.Children.Add(done);
            var helpContent = new StackPanel();
            void Line(string title, string detail)
            {
                var heading=Text(title,15,strong:true);
                heading.Margin=new Thickness(0,0,0,4);
                helpContent.Children.Add(heading);
                var explanation=Text(detail,13,colors.Muted);
                explanation.TextWrapping=TextWrapping.Wrap;
                explanation.Margin=new Thickness(0,0,0,12);
                helpContent.Children.Add(explanation);
            }
            if (vjoy)
            {
                Line("1. 打开 Configure vJoy","在 Windows 开始菜单搜索 Configure vJoy。勾选左下角 Enable vJoy，选择顶部设备 1。");
                Line("2. 配置轴和按钮","在 Axes 勾上 X、Y、Z。Number of Buttons 建议设为 16；已有更多就保留。其余轴、POV 和力反馈保持原样，不点 Reset All。");
                Line("3. 应用并确认","有改动时点 Apply。返回 Pad2Wheel，点「重新检测」；显示「已就绪」即可。");
                var caption=Text("实机示例 · Configure vJoy 2.2.2.0（只看下面标出的项目）",12,colors.Muted);
                caption.TextWrapping=TextWrapping.Wrap; helpContent.Children.Add(caption);
                var visual = new Canvas { Width=586, Height=825, ClipToBounds=true };
                var picture = new Image { Width=586, Height=825, Stretch=Stretch.Uniform,
                    Source=new BitmapImage(new Uri("pack://application:,,,/Assets/Configure-vJoy-2220.png")) };
                AutomationProperties.SetName(picture,"Configure vJoy 设备 1 配置示例");
                visual.Children.Add(picture);
                void Mark(double x,double y,double w,double h)
                {
                    var outline=new Border { Width=w,Height=h,BorderBrush=Brushes.Red,BorderThickness=new Thickness(4),
                        CornerRadius=new CornerRadius(4),IsHitTestVisible=false };
                    Canvas.SetLeft(outline,x); Canvas.SetTop(outline,y); visual.Children.Add(outline);
                }
                Mark(24,93,41,29); Mark(50,210,60,91); Mark(228,209,97,43);
                Mark(244,605,100,44); Mark(13,779,141,33);
                helpContent.Children.Add(new Viewbox { MaxWidth=365, StretchDirection=StretchDirection.DownOnly,
                    Margin=new Thickness(0,8,0,0), HorizontalAlignment=HorizontalAlignment.Left, Child=visual });
            }
            else
            {
                Line("1. 没有重复输入就不用开","「已安装 · 未开启隐藏」是正常状态。只有游戏同时收到真实手柄和虚拟方向盘输入，才考虑防抢。");
                Line("2. G7 Pro 2.4G：优先用软件的防抢入口","退出游戏，先安全停止底座，再到对应的「游戏配置」页，找到「防抢 · 仅 G7 Pro 2.4G」。核对游戏程序和接收器，再按页面提示开启。");
                Line("3. 已经在 HidHide 配过规则？","Pad2Wheel 不接管外部规则。请在 原工具核对：普通模式须放行本目录的 Pad2Wheel.exe 和 G7Pro.Motion.exe，不要放行游戏。反向模式则相反，名单是要屏蔽的程序。不要清空原规则或隐藏 vJoy。");
                Line("4. 确认结果","返回这里点「重新检测」。最后进游戏，确认虚拟方向盘仍可用，并且一次操作不会响应两次。");
            }
            layout.Children.Add(new ScrollViewer { Content=helpContent, VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled });
            help.Content=layout;
            help.ShowDialog();
        }

        void ShowDrivers()
        {
            if (step != 0 || driverStage is null) return;
            PointCue(ref guideCue,null,MotionLook.Off,null);
            guideFollow=null;
            driverStage.Children.Clear();
            var cards = new Grid();
            var joyCard = Driver("vJoy","给游戏提供方向盘 · 必需","wheel",joy,VJoyRelease);
            var hideCard = Driver("HidHide","避免手柄抢输入 · 按需","shield",hide,InputIsolation.DownloadPage);
            if (narrow)
            {
                var vertical = new StackPanel();
                joyCard.Margin = new Thickness(0,0,0,8);
                vertical.Children.Add(joyCard); vertical.Children.Add(hideCard); cards.Children.Add(vertical);
            }
            else
            {
                cards.ColumnDefinitions.Add(new ColumnDefinition());
                cards.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
                cards.ColumnDefinitions.Add(new ColumnDefinition());
                Grid.SetColumn(hideCard,2);
                cards.Children.Add(joyCard); cards.Children.Add(hideCard);
            }
            driverStage.Children.Add(cards);
            if (!checking && !configuringVJoy && !autoVJoyAttempted && !SetupBusy() &&
                firstSetup != null && VJoyFirstSetup.Plan(firstSetup)==VJoyFirstSetup.Decision.CreateMissing)
            {
                var init=Button("自动创建缺失的 vJoy 设备 1",()=>_ = CreateVJoy());
                AutomationProperties.SetName(init,"自动创建缺失的 vJoy 设备 1");
                init.Margin=new Thickness(0,10,0,0); init.HorizontalAlignment=HorizontalAlignment.Left;
                driverStage.Children.Add(init);
                guideFollow=init;
                var scope=Text("仅当原驱动没有任何已配置设备时可用；创建 X/Y/Z、16 键、1 个 POV 与虚拟力反馈能力（非物理力反馈）。需要管理员授权。",12,colors.Muted);
                scope.Margin=new Thickness(0,5,0,0);driverStage.Children.Add(scope);
            }
            if (firstSetupResult!=null || configuringVJoy)
            {
                var outcome=Text(configuringVJoy?(firstSetupResult ?? "正在等待官方 vJoy 配置工具…"):firstSetupResult,13,colors.Muted);
                outcome.Margin=new Thickness(0,9,0,0);driverStage.Children.Add(outcome);
            }
            var statusFooter = new DockPanel { LastChildFill = true, Margin = new Thickness(0,11,0,0) };
            var scan = Button(checking ? "正在检测…" : "↻  重新检测",()=>_ = Check(),false,117);
            scan.IsEnabled = !checking && !configuringVJoy;
            scan.Margin = new Thickness(9,0,0,0); DockPanel.SetDock(scan,Dock.Right);
            statusFooter.Children.Add(scan);
            var callout = Text("HidHide 按需安装；只有游戏同时响应真实手柄和虚拟方向盘时，才考虑防抢。已有规则请在原工具核对。",12.5,colors.Muted);
            callout.VerticalAlignment = VerticalAlignment.Center; statusFooter.Children.Add(callout);
            driverStage.Children.Add(statusFooter);
        }

        void Row(string number, string title, string detail, string icon)
        {
            var line = new DockPanel { LastChildFill = true, Margin = new Thickness(0,0,0,9) };
            var badge = GuideIcon(icon,colors.Accent,30);
            badge.Margin = new Thickness(0,0,12,0); DockPanel.SetDock(badge,Dock.Left);
            line.Children.Add(badge);
            var messages = new StackPanel();
            messages.Children.Add(Text(title,16,strong:true));
            var explanation = Text(detail,13,colors.Muted);
            explanation.Margin = new Thickness(0,3,0,0); messages.Children.Add(explanation);
            line.Children.Add(messages);
            var panel = Card(line,new Thickness(13,10,13,2)); panel.Margin = new Thickness(0,0,0,9);
            AutomationProperties.SetName(panel,number + " " + title);
            content.Children.Add(panel);
        }

        void ShowStep()
        {
            PointCue(ref guideCue,null,MotionLook.Off,null);
            CockpitPolish.CancelEntrance(content);
            guideFollow=guideDiagnostic=null;
            SetGuideDemo(rotation,false);
            progress.Children.Clear();
            progressBars.Clear();
            content.Children.Clear();
            driverStage = null;
            for(int i=0;i<names.Length;i++)
            {
                bool active = i==step;
                var segment = new StackPanel { Margin = new Thickness(0,0,i==3 ? 0 : 9,0) };
                var bar = new Border { Height = 3, CornerRadius = new CornerRadius(2), Background=colors.Edge };
                progressBars.Add(bar); segment.Children.Add(bar);
                var label=Text($"{i+1:00}  {names[i]}",12,active ? colors.Ink : colors.Muted,strong:active);
                label.Margin = new Thickness(0,6,0,0); segment.Children.Add(label);
                int target = i;
                var jump = new Button { Content = segment, Padding = new Thickness(0), BorderThickness = new Thickness(0),
                    Background = Brushes.Transparent, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    VerticalContentAlignment=VerticalAlignment.Center, Cursor = Cursors.Hand,
                    Template=(ControlTemplate)Templates["GuideProgressFrame"],FocusVisualStyle=null };
                Identify(jump,"guide-step-"+(i+1));
                AutomationProperties.SetName(jump, $"查看第{i+1}步：{names[i]}");
                jump.Click += (_,_) => { if(!configuringVJoy){step=target; ShowStep();} };
                progress.Children.Add(jump);
            }
            var title=Text(titles[step],narrow ? 24 : 30,strong:true);
            title.Margin = new Thickness(0,0,0,2); content.Children.Add(title);
            var sub=Text(subtitles[step],13,colors.Muted);
            sub.Margin = new Thickness(0,0,0,8); content.Children.Add(sub);
            var state = Evidence();
            observedText = Text(state.Detail(step),13,colors.Accent,strong:true);
            observedText.TextWrapping=TextWrapping.Wrap;
            observedText.Margin=new Thickness(0,0,0,14);
            content.Children.Add(observedText);
            switch(step)
            {
                case 0:
                    driverStage = new StackPanel();
                    content.Children.Add(driverStage); ShowDrivers();
                    break;
                case 1:
                    Row("00","先把手柄接好","开机并按设备说明连接电脑；无线接收器需插好。手机转向可以直接扫码。","link");
                    Row("01","只用手柄","检测到支持体感的手柄时，可选择体感转向，扳机和按键照常用。","pad");
                    Row("02","手柄 + 手机仪表","保留手柄分配；手机选仪表。同一局域网内扫「连接手机仪表」。","phone");
                    Row("03","手机转向 + 手柄油刹","手机选转向，也可兼任仪表。手柄继续管油刹和按键。","link");
                    Row("04","手机全控驾驶","没有手柄也能玩：选择手机全控，横屏握持。触屏油刹与换挡经电脑的 vJoy 输出。","phone");
                    content.Children.Add(Text("XInput 通道可用按键和扳机，不代表体感受支持。未识别到时，保持设备连接、手柄开机，直接导出诊断；不用另跑 BAT。",12,colors.Muted));
                    if (!engine.Busy) guideFollow=Follow("连接设备  ›",()=>{if(Navigate("home"))OpenHomeConnections();});
                    guideDiagnostic=Follow("查看并导出诊断",ShowInputReport);
                    break;
                case 2:
                    if(Map.IsKp40Trial)
                    {
                        Row("01","官方映射实验 · 非原生六轴","摆正静稳，松开两扳机和所有物理按键，按真实提示右转、回正、左转、回正。不进行60°物理校准。","wheel");
                        Row("02","配置中的游戏","完成方向确认后选择已运行的白名单游戏试玩；仅输出转向比例及油刹，原物理按键保留。","shield");
                        if(engine.Busy)guideFollow=Follow("打开映射确认  ›",()=>{if(Navigate("home"))Calibrate();});
                        else guideFollow=Follow("连接设备  ›",()=>{if(Navigate("home"))OpenHomeConnections();});
                        break;
                    }
                    var tabs = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0,0,0,12) };
                    var a = Button("手柄体感",()=>{variant=0;ShowStep();},variant==0,121);
                    a.Margin = new Thickness(0,0,8,0);
                    tabs.Children.Add(a);
                    tabs.Children.Add(Button("手机转向",()=>{variant=1;ShowStep();},variant==1,108));
                    content.Children.Add(tabs);
                    if(variant==0)
                    {
                        var matrix = new Grid();
                        if (narrow) matrix.RowDefinitions.Add(new RowDefinition());
                        if (narrow) matrix.RowDefinitions.Add(new RowDefinition());
                        else
                        {
                            matrix.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(204) });
                            matrix.ColumnDefinitions.Add(new ColumnDefinition());
                        }
                        var motion = GuideMotion(rotation);
                        motion.Margin=narrow ? new Thickness(0,0,0,9) : new Thickness(0,0,14,0);
                        matrix.Children.Add(motion);
                        var actions = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                        actions.Children.Add(Text("①  竖握摆正，稳住 1 秒",15,strong:true));
                        actions.Children.Add(Text("②  慢慢向右转约 60°，停稳",15,strong:true));
                        actions.Children.Add(Text("③  回正、松扳机，点「完成并回中」",15,strong:true));
                        if(narrow) Grid.SetRow(actions,1); else Grid.SetColumn(actions,1);
                        matrix.Children.Add(actions); content.Children.Add(matrix);
                        var jump = Text("已支持的 G7 Pro 专用体感通道：启动后打开「60° 手持快速校准」。动画仅作示范。",12,colors.Muted);
                        jump.Margin = new Thickness(0,10,0,0); content.Children.Add(jump);
                    }
                    else
                    {
                        Row("01","手机摆正，点「回中」","扫码并允许运动访问。屏幕朝自己，停半秒，再松开扳机和按键。不用右转 60°。","phone");
                        Row("02","只用仪表就不用校准","仪表只显示画面。如果手柄负责转向，按对应的校准提示操作。","wheel");
                    }
                    if (engine.Busy && Map.Steering == Source.G7)
                        guideFollow=Follow("打开 60° 手持快速校准  ›",()=>{if(Navigate("home"))Calibrate();});
                    if (engine.Busy && Map.Steering == Source.Phone && Snapshot.Fresh && Snapshot.Stage >= 3)
                        guideFollow=Follow("返回首页回中  ›",()=>Navigate("home"));
                    break;
                case 3:
                    Row("01","游戏里先选 vJoy","创建或选择自定义方向盘。手动绑定 X 转向、Y 油门、Z 刹车；不要选陀螺仪本体。","wheel");
                    if(Map.IsKp40Trial)Row("02","北通官方映射实验","手动只绑定 vJoy X/Y/Z；保留原物理手柄按键，不重复绑定原扳机/摇杆给同一动作。若游戏两路同时响应，请安全停止。确认中心与方向后，还需在首页显式启用当前已运行的白名单游戏。","shield");
                    var guide = new StackPanel();
                    guide.Children.Add(Text("可选 · 导入方向盘轴",16,strong:true));
                    var prep = Text("Steam《地平线 4》和《欧卡 2》支持已知配置；Xbox 版《地平线 4》仅在检测到兼容文件时提供选项。其他游戏手动绑定。先退出游戏并安全停止，再点「写入游戏配置」。选择存档和轴，核对预览后确认才会写入；原有按键不动。",13,colors.Muted);
                    prep.Margin = new Thickness(0,4,0,0); guide.Children.Add(prep);
                    if (!verifying || openGameChooser is not null)
                    {
                        var open = Button("打开游戏配置  ›",()=>{visitGameSettings=true;dialog.Close();});
                        open.Margin = new Thickness(0,10,0,0);
                        open.HorizontalAlignment = HorizontalAlignment.Left;
                        guide.Children.Add(open);
                        guideFollow=open;
                    }
                    else
                    {
                        var demo = Text("这是独立体验。正式版从「游戏配置」选择游戏再继续。",12,colors.Muted);
                        demo.Margin = new Thickness(0,8,0,0); guide.Children.Add(demo);
                    }
                    var panel = Card(guide,new Thickness(14,11,14,12));
                    panel.Margin = new Thickness(0,0,0,10); content.Children.Add(panel);
                    Row("03","确认游戏白名单","到对应游戏页确认「白名单已开」。没有列出的游戏请添加实际游戏主程序（不是 Steam / Xbox 启动器）。切回游戏前台，松开扳机和按键后再验证。","shield");
                    content.Children.Add(Text("已有键位可跳过导入。先轻转和轻踩，核对游戏实际响应；列入名单不等于已兼容。",12,colors.Muted));
                    break;
            }
            hint.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
            back.Visibility = step==0 ? Visibility.Hidden : Visibility.Visible;
            next.Content = step==3 ? "完成指引" : "下一步  ›";
            AutomationProperties.SetName(next,(string)next.Content);
            RefreshEvidence();
            CockpitPolish.Stagger(content,content.Children.OfType<FrameworkElement>(),CanAnimateInterface(dialog));
            UpdateGuideDemo();
            scroller.ScrollToTop();
        }

        async Task CreateVJoy()
        {
            if (configuringVJoy || checking || !alive || autoVJoyAttempted || SetupBusy() || firstSetup==null ||
                VJoyFirstSetup.Plan(firstSetup)!=VJoyFirstSetup.Decision.CreateMissing) return;
            bool confirmed = verifying ? confirmFirstSetup?.Invoke()==true :
                MessageBox.Show(dialog,"仅创建当前不存在的 vJoy 设备 1：X/Y/Z、16 键、1 个 POV，启用虚拟设备的全部力反馈效果（不代表手柄或方向盘有物理力反馈）。已有设备和 HidHide 不会更改。Windows 将请求管理员授权。是否继续？","确认创建 vJoy 设备 1",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)==MessageBoxResult.Yes;
            if (!confirmed) return;
            autoVJoyAttempted=true; configuringVJoy=true; firstSetupResult=null; ShowDrivers();
            try
            {
                var result=verifying
                    ? (applyFirstSetup!=null ? await applyFirstSetup() : new VJoyFirstSetup.Result(false,"测试未提供创建操作。"))
                    : await VJoyFirstSetup.CreateMissingAsync(true,SetupBusy,() =>
                        dialog.Dispatcher.BeginInvoke(new Action(() =>
                        {
                            if (!alive || !configuringVJoy) return;
                            firstSetupResult="官方工具仍在运行，正在等待配置完成。请勿再次启动软件或配置工具。";
                            ShowDrivers();
                        })));
                firstSetupResult=result.Detail;
            }
            catch { firstSetupResult="未确认 vJoy 配置完成；请检查原工具后重新检测，不要重复创建。"; }
            finally
            {
                configuringVJoy=false;
                if(alive) { ShowDrivers();await Check(); }
            }
        }

        async Task Check()
        {
            if (checking || configuringVJoy || !alive) return;
            if (SetupBusy())
            {
                firstSetup=null;
                joy = inputReport.Current?.VJoyChecked == true
                    ? new("本次已通过启动检查","正在使用 vJoy，安全停止后可重新检查配置。",GuideDrivers.State.Ready)
                    : new("运行中 · 未重新检测","请先安全停止，再检查驱动。",GuideDrivers.State.Advice);
                hide = new("运行中 · 未重新检测","仅在游戏有重复输入时需要；停止驾驶后可核对。",GuideDrivers.State.Advice);
                ShowDrivers();RefreshEvidence();
                return;
            }
            checking = true;
            ShowDrivers();
            try
            {
                var probeJoy = Task.Run(() => GuideDrivers.VJoy(readAxes?.Invoke() ?? EnvironmentCheck.Run().Axes));
                var probeHide = Task.Run(() => readHide?.Invoke() ?? GuideDrivers.HidHideStatus());
                try { joy = await probeJoy; }
                catch { joy = new("暂无法确认","可用 Configure vJoy 核对，随后重新检测。",GuideDrivers.State.Advice); }
                try { hide = await probeHide; }
                catch { hide = GuideDrivers.HidHideFailure(false,false,null); }
                // Avoid concurrent attempts to inspect vJoy SDK state.
                try { firstSetup=await Task.Run(() => verifying ? readFirstSetup?.Invoke() : VJoyFirstSetup.Read(false)); } catch { firstSetup=null; }
            }
            finally { checking = false; if(alive) {ShowDrivers();RefreshEvidence();} }
        }

        void Arrange()
        {
            if (!IsVisible || hook is null || !TryMonitor(hook.Handle,out var screen)) return;
            var dpi = VisualTreeHelper.GetDpi(this);
            double width = Math.Clamp((screen.Work.Right-screen.Work.Left)/dpi.DpiScaleX-24,360,756);
            double height = Math.Clamp((screen.Work.Bottom-screen.Work.Top)/dpi.DpiScaleY-24,360,580);
            dialog.Width=width; dialog.Height=height;
            dialog.UpdateLayout();
            var dh = new WindowInteropHelper(dialog).Handle;
            if(dh != IntPtr.Zero && GetGuideRect(hook.Handle,out var parent) && GetGuideRect(dh,out var actual))
            {
                var pos = GuidePosition(parent,screen.Work,actual.Right-actual.Left,actual.Bottom-actual.Top);
                _ = SetGuidePosition(dh,IntPtr.Zero,pos.X,pos.Y,0,0,0x15); // no size, z-order or activation change
            }
        }

        dialog.SizeChanged += (_,_) =>
        {
            bool now = dialog.ActualWidth < 581;
            if (now != narrow) { narrow=now; ShowStep(); }
        };
        dialog.SourceInitialized += (_,_)=>ApplyFrame(dialog,colors.Light);
        var evidenceTimer=new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(500)};
        evidenceTimer.Tick+=(_,_)=>RefreshEvidence();
        void UpdateGuideDemo()=>SetGuideDemo(rotation,step==2&&variant==0&&CanAnimateInterface(dialog));
        dialog.Loaded += (_,_)=>{Arrange();CockpitPolish.Stagger(content,content.Children.OfType<FrameworkElement>(),CanAnimateInterface(dialog));UpdateGuideDemo();_ = Check();evidenceTimer.Start();};
        dialog.Activated+=(_,_)=>{RefreshEvidence();UpdateGuideDemo();};
        dialog.Deactivated+=(_,_)=>{PointCue(ref guideCue,null,MotionLook.Off,null);CockpitPolish.CancelEntrance(content);SetGuideDemo(rotation,false);};
        dialog.ContentRendered += (_,_)=>Arrange();
        dialog.DpiChanged += (_,_)=>dialog.Dispatcher.InvokeAsync(Arrange,DispatcherPriority.Loaded);
        dialog.PreviewKeyDown += (_,args)=>{if(args.Key==Key.Escape){args.Handled=true;dialog.Close();}};
        dialog.Closing += (_,args)=>{if(configuringVJoy)args.Cancel=true;};
        dialog.Closed += (_,_)=>{alive=false;evidenceTimer.Stop();SetGuideDemo(rotation,false);if(first)store.DismissSetupGuide();};
        ShowStep();
        ShowOwnedDimmed(dialog);
        if (follow != null) follow();
        if (visitGameSettings)
        {
            if (openGameChooser is null) ChooseGame();
            else openGameChooser();
        }
    }

    private static void ShowOwnedDimmed(Window dialog)
    {
        // Shared by first-run and the home connection panel; no DWM effects.
        var ownerGrid = dialog.Owner?.Content as Grid;
        var shade = new Border { Background = new SolidColorBrush(Color.FromArgb(110,0,0,0)),
            IsHitTestVisible = false, Focusable = false };
        Grid.SetRowSpan(shade,Math.Max(1,ownerGrid?.RowDefinitions.Count ?? 1));
        Grid.SetColumnSpan(shade,Math.Max(1,ownerGrid?.ColumnDefinitions.Count ?? 1));
        System.Windows.Controls.Panel.SetZIndex(shade,int.MaxValue);
        ownerGrid?.Children.Add(shade);
        try { dialog.ShowDialog(); }
        finally { ownerGrid?.Children.Remove(shade); }
    }

    internal static bool VerifyGuidePlacement()
    {
        // Simulated work areas in physical pixels: primary 100%, left 125%, and compact 200%.
        var primary = GuidePosition(new PixelRect { Left=136, Top=109, Right=1456, Bottom=831 },
            new PixelRect { Right=1600, Bottom=852 }, 756,580);
        var left = GuidePosition(new PixelRect { Left=-1500, Top=40, Right=-180, Bottom=930 },
            new PixelRect { Left=-1600, Right=0, Bottom=960 },945,725);
        var clipped = GuidePosition(new PixelRect { Left=0, Top=0, Right=620, Bottom=440 },
            new PixelRect { Left=10, Top=20, Right=1024, Bottom=740 },880,690);
        return primary.X==418 && primary.Y==180 && left.X==-1313 && left.Y==122 &&
            clipped.X==10 && clipped.Y==20;
    }
    private static PixelPoint GuidePosition(PixelRect owner, PixelRect work, int w, int h) =>
        new(Math.Clamp(owner.Left+(owner.Right-owner.Left-w)/2,work.Left,Math.Max(work.Left,work.Right-w)),
            Math.Clamp(owner.Top+(owner.Bottom-owner.Top-h)/2,work.Top,Math.Max(work.Top,work.Bottom-h)));

    [DllImport("user32.dll",EntryPoint="GetWindowRect")]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetGuideRect(IntPtr handle,out PixelRect rect);
    [DllImport("user32.dll",EntryPoint="SetWindowPos")]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetGuidePosition(IntPtr handle,IntPtr after,int x,int y,int cx,int cy,uint flags);

    private static FrameworkElement GuideIcon(string kind, Brush brush, double size)
    {
        string path=kind switch {
            "brand"=>"M4,6 L9,6 L5,18 L1,18 Z M13,6 L18,6 L14,18 L9,18 Z M22,6 L26,6 L22,18 L18,18 Z",
            "wheel"=>"M13,3 A10,10 0 1 1 12.99,3 M4,11 L10,11 M16,11 L22,11 M13,16 L13,22 M13,10 A3,3 0 1 1 12.99,10",
            "shield"=>"M13,2 L22,6 L22,13 Q21,20 13,24 Q5,20 4,13 L4,6 Z M9,13 L12,16 L17,10",
            "phone"=>"M7,3 Q5,3 5,5 L5,21 Q5,23 7,23 L19,23 Q21,23 21,21 L21,5 Q21,3 19,3 Z M11,19 L15,19",
            "link"=>"M3,7 L12,7 L17,12 L24,12 M3,19 L12,19 L17,14 M3,4 L3,10 M3,16 L3,22 M24,9 L24,15",
            _=>"M7,7 L19,7 Q22,7 23,11 L25,19 Q25,22 22,21 L17,17 L9,17 L4,21 Q1,22 1,19 L3,11 Q4,7 7,7 Z M6,12 L12,12 M9,9 L9,15 M17,12 L19,12 M20,15 L22,15"
        };
        return new System.Windows.Shapes.Path {
            Data = Geometry.Parse(path), Stroke = brush, Fill = kind=="brand" ? brush : null,
            StrokeThickness = 1.45, StrokeLineJoin = PenLineJoin.Round,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            Width = size, Height = size, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center
        };
    }

    private FrameworkElement GuideMotion(RotateTransform rotation)
    {
        var stage = new Grid { Background = colors.Recess, Height = 126, ClipToBounds = true };
        var arc = new Ellipse { Width=105, Height=105, Stroke=colors.Edge, StrokeThickness=1,
            StrokeDashArray=new DoubleCollection([4,4]), HorizontalAlignment=HorizontalAlignment.Center };
        stage.Children.Add(arc);
        var art = GuideIcon("pad",colors.Accent,65);
        art.HorizontalAlignment = HorizontalAlignment.Center;
        art.RenderTransform = rotation; art.RenderTransformOrigin = new Point(.5,.5);
        stage.Children.Add(art);
        var label = Text("0°  →  60°  →  0°",12,colors.Muted,digits:true,align:TextAlignment.Center);
        label.VerticalAlignment = VerticalAlignment.Bottom; label.Margin = new Thickness(0,0,0,5);
        stage.Children.Add(label);
        return new Border { Child=stage, BorderBrush=colors.Edge, BorderThickness=new Thickness(1),CornerRadius = new CornerRadius(12) };
    }

    // Preserve the existing instructional 0→60→0 example. Restart on actual
    // activation in this guide step only; keep motion-off static and remove the
    // clock immediately when the guide is left or deactivated.
    internal static void SetGuideDemo(RotateTransform rotation,bool allowed)
    {
        if(!allowed)
        {
            rotation.BeginAnimation(RotateTransform.AngleProperty,null);
            rotation.Angle=0;
            return;
        }
        if(DependencyPropertyHelper.GetValueSource(rotation,RotateTransform.AngleProperty).IsAnimated)return;
        var motion=new DoubleAnimationUsingKeyFrames { Duration=TimeSpan.FromSeconds(5),RepeatBehavior=RepeatBehavior.Forever };
        foreach(var p in new[]{(0d,0d),(1d,0d),(2.1,60d),(3.1,60d),(4.2,0d),(5d,0d)})
            motion.KeyFrames.Add(new EasingDoubleKeyFrame(p.Item2,KeyTime.FromTimeSpan(TimeSpan.FromSeconds(p.Item1)),
                new SineEase{EasingMode=EasingMode.EaseInOut}));
        rotation.BeginAnimation(RotateTransform.AngleProperty,motion);
    }
}
