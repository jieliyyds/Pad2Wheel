using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Microsoft.Win32;

namespace G7Pro;

internal sealed partial class MainWindow
{
    private string diagnosticsGameId;
    private System.Threading.Tasks.Task<string[]> activeInputScan;
    private string[] latestInputEvidence = [];
    private (GameProfile Game, bool Saved, string Source) DiagnosticTarget()
    {
        var current=store.Games.FirstOrDefault(g=>g.Id==diagnosticsGameId);
        if(current!=null) return (current,store.HasSavedGame(current.Id),"本次在配置页选择");
        if(!store.Settings.AutoSwitch && store.HasSavedGame(selected))
            return (store.Games.FirstOrDefault(g=>g.Id==selected),true,"已保存手动路由（不表示正在玩）");
        return (null,false,"本次未选择，不用默认游戏代替");
    }
    private void ShowInputReport()=>ShowInputReport(null);
    private void ShowInputReport(SupportAnswer initial)
    {
        SupportAnswer answer=initial;
        bool revise;
        do
        {
            SupportAnswer picked=null;
            BuildSupportSurveyWindow(a=>picked=a,answer).ShowDialog();
            if(picked==null)return;
            answer=picked;
            var activeEvidence=RequestActiveDiagnostic(answer);
            revise=ShowInputReportPreview(answer,activeEvidence);
        }while(revise);
    }

    private bool ShowInputReportPreview(SupportAnswer answer,string[] activeEvidence)
    {
        // Only one native scan per app. A reopened dialog can reuse an ongoing inventory,
        // but its game selection is captured afresh and never inherited from a timed-out request.
        if(activeInputScan==null || activeInputScan.IsCompleted) {
            System.Threading.Volatile.Write(ref latestInputEvidence,[]);
            activeInputScan=System.Threading.Tasks.Task.Run(()=>{
                try {return InputDiagnosticInventory.Capture(e=>System.Threading.Volatile.Write(ref latestInputEvidence,e));}
                catch {return System.Threading.Volatile.Read(ref latestInputEvidence)
                    .Append("实时检测未完成；以上为已得到的独立检测结果。").ToArray();}
            });
        }
        var target=DiagnosticTarget();
        var feedbackGame=answer?.GameId!=null && answer.Platform!=GamePlatform.Unknown && store.HasSavedGame(answer.GameId)
            ?store.Games.FirstOrDefault(g=>g.Id==answer.GameId && g.Platform==answer.Platform):null;
        var version=System.Threading.Tasks.Task.Run(()=>(Selected:SupportDiagnostics.VersionText(target.Saved?target.Game:null),
            Feedback:SupportDiagnostics.VersionText(feedbackGame),
            Forza:ForzaSupportProfile.Capture(answer,feedbackGame)));
        var scan=activeInputScan;
        var elapsed=Stopwatch.StartNew();
        var timer=new System.Windows.Threading.DispatcherTimer {Interval=TimeSpan.FromMilliseconds(100)};
        TextBox reportText=null;
        Button saveButton=null;
        bool revise=false;
        Window dialog=BuildInputReportWindow(answer:answer,revise:()=>revise=true,liveEvidence:["正在读取设备和驱动能力，请稍候。最多等待 10 秒；如超时可保存已完成部分。"],
            collecting:(text,save)=>{reportText=text;saveButton=save;});
        timer.Tick+=(_,_)=>{
            if((!scan.IsCompleted || !version.IsCompleted) && elapsed.Elapsed < TimeSpan.FromSeconds(10))return;
            timer.Stop();
            string[] evidence;
            if(scan.IsCompletedSuccessfully)evidence=scan.Result;
            else evidence=System.Threading.Volatile.Read(ref latestInputEvidence).Append(
                "本次实时检测尚未全部结束（超时或读取失败）；上列为已经完成的部分。同一后台扫描仍在进行时不会重复启动。").ToArray();
            reportText.Text=RenderInputReport(target,version.IsCompletedSuccessfully?version.Result.Selected:null,[..(activeEvidence??[]),..(version.IsCompletedSuccessfully?version.Result.Forza:answer?.ShareForzaStructure==true?new[]{"Forza 安装资源结构：读取超时或失败；未导出文件。"}:Array.Empty<string>()),..evidence],answer,
                version.IsCompletedSuccessfully?version.Result.Feedback:null);
            saveButton.IsEnabled=true;
        };
        dialog.Closed+=(_,_)=>timer.Stop();
        timer.Start();
        dialog.ShowDialog();
        return revise;
    }

    private string RenderInputReport((GameProfile Game,bool Saved,string Source) target,string version,string[] evidence,SupportAnswer answer=null,string feedbackVersion=null)
    {
        var enabled=store.Games.Count(g=>g.Allowed);
        var context=SupportDiagnostics.Context(target.Game,target.Saved,store.Settings.AutoSwitch,target.Source,version);
        var feedback=SupportSurvey.Normalize(answer);
        string[] feedbackEvidence=feedback?.GameId!=null?["反馈所指游戏的文件版本（仅查已保存的同平台游戏路径）："+
            (feedbackVersion??"未知（未读取或超时）")]:[];
        return inputReport.Preview(InputReport.Route(Map.Steering),Snapshot,[..feedbackEvidence,..context,$"前台白名单：{enabled}/{store.Games.Count} 条允许输出（含内置规则，不代表已安装这些游戏）。",inputReport.ConfigStatus(),"",..(evidence??[])],answer);
    }

    private Window BuildInputReportWindow(Action<string> saveFixture = null, string[] liveEvidence = null,
        Action<TextBox,Button> collecting = null, Action<Uri> launchFixture = null, string fixtureAddress = null, Func<bool> saveConsentFixture = null,SupportAnswer answer=null,Action revise=null)
    {
        string preview=RenderInputReport(DiagnosticTarget(),null,liveEvidence,answer);
        Window dialog = Dialog("输入诊断 · 查看与反馈", 700, 630);
        var body = (Canvas)dialog.Content;
        var compose=SupportMailbox.Compose(verifying && launchFixture!=null ? fixtureAddress : SupportMailbox.Recipient);
        var topic=answer==null?null:SupportSurvey.Find(answer.Category);
        Add(body, Text(topic==null?"检查结果只留在本机。请先看一遍，分享由你决定。":
            "已选："+topic.Label+" · 检查下方内容后再决定是否反馈。",15, colors.Muted),24,70,650,34);
        var text = new TextBox
        {
            Text = preview, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, FontSize = 15,
            Background = colors.Recess, Foreground = colors.Ink, BorderBrush = colors.Edge,
            Padding = new Thickness(10), VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        System.Windows.Automation.AutomationProperties.SetName(text, "本地诊断报告预览");
        Add(body, text, 24, 110, 650, 303);
        var note=Text(compose==null?"可保存本地报告；此构建未启用邮件反馈。":
            "写邮件会先保存报告。请在邮件里附上这份 .txt，再由你点发送。",14,colors.Muted);
        Add(body,note,24,419,650,58);
        var filePath=Text("尚未保存报告",12,colors.Muted);
        Add(body,filePath,24,480,650,55);
        string savedPath=null;
        bool savedHere=false;
        var folder=Action("打开报告文件夹",()=>{
            if(savedPath==null)return;
            try{Process.Start(new ProcessStartInfo(Path.GetDirectoryName(savedPath)){UseShellExecute=true});}
            catch(Exception){note.Text="无法打开文件夹，请复制或记下下方完整位置。";}
        });
        folder.IsEnabled=false;
        Add(body,folder,24,540,143,35);
        var recipient=compose==null?null:compose.OriginalString.Split('?')[0][7..];
        var copy=Action("复制支持邮箱",()=>{
            if(recipient==null)return;
            try{Clipboard.SetText(recipient);note.Text="支持邮箱已复制："+recipient+"。可发送邮件时手动附报告。";}
            catch(Exception){note.Text="复制失败，请手动使用："+recipient;}
        });
        copy.IsEnabled=recipient!=null;
        Add(body,copy,184,540,132,35);
        var copyPath=Action("复制附件路径",()=>{
            if(savedPath==null)return;
            try{Clipboard.SetText(savedPath);note.Text="附件路径已复制。";}
            catch(Exception){note.Text="复制失败，请手动记下报告位置。";}
        });
        copyPath.IsEnabled=false;
        Add(body,copyPath,334,540,132,35);
        bool Save()
        {
            string displayed=text.Text;
            if(saveFixture!=null){if(saveConsentFixture?.Invoke()==false)return false;saveFixture(displayed);savedHere=true;return true;}
            var pick=new SaveFileDialog {FileName="Pad2Wheel-输入诊断.txt",Filter="文本报告 (*.txt)|*.txt",
                AddExtension=true,DefaultExt=".txt",OverwritePrompt=true};
            if(pick.ShowDialog(dialog)!=true)return false;
            try {InputReport.SavePreview(pick.FileName,displayed);savedPath=pick.FileName;filePath.Text="报告位置："+savedPath;filePath.ToolTip=savedPath;folder.IsEnabled=true;copyPath.IsEnabled=true;savedHere=true;return true;}
            catch(Exception error) when(error is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException)
            { note.Text="保存失败。请选择可写的本地文件夹重试；没有发送。";return false; }
        }
        var save=Action("保存报告…",()=>{
            if(Save()) note.Text=compose==null?"已保存到你选择的位置，未发送。":"已保存。要反馈，请点「写邮件」并自行添加刚保存的 .txt。";
        },primary:compose==null);
        Add(body,Action("关闭",dialog.Close),24,582,86,40);
        if(revise!=null)Add(body,Action("返回修改选择",()=>{revise();dialog.Close();}),122,582,142,40);
        Add(body,save,388,582,120,40);
        var email=Action("写邮件…",()=>{
            if(compose==null || !save.IsEnabled || (!savedHere && !Save()))return;
            try
            {
                if(launchFixture!=null)launchFixture(compose);
                else Process.Start(new ProcessStartInfo(compose.AbsoluteUri){UseShellExecute=true});
                note.Text=$"请在邮件里添加刚保存的 .txt，然后手动发送。未打开？可自行写给 {compose.OriginalString.Split('?')[0][7..]}。";
            }
            catch(Exception e) when(e is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException or System.Security.SecurityException)
            { note.Text=$"未能打开邮件应用，报告仍在本机。可自行发给 {compose.OriginalString.Split('?')[0][7..]} 并附上 .txt。"; }
        },primary:compose!=null);
        if(compose==null) email.IsEnabled=false;
        else email.SetBinding(UIElement.IsEnabledProperty,new Binding(nameof(UIElement.IsEnabled)){Source=save,Mode=BindingMode.OneWay});
        Add(body,email,523,582,151,40);
        if(collecting!=null){save.IsEnabled=false;collecting(text,save);}
        return dialog;
    }

    internal Window VerifyInputReportWindow(Action<string> savePreview, string[] liveEvidence = null,
        Action<Uri> launchFixture=null, string fixtureAddress=null,Func<bool> saveConsentFixture=null,SupportAnswer answer=null,Action revise=null) =>
        BuildInputReportWindow(savePreview,liveEvidence,launchFixture:launchFixture,fixtureAddress:fixtureAddress,saveConsentFixture:saveConsentFixture,answer:answer,revise:revise);
}
