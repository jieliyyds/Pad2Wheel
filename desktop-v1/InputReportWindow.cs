using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace G7Pro;

internal sealed partial class MainWindow
{
    private void ShowInputReport()
    {
        var window = BuildInputReportWindow();
        window.ShowDialog();
    }

    private Window BuildInputReportWindow(Action<string> saveFixture = null)
    {
        string preview = inputReport.Preview(InputReport.Route(Map.Steering), Snapshot);
        Window dialog = Dialog("输入诊断 · 先预览，再保存到本机", 700, 525);
        var body = (Canvas)dialog.Content;
        Add(body, Text("下面就是将要保存的全部内容。无需停止底座，也不会发给任何人。", 15, colors.Muted), 24, 70, 650, 34);
        var text = new TextBox
        {
            Text = preview, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, FontSize = 15,
            Background = colors.Recess, Foreground = colors.Ink, BorderBrush = colors.Edge,
            Padding = new Thickness(10), VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        System.Windows.Automation.AutomationProperties.SetName(text, "本地诊断报告预览");
        Add(body, text, 24, 110, 650, 317);
        Add(body, Action("关闭", dialog.Close), 444, 451, 89, 40);
        Add(body, Action("保存报告…", () =>
        {
            if (saveFixture != null) { saveFixture(preview); return; }
            var pick = new SaveFileDialog
            {
                FileName = "Pad2Wheel-输入诊断.txt", Filter = "文本报告 (*.txt)|*.txt",
                AddExtension = true, DefaultExt = ".txt", OverwritePrompt = true
            };
            if (pick.ShowDialog(dialog) != true) return;
            try { InputReport.SavePreview(pick.FileName, preview); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
            {
                MessageBox.Show(dialog, "未能保存。请选择可写的本地文件夹后重试。", "Pad2Wheel"); return;
            }
            MessageBox.Show(dialog, "已保存到你选择的位置，未发送。", "Pad2Wheel");
        }, primary: true), 546, 451, 128, 40);
        return dialog;
    }

    internal Window VerifyInputReportWindow(Action<string> savePreview) => BuildInputReportWindow(savePreview);
}
