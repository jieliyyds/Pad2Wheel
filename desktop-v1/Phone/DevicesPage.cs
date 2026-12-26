using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace G7Pro;

internal sealed partial class MainWindow
{
    private DeviceMap sampleMap;
    private DeviceMap Map => sampleMap ?? homeRunMap ?? store.Devices;
    private bool phoneSteering => Map.Steering == Source.Phone;
    private bool Locked => engine.Busy || changingHost || clearing || phoneHost != null;
    private static string DeviceName(Source source) => source switch
    {
        Source.G7 => "手柄 · 专用体感",
        Source.Kp40Mapped => "北通鲲鹏40 · 官方映射实验",
        Source.Pad => "手柄 · 油刹/按键",
        Source.Phone => "手机", Source.External => "外设",
        _ => "未分配"
    };
    private static string RoleName(Role role) => role switch
    {
        Role.Steering => "转向", Role.Pedals => "油门 / 刹车", Role.Buttons => "按键", Role.Auxiliary => "换挡与辅助", _ => "仪表盘"
    };
    private static string Capabilities(Source source) => string.Join("  ·  ",
        DeviceMap.Roles.Where(r => DeviceMap.Can(source, r)).Select(RoleName));

    private void SaveMap(DeviceMap next, DeviceMap expected)
    {
        if (RoutingCleanupUnconfirmed) throw new InvalidOperationException(CleanupUnconfirmedText);
        if (Locked) throw new InvalidOperationException("请先在通用体感底座安全停止并关闭配对。");
        if(draft?.Dirty==true) throw new InvalidOperationException("请先保存或放弃设备分配草稿，再修改外设身份或校准。");
        // SaveDevices rechecks disk under the write lock immediately before replacement.
        store.SaveDevices(next, expected);
        draft = null;
        homeRunMap = null;
        pairingOpen = false;
        Rebuild();
    }

    private void AddDevice() => OpenDetectedLibrary();

    private void EditDevice(Source device, string verifiedPadClass=null)
    {
        bool touch = device == Source.Phone;
        int actionY = touch ? 355 : 257;
        var dialog = Dialog("添加 " + DeviceName(device), 530, touch ? 424 : 326);
        var body = (Canvas)dialog.Content;
        Add(body, Text(touch ? "勾选会替换原来源。选择手机触控油刹或按键时，同时使用手机转向。" : "选择用途，可多选或暂不分配。勾选将替换原来源。", 15), 23, 75, 481, 44);
        Dictionary<Role, CheckBox> choices = [];
        foreach (var role in DeviceMap.Roles.Where(r => DeviceMap.Can(device, r)))
        {
            var box = new CheckBox { Content = RoleName(role) + "     当前：" + DeviceName(Work[role]),
                Foreground = colors.Ink, FontSize = 16, VerticalContentAlignment = VerticalAlignment.Center };
            Add(body, box, 27, 127 + choices.Count * 49, 470, 40);
            choices.Add(role, box);
        }
        Add(body, Action("取消", dialog.Close), 243, actionY, 105, 43);
        Add(body, Action("加入草稿", () =>
        {
            var next = Work.Has(device) ? Work : Work.Add(device);
            if(device==Source.Pad && verifiedPadClass is "g7" or "xbox") next=next with {PadPlan=verifiedPadClass};
            if(touch && (choices[Role.Pedals].IsChecked==true || choices[Role.Buttons].IsChecked==true))
                next=next.Assign(Role.Steering,Source.Phone);
            foreach (var (role, box) in choices)
                if (box.IsChecked == true) next = next.Assign(role, device);
            Stage(next);
            dialog.Close();
        }, true), 361, actionY, 142, 43);
        dialog.ShowDialog();
    }

    private void RemoveDevice(Source device)
    {
        var dialog = Dialog("移除 " + DeviceName(device), 500, 236);
        var body = (Canvas)dialog.Content;
        string uses = string.Join("、", DeviceMap.Roles.Where(r => Work[r] == device).Select(RoleName));
        if (device == Source.Pad && Work.Hardware.Triggers)
            uses = (uses.Length > 0 ? uses + "、" : "") + "LT / RT 辅助映射";
        Add(body, Text(uses.Length == 0 ? "这只设备未分配用途。确认移除？" : "以下通道会取消分配：" + uses + "。不会替换为其他设备。",16), 24, 75, 450, 70);
        Add(body, Action("取消", dialog.Close), 239, 163, 103, 43);
        Add(body, Action("确认移除", () => { Stage(Work.Remove(device)); dialog.Close(); }, true), 354, 163, 122, 43);
        dialog.ShowDialog();
    }

}
