using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Automation;

namespace G7Pro;

internal sealed partial class MainWindow
{
    private readonly Dictionary<Role, TextBlock> pitLabels = [];
    private readonly Dictionary<Role, (Border icon, Border glow)> pitRoleVisuals = [];
    private readonly Dictionary<Role, string> pitRoleTones = [];
    private TextBlock pitState, sessionCaption;
    private PitRoad road;
    private PitLaneAtmosphere stageAtmosphere;
    private EffectBackdrop effects;
    private Border statusStrip, homeStatusGlow;
    private string lastHomeVisualState;
    private Button homeGuide;
    private void PitTitle(string number, string name, string caption)
    {
        var pit = Text("PIT", 42, colors.Ink, true, true);
        pit.FontStyle = FontStyles.Italic;
        var code = Text(number, 42, colors.Accent, true, true);
        code.FontStyle = FontStyles.Italic;
        Add(canvas, pit, 42, 28, 76, 56);
        Add(canvas, code, 116, 28, 62, 56);
        Add(canvas, new Border { Background = colors.Edge }, 188, 32, 1, 47);
        var title = Text(name, 22, strong: true);
        title.TextWrapping = TextWrapping.NoWrap;
        title.ToolTip = name;
        Add(canvas, title, 210, 23, 478, 33);
        sessionCaption = Text(caption, 15, colors.Muted);
        sessionCaption.TextWrapping = TextWrapping.NoWrap;
        Add(canvas, sessionCaption, 210, 59, 645, 29);
    }

    private void PitSection(Canvas host, string number, string name)
    {
        Add(host, Text(number, 23, colors.Accent, true, true), 27, 24, 36, 33);
        Add(host, Text(name, 21, strong: true), 65, 23, 324, 34);
    }

    private static ScrollViewer Scroller(FrameworkElement child) => new()
    {
        Content = child,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        CanContentScroll = false
    };

    private Button PitAction(Canvas host, string caption, Action handler, int x, int y, int w, int h = 44, bool primary = false)
    {
        var b = Action(caption, handler, primary);
        b.FontSize = 15;
        Add(host, b, x, y, w, h);
        return b;
    }

    private static FrameworkElement LineIcon(string data, Brush brush) => new System.Windows.Shapes.Path
    {
        Data = Geometry.Parse(data),
        Stroke = brush,
        StrokeThickness = 1.8,
        Stretch = Stretch.Uniform,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        Width = 24,
        Height = 24
    };

    private Border Symbol(Role role, Brush brush,bool rack=false)
    {
        string data = role switch
        {
            Role.Pedals => "M5 4V20 M10 9V20 M15 4V20 M20 13V20",
            Role.Buttons => "M10 5A2 2 0 1 0 14 5A2 2 0 1 0 10 5 M10 19A2 2 0 1 0 14 19A2 2 0 1 0 10 19 M3 12A2 2 0 1 0 7 12A2 2 0 1 0 3 12 M17 12A2 2 0 1 0 21 12A2 2 0 1 0 17 12",
            Role.Auxiliary => "M5 4V20 M12 4V20 M19 4V12H5 M3 4H7 M10 4H14 M17 4H21",
            Role.Dashboard => "M2 5H22V19H2Z M6 15A6 6 0 0 1 18 15 M12 15L15 11",
            _ => "M4 18A10 10 0 1 1 20 18 M12 2V6 M12 8L17 13 M12 13A1 1 0 1 1 12.01 13"
        };
        return new Border
        {
            Background = rack&&!SystemParameters.HighContrast?Brushes.Transparent:CockpitPolish.Finish(colors.Recess),
            BorderBrush = rack&&!SystemParameters.HighContrast?CockpitPolish.Tint(colors.Edge,76):colors.Edge, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(rack?3:8),
            Child = LineIcon(data, brush)
        };
    }

    private bool? angleForWheel;
    private double homeAngleExtra;
    private void PositionWheelReadout(bool shown)
    {
        if(angle is null||angleCaption is null||gauge is null||angleForWheel==shown)return;
        angleForWheel=shown;
        if(shown)
        {
            // Fixed numerical HUD above the rotating wheel, not a rotated hub
            // value. Existing angle TextBlock and every real datum are retained.
            double top=PitMetrics.DialReadoutTop(homeAngleExtra);
            angle.FontSize=39;angle.Height=PitMetrics.DialReadoutHeight;
            Canvas.SetTop(angle,top);
            angleCaption.Height=PitMetrics.DialCaptionHeight;Canvas.SetTop(angleCaption,top-PitMetrics.DialCaptionHeight);
        }
        else
        {
            angle.FontSize=64;angle.Height=79;
            Canvas.SetTop(angle,PitMetrics.DialCenter(homeAngleExtra)-45);
            angleCaption.Height=32;Canvas.SetTop(angleCaption,PitMetrics.DialCenter(homeAngleExtra)+35);
        }
    }

    // The study places the single primary instrument first; the input rack
    // retains the same physical controls and spacious internal grid.
    private Canvas RacePanel(double x,double width,bool hero)
    {
        if(SystemParameters.HighContrast)return Panel(canvas,x,112,width,690,highlight:hero);
        var inner=new Canvas();
        var panel=new CutPanel
        {
            Fill=PitLaneAtmosphere.PanelFill(colors,hero),
            Line=PitLaneAtmosphere.PanelLine(colors,hero),
            Highlight=hero?colors.Accent:null,
            Child=inner
        };
        Add(canvas,panel,x,112,width,690);
        return inner;
    }

    private void Home()
    {
        ResetHomeMotion();angleForWheel=null;homeAngleExtra=0;
        if(!SystemParameters.HighContrast)
        {
            canvas.Background=PitLaneAtmosphere.Workspace(colors);
            Add(canvas,new Border{Background=PitLaneAtmosphere.Header(colors),IsHitTestVisible=false},0,0,1600,103);
            Add(canvas,new Border{Background=CockpitPolish.Tint(colors.Edge,104),IsHitTestVisible=false},42,99,1516,1);
            Add(canvas,new Border{Background=CockpitPolish.Tint(colors.Accent,210),IsHitTestVisible=false},42,98,116,2);
        }
        PitTitle("01", "驾驶前检查", "");
        homeGuide = PitAction(canvas, "使用指引  ›", () =>
        {
            var next = OnboardingProgress.Read(Snapshot,inputReport.Current,Current,false,RoutingCleanupUnconfirmed);
            SetupChecklist(initialStep: next.NextStep);
        }, 871, 32, 280, 47);
        Identify(homeGuide,"home-onboarding-guide");
        serviceNote = Text("", 16, colors.Muted);
        Add(canvas, serviceNote, 1173, 43, 148, 28);
        homeStart = PitAction(canvas, "连接设备", StartOrStop, 1335, 32, 223, 47, true);
        Identify(homeStart, "home-drive-start");
        var inputs = RacePanel(1105,453,false);
        PitSection(inputs, "02", "输入来源");
        var assignments = PitAction(inputs, "查看分配  ›", () => Navigate("devices"), 297, 20, 131, 39);
        assignments.Background = assignments.BorderBrush = Brushes.Transparent;
        assignments.Foreground = colors.Muted;
        pitLabels.Clear();pitRoleVisuals.Clear();pitRoleTones.Clear();
        var list = new StackPanel();
        foreach (var role in new[] { Role.Steering, Role.Pedals, Role.Buttons, Role.Auxiliary, Role.Dashboard })
        {
            string path = Assignment(role);
            string[] parts = path.Split(" + ", StringSplitOptions.RemoveEmptyEntries);
            bool split = parts.Length > 1 && path.Length > 28;
            var row = new Canvas { MinHeight = 68 + (split ? 21 * (parts.Length - 1) : 0) };
            list.Children.Add(row);
            Add(row, new Border { Background = SystemParameters.HighContrast?colors.Edge:CockpitPolish.Tint(colors.Edge,124) }, 0, 0, 380, 1);
            var icon=Symbol(role,colors.Ink,rack:true);
            Add(row,icon,0,15,36,36);
            var glow=new Border{CornerRadius=new CornerRadius(3),BorderThickness=new Thickness(1.3),Opacity=0,IsHitTestVisible=false};
            Add(row,glow,0,15,36,36);
            pitRoleVisuals[role]=(icon,glow);
            Add(row, Text(RoleName(role), 17, strong: true), 49, 8, 191, 27);
            var source = Text(split ? string.Join("\n", parts) : path, 14, colors.Muted);
            source.ToolTip = path;
            Add(row, source, 49, 34, 327, row.MinHeight - 38);
            pitLabels[role] = Text("", 14, colors.Muted, align: TextAlignment.Right);
            Add(row, pitLabels[role], 245, 10, 133, 24);
        }
        var sourceList = Scroller(list);
        Add(inputs, sourceList, 26, 81, 402, 345);
        Grow(sourceList);
        reflow += d =>
        {
            double spare = Math.Max(0, 345 + d - list.Children.OfType<Canvas>().Sum(child => child.MinHeight));
            double pad = Math.Floor(spare / list.Children.Count);
            foreach (Canvas row in list.Children)
            {
                row.Height = row.MinHeight + pad;
                foreach (FrameworkElement element in row.Children)
                    if (element is not Border { Height: 1 })
                        element.RenderTransform = new TranslateTransform(0, pad * .5);
            }
        };
        Add(inputs, new Border { Background = colors.Edge }, 26, 435, 400, 1);
        if(!SystemParameters.HighContrast)
            Add(inputs,new Border{Background=PitLaneAtmosphere.RackPlate(colors),CornerRadius=new CornerRadius(5),IsHitTestVisible=false},18,446,417,82);
        foreach (bool braking in new[] { false, true })
        {
            int x = braking ? 240 : 26;
            string title = braking ? "刹车" : "油门";
            Add(inputs, Text(title + (Map.Pedals == Source.Pad ? (braking ? "  LT" : "  RT") : (braking ? "  Z" : "  Y")), 16, strong: true), x, 459, 87, 25);
            var amount = Text("—", 17, colors.Ink, true, align: TextAlignment.Right);
            Add(inputs, amount, x + 77, 459, 109, 26);
            var leds = new Segments(colors, braking);
            Add(inputs, leds, x, 498, 186, 16);
            if (braking) { brake = amount; brakeBar = leds; } else { throttle = amount; throttleBar = leds; }
        }
        if (Map.Dashboard == Source.Phone && !phoneSteering)
        {
            phoneLink = PitAction(inputs, "连接手机仪表", OpenPhonePanel, 26, 548, 191);
            Identify(phoneLink, "home-dashboard-link");
        }
        else if (Map.UsesPhone) phoneLink = PitAction(inputs, "手机连接", OpenPhonePanel, 26, 548, 191);
        else PitAction(inputs, "＋ 添加设备", () => Navigate("devices"), 26, 548, 191);
        if (Map.Hardware.Ports.Length > 0) PitAction(inputs, "外设连接与校准", ProbePorts, 229, 548, 198);
        if(Map.IsKp40Trial)
            homeCalibrate=PitAction(inputs,"校准方向盘",Calibrate,229,548,198);
        else if (Map.Steering == Source.G7)
            homeCalibrate = PitAction(inputs, "60° 手持快速校准", Calibrate, 229, Map.Hardware.Ports.Length > 0 ? 606 : 548, 198);
        if (Map.UsesPad)
            Add(inputs, Text(Map.IsKp40Trial?"仅虚拟油刹 / 原物理按键不复制":"驾驶油门 / 按键可用同一只手柄", 14, colors.Muted), 26, 620, 386, 32);

        StretchPanel(inputs);
        Lower(inputs, 420);

        var stage = RacePanel(42,1045,true);
        stageAtmosphere=new PitLaneAtmosphere(colors);
        Add(stage,stageAtmosphere,1,1,1043,688);
        Grow(stageAtmosphere);
        PitSection(stage, "01", "转向检查");
        rangeInfo = Text("", 16, colors.Muted, true, align: TextAlignment.Right);
        deadzoneInfo = Text("", 16, colors.Muted, true, align: TextAlignment.Right);
        limitsInfo = Text("", 14, colors.Muted);
        Add(stage, rangeInfo, 690, 27, 148, 29);
        Add(stage, deadzoneInfo, 847, 27, 165, 29);
        StretchPanel(stage);
        if (store.Settings.Effect == EffectLook.Classic)
        {
            road = new PitRoad(colors) { IsHitTestVisible = false };
            Add(stage, road, 21, 161, 1003, 365);
            Grow(road);
        }
        else if (store.Settings.Effect == EffectLook.Warp)
        {
            effects = new EffectBackdrop(colors) { IsHitTestVisible = false };
            Add(stage, effects, 21, 130, 1003, 414);
            Grow(effects);
        }
        gauge = new Gauge(colors) { Range = Map.PhoneHandheld ? GameProfile.PhoneHandheldRange : Current.Range };
        double nominal=PitMetrics.Diameter(0), nominalTop=PitMetrics.DialTop(0);
        Add(stage, gauge, (1045-nominal)*.5, nominalTop, nominal, nominal);
        cockpitCeremony=new MotionInk{DialDiameter=nominal};
        Add(stage,cockpitCeremony,(1045-nominal-120)*.5,nominalTop-32,nominal+120,nominal+64);
        reflow += extra =>
        {
            double size = PitMetrics.Diameter(extra);
            gauge.Width = gauge.Height = size;
            Canvas.SetLeft(gauge, (1045 - size) * .5);
            Canvas.SetTop(gauge, PitMetrics.DialTop(extra));
            cockpitCeremony.Width=size+120;cockpitCeremony.Height=size+64;cockpitCeremony.DialDiameter=size;
            Canvas.SetLeft(cockpitCeremony,(1045-size-120)*.5);
            Canvas.SetTop(cockpitCeremony,PitMetrics.DialTop(extra)-32);
        };
        // Keep the existing real data TextBlocks, placing them in the abstract
        // dial's negative space. Reflow stays centered at every supported DPI.
        angleCaption=Text("",15,colors.Muted,align:TextAlignment.Center);
        Add(stage,angleCaption,312.5,380,420,32);
        angle=Text("—",64,colors.Ink,true,true,TextAlignment.Center);
        angle.FontFamily=new FontFamily("Segoe UI Variable Display, Segoe UI");
        angle.TextWrapping=TextWrapping.NoWrap;
        Add(stage,angle,332.5,300,380,79);
        reflow+=extra=>
        {
            homeAngleExtra=extra;angleForWheel=null;
            PositionWheelReadout(gauge.WheelPresented);
        };
        Add(stage, statusStrip = new Border
        {
            Background = SystemParameters.HighContrast?colors.Recess:colors.Canvas,
            CornerRadius = new CornerRadius(4),
            BorderBrush = colors.Accent,
            BorderThickness = new Thickness(3, 0, 0, 0)
        }, 88, PitMetrics.DialStatusTop, 869, 83);
        homeStatusGlow=new Border{CornerRadius=new CornerRadius(4),BorderThickness=new Thickness(1.5),Opacity=0,IsHitTestVisible=false};
        Add(stage,homeStatusGlow,88,PitMetrics.DialStatusTop,869,83);
        lastHomeVisualState=null;
        pitState = Text("", 17, strong: true);
        Add(stage, pitState, 106, 556, 500, 26);
        liveNote = Text("", 14, colors.Muted);
        Add(stage, liveNote, 106, 585, 532, 42);
        Add(stage, Text($"Ctrl + Alt + {store.Settings.Hotkey}", 14, colors.Muted, true), 657, 577, 128, 27);
        homeCenter = PitAction(stage, "一键回中", () => engine.Request("center"), 797, 565, 139, 46, true);
        Add(stage, limitsInfo, 30, 647, 582, 29);
        var report = PitAction(stage, "查看并导出诊断", ShowInputReport, 640, 636, 180, 40);
        Identify(report, "input-diagnostic-preview");
        var diagnose = PitAction(stage, "波形与链路诊断  ›", () => { detailsOpen = true; Rebuild(); }, 831, 636, 187, 40);
        diagnose.Background = diagnose.BorderBrush = Brushes.Transparent;
        diagnose.Foreground = colors.Muted;
        Identify(diagnose, "diagnostics");
        Lower(stage, 534);
        if (trace == null) trace = new Plot(colors, false);
        inputRate = Text("", 23, colors.Ink, true);
        outputRate = Text("", 23, colors.Accent, true);
        if (detailsOpen) PitDiagnostics();
        if (pairingOpen && Map.UsesPhone) PairingPanel();
    }

    private void PitDiagnostics()
    {
        var cover = new Canvas { Background = new SolidColorBrush(Color.FromArgb(180, 0, 0, 0)) };
        Add(canvas, cover, 0, 0, canvas.Width, canvas.Height);
        Grow(cover);
        int reportTop = phoneSteering ? 516 : 380;
        int height = reportTop + 142;
        var panel = Panel(cover, 290, 410 - height / 2d, 1020, height);
        AnchorY((FrameworkElement)panel.Parent, .5);
        Add(panel, Text("实时链路   /   最近 150 次采样", 23, strong: true), 26, 24, 555);
        PitAction(panel, "返回底座", () => { detailsOpen = false; Rebuild(); }, 839, 18, 151);
        if(Map.IsKp40Trial)
            Add(panel,Text("北通官方映射来源只有比例，不测物理角度波形。实际普通输入、前台、三轴成功写入及停止分类已纳入原有输入诊断。",18,colors.Muted),30,102,940,129);
        else
        {
            Add(panel, Text("转向角度", 15, colors.Accent), 28, 115, 108);
            Add(panel, Text("输入心跳", 15, colors.Good), 28, 201, 108);
            Add(panel, trace, 124, 81, 864, 164);
        }
        Add(panel, Text("输入处理频率", 15, colors.Muted), 27, 270, 180);
        Add(panel, Text("方向盘实际输出", 15, colors.Muted), 252, 270, 200);
        Add(panel, inputRate, 27, 300, 194, 40);
        Add(panel, outputRate, 252, 300, 196, 40);
        renderStat = Text("", 16, colors.Ready);
        outputStat = Text("", 16, colors.Muted);
        transportStat = Text("", 16, colors.Muted);
        Add(panel, renderStat, 486, 268, 500, 32);
        Add(panel, outputStat, 486, 302, 500, 32);
        Add(panel, transportStat, 486, 336, 500, 32);
        if (phoneSteering)
        {
            phoneSamples = Text("", 16, colors.Ink);
            phoneDelivery = Text("", 16, colors.Ink);
            Add(panel, phoneSamples, 27, 386, 960, 28);
            Add(panel, phoneDelivery, 27, 420, 960, 28);
            Add(panel, Text("跳过为本次累计，不等于网络丢包；重复指一秒内画面沿用旧样本。往返不代表端到端延迟。", 15, colors.Muted), 27, 463, 961, 38);
        }
        Add(panel, new Border { Background = colors.Recess, CornerRadius = new CornerRadius(5) },
            27, reportTop, 966, 114);
        Add(panel, Text("上一段驾驶", 17, strong: true), 43, reportTop + 10, 153, 25);
        driveStamp = Text("", 14, colors.Muted, align: TextAlignment.Right);
        driveRates = Text("", 16, colors.Ink);
        driveNote = Text("", 14, colors.Muted);
        driveStamp.TextWrapping = TextWrapping.NoWrap;
        driveNote.TextWrapping = TextWrapping.NoWrap;
        Identify(driveRates, "previous-drive-rates");
        Identify(driveNote, "previous-drive-reason");
        Add(panel, driveStamp, 203, reportTop + 11, 771, 25);
        Add(panel, driveRates, 43, reportTop + 42, 929, 25);
        Add(panel, driveNote, 43, reportTop + 77, 929, 24);
        ShowDrivingReport(Snapshot);
    }

    private void RefreshPit(Telemetry s, string status, Brush color)
    {
        statusStrip.BorderBrush = color;
        if(lastHomeVisualState!=status)
        {
            bool changed=lastHomeVisualState!=null;
            lastHomeVisualState=status;
            homeStatusGlow.Background=Brushes.Transparent;
            homeStatusGlow.BorderBrush=CockpitPolish.Tint(colors.Accent,124);
            CockpitPolish.Pulse(homeStatusGlow,changed && s.Running && s.Fresh && CanAnimateCockpit(),480,.62);
        }
        var guidance = OnboardingProgress.Read(s,inputReport.Current,Current,false,RoutingCleanupUnconfirmed);
        string guideLabel=Map.IsKp40Trial&&guidance.CenterReady&&!s.MappedArmed?"启用方向盘 · 使用指引":guidance.HomeLabel;
        if ((string)homeGuide.Content != guideLabel) homeGuide.Content=guideLabel;
        string guideHint=guidance.Detail(guidance.NextStep);
        if (homeGuide.ToolTip as string != guideHint) homeGuide.ToolTip=guideHint;
        bool prompt = homeCenter.IsEnabled && s.Recenter;
        homeCenter.Background = prompt ? colors.Solid : colors.Panel;
        homeCenter.Foreground = prompt ? colors.SelectedInk : colors.Ink;
        bool mapped=Map.IsKp40Trial||s.MappedSteering&&s.Running;
        Set(pitState, status + (s.Live||mapped ? "" : "   ·   未输出"), color);
        Set(sessionCaption, mapped?MappedRunUi.Caption(s):s.Game.Length > 0 ? "前台游戏  /  " + (store.Games.FirstOrDefault(g => g.Id == s.Game)?.Name ?? s.Game)
            : "当前没有白名单游戏在前台");
        if (homeStart.Tag is not bool running || running != s.Running)
        {
            homeStart.Tag = s.Running;
            homeStart.Background = s.Running ? colors.Panel : colors.Solid;
            homeStart.Foreground = s.Running ? colors.Ink : colors.SelectedInk;
        }
        // The optical stage is a passive view of the same existing status,
        // never an alternate success/source gate. Loss/protection returns
        // immediately; uncalibrated input never appears as drive output.
        int atmosphere=guidance.Live?3:guidance.CenterReady?2:guidance.InputReady?1:0;
        if(!s.Running||s.Ambiguous||s.ResumePending||!guidance.InputReady)atmosphere=0;
        stageAtmosphere?.Show(atmosphere,!detailsOpen&&!pairingOpen&&InterfaceCueMode(this)==MotionLook.Full);
        RefreshHomeMotion(s,guidance);
        foreach (var (role, label) in pitLabels)
        {
            var state = RoutingDraft.State(Map, role, s, showSample && s.MotionReady || phoneHost?.Connected == true, phoneHost?.HasPaired == true, phoneHost != null);
            var signalColor=StateBrush(state.Tone);
            Set(label,state.Label,signalColor);
            if(!pitRoleTones.TryGetValue(role,out var previous)||previous!=state.Tone)
            {
                pitRoleTones[role]=state.Tone;
                var visual=pitRoleVisuals[role];
                bool neutral=state.Tone.Length==0;
                visual.icon.Background=SystemParameters.HighContrast?CockpitPolish.Finish(colors.Recess):neutral?Brushes.Transparent:CockpitPolish.Tint(signalColor,15);
                visual.icon.BorderBrush=SystemParameters.HighContrast?(neutral?colors.Edge:signalColor):
                    neutral?CockpitPolish.Tint(colors.Edge,76):CockpitPolish.Tint(signalColor,65);
                if(visual.icon.Child is System.Windows.Shapes.Path path)path.Stroke=neutral?colors.Ink:signalColor;
                visual.glow.Background=Brushes.Transparent;
                visual.glow.BorderBrush=CockpitPolish.Tint(colors.Ready,155);
                // Initial paints and unavailable channels are static; only an observed recovery lights this rim.
                CockpitPolish.Pulse(visual.glow,previous!=null && state.Tone=="good" && CanAnimateCockpit(),410,.62);
            }
        }
    }
}
