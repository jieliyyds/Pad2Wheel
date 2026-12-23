using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace G7Pro;

internal sealed partial class MainWindow
{
    private bool ReviewChange(Window parent, GameProfile game, string file, GameConfig.Fh4Platform? platform = null)
    {
        var dialog = Dialog("选择要修改的方向盘轴", 748, 624);
        dialog.Owner = parent;
        var host = (Canvas)dialog.Content;
        var path = Text((platform is GameConfig.Fh4Platform p ? GameConfig.Fh4PlatformName(p)+" · " : "")+file,14,colors.Muted);
        path.ToolTip = file;
        Add(host,path,24,63,700,52);
        var slots = LogicalOutput.Table(Map);
        var axes = slots.Take(3).Select(slot => new CheckBox
        {
            Content = slot.Label + "  " + Short(slot.Origin ?? "未分配",10),
            IsEnabled = slot.Assigned, IsChecked = slot.Assigned, Foreground = colors.Ink, ToolTip = slot.Display
        }).ToArray();
        for(int i=0;i<3;i++) Add(host,axes[i],24+i*160,125,155,30);
        var help = Text("",14,colors.Warm);
        Add(host,help,24,165,700,58);
        var diff = new TextBox { IsReadOnly=true, TextWrapping=TextWrapping.NoWrap, VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Auto, Background=colors.Recess, Foreground=colors.Ink,
            FontFamily = new FontFamily("Consolas"), FontSize=13, Padding = new Thickness(7) };
        Add(host,diff,24,225,700,284);
        var note = Text("仅修改上方文件。先退出游戏，等待云同步完成。每次操作前会另存本地快照。",13,colors.Muted);
        Add(host,note,24,519,700,46);
        GameConfig.Preview plan = null;
        bool saved = false;
        var apply = Action("确认写入",() =>
        {
            try
            {
                if (plan == null || engine.Busy) throw new InvalidOperationException("请先安全停止，再重新预览。");
                saved = GameConfig.Commit(plan);
                inputReport.ConfigEvent(game.Id,saved?SupportConfigStage.Committed:SupportConfigStage.Unchanged);
                dialog.Close();
            }
            catch (Exception ex) { inputReport.ConfigEvent(game.Id,SupportConfigStage.CommitFailed);Set(note,ConfigError(ex),colors.Bad); }
        },true);
        Add(host,Action("取消",dialog.Close),393,565,119,40);
        Add(host,apply,526,565,198,40);
        void Refresh()
        {
            apply.IsEnabled = false;
            plan = null;
            diff.Text = "";
            int mask = 0;
            for (int i=0;i<3;i++)
            {
                if (axes[i].IsChecked == true) mask |= 1 << i;
            }
            help.Text = "只修改勾选的方向盘轴。其他轴、按键、键鼠和游戏设置保持原样。";
            if (mask==0) { help.Text="请勾选至少一条已分配轴。"; return; }
            try
            {
                plan = GameConfig.Prepare(game,file,store.Root,mask);
                diff.Text = plan.Difference();
                diff.ScrollToHome();
                apply.IsEnabled = plan.Changed;
            }
            catch (Exception ex) { inputReport.ConfigEvent(game.Id,SupportConfigStage.PreviewFailed);diff.Text=ConfigError(ex); }
        }
        foreach (var choice in axes) choice.Click += (_,_)=>Refresh();
        Refresh();
        if (verifying) VerifyConfigReviewOpened?.Invoke(dialog);
        ShowOwnedDimmed(dialog);
        return saved;
    }
}
