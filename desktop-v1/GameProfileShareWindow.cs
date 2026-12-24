using System.IO;
using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Microsoft.Win32;

namespace G7Pro;

internal sealed partial class MainWindow
{
    private bool openingGameProfileShare;
    internal Func<GameProfile,Window> VerifyShareWindow { get; set; }
    private async void OpenGameProfileShare(GameProfile game,string preferredPath=null)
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
            if(preferredPath!=null&&GameConfigLocations.Safe(preferredPath)&&File.Exists(preferredPath))
                files=files.Append(GameProfileShare.Manual(game,preferredPath)).DistinctBy(x=>x.Path,StringComparer.OrdinalIgnoreCase).ToArray();
            ShowOwnedDimmed(GameProfileShareDialog(game,files,privateOnly:true,preferredPath:preferredPath));
        }
        finally { openingGameProfileShare = false; }
    }

    // Fixture delegates only substitute local file pickers; production UI still
    // performs the exact preview, consent and write operations exercised by tests.
    internal Window GameProfileShareDialog(GameProfile game, GameProfileShare.Candidate[] files,
        Func<string> chooseFixture = null, Func<string> saveFixture = null,bool privateOnly=false,string preferredPath=null)
    {
        var dialog=Dialog(privateOnly?"私下导出游戏输入配置":"分享游戏输入配置", 740, privateOnly?610:760);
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
                    DereferenceLinks=false, Filter="输入配置|*.ini;*.cfg;*.json;*.xml;*.txt;*.sii;*.Profiles;*.inputdeviceconfiguration;*.diff;Profiles|所有文件（仍会验证文件名和格式）|*.*" };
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
        Add(body,Text("社区投稿（可选）：仅限已知文本格式；仍可能有设备标识，须人工核对。",12,colors.Muted),24,538,692,24);
        Add(body,Text("发行平台",13,colors.Muted),24,569,90,25);
        var platform = new ComboBox { ItemsSource=new[]{"Steam","Xbox App","Epic","Other"}, SelectedIndex=game.Platform switch {GamePlatform.Steam=>0,GamePlatform.Xbox=>1,GamePlatform.Epic=>2,GamePlatform.Other=>3,_=>-1}, FontSize=13 };
        platform.ToolTip="如已确认游戏平台，则预选该平台；请核对本次真实游玩的版本。";
        AutomationProperties.SetName(platform,"社区发行平台");
        Add(body,platform,116,566,180,30);
        Add(body,Text("游戏版本",13,colors.Muted),320,569,80,25);
        var version = new TextBox { FontSize=13,MaxLength=64 };
        AutomationProperties.SetName(version,"社区游戏版本");
        Add(body,version,410,566,306,30);
        Add(body,Text("不知道版本请填写 unknown；不填写用户名、账号或序列号。",12,colors.Muted),24,602,692,24);
        var played = new CheckBox { Content="我确认已实际游玩成功，愿意公开投稿本配置（待开发者审核）。",Foreground=colors.Ink,FontSize=13 };
        AutomationProperties.SetName(played,"确认真实游戏成功");
        Add(body,played,24,628,692,29);
        Add(body,Text("GitHub 公开附件拖入即上传；先另行核对 ZIP 内容。软件不会自动上传。",12,colors.Muted),24,664,692,24);
        Add(body,Action("取消",dialog.Close),24,706,82,36);

        GameProfileShare.Snapshot snapshot=null;
        var issue=Action("打开 GitHub 投稿页",() =>
        {
            if(privateOnly)return;
            // No query parameters, IDs, file paths, credentials or attachment data leave the app.
            if(MessageBox.Show(dialog,"GitHub 公开附件在拖入网页时即上传。请确认 ZIP 仅含愿意公开的配置，不含个人信息。现在只打开投稿页，不上传。","打开公开投稿页",MessageBoxButton.OKCancel,MessageBoxImage.Warning)!=MessageBoxResult.OK)return;
            string url="https://github.com/jieliyyds/Pad2Wheel/issues/new?title="+Uri.EscapeDataString("[配置投稿] 游戏名称 / 平台")+"&body="+Uri.EscapeDataString("请附上刚才导出的社区投稿 ZIP。\n此配置是玩家自报可用，等待维护者审核，不是官方模板。");
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute=true }); }
            catch(Exception error){note.Text=ConfigError(error);}
        });
        issue.IsEnabled=false;
        Add(body,issue,116,706,200,36);
        GameProfileShare.CommunityMetadata Metadata()=>new(platform.SelectedItem as string,version.Text.Trim(),played.IsChecked==true);
        void Save(bool community)
        {
            if(snapshot==null || consent.IsChecked!=true || privateOnly&&community)return;
            try
            {
                var metadata=community ? Metadata():null;
                if(community)snapshot.CheckCommunity(metadata);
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
                snapshot.Save(dest,metadata);
                issue.IsEnabled=community;
                note.Text=community ? "已保存社区投稿 ZIP；核对无个人信息后，可打开 GitHub 投稿页，手动附上 ZIP。" :
                    "已导出本地诊断 ZIP。请私下交给开发者，游戏原文件没有修改。";
                consent.IsChecked=false;
                if(saveFixture==null)
                    MessageBox.Show(dialog,"已保存：\n"+dest+"\n\n"+(community?"核对 ZIP 后可自行打开 GitHub 投稿页；公开附件拖入即上传。":"仅私下发送给开发者；软件没有联网发送。"),"分享配置已导出",MessageBoxButton.OK,MessageBoxImage.Information);
            }
            catch(Exception error) {note.Text=error is IOException?"无法新建 ZIP（可能已有同名文件）。请另选名称。":ConfigError(error);}
        }
        var save=Action("本地诊断 ZIP…",()=>Save(false),true);
        var communitySave=Action("社区投稿 ZIP…",()=>Save(true),true);
        AutomationProperties.SetName(communitySave,"导出社区投稿 ZIP");
        Add(body,communitySave,532,706,184,36);
        communitySave.IsEnabled=false;
        void RefreshShare()
        {
            save.IsEnabled=snapshot!=null && consent.IsChecked==true;
            communitySave.IsEnabled=false;
            if(!save.IsEnabled||privateOnly)return;
            try{snapshot.CheckCommunity(Metadata());communitySave.IsEnabled=true;}catch(InvalidOperationException){}
        }
        AutomationProperties.SetName(save,"导出游戏输入配置 ZIP");
        save.IsEnabled=false;
        Add(body,save,336,706,186,36);
        consent.Checked+=(_,_)=>RefreshShare();
        consent.Unchecked+=(_,_)=>RefreshShare();
        platform.SelectionChanged+=(_,_)=>RefreshShare();
        version.TextChanged+=(_,_)=>RefreshShare();
        played.Checked+=(_,_)=>RefreshShare();
        played.Unchecked+=(_,_)=>RefreshShare();
        choices.SelectionChanged+=(_,_) =>
        {
            snapshot=null;
            consent.IsChecked=false;
            played.IsChecked=false;
            issue.IsEnabled=false;
            RefreshShare();
            if(choices.SelectedItem is not GameProfileShare.Candidate chosen) {preview.Text="请选择一份输入配置。";return;}
            try
            {
                snapshot=GameProfileShare.Read(game,chosen);
                note.Text=$"{snapshot.Name} · {snapshot.Size:N0} 字节 · {snapshot.Platform}"+(snapshot.CommunityBlock is string block?"\n"+block:"");
                RefreshShare();
                preview.Text=snapshot.Preview;
            }
            catch(Exception error){note.Text=ConfigError(error);preview.Text="未通过验证，不可导出。";}
        };
        if(privateOnly)
        {
            // The public path is exclusively the guided, verified-play batch flow.
            foreach(FrameworkElement child in body.Children)
                if(Canvas.GetTop(child)>=538)child.Visibility=Visibility.Collapsed;
            Add(body,Text("只保存本地 ZIP；请核对内容后私下交给开发者。不会自动发送。",12,colors.Muted),24,540,692,24);
            save.Visibility=Visibility.Visible; Canvas.SetTop(save,565);Canvas.SetLeft(save,530);
            var close=Action("取消",dialog.Close);Add(body,close,24,565,100,36);
            communitySave.IsEnabled=false;issue.IsEnabled=false;
        }
        if(preferredPath!=null)choices.SelectedItem=((IEnumerable<GameProfileShare.Candidate>)choices.ItemsSource)
            .FirstOrDefault(x=>x.Path.Equals(preferredPath,StringComparison.OrdinalIgnoreCase));
        else if(files.Length==1) choices.SelectedIndex=0;
        return dialog;
    }
}
