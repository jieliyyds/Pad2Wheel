using System.Windows;
using System.Windows.Controls;

namespace G7Pro;

internal sealed partial class MainWindow
{
    private void AddGlobalGrip()
    {
        var box = Panel(canvas, 42, 444, 1516, 119);
        StretchPanel(box,.19);
        AnchorY((FrameworkElement)box.Parent,.48);
        Add(box, Text("握把反馈", 22, strong:true), 23, 16, 285);
        Setting(box, "默认启用短震", "每款游戏可以单独覆盖", 60, store.Settings.GripFeedback,
            enabled => UpdateSettings(store.Settings with { GripFeedback = enabled }, true),281);
        Add(box, Text("仅向已分配、可确认的单只 XInput 手柄发送短震。不改游戏自身的震动设置。", 15), 403, 26, 1063, 35);
        Add(box, Text("目前支持《地平线 4》换挡与打滑。游戏数据输出填 127.0.0.1:31364，可与手机仪表同时使用。", 14, colors.Muted),
            403, 65, 1063, 54);
        Lower(box,16,.095);
    }

    private void AddGripOverride(Canvas box, GameProfile game)
    {
        string state = game.GripFeedback switch { true => "开", false => "关", _ => store.Settings.GripFeedback ? "全局 · 开" : "全局 · 关" };
        string support = GripTarget.Supports(game.Id) ? "由游戏遥测触发，需开启数据输出。" : "暂无此游戏的反馈来源，设置仅保存。";
        Add(box, Action("握把反馈  /  " + state + "  ▾", () =>
        {
            var dialog = Dialog("握把反馈  /  仅此游戏", 540, 258);
            var body = (Canvas)dialog.Content;
            Add(body, Text(support, 16), 24, 74, 492, 35);
            Add(body, Text("沿用全局时，修改全局开关会同步生效。单独设置只对本游戏有效。", 14, colors.Muted), 24, 114, 492, 54);
            foreach (var (label, mode, x) in new (string, bool?, int)[] {
                (store.Settings.GripFeedback ? "沿用全局（开）" : "沿用全局（关）",null,24), ("本游戏开",true,193), ("本游戏关",false,362) })
                Add(body, Action(label, () =>
                {
                    if (SaveGame(Find(game.Id) with { GripFeedback = mode })) dialog.Close();
                }, game.GripFeedback == mode), x, 184, 152, 44);
            dialog.ShowDialog();
        }, tip: support), 282, 20, 198, 35);
    }
}
