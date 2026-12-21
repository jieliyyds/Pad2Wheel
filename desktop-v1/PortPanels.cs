using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using G7Pro.Extensions;
using Link = G7Pro.Extensions.Binding;

namespace G7Pro;

internal sealed partial class MainWindow
{
    private Task portPreviewClosed = Task.CompletedTask;
    private static string Short(string value, int n = 18) => value.Length <= n ? value : value[..(n - 5)] + "…" + value[^4..];
    private static string PortName(Port p) => p.Type switch
    {
        "com" => p.Address, "hid" => "HID " + p.Address[..6], _ => "本机桥接 " + Short(p.Address)
    };
    private static string AuxiliarySummary(DeviceMap map) =>
        map.Buttons == Source.None ? "未分配" : "沿用主按键";

    private string Assignment(Role role)
    {
        if (Map[role] == Source.External)
            return string.Join(" + ", Map.Hardware.Routes.Where(r => r.Role == role)
                .Select(r => r.Device == Link.XInput ? "手柄扳机" : Short(r.Device, 14)).Distinct());
        if (role == Role.Auxiliary) return AuxiliarySummary(Map);
        return Map[role] == Source.None && role != Role.Steering ? "关闭" : DeviceName(Map[role]);
    }
    private ComboBox Choices(string[] names, int index = 0)
    {
        var combo = new ComboBox { ItemsSource = names, SelectedIndex = index, FontSize = 14,
            Foreground = System.Windows.Media.Brushes.Black, VerticalContentAlignment = VerticalAlignment.Center };
        return combo;
    }

    // Registration never opens a serial stream. The Home probe is the explicit
    // trust step, displaying an identity and live values before binding it.
    private void PortsPanel()
    {
        var window = Dialog("外设库  /  添加与移除", 748, 530);
        var body = (Canvas)window.Content;
        Add(body, Text("登记地址并保存 → 首页「外设连接」读取能力 → 回到通道分配。最多登记 8 个。", 15, colors.Muted), 22, 69, 710, 44);
        var options = WindowsPorts.Com().Select(c => (Port:new Port("com",c), Label:"USB 串口 · " + c))
            .Concat(GenericHIDProvider.Discover().Select(x => (Port:x.Port, Label:"游戏 HID · " + x.Label))).ToArray();
        var selector = Choices(["本机桥接 · P2W", ..options.Select(x => x.Label)]);
        var address = Input("", "本机桥接名称", 40);
        selector.SelectionChanged += (_, _) => address.IsEnabled = selector.SelectedIndex == 0;
        Add(body, selector, 24, 112, 337, 40);
        Add(body, address, 371, 112, 195, 40);
        Add(body, Action("登记", () =>
        {
            var port = selector.SelectedIndex == 0 ? new Port("pipe", address.Text.Trim()) : options[selector.SelectedIndex-1].Port;
            var next = Work.Register([..Work.Hardware.Ports, port]);
            if (next.Hardware.Ports.Any(p=>!p.Valid) || next.Hardware.Ports.Length>8 || Work.Hardware.Ports.Any(p=>p.Type==port.Type&&p.Address.Equals(port.Address,StringComparison.OrdinalIgnoreCase))) { Banner("请检查名称、重复地址或数量。桥接名称只用英文字母、数字、点、短横线与下划线。"); return; }
            Stage(next);
            window.Close();
        }, true), 580, 112, 145, 40);
        Add(body, Text("桥接填名称，不填路径。仅选择信任的设备；不自动扫描串口内容。", 14, colors.Muted), 24, 166, 700, 38);
        var stack = new StackPanel();
        Add(body, new ScrollViewer { Content=stack, VerticalScrollBarVisibility=ScrollBarVisibility.Auto }, 22, 206, 704, 246);
        foreach (var p in Work.Hardware.Ports)
        {
            var row = new Canvas { Width=675, Height=59 };
            stack.Children.Add(row);
            var d = p.Identity;
            string uses = string.Join("、", Work.Hardware.Routes.Where(r => r.Device == d?.Id).Select(r => RoleName(r.Role)).Distinct());
            Add(row, Text(PortName(p) + "   ·   " + (d == null ? "待首页识别" : Short(d.Id) + $"   /   {d.Axes.Length} 轴 · {d.Buttons.Length} 键"), 15), 4, 4, 540, 25);
            Add(row, Text(uses.Length > 0 ? uses : "未分配", 13, colors.Muted), 4, 28, 532, 22);
            Add(row, Action("移除", () =>
            {
                if (uses.Length != 0) { Banner("请先修改或取消以下通道的绑定：" + uses); return; }
                Stage(Work.Register(Work.Hardware.Ports.Where(x => x != p).ToArray()));
                window.Close();
            }), 551, 5, 111, 38);
        }
        bool saved = draft?.Dirty != true && Work.Hardware.Ports.Length != 0;
        if (!saved) Add(body, Text("先登记并保存分配，再到底座连接。", 14, colors.Muted), 24, 475, 474, 31);
        Add(body, Action(saved ? "去底座连接  ›" : "返回编辑", () =>
        {
            window.Close();
            if (saved) Navigate("home");
        }), 523, 465, 201, 42);
        window.ShowDialog();
    }

    private void ProbePorts()
    {
        if (engine.ReleasingExternal) { Banner("外设连接仍在关闭。请稍候，再读取外设。"); return; }
        if (!engine.Busy && draft?.Dirty==true) { Banner("请先保存或放弃设备草稿，再连接并确认外设。"); return; }
        if (engine.Busy && engine.State.ExternalIssue is string issue)
        {
            var confirm = Dialog("外设连接",535,241);
            var hold = (Canvas)confirm.Content;
            Add(hold,Text(issue + "。只重连断流的外设，手机基准不变。恢复后需摆正并手动回中。",16),24,75,483,90);
            Add(hold,Action("取消",confirm.Close),240,171,110,42);
            Add(hold,Action("重连外设",()=>{engine.Request("retry-external"); confirm.Close();},true),363,171,146,42);
            confirm.ShowDialog();
            return;
        }
        if (Locked)
        {
            Banner(engine.State.ExternalIssue ?? (engine.State.Fresh ? "已分配外设的输入正常。校准前请先停止底座、关闭配对。" : "请先停止底座并关闭手机配对，再单独读取和校准外设。"));
            return;
        }
        var baseline = store.Devices;
        var ports = baseline.Hardware.Ports;
        if (ports.Length == 0) { Banner("已保存的配置里没有外设。请先登记并保存。"); return; }
        var window = Dialog("外设连接与行程校准", 746, 495);
        var body = (Canvas)window.Content;
        var select = Choices(ports.Select(p => PortName(p) + "  ·  " + (p.Identity == null ? "尚未识别" : Short(p.Identity.Id))).ToArray());
        Add(body,select,24,75,465,42);
        var status = Text("选择后点连接。仅预览，不向游戏发送输入。", 16, colors.Ready);
        Add(body,status,24,137,699,55);
        var monitor = Text("", 14, colors.Ink);
        Add(body,new ScrollViewer { Content=monitor, VerticalScrollBarVisibility=ScrollBarVisibility.Auto },24,195,690,126);
        LiveProvider active = null;
        Dictionary<string,(double Min,double Max)> range = new();
        bool collect = false, closed = false;
        var timer = new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(40) };
        Button connect = null;
        connect = Action("连接并读取", async () =>
        {
            connect.IsEnabled = false;
            timer.Stop();
            status.Text = "正在准备连接…";
            try
            {
                await (active?.CloseAsync() ?? portPreviewClosed).WaitAsync(TimeSpan.FromSeconds(3));
                if (closed) return;
                active = ports[select.SelectedIndex].Create();
                select.IsEnabled = false;
                collect = false;
                active.Open(default);
                timer.Start();
            }
            catch (TimeoutException) { status.Text = "旧外设连接还没有释放。请稍后重试。"; }
            catch (Exception error) { status.Text = Engine.Friendly(error); }
            finally { if (!closed) connect.IsEnabled = true; }
        },true);
        Add(body,connect,506,75,216,42);
        timer.Tick += (_,_) =>
        {
            var sample = active.Read(Stopwatch.GetTimestamp());
            var d = active.Identity;
            status.Text = active.Status + (d == null ? "" : "  ·  " + d.Id + $"  /  {d.Axes.Length} 轴  {d.Buttons.Length} 键");
            if (sample == null) { monitor.Text = ""; return; }
            var rows = new List<string>();
            foreach (var axis in d.Axes)
            {
                double pos = sample.Axes[axis.Key];
                if (axis.Center != null) pos = (pos + 1) / 2;
                if (collect)
                {
                    var prior = range.GetValueOrDefault(axis.Key, (pos,pos));
                    range[axis.Key] = (Math.Min(prior.Item1,pos),Math.Max(prior.Item2,pos));
                }
                rows.Add(axis.Key + $"    {pos:P1}" + (collect ? $"      采集范围 {range[axis.Key].Min:P1} – {range[axis.Key].Max:P1}" : ""));
            }
            rows.Add("按下：" + string.Join("  ", sample.Buttons.Where(k => k.Value==1).Select(k=>k.Key)));
            monitor.Text = string.Join("\n",rows);
        };
        var hint = Text("默认使用设备声明的全量程。已绑定轴可选采集：从最小到最大缓慢走完行程。",14,colors.Muted);
        Add(body,hint,24,339,690,57);
        Add(body,Action("采集已绑定轴", () =>
        {
            if (active?.Read(Stopwatch.GetTimestamp()) == null) return;
            range.Clear();
            collect = true;
            hint.Text = "采集中：只更新行程达到 5% 的已绑定轴。转向请转到左右极限，确保物理中点对称。";
        }),24,421,182,45);
        Add(body,Action("取消",window.Close),397,421,119,45);
        Add(body,Action("确认身份并保存", () =>
        {
            if (active?.Read(Stopwatch.GetTimestamp()) == null) { Banner("尚未收到有效数据。"); return; }
            try
            {
                SavePortCalibration(baseline,select.SelectedIndex,active.Identity,active.DeviceId,collect ? range : null);
                window.Close();
            }
            catch (Exception error) when (error is InvalidOperationException or System.IO.IOException or UnauthorizedAccessException)
            {
                hint.Text = error is InvalidOperationException ? error.Message : "无法写入配置；采集结果仍保留在这个窗口。";
            }
        },true),529,421,191,45);
        window.Closed += (_,_) =>
        {
            closed = true;
            timer.Stop();
            if (active != null) portPreviewClosed = active.CloseAsync();
        };
        window.ShowDialog();
    }

    // Preserve the panel's identity/range against exactly the saved layout at open.
    // If another writer changed it, keep the preview/capture open and do not write.
    private void SavePortCalibration(DeviceMap baseline, int index, Descriptor identity, string deviceId,
        IReadOnlyDictionary<string,(double Min,double Max)> range)
    {
        var next = baseline.Register(baseline.Hardware.Ports
            .Select((port,i)=>i==index ? port with { Identity=identity } : port).ToArray());
        if (range != null)
        {
            var routes = next.Rig.Routes.Select(r => r.Device == deviceId && range.TryGetValue(r.Input,out var span) &&
                span.Max-span.Min >= .05 ? r with { Low=span.Min, High=span.Max } : r).ToArray();
            next = next with { Rig = next.Rig with { Routes=routes } };
        }
        if (!next.Valid) throw new InvalidOperationException("此身份已登记或能力无效。");
        SaveMap(next,baseline);
    }
}
