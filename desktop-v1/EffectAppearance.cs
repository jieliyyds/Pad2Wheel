using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace G7Pro;

internal sealed partial class MainWindow
{
    private void ChooseEffects()
    {
        var dial = Dialog("底座动效", 579, 286);
        if (verifying && IsVisible) dial.Owner = this;
        var body = (Canvas)dial.Content;
        bool previewMotion=MotionLook.Key(store.Settings.Motion)==MotionLook.Full&&
            SystemParameters.ClientAreaAnimation&&!SystemParameters.HighContrast;
        Add(body, Text(previewMotion ? "悬停或用 Tab 聚焦可播放模拟预览。点击选中，应用后生效。" :
            "界面动效已暂停模拟预览。仍可选择底座背景，应用后保留选择。", 15, colors.Muted), 24, 67, 531, 27);
        var tiles = new Dictionary<string, (Button Button, Action<double?> Render, TextBlock Mark)>();
        string selected = store.Settings.Effect, playing = null;
        var clock = new Stopwatch();
        var tick = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(50) };

        bool CanPlay() => CanAnimateInterface(dial);
        void Stop()
        {
            tick.Stop();
            clock.Reset();
            if (playing == null) return;
            tiles[playing].Render(null);
            AutomationProperties.SetItemStatus(tiles[playing].Button, "");
            playing = null;
        }
        void Play(string key)
        {
            if (playing == key || key == EffectLook.Off || !CanPlay()) return;
            Stop();
            playing = key;
            clock.Restart();
            tiles[key].Render(0);
            AutomationProperties.SetItemStatus(tiles[key].Button, "模拟预览播放中");
            tick.Start();
        }
        tick.Tick += (_, _) =>
        {
            if (playing == null || !CanPlay() || clock.ElapsedMilliseconds >= EffectDemo.Milliseconds) { Stop(); return; }
            tiles[playing].Render(clock.Elapsed.TotalMilliseconds);
        };
        void Choose(string key)
        {
            selected = key;
            foreach (var (id, tile) in tiles)
            {
                tile.Mark.Text = id == key ? "✓" : " ";
                tile.Button.BorderBrush = id == key ? colors.Accent : colors.Edge;
                AutomationProperties.SetName(tile.Button, EffectLook.Name(id) + (id == key ? "，已选" : ""));
            }
        }
        for (int i = 0; i < EffectLook.Choices.Count; i++)
        {
            string key = EffectLook.Choices[i];
            var tile = PitAction(body, "", () => Choose(key), 24 + 177 * i, 105, 167, 107);
            Identify(tile, "effect-" + key);
            AutomationProperties.SetHelpText(tile, key == EffectLook.Off ? "关闭背景动效，保留仪表和提示。" : previewMotion ?
                "鼠标悬停或键盘聚焦播放；空格选中，不会立即应用。" : "当前界面动效暂停预览；空格选中，不会立即应用。");
            tile.Padding = new Thickness(0);
            var card = new Canvas { Width = 155, Height = 94, IsHitTestVisible = false };
            tile.Content = card;
            var stage = new Grid { ClipToBounds = true, Background = colors.Recess };
            Add(card, stage, 0, 0, 155, 65);
            var frame = new Canvas { Width = 764, Height = 320 };
            stage.Children.Add(new Viewbox { Child = frame });
            EffectBackdrop scene = null;
            PitRoad road = null;
            if (key == EffectLook.Classic)
                Add(frame, road = new PitRoad(colors), 0, 0, 764, 320);
            else if (key != EffectLook.Off)
                Add(frame, scene = new EffectBackdrop(colors), 0, 0, 764, 320);
            // Tiny neutral reference stays fixed, like the real wheel and instruments.
            // No live gauge, wheel image, or service involved in these thumbnails.
            var anchor = new System.Windows.Shapes.Ellipse { Stroke = colors.Edge, StrokeThickness = 4 };
            Add(frame, anchor, 318, 92, 128, 128);
            if (key == EffectLook.Off)
                Add(frame, Text("不显示背景", 54, colors.Muted, align: TextAlignment.Center), 202, 113, 360, 80);
            Add(card, Text(EffectLook.Name(key), 13, strong: true), 4, 71, 128, 20);
            var mark = Text(" ", 15, colors.Accent, strong: true);
            Add(card, mark, 139, 69, 16, 20);
            tiles.Add(key, (tile, time =>
            {
                if (!time.HasValue)
                {
                    scene?.Clear();
                    road?.Sample(null, false, false);
                    return;
                }
                var sample = EffectDemo.At(time.Value);
                scene?.Show(sample);
                road?.Sample(sample.Turn * 90, true, true);
            }, mark));
            tile.MouseEnter += (_, _) => Play(key);
            tile.MouseLeave += (_, _) => { if (playing == key) Stop(); };
            tile.GotKeyboardFocus += (_, _) => Play(key);
            tile.LostKeyboardFocus += (_, _) => { if (playing == key && !tile.IsMouseOver) Stop(); };
        }
        Choose(selected);
        var cancel = PitAction(body, "取消", dial.Close, 292, 228, 111, 40);
        Identify(cancel, "effect-cancel");
        Identify(PitAction(body, "应用", () => dial.DialogResult = true, 413, 228, 142, 40, true), "effect-apply");
        dial.Loaded += (_, _) => { cancel.Focus(); };
        dial.Deactivated += (_, _) => Stop();
        dial.Closed += (_, _) => Stop();
        if (dial.ShowDialog() != true || selected == store.Settings.Effect) return;
        string hotkey = hotkeyField?.Text;
        store.Save(store.Settings with { Effect = selected });
        Rebuild();
        if (hotkey != null && hotkeyField != null) hotkeyField.Text = hotkey;
    }
}
