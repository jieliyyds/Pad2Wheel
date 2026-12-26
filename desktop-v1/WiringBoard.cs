using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Automation;
using G7Pro.Extensions;
using Pin = G7Pro.RoutingDraft.Pin;
using Link = G7Pro.Extensions.Binding;

namespace G7Pro;

internal sealed partial class MainWindow
{
    // One card per device/capability group. Built-in readers remain separate routing endpoints.
    // Edges are in the gutter only; never cross controls. No external drag payloads accepted.
    private void DrawBoard()
    {
        bool expanded = !inspectorOpen && editingSource == null;
        var savedSockets=savedRouteCue;
        savedRouteCue=null;
        var board = Panel(canvas, 42, 112, expanded ? 1516 : 872, 601);
        StretchPanel(board);
        int targetX = expanded ? 539 : 470;
        var hint = Text(wire == null ? "从设备右侧圆点拖至通道，或依次点击两端。虚线表示草稿。" :
            "已选：" + Short(PinName(wire), 34) + "   →   请选择高亮的通道", 15, wire == null ? colors.Muted : colors.Accent);
        int gap = targetX - 270;
        board.Background = Brushes.Transparent;
        PitSection(board, "01", "设备 / 输入端");
        Add(board, Text("02", 23, colors.Accent, true, true), targetX, 24, 35, 33);
        Add(board, Text("功能通道", 21, strong: true), targetX + 39, 23, 225, 34);
        if (expanded)
        {
            Add(board, Text("03", 23, colors.Accent, true, true), 1111, 24, 36, 33);
            Add(board, Text("虚拟输出", 21, strong: true), 1150, 23, 206, 34);
        }
        var cancel = PitAction(board, "取消连线", () => { wire = null; Rebuild(); }, 303, 18, 128, 38);
        cancel.Visibility = wire == null ? Visibility.Hidden : Visibility.Visible;
        var routes = RoutingDraft.Sockets;
        var stack = new StackPanel();
        var scroll = Scroller(stack);
        Add(board, scroll, 18, 77, 302, 413);
        Grow(scroll);
        var gutter = new Canvas { ClipToBounds = true, IsHitTestVisible = false };
        Add(board, gutter, 270, 77, gap, 413);
        Grow(gutter);
        var ghost = new Canvas { IsHitTestVisible = false };
        Identify(ghost, "cable-preview");
        var locations = new Dictionary<string, int>();
        var dropZones = new List<(Button Button, Role Role, int Slot)>();
        var lines = new List<(string Key, Role Role, int Target, bool Changed, int Slot)>();
        double vertical = 0;
        void Draw(string highlight = null,bool committedCue=false)
        {
            gutter.Children.Clear();
            foreach (var edge in lines.OrderBy(l => l.Key == highlight || highlight == null && l.Role == focusRole))
            {
                if (!locations.TryGetValue(edge.Key, out int center)) continue;
                double start = center - scroll.VerticalOffset;
                double end = edge.Target + vertical * ((edge.Target - 30) / 69.0 + .25) / 6;
                bool lit = highlight != null ? edge.Key == highlight : edge.Role == focusRole;
                var brush = lit ? colors.Accent : edge.Role == Role.Dashboard ? colors.Ready : colors.Muted;
                var curve = Cable(new Point(0, start), new Point(gap, end), brush, edge.Changed);
                curve.Opacity = lit ? 1 : .5;
                gutter.Children.Add(curve);
                if(committedCue&&!edge.Changed&&savedSockets?.Contains((edge.Role,edge.Slot))==true)
                {
                    try
                    {
                        var shine=new MechanicalTrace(curve.Data,colors.Ready);
                        Add(gutter,shine,0,0,gap,gutter.Height);
                        _=Dispatcher.InvokeAsync(()=>
                        {
                            if(shine.IsLoaded&&ReferenceEquals(shine.Parent,gutter)&&CanAnimateCockpit())
                                RegisterTrace(shine);
                        },System.Windows.Threading.DispatcherPriority.Loaded);
                    }
                    catch(Exception error){System.Diagnostics.Debug.WriteLine(error);}
                }
                foreach (var (x, y) in new[] { (0d, start), ((double)gap - 8, (double)end) })
                    Add(gutter, new System.Windows.Shapes.Ellipse { Fill = brush }, x, y - 4, 8, 8);
            }
        }
        double restoreOffset = sourceOffset;
        scroll.ScrollChanged += (_, _) => { if (scroll.IsLoaded) sourceOffset = scroll.VerticalOffset; Draw(); };
        scroll.Loaded += (_, _) => scroll.ScrollToVerticalOffset(restoreOffset);
        var pins = RoutingDraft.Pins(Work).ToArray();
        bool controllerCombined = RoutingDraft.GroupController(Work);
        double sourceTop = 0;
        foreach (var group in pins.GroupBy(NodeKey))
        {
            var key = group.Key;
            var list = group.ToArray();
            if (controllerCombined && key == "@Pad") continue;
            if (controllerCombined && key == "@G7")
            {
                var activePad = pins.Where(p => NodeKey(p) == "@Pad").ToArray();
                var pad = sourceSelections.TryGetValue("@Pad", out var selectedPad) && activePad.Contains(selectedPad)
                    ? selectedPad : activePad[0];
                int height = RoutingDraft.ControllerCardHeight(Work);
                var row = new Canvas { Height = height };
                stack.Children.Add(row);
                var combinedFace = Panel(row, 0, 0, 277, height - 5, darkInset: true);
                Identify(combinedFace, "controller-capability-group");
                combinedFace.ToolTip = "同一只已兼容手柄可以提供这两类输入。这里按手柄能力分组，不识别或绑定物理设备身份。";
                Add(combinedFace, Text("手柄", 17, strong: true), 13, 9, 227, 26);
                Add(combinedFace, Text("扳机 · 按键 · 2.4G 体感", 13, colors.Muted), 13, 36, 228, 22);
                void Input(Pin selected, string inputKey, string label, int y)
                {
                    locations.Add(inputKey, (int)sourceTop + y + 15);
                    bool isChosen = wire == selected;
                    var button = PitAction(row, label, () => { }, 10, y, 263, 30);
                    Identify(button, "pin-" + inputKey);
                    button.Template = SocketFrame;
                    button.BorderBrush = isChosen ? colors.Accent : colors.Edge;
                    button.Background = colors.Panel;
                    button.ToolTip = "点选或拖至目标，F2 编辑  /  " + PinName(selected);
                    AutomationProperties.SetName(button, PinName(selected));
                    button.PreviewKeyDown += (_, e) => { if (e.Key == Key.F2) { e.Handled = true; ShowSource(selected); } };
                    var labelAndPort = new Canvas { Width = 247, Height = 26 };
                    Add(labelAndPort, Text(label, 13, isChosen ? colors.Accent : colors.Ink), 8, 5, 205, 20);
                    var socket = new System.Windows.Shapes.Ellipse { Fill = isChosen ? colors.Accent : colors.Panel, Stroke = colors.Accent, StrokeThickness = 2.5 };
                    Add(labelAndPort, socket, 229, 5, 16, 16);
                    Identify(socket, "port-" + inputKey);
                    socket.Cursor = Cursors.Cross;
                    button.Content = labelAndPort;
                    button.MouseEnter += (_, _) => Draw(inputKey);
                    button.MouseLeave += (_, _) => Draw();
                    void Select()
                    {
                        wire = isChosen ? null : selected;
                        inspectorOpen = false; editingSource = null;
                        pendingFocus = "pin-" + inputKey;
                        Rebuild();
                    }
                    button.Click += (_, _) => Select();
                    WirePointer(board, ghost, button, socket, selected, dropZones, Select, hint);
                }
                Input(list[0], "@G7", "2.4G 体感转向", 62);
                Input(pad, "@Pad", pad.Kind == Source.External ? pad.Input + " 扳机辅助" : "XInput 扳机 / 按键", 97);
                if (activePad.Length > 1)
                {
                    var choose = PitAction(row, "选择手柄输入  ▾", () => { }, 10, 131, 263, 29);
                    choose.Click += (_, _) => PinMenu(choose, activePad, p =>
                    {
                        sourceSelections["@Pad"] = p;
                        inspectorOpen = false; editingSource = null;
                        wire = p; pendingFocus = "pin-@Pad";
                        Rebuild();
                    });
                }
                sourceTop += height;
                continue;
            }
            int center = (int)sourceTop + (list.Length > 1 ? 18 : 34);
            locations.Add(key, center);
            sourceTop += 86;
            var source = new Canvas { Height = 86 };
            stack.Children.Add(source);
            Pin pin = sourceSelections.TryGetValue(key, out var existing) && list.Contains(existing) ? existing : list[0];
            bool selectedPin = wire == pin;
            string text = pin.Kind == Source.External ? Short(pin.Device == Link.XInput ? "XInput 手柄" : pin.Device, 20) : DeviceName(pin.Kind);
            var node = PitAction(source, text, () => { }, 0, 0, 277, list.Length > 1 ? 36 : 67);
            Identify(node, "pin-" + key);
            node.Template = SocketFrame;
            node.Background = colors.Recess;
            node.PreviewKeyDown += (_, e) => { if (e.Key == Key.F2) { e.Handled = true; ShowSource(pin); } };

            node.ToolTip = "点选或拖至目标，F2 编辑  /  " + PinName(pin);
            AutomationProperties.SetName(node, PinName(pin));
            var face = new Canvas { Width = 258, Height = list.Length > 1 ? 32 : 62 };
            var icon = key switch
            {
                "@Phone" => "M7 2H17Q19 2 19 4V20Q19 22 17 22H7Q5 22 5 20V4Q5 2 7 2 M11 18H13",
                "@G7" or "@Pad" => "M9 6H15Q20 4 21 12L22 17Q22 21 18 19L15 16H9L6 19Q2 21 2 17L3 12Q4 4 9 6 M6 11H10 M8 9V13 M15 12H15.5 M17 10H18",
                _ => "M12 21V3L9 6M12 3L15 6M12 17L6 12V9M12 14L18 10V7M5 9H7M17 7H19"
            };
            Add(face, LineIcon(icon, selectedPin ? colors.Accent : colors.Ink), 7, (face.Height - 23) / 2, 23, 23);
            Add(face, Text(text, 16, selectedPin ? colors.Accent : colors.Ink, strong: true), 42, list.Length > 1 ? 4 : 6, 188, 25);
            if (list.Length == 1)
            {
                string description = pin.Kind switch
                {
                    Source.Pad => "扳机 · 按键",
                    Source.G7 => "2.4G 体感",
                    Source.Phone => "体感 · 触控 · 仪表",
                    _ => pin.Input + (pin.Axis ? " · 轴" : " · 键")
                };
                Add(face, Text(Short(description, 19), 13, colors.Muted), 42, 33, 190, 24);
            }
            var port = new System.Windows.Shapes.Ellipse { Fill = selectedPin ? colors.Accent : colors.Panel, Stroke = colors.Accent, StrokeThickness = 2.5 };
            Add(face, port, 235, face.Height / 2 - 8, 16, 16);
            Identify(port, "port-" + key);
            port.Cursor = Cursors.Cross;
            node.Content = face;
            node.BorderBrush = selectedPin ? colors.Accent : colors.Edge;
            node.Foreground = selectedPin ? colors.Accent : colors.Ink;

            if (list.Length > 1)
            {
                string portName = pin.Kind == Source.External ? pin.Input + (pin.Axis ? "  轴" : "  键") : "扳机与按键";
                var choose = PitAction(source, Short(portName, 20) + "    ▾", () => { }, 0, 36, 277, 34);

                choose.Click += (_, _) => PinMenu(choose, list, p =>
                {
                    sourceSelections[key] = p;
                    inspectorOpen = false; editingSource = null;
                    wire = p;
                    pendingFocus = "pin-" + key;
                    Rebuild();
                });
            }

            source.MouseEnter += (_, _) => Draw(key);
            source.MouseLeave += (_, _) => Draw();
            void Select()
            {
                wire = selectedPin ? null : pin;
                inspectorOpen = false; editingSource = null;
                pendingFocus = "pin-" + key;
                Rebuild();
            }
            node.Click += (_, _) => Select();
            WirePointer(board, ghost, node, port, pin, dropZones, Select, hint);
        }
        if (locations.Count == 0) stack.Children.Add(Text("请先添加设备。\n外设需在底座确认身份。", 16, colors.Muted));
        foreach (var p in Work.Hardware.Ports.Where(p => p.Identity == null))
            stack.Children.Add(Text(PortName(p) + "  ·  待底座识别", 15, colors.Warm));
        var merge = new Canvas { IsHitTestVisible = false };
        if (expanded) { Add(board, merge, 0, 0, 1516, 601); Grow(merge); }
        reflow += extra => { vertical = extra; Draw(); };
        for (int n = 0; n < routes.Length; n++)
        {
            var (role, slot, label) = routes[n];
            int y = 77 + n * 69;
            var src = Work[role];
            bool changed = routes[n].Changed(draft.Original, Work);
            var bindings = routes[n].Bindings(Work).ToArray();
            string[] origins = routes[n].Origins(Work);
            if (expanded && routes[n].IsOutput && origins.Length != 0)
            {
                var color = role == focusRole ? colors.Accent : colors.Muted;
                // Leave a straight section behind the visible disconnect control.
                int join = targetX + (wire == null ? 404 : 292);
                var stub = Cable(new Point(targetX + 292, y + 30), new Point(join, y + 30), color, changed);
                var curve = Cable(new Point(join, y + 30), new Point(1111, 244), color, changed);
                stub.Opacity = role == focusRole ? 1 : .60;
                merge.Children.Add(stub);
                curve.Opacity = role == focusRole ? 1 : .60;
                merge.Children.Add(curve);
                double weight = (n + .25) / 6;
                reflow += extra =>
                {
                    var joint = new Point(join, y + 30 + weight * extra);
                    stub.Data = Curve(new Point(targetX + 292, joint.Y), joint);
                    curve.Data = Curve(joint, new Point(1111, 244 + .4 * extra));
                };
            }
            foreach (var o in origins) lines.Add((o, role, n * 69 + 30, changed,slot));
            bool compatible = wire == null || wire.Available(Work, role, slot);
            var target = PitAction(board, label, () => SelectTarget(wire, role, slot), targetX, y, 292, 60);
            AnchorY(target, (n + .25) / 6);
            target.Template = SocketFrame;
            target.Background = colors.Recess;
            target.PreviewMouseDoubleClick += (_, e) => { e.Handled = true; PickRole(role); };
            dropZones.Add((target, role, slot));
            target.IsEnabled = compatible;
            if (!compatible) ToolTipService.SetShowOnDisabled(target, true);
            if (origins.Length > 0 && wire == null)
            {
                var multi = bindings.Length > 1;
                string labelText = multi ? "逐键编辑" : role == Role.Pedals && Work.Pedals == Source.Pad ? "断开双扳机" : "断开";
                var unlink = PitAction(board, labelText, () => RemoveCable(role, slot), targetX + 300, y + 12, 94, 36);
                unlink.Background = colors.Panel;
                unlink.ToolTip = multi ? "在详情选择要断开的键" : labelText + "  /  Delete";
                Identify(unlink, "unlink-" + role + "-" + slot);
                AnchorY(unlink, (n + .25) / 6);
                target.PreviewKeyDown += (_, e) => { if (e.Key == Key.Delete) { e.Handled = true; RemoveCable(role, slot); } };
            }

            target.BorderBrush = (wire != null ? compatible : focusRole == role) ? colors.Accent : colors.Edge;
            Identify(target, "target-" + role + "-" + slot);
            var panel = new Canvas { Width = 274, Height = 56 };
            target.Content = panel;
            Add(panel, new System.Windows.Shapes.Ellipse { Fill = origins.Length == 0 ? colors.Panel : colors.Accent, Stroke = compatible ? colors.Accent : colors.Muted, StrokeThickness = 2 }, -15, 21, 14, 14);
            Add(panel, Text(label, 16, role == Role.Dashboard ? colors.Ready : colors.Ink, strong: true), 8, 4, 123, 25);
            var status = Text("", 13, colors.Muted, align: TextAlignment.Right);
            roleStatus.Add((role, status, changed, role == Role.Pedals && draft.Error != null && origins.Length == 0));
            if (beforeEdit != null && routes[n].Changed(beforeEdit, Work)) CueRoute(panel, -21, 15, 26, 26, true);
            Add(panel, status, 133, 6, 128, 23);
            string origin = src == Source.External ? string.Join("   ", bindings.Select(b => b.Device + " / " + b.Input + (b.Reverse ? " 反向" : "") +
                (role is Role.Buttons or Role.Auxiliary ? " → 键 " + b.Output : ""))) :
                src == Source.None ? role == Role.Auxiliary ? AuxiliarySummary(Work) : "未分配" : DeviceName(src) +
                (role == Role.Pedals ? slot == 1 ? " / RT" : " / LT" : "");
            if (src == Source.None) target.Background = colors.Panel;
            if (origin == "") origin = role == Role.Pedals ? "请从左侧拖入一个轴" : "待连线";
            target.ToolTip = compatible ? origin : wire.Supports(Work, role) ? "已分配，请先断开旧线" : "输入与通道不兼容";
            AutomationProperties.SetName(target, label + "：" + origin);
            Add(panel, Text(Short(origin, 23), 13, colors.Muted), 6, 30, 262, 23);
        }
        Draw();
        // Let the persisted map and restored scroll offset paint first. Scope
        // the finite cue to this exact instance and clear it on redraw.
        if(savedSockets?.Count>0)
        {
            bool shown=false;
            board.Loaded+=(_,_)=>_ = Dispatcher.InvokeAsync(()=>
            {
                if(shown)return;shown=true;
                if(board.IsLoaded&&gutter.IsVisible&&page=="devices"&&draft?.Dirty!=true&&CanAnimateCockpit())
                    Draw(committedCue:true);
            },System.Windows.Threading.DispatcherPriority.ContextIdle);
        }
        if (expanded)
        {
            var output = PitAction(board, "虚拟方向盘", ShowOutputs, 1111, 152, 332, 184);
            AnchorY(output, .4);
            output.Template = SocketFrame;
            output.Background = colors.Recess;
            output.BorderBrush = colors.Edge;
            var face = new Canvas { Width = 315, Height = 177 };
            output.Content = face;
            AutomationProperties.SetName(output, "打开生效中的 vJoy 轴键");
            Add(face, new Viewbox { Child = new WheelIcon(colors.Accent) { Width = 21, Height = 21 } }, 135, 18, 45, 45);
            Add(face, Text("虚拟方向盘", 21, strong: true, align: TextAlignment.Center), 0, 72, 315, 32);
            Add(face, Text("vJoy  /  设备 1", 17, colors.Ready, align: TextAlignment.Center), 0, 107, 315, 27);
            Add(face, Text("查看生效中的轴键  ›", 14, colors.Muted, align: TextAlignment.Center), 0, 140, 315, 27);
            Add(board, Text(draft.Error != null ? "踏板未接齐，不能保存。" :
                Work.CanStart ? "只显示分配关系，不代表正在输出。" : "缺少转向，暂不能启动。",
                15, Work.CanStart ? colors.Muted : colors.Warm, align: TextAlignment.Center), 1084, 357, 384, 52);
            AnchorY((FrameworkElement)board.Children[board.Children.Count - 1], .4);
            Add(board, new Border { Background = colors.Edge }, targetX + 408, 450, 485, 1);
            Add(board, Text("显示分支  /  不占 vJoy 轴或按键", 15, colors.Ready), targetX + 407, 463, 432, 33);
        }
        Add(board, ghost, 0, 0, ((CutPanel)board.Parent).Width, 601);
        Grow(ghost);
        Add(board, Text("双击来源查看用途。手柄扳机成对分配，外设油门和刹车可分别选择。", 14, colors.Muted), 25, 548, 822, 33);
        Add(board, hint, 25, 514, 822, 34);
        AnchorY(hint);
        AnchorY((FrameworkElement)board.Children[board.Children.Count - 2]);
        if (expanded)
            foreach (FrameworkElement leaf in board.Children.OfType<FrameworkElement>().Where(c => Canvas.GetLeft(c) > 940 && Canvas.GetTop(c) >= 450))
                AnchorY(leaf, 5.25 / 6);
    }

    private void SelectTarget(Pin pin, Role role, int slot)
    {
        if (pin == null) { PickRole(role); return; }
        if (!pin.Available(Work, role, slot)) throw new InvalidOperationException("请选择兼容通道。");
        if (pin.Kind == Source.External && role is Role.Buttons or Role.Auxiliary)
        {
            focusRole = role;
            editingSource = null;
            inspectorOpen = true;
            slotsOffset = 0;
            wire = pin;
            pendingFocus = "slot-" + role + "-1";
            Rebuild();
            return;
        }
        LinkInput(pin, role, slot, fromBoard: true);
    }
    private static StreamGeometry Curve(Point a, Point b)
    {
        var geometry = new StreamGeometry();
        using (var p = geometry.Open())
        {
            p.BeginFigure(a, false, false);
            double offset = (b.X - a.X) * .46;
            p.BezierTo(new Point(a.X + offset, a.Y), new Point(b.X - offset, b.Y), b, true, false);
        }
        geometry.Freeze();
        return geometry;
    }
    private static System.Windows.Shapes.Path Cable(Point a, Point b, Brush color, bool dotted)
    {
        return new System.Windows.Shapes.Path
        {
            Data = Curve(a, b),
            Stroke = color,
            StrokeThickness = 2,
            StrokeDashArray = dotted ? new DoubleCollection { 4, 3 } : null,
            IsHitTestVisible = false
        };
    }
}
