using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Pin = G7Pro.RoutingDraft.Pin;
using Link = G7Pro.Extensions.Binding;

namespace G7Pro;

internal sealed partial class MainWindow
{
    // Keep the clipped silhouette of the original connection cards, not ordinary chrome.
    private static ControlTemplate SocketFrame => (ControlTemplate)Templates[nameof(SocketFrame)];
    private bool inspectorOpen;
    private Pin editingSource;
    private void ShowSource(Pin pin)
    {
        wire = null;
        editingSource = pin;
        inspectorOpen = false;
        pendingFocus = "connect-source";
        Rebuild();
    }
    private void PlaceSource(Pin pin)
    {
        if (!RoutingDraft.Pins(Work).Contains(pin)) return;
        var key = NodeKey(pin);
        var groups = RoutingDraft.Pins(Work).Select(NodeKey).Distinct();
        bool joined = RoutingDraft.GroupController(Work);
        string focus = joined && key == "@Pad" ? "@G7" : key;
        int top = groups.Where(k => !joined || k != "@Pad").TakeWhile(k => k != focus)
            .Sum(k => joined && k == "@G7" ? RoutingDraft.ControllerCardHeight(Work) : 86);
        sourceOffset = Math.Max(0, top - 90);
        sourceSelections[key] = pin;
        inspectorOpen = false;
        editingSource = null;
        wire = pin;
        pendingFocus = "pin-" + key;
        Rebuild();
    }
    private static string NodeKey(Pin pin) => pin.Kind == Source.External ?
        pin.Device == Link.XInput ? "@Pad" : pin.Device : "@" + pin.Kind;

    private void SourceInspector(Pin pin)
    {
        var area = Panel(canvas, 934, 112, 624, 601);
        string key = NodeKey(pin);
        StretchPanel(area);
        PitSection(area, "03", "输入节点");
        PitAction(area, "返回", () => { editingSource = null; Rebuild(); }, 498, 17, 101, 39);
        Add(area, Text(PinName(pin), 17, strong: true), 25, 83, 569, 61);
        var inputs = RoutingDraft.Pins(Work).Where(p => NodeKey(p) == key).ToArray();
        var button = PitAction(area, "从这里连线", () => PlaceSource(pin), 25, 155, 179, 44, true);
        Identify(button, "connect-source");
        if (inputs.Length > 1)
        {
            var select = PitAction(area, "选择输入  ▾", () => { }, 223, 155, 156);
            select.Click += (_, _) => PinMenu(select, inputs, ShowSource);
        }
        var remove = PitAction(area, "设备管理", LibraryPanel, 426, 155, 172);
        Add(area, Text("已分配的通道   /   点选可更换输入或移除线路", 15, colors.Muted), 25, 231, 563, 35);
        var stack = new StackPanel();
        var items = Scroller(stack);
        Add(area, items, 25, 280, 572, 252);
        Grow(items);
        foreach (var role in driveRoles)
        {
            bool linked = Work[role] != Source.None && Work[role] != Source.External && NodeKey(new(Work[role])) == key;
            var routes = Work.Hardware.Routes.Where(b => b.Role == role && (b.Device == Link.XInput ? "@Pad" : b.Device) == key);
            foreach (string row in routes.Select(b => b.Input + "   →   " + RoleName(role) + (role == Role.Pedals ? (b.Output == 1 ? " · 油门" : " · 刹车") : role == Role.Steering ? "" : " / 键 " + b.Output))
                .Concat(linked ? [RoleName(role)] : Array.Empty<string>()))
            {
                var go = Action(row + "     ›", () => PickRole(role));
                go.Height = 44; go.Margin = new Thickness(0, 0, 0, 7);
                stack.Children.Add(go);
            }
        }
        if (stack.Children.Count == 0) stack.Children.Add(Text("尚未分配。", 15, colors.Muted));
    }
    private void Presets()
    {
        var dialog=Dialog("常用预设  /  只修改草稿",627,541);
        var body=(Canvas)dialog.Content;
        Add(body,Text("先选用途，启用时再核对实体。专用体感及专用油刹方案只支持已兼容的型号。",15,colors.Muted),24,67,571,44);
        var display=new CheckBox { Content="手机显示仪表", IsChecked=Work.Dashboard==Source.Phone,
            Foreground=colors.Ink,FontSize=16,VerticalContentAlignment=VerticalAlignment.Center };
        Add(body,display,25,116,570,34);
        int y=162;
        foreach(var id in ConnectionPlan.Presets)
        {
            var btn=PitAction(body,ConnectionPlan.Title(id),()=>
            {
                var layout=ConnectionPlan.Layout(id,Work,display.IsChecked==true);
                var next=Work;
                foreach(var src in DeviceMap.Supported.Where(d=>layout.Has(d)&&!next.Has(d))) next=next.Add(src);
                foreach(var role in new[]{Role.Steering,Role.Pedals,Role.Buttons,Role.Dashboard})
                    next=next.Assign(role,layout[role]);
                if(id==ConnectPlan.PhoneFull) next=next.Assign(Role.Auxiliary,Source.None);
                Stage(next with {PadPlan=layout.PadPlan});dialog.Close();
            },25,y,574,45);
            Identify(btn,"editor-preset-"+id);
            y+=51;
        }
        if(Work.Pedals==Source.External)
            PitAction(body,"手机转向 + 保留已分配的独立踏板",()=>{Stage(RoutingDraft.Preset(Work,Source.Phone,false));dialog.Close();},25,y,574,45);
        PitAction(body,"自定义：在设备与通道手动分配",dialog.Close,25,477,574,40);
        ShowOwnedDimmed(dialog);
    }
}
