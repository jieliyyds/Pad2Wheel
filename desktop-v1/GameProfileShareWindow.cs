using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Microsoft.Win32;

namespace G7Pro;

internal sealed partial class MainWindow
{
    private bool openingGameProfileShare;
    internal Func<GameProfile,Window> VerifyShareWindow { get; set; }
    private async void OpenGameProfileShare(GameProfile game)
    {
        if(verifying && VerifyShareWindow!=null) { VerifyShareWindow(game).ShowDialog(); return; }
        if (openingGameProfileShare) return;
        openingGameProfileShare = true;
        try
        {
            GameProfileShare.Candidate[] files;
            try { files = await Task.Run(() => GameProfileShare.Discover(game)); }
            catch (Exception) { files = []; }
            if (closing) return;
            ShowOwnedDimmed(GameProfileShareDialog(game, files));
        }
        finally { openingGameProfileShare = false; }
    }

    // Fixture delegates only substitute local file pickers; production UI still
    // performs the exact preview, consent and write operations exercised by tests.
    internal Window GameProfileShareDialog(GameProfile game, GameProfileShare.Candidate[] files,
        Func<string> chooseFixture = null, Func<string> saveFixture = null)
    {
        var dialog=Dialog("分享游戏输入配置", 740, 620);
        var body=(Canvas)dialog.Content;
        Add(body,Text(game.Name+" · 先在游戏内完成绑定并保存，完全退出游戏后再导出。",15,strong:true),24,65,692,34);
        Add(body,Text(GameProfileShare.Guidance(game),13,colors.Muted),24,102,692,53);
        var choices=new ListBox { ItemsSource=files.ToList(), DisplayMemberPath=nameof(GameProfileShare.Candidate.Label),
            Background=colors.Recess, Foreground=colors.Ink, BorderBrush=colors.Edge, FontSize=13 };
        AutomationProperties.SetName(choices,"输入配置候选");
        ScrollViewer.SetHorizontalScrollBarVisibility(choices,ScrollBarVisibility.Auto);
        Add(body,choices,24,163,692,100);
        var preview=new TextBox { Text="请选择一份输入配置。", IsReadOnly=true, TextWrapping=TextWrapping.NoWrap,
            VerticalScrollBarVisibility=ScrollBarVisibility.Auto, HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,
            Background=colors.Recess, Foreground=colors.Ink, BorderBrush=colors.Edge, FontSize=12 };
        AutomationProperties.SetName(preview,"导出内容预览");
        var note=Text(files.Length==0 ? "没有自动找到文件，可手动选择。如果是未知二进制格式，请先反馈游戏名称。" :
            "选中后预览，导出的内容就是预览时读取的这份文件。",13,colors.Muted);
        Add(body,note,24,273,530,50);
        Add(body,Action("手动选择…",() =>
        {
            string file;
            if(chooseFixture!=null) file=chooseFixture();
            else
            {
                var picker=new OpenFileDialog { Title="只选择游戏的输入配置文件", CheckFileExists=true, Multiselect=false,
                    DereferenceLinks=false, Filter="输入配置|*.ini;*.cfg;*.json;*.xml;*.txt;*.sii;*.Profiles;*.inputdeviceconfiguration;Profiles|所有文件（仍会验证文件名和格式）|*.*" };
                file=picker.ShowDialog(dialog)==true ? picker.FileName : null;
            }
            if(file==null)return;
            try
            {
                var item=GameProfileShare.Manual(game,file);
                var list=((IEnumerable<GameProfileShare.Candidate>)choices.ItemsSource).ToList();
                var existing=list.FirstOrDefault(c=>c.Path.Equals(file,StringComparison.OrdinalIgnoreCase));
                if(existing==null){list.Add(item);choices.ItemsSource=list;existing=item;}
                choices.SelectedItem=existing;
            }
            catch(Exception error){note.Text=ConfigError(error);}
        }), 562,273,154,35);
        Add(body,preview,24,325,692,167);
        var consent=new CheckBox { Content="我已核对选中文件，愿意分享该输入配置（含可能存在的设备标识）。",
            Foreground=colors.Ink, FontSize=13 };
        AutomationProperties.SetName(consent,"确认分享选择的输入配置");
        Add(body,consent,24,505,692,30);
        Add(body,Text("仅生成本地 ZIP，不联网发送，也不会更改游戏原文件。",12,colors.Muted),24,538,692,24);
        Add(body,Action("取消",dialog.Close),470,572,100,36);

        GameProfileShare.Snapshot snapshot=null;
        var save=Action("导出 ZIP…",() =>
        {
            if(snapshot==null || consent.IsChecked!=true)return;
            try
            {
                string dest;
                if(saveFixture!=null)dest=saveFixture();
                else
                {
                    var picker=new SaveFileDialog { Title="保存游戏输入配置分享包", Filter="ZIP 压缩包|*.zip",
                        FileName="Pad2Wheel-"+snapshot.GameId+"-input-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+".zip", AddExtension=true,
                        DefaultExt=".zip", OverwritePrompt=true };
                    dest=picker.ShowDialog(dialog)==true?picker.FileName:null;
                }
                if(dest==null)return;
                snapshot.Save(dest);
                note.Text="已导出 ZIP。请把这个 ZIP 发给开发者，游戏原文件没有修改。";
                consent.IsChecked=false;
                if(saveFixture==null)
                    MessageBox.Show(dialog,"已保存：\n"+dest+"\n\n直接发送 ZIP 即可。本软件没有联网发送。","分享配置已导出",MessageBoxButton.OK,MessageBoxImage.Information);
            }
            catch(Exception error) {note.Text=error is IOException?"无法新建 ZIP（可能已有同名文件）。请另选名称。":ConfigError(error);}
        },true);
        AutomationProperties.SetName(save,"导出游戏输入配置 ZIP");
        save.IsEnabled=false;
        Add(body,save,580,572,136,36);
        consent.Checked+=(_,_)=>save.IsEnabled=snapshot!=null;
        consent.Unchecked+=(_,_)=>save.IsEnabled=false;
        choices.SelectionChanged+=(_,_) =>
        {
            snapshot=null;
            consent.IsChecked=false;
            save.IsEnabled=false;
            if(choices.SelectedItem is not GameProfileShare.Candidate chosen) {preview.Text="请选择一份输入配置。";return;}
            try
            {
                snapshot=GameProfileShare.Read(game,chosen);
                note.Text=$"{snapshot.Name} · {snapshot.Size:N0} 字节 · {snapshot.Platform}";
                preview.Text=snapshot.Preview;
            }
            catch(Exception error){note.Text=ConfigError(error);preview.Text="未通过验证，不可导出。";}
        };
        if(files.Length==1) choices.SelectedIndex=0;
        return dialog;
    }
}
