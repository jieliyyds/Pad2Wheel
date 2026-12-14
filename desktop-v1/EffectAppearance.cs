using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace G7Pro;

internal sealed partial class MainWindow
{
    private void ChooseEffects()
    {
        var dial = Dialog("底座动效", 750, 503);
        if (verifying && IsVisible) dial.Owner = this;
        var body = (Canvas)dial.Content;
        Add(body, Text("桌面独立设置 · 只改变背景，不改变转向和输出。", 15, colors.Muted), 24, 67, 700, 25);
        var stage = Panel(body, 23, 217, 704, 163, darkInset: true);
        var note = Text("", 15, colors.Muted);
        Add(body, note, 24, 393, 700, 26);
        string selected = store.Settings.Effect;
        var tiles = new Dictionary<string, Button>();
        void Choose(string key)
        {
            selected = key;
            foreach (var (id, tile) in tiles)
            {
                tile.Content = (id == key ? "✓  " : "") + EffectLook.Name(id);
                tile.BorderBrush = id == key ? colors.Accent : colors.Edge;
                AutomationProperties.SetName(tile, EffectLook.Name(id) + (id == key ? "，已选" : ""));
            }
            stage.Children.Clear();
            var frame = new Canvas { Width = 666, Height = 151 };
            Add(stage, frame, 19, 6, 666, 151);
            var wheel = new Gauge(colors) { Range = 900, Angle = -19.6, IsHitTestVisible = false };
            if (key == EffectLook.Classic)
            {
                var road = new PitRoad(colors);
                Add(frame, road, 0, 0, 666, 151);
            }
            else if (key != EffectLook.Off)
            {
                var scene = new EffectBackdrop(colors, key);
                Add(frame, scene, 0, 0, 666, 151);
                // One-shot sample, no timer and no reading from the engine.
                scene.Show(new EffectInput(2, -.4, 0, 0));
            }
            Add(frame, wheel, 265, 7, 136, 136);
            note.Text = key switch
            {
                EffectLook.Pulse => "加速时外扩，制动时收拢；固定读数不动。",
                EffectLook.Warp => "光点随油门拉长、随转向偏移；没有真实车速时不显示车速。",
                EffectLook.Road => "近处路桩随油门掠过，整条道路顺着角度弯过去。",
                EffectLook.Wind => "气流沿盘缘分开，通过攻角和收紧表达转向与制动。",
                EffectLook.Rain => "雨珠在玻璃上随风压延伸；制动后更接近垂滴。",
                EffectLook.Off => "关闭背景动效，保留仪表和提示。",
                _ => "使用旧版夜赛透视线。"
            };
        }
        for (int i = 0; i < EffectLook.Choices.Count; i++)
        {
            string key = EffectLook.Choices[i];
            var tile = PitAction(body, EffectLook.Name(key), () => Choose(key), 23 + 179 * (i % 4), 107 + 50 * (i / 4), 164, 42);
            Identify(tile, "effect-" + key);
            tiles.Add(key, tile);
        }
        Choose(selected);
        Identify(PitAction(body, "取消", dial.Close, 450, 438, 125, 43), "effect-cancel");
        Identify(PitAction(body, "应用", () => dial.DialogResult = true, 585, 438, 142, 43, true), "effect-apply");
        if (dial.ShowDialog() != true || selected == store.Settings.Effect) return;
        string hotkey = hotkeyField?.Text;
        store.Save(store.Settings with { Effect = selected });
        Rebuild();
        if (hotkey != null && hotkeyField != null) hotkeyField.Text = hotkey;
    }
}
