using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace G7Pro;

internal sealed partial class MainWindow
{
    private System.Threading.Tasks.Task<string[]> activeInputScan;
    private string[] latestInputEvidence = [];
    private void ShowInputReport()
    {
        // Only one native scan per app at any time. A timed-out UI can be
        // reopened while a blocked native call is still outstanding.
        if(activeInputScan==null || activeInputScan.IsCompleted) {
            System.Threading.Volatile.Write(ref latestInputEvidence,[]);
            activeInputScan=System.Threading.Tasks.Task.Run(()=>{
                try {return InputDiagnosticInventory.Capture(e=>System.Threading.Volatile.Write(ref latestInputEvidence,e));}
                catch {return System.Threading.Volatile.Read(ref latestInputEvidence)
                    .Append("实时检测未完成；以上为已得到的独立检测结果。").ToArray();}
            });
        }
        var scan=activeInputScan;
        var elapsed=System.Diagnostics.Stopwatch.StartNew();
        var timer=new System.Windows.Threading.DispatcherTimer {Interval=TimeSpan.FromMilliseconds(100)};
        TextBox reportText=null;
        Button saveButton=null;
        Window dialog=BuildInputReportWindow(liveEvidence:["正在读取设备和驱动能力，请稍候。最多等待 10 秒；如超时可保存已完成部分。"],
            collecting:(text,save)=>{reportText=text;saveButton=save;});
        timer.Tick+=(_,_)=>{
            if(!scan.IsCompleted && elapsed.Elapsed < TimeSpan.FromSeconds(10))return;
            timer.Stop();
            string[] evidence;
            if(scan.IsCompletedSuccessfully)evidence=scan.Result;
            else evidence=System.Threading.Volatile.Read(ref latestInputEvidence).Append(
                "本次实时检测尚未全部结束（超时或读取失败）；上列为已经完成的部分。同一后台扫描仍在进行时不会重复启动。").ToArray();
            reportText.Text=inputReport.Preview(InputReport.Route(Map.Steering),Snapshot,evidence);
            saveButton.IsEnabled=true;
        };
        dialog.Closed+=(_,_)=>timer.Stop();
        timer.Start();
        dialog.ShowDialog();
    }

    private Window BuildInputReportWindow(Action<string> saveFixture = null, string[] liveEvidence = null,
        Action<TextBox,Button> collecting = null)
    {
        string preview = inputReport.Preview(InputReport.Route(Map.Steering), Snapshot, liveEvidence);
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
        var save=Action("保存报告…", () =>
        {
            string displayed=text.Text;
            if (saveFixture != null) { saveFixture(displayed); return; }
            var pick = new SaveFileDialog
            {
                FileName = "Pad2Wheel-输入诊断.txt", Filter = "文本报告 (*.txt)|*.txt",
                AddExtension = true, DefaultExt = ".txt", OverwritePrompt = true
            };
            if (pick.ShowDialog(dialog) != true) return;
            try { InputReport.SavePreview(pick.FileName, displayed); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
            {
                MessageBox.Show(dialog, "未能保存。请选择可写的本地文件夹后重试。", "Pad2Wheel"); return;
            }
            MessageBox.Show(dialog, "已保存到你选择的位置，未发送。", "Pad2Wheel");
        }, primary: true);
        Add(body,save, 546, 451, 128, 40);
        if(collecting!=null){save.IsEnabled=false;collecting(text,save);}
        return dialog;
    }

    internal Window VerifyInputReportWindow(Action<string> savePreview, string[] liveEvidence = null) => BuildInputReportWindow(savePreview,liveEvidence);
}
