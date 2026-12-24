using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Microsoft.Win32;

namespace G7Pro;

internal sealed partial class MainWindow
{
    internal Func<GameProfile[],GameProfile,Window> VerifyCommunityDialog {get;set;}
    private void OpenGuidedCommunityShare(GameProfile game)
    {
        var choices=store.Games.ToArray();
        if(verifying&&VerifyCommunityDialog!=null){VerifyCommunityDialog(choices,game).ShowDialog();return;}
        if(verifying&&VerifyShareWindow!=null){OpenGameProfileShare(game);return;}
        ShowOwnedDimmed(GuidedCommunityDialog(choices,game));
    }
    internal Window GuidedCommunityDialog(GameProfile[] games, GameProfile current,
        Func<GameProfile,GameProfileShare.Candidate[]> discoverFixture=null,
        Func<GameProfile,string> pickFixture=null, Func<string> saveFixture=null,
        Action<string> launchFixture=null, Action<SupportAnswer> failureFixture=null)
    {
        var dialog=Dialog("分享已玩通的游戏配置",740,740);
        var body=(Canvas)dialog.Content;
        var host=new StackPanel { Width=692 };
        Add(body,new ScrollViewer{Content=host,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled},24,65,692,650);
        var selected=new List<GameProfile>();
        var good=new List<GameProfileShare.Submission>();
        var failed=new List<GameProfile>();
        int skipped=0,index=0;
        bool closed=false;
        dialog.Closed+=(_,_)=>closed=true;
        TextBlock Label(string value,double size=14) => new() { Text=value,FontSize=size,Foreground=colors.Ink,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,4) };
        Button Button(string name,Action action)
        {
            var b=Action(name,action);b.Height=36;b.Margin=new Thickness(0,3,8,3);
            AutomationProperties.SetName(b,name);return b;
        }
        CheckBox Check(string name,bool initial=false)
        {
            var c=new CheckBox { Content=name,Foreground=colors.Ink,IsChecked=initial,Margin=new Thickness(0,5,0,5) };
            AutomationProperties.SetName(c,name);return c;
        }
        void Launch(string url) { if(launchFixture!=null)launchFixture(url);else Process.Start(new ProcessStartInfo(url){UseShellExecute=true}); }
        void Mail()
        {
            var uri=SupportMailbox.Compose(SupportMailbox.Recipient);
            if(uri!=null)Launch(uri.AbsoluteUri+"&body="+Uri.EscapeDataString("请手动附上刚才核对过的配置 ZIP。"));
        }
        void Failure(GameProfile game,bool preserve=false)
        {
            var answer=new SupportAnswer(SupportCategory.Game,SupportObservation.Unknown,game?.Id,game?.Platform??GamePlatform.Unknown);
            if(!preserve)dialog.Close();
            if(failureFixture!=null)failureFixture(answer);
            else if(preserve)ShowInputReport(answer);
            else Dispatcher.BeginInvoke(new Action(()=>ShowInputReport(answer)));
        }
        void SelectGames()
        {
            host.Children.Clear();
            host.Children.Add(Label("1 / 3　只勾选已经实际玩通的游戏（最多10款）",18));
            var list=new StackPanel();
            var gameChecks=games.GroupBy(g=>g.Id).Select(g=>g.First()).Select(g=>(game:g,check:Check(g.Name,g.Id==current?.Id))).ToArray();
            foreach(var item in gameChecks)list.Children.Add(item.check);
            host.Children.Add(new ScrollViewer{Content=list,Height=410,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
            var error=Label("");host.Children.Add(error);
            host.Children.Add(Button("下一步",()=>{
                selected=gameChecks.Where(x=>x.check.IsChecked==true).Select(x=>x.game).ToList();
                if(selected.Count is <1 or >GameProfileShare.MaxBatchGames){error.Text="请选择 1 至 10 款游戏。";return;}
                CheckGame();
            }));
            host.Children.Add(Button("没玩通？生成诊断并反馈",()=>Failure(current)));
            if(current!=null)host.Children.Add(Button("只导出本款诊断文件（私下）",()=>{dialog.Close();OpenGameProfileShare(current);}));
            host.Children.Add(Button("取消",dialog.Close));
        }
        void CheckGame()
        {
            if(index>=selected.Count){Review();return;}
            host.Children.Clear();
            var game=selected[index];GameProfileShare.Snapshot snapshot=null;
            host.Children.Add(Label($"2 / 3　{index+1}/{selected.Count}　{game.Name}",18));
            var found=Check("游戏已找到并能正常启动");
            var configured=Check("基础配置已完成");
            var played=Check("已在实际游戏里成功游玩");
            var viewed=Check("已核对这份具体配置的预览");
            var platforms=new ComboBox{ItemsSource=new[]{"Steam","Xbox App","Epic","Other"},SelectedIndex=game.Platform switch{GamePlatform.Steam=>0,GamePlatform.Xbox=>1,GamePlatform.Epic=>2,GamePlatform.Other=>3,_=>-1},Height=30};
            AutomationProperties.SetName(platforms,"本次发行平台");
            var version=new TextBox{MaxLength=64,Height=30};
            AutomationProperties.SetName(version,"本次游戏版本");
            var metaRow=new StackPanel{Orientation=Orientation.Horizontal};
            platforms.Width=210;version.Width=210;
            metaRow.Children.Add(Label("平台  "));metaRow.Children.Add(platforms);metaRow.Children.Add(Label("  版本  "));metaRow.Children.Add(version);host.Children.Add(metaRow);
            host.Children.Add(Label("版本未知可明确填 unknown。不要输入用户名或账号。",12));
            foreach(var c in new[]{found,configured,played})host.Children.Add(c);
            var fileList=new ListBox{Height=80,DisplayMemberPath=nameof(GameProfileShare.Candidate.Label),Background=colors.Recess,Foreground=colors.Ink};
            AutomationProperties.SetName(fileList,"具体配置文件");
            host.Children.Add(fileList);
            var preview=new TextBox{Height=125,IsReadOnly=true,TextWrapping=TextWrapping.NoWrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,Background=colors.Recess,Foreground=colors.Ink};
            AutomationProperties.SetName(preview,"本款冻结预览");
            var note=Label("请选择输入配置文件。",12);
            var validation=Label("",13);
            string initialFolder=null;
            host.Children.Add(Button("手动选择配置文件…",()=>{
                string path;
                if(pickFixture!=null)path=pickFixture(game);
                else{var picker=new OpenFileDialog{Title="选择单独的游戏输入配置",CheckFileExists=true,Multiselect=false,DereferenceLinks=false,Filter="输入配置|*.ini;*.cfg;*.json;*.xml;*.txt;*.sii;*.Profiles;*.diff;*.inputdeviceconfiguration;Profiles|所有文件（仍验证）|*.*",InitialDirectory=initialFolder??""};path=picker.ShowDialog(dialog)==true?picker.FileName:null;}
                if(path==null)return;
                try{var item=GameProfileShare.Manual(game,path);var files=(fileList.ItemsSource as IEnumerable<GameProfileShare.Candidate>??[]).ToList();files.Add(item);fileList.ItemsSource=files;fileList.SelectedItem=item;}catch(Exception e){note.Text=ConfigError(e);}
            }));
            host.Children.Add(preview);host.Children.Add(viewed);host.Children.Add(note);host.Children.Add(validation);
            var next=Button("确认这款，继续",()=>{
                if(snapshot==null)return;
                var entry=new GameProfileShare.Submission(snapshot,new(platforms.SelectedItem as string,version.Text.Trim(),played.IsChecked==true),found.IsChecked==true,configured.IsChecked==true,viewed.IsChecked==true);
                try{GameProfileShare.CheckBatch(good.Append(entry).ToArray(),false);good.Add(entry);index++;CheckGame();}catch(Exception e){note.Text=ConfigError(e);}
            });
            next.IsEnabled=false;host.Children.Add(next);
            host.Children.Add(Button("这款未成功，继续",()=>{failed.Add(game);index++;CheckGame();}));
            host.Children.Add(Button("暂不分享这款，继续",()=>{skipped++;index++;CheckGame();}));
            host.Children.Add(Button("反馈这款的问题（保留当前批次）",()=>Failure(game,true)));
            host.Children.Add(Button("取消整批",dialog.Close));
            void Refresh()
            {
                next.IsEnabled=false;
                if(snapshot==null){validation.Text="请先选择可读取的配置文件。";return;}
                if(platforms.SelectedItem==null){validation.Text="请选择实际发行平台。";return;}
                if(string.IsNullOrWhiteSpace(version.Text)){validation.Text="请填写版本；不知道可填 unknown。";return;}
                if(found.IsChecked!=true){validation.Text="请确认已找到游戏并正常启动。";return;}
                if(configured.IsChecked!=true){validation.Text="请确认基础配置已完成。";return;}
                if(played.IsChecked!=true){validation.Text="请确认在真实游戏中成功游玩。";return;}
                if(viewed.IsChecked!=true){validation.Text="请核对具体配置预览后打勾。";return;}
                try{GameProfileShare.CheckBatch(good.Append(new(snapshot,new(platforms.SelectedItem as string,version.Text.Trim(),played.IsChecked==true),found.IsChecked==true,configured.IsChecked==true,viewed.IsChecked==true)).ToArray(),false);next.IsEnabled=true;validation.Text=snapshot.CommunityBlock==null?"可以加入公开或私下分享。":"可加入私下批次，不会加入 GitHub 公开 ZIP。";}
                catch(Exception e){validation.Text=ConfigError(e);}
            }
            foreach(var c in new[]{found,configured,played,viewed}){c.Checked+=(_,_)=>Refresh();c.Unchecked+=(_,_)=>Refresh();}
            platforms.SelectionChanged+=(_,_)=>Refresh();version.TextChanged+=(_,_)=>Refresh();
            fileList.SelectionChanged+=(_,_)=>{
                snapshot=null;viewed.IsChecked=false;preview.Text="";
                if(fileList.SelectedItem is GameProfileShare.Candidate file)
                    try{snapshot=GameProfileShare.Read(game,file);preview.Text=snapshot.Preview;note.Text=snapshot.CommunityBlock??"核对预览，确认后继续。";}
                    catch(Exception e){note.Text=ConfigError(e);}
                Refresh();
            };
            // Real discovery remains scoped to the selected game; tests inject fixtures only.
            async void Discover()
            {
                try{
                    var data=discoverFixture!=null?(discoverFixture(game),Array.Empty<GameConfigLocations.Location>()):
                        await Task.Run(()=> (GameProfileShare.Discover(game),GameConfigLocations.Discover(game)));
                    var files=data.Item1;
                    if(closed || index>=selected.Count || selected[index].Id!=game.Id)return;
                    var candidates=data.Item2.Where(x=>x.Player&&!x.Hint).Take(2).ToArray();
                    if(candidates.Length==1)initialFolder=GameConfigLocations.ExistingFolder(candidates[0].Path);
                    if(fileList.ItemsSource==null){fileList.ItemsSource=files;if(files.Length==1)fileList.SelectedIndex=0;}
                    if(files.Length==0)note.Text=initialFolder==null?"没有自动找到经过格式验证的分享候选；可手动选择输入文件。":"已定位本机输入文件目录，点击手动选择；格式仍需校验。";
                }
                catch(Exception){note.Text="没有自动找到配置，可手动选择。";}
            }
            Refresh();Discover();
        }
        void Review()
        {
            host.Children.Clear();
            var publicEntries=good.Where(x=>x.Snapshot.CommunityBlock==null).ToArray();
            host.Children.Add(Label($"3 / 3　公开 {publicEntries.Length} 款 · 私下可分享 {good.Count} 款 · 未成功 {failed.Count} 款 · 跳过 {skipped} 款",18));
            var summary=new StackPanel();
            foreach(var item in good)summary.Children.Add(Label($"{item.Snapshot.Game} · {item.Metadata.Platform} · {item.Metadata.Version}\n{item.Snapshot.Name} · {item.Snapshot.Size:N0} 字节 · 玩家自报待审核 · "+(item.Snapshot.CommunityBlock==null?"可公开/私下":"仅私下"),13));
            host.Children.Add(new ScrollViewer{Content=summary,Height=200,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
            foreach(var game in failed)host.Children.Add(Button(game.Name+"：生成诊断并反馈（保留批次）",()=>Failure(game,true)));
            var status=Label("尚未导出或提交。");host.Children.Add(status);
            string id=null, publicPath=null, privatePath=null;
            var receipt=new TextBox{Height=29,MaxLength=200};
            AutomationProperties.SetName(receipt,"用户回填的投稿网址");
            var publicConsent=Check("我已核对全部内容，同意 GitHub 公开附件（拖入网页即上传）");
            var github=Button("打开 GitHub 投稿页（手动附 ZIP）",()=>{
                try{string title="[配置投稿] "+id;
                    string text="投稿编号："+id+"\n请手动附上刚才导出的社区 ZIP，并登录后提交。玩家自报可玩，待审核。";
                    Launch("https://github.com/jieliyyds/Pad2Wheel/issues/new?title="+Uri.EscapeDataString(title)+"&body="+Uri.EscapeDataString(text));
                    status.Text="已打开提交页。登录、手动附公开 ZIP，再点提交：\n"+publicPath;
                }catch(Exception e){status.Text=ConfigError(e);}
            });github.IsEnabled=false;
            var mail=Button("没有 GitHub？打开私下邮件草稿",()=>{
                try{Mail();status.Text="请手动附上以下 ZIP 再发送（软件不会自动发送）：\n"+(privatePath??publicPath);}
                catch(Exception){status.Text="未打开邮件应用，请复制邮箱 "+SupportMailbox.Recipient+"，自行添加以下 ZIP：\n"+(privatePath??publicPath);}
            });mail.IsEnabled=false;
            void SavePrivate()
            {
                try {
                    string path;
                    if(saveFixture!=null)path=saveFixture();
                    else {var picker=new SaveFileDialog{Title="保存私下配置包（勿公开）",Filter="ZIP|*.zip",DefaultExt=".zip",AddExtension=true,FileName="Pad2Wheel-Private-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+".zip"};path=picker.ShowDialog(dialog)==true?picker.FileName:null;}
                    if(path==null)return;
                    GameProfileShare.SaveBatch(path,good.ToArray(),false);privatePath=path;mail.IsEnabled=true;status.Text="私下 ZIP 已保存；不能公开上传。请手动附文件：\n"+path;
                }catch(Exception e){status.Text=ConfigError(e);}
            }
            var save=Button("保存公开投稿 ZIP",()=>{
                try{string path;
                    if(saveFixture!=null)path=saveFixture();
                    else{var picker=new SaveFileDialog{Title="保存社区配置投稿包",Filter="ZIP|*.zip",DefaultExt=".zip",AddExtension=true,OverwritePrompt=true,FileName="Pad2Wheel-Community-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+".zip"};path=picker.ShowDialog(dialog)==true?picker.FileName:null;}
                    if(path==null)return;
                    id=GameProfileShare.SaveBatch(path,publicEntries);publicPath=path;status.Text="公开 ZIP 已保存，尚未提交。请在网页或邮件手动附此文件：\n"+path;mail.IsEnabled=true;github.IsEnabled=publicConsent.IsChecked==true;
                }catch(Exception e){status.Text=ConfigError(e);}
            });save.IsEnabled=publicEntries.Length>0;host.Children.Add(save);
            host.Children.Add(Label("公开 ZIP 仅包含支持公开投稿的配置；私下 ZIP 包含全部已确认配置（可能含设备及个人标识）。",12));
            var privateConsent=Check("我已核对全部内容，同意私下分享（可能含设备及个人标识）");
            var privateSave=Button("保存全部已确认的私下 ZIP",SavePrivate);privateSave.IsEnabled=false;
            privateConsent.Checked+=(_,_)=>privateSave.IsEnabled=good.Count>0;
            privateConsent.Unchecked+=(_,_)=>privateSave.IsEnabled=false;
            host.Children.Add(privateConsent);host.Children.Add(privateSave);
            void Folder(string path){if(path==null){status.Text="请先保存对应 ZIP。";return;}try{Process.Start(new ProcessStartInfo(Path.GetDirectoryName(path)){UseShellExecute=true});}catch(Exception){status.Text="无法打开文件夹，文件位于：\n"+path;}}
            host.Children.Add(Button("打开公开 ZIP 所在文件夹",()=>Folder(publicPath)));
            host.Children.Add(Button("打开私下 ZIP 所在文件夹",()=>Folder(privatePath)));
            host.Children.Add(Button("复制支持邮箱",()=>{try{Clipboard.SetText(SupportMailbox.Recipient);status.Text="邮箱已复制："+SupportMailbox.Recipient;}catch(Exception){status.Text="复制失败，请手动使用："+SupportMailbox.Recipient;}}));
            host.Children.Add(publicConsent);host.Children.Add(github);host.Children.Add(mail);
            host.Children.Add(Button("复制公开投稿链接",()=>{if(id==null||publicConsent.IsChecked!=true){status.Text="请先保存公开 ZIP 并确认公开。";return;}try{Clipboard.SetText("https://github.com/jieliyyds/Pad2Wheel/issues/new?title="+Uri.EscapeDataString("[配置投稿] "+id)+"&body="+Uri.EscapeDataString("投稿编号："+id+"\n请手动附公开 ZIP，玩家自报可玩、待审核。"));status.Text="投稿链接已复制；请附公开 ZIP：\n"+publicPath;}catch(Exception){status.Text="复制失败，请使用本页打开 GitHub。";}}));
            host.Children.Add(Label("提交后可粘贴公开 Issue 网址，核对 GitHub 是否收到。",12));host.Children.Add(receipt);
            var record=Button("核对公开 Issue（可选）",async ()=>{
                if(id==null || !Uri.TryCreate(receipt.Text.Trim(),UriKind.Absolute,out var uri) || uri.Scheme!="https" || uri.Host!="github.com" ||
                    !System.Text.RegularExpressions.Regex.IsMatch(uri.AbsolutePath,@"^/jieliyyds/Pad2Wheel/issues/[1-9][0-9]*$",System.Text.RegularExpressions.RegexOptions.IgnoreCase) ||
                    !string.IsNullOrEmpty(uri.UserInfo) || !uri.IsDefaultPort || !string.IsNullOrEmpty(uri.Query)) {status.Text="请输入本项目的真实 Issue 网址。";return;}
                if(launchFixture!=null){status.Text="测试不访问网络；未验证。";return;}
                status.Text="核对 GitHub 公共 Issue 中…";
                try
                {
                    string number=uri.AbsolutePath.Split('/').Last();
                    using var client=new HttpClient{Timeout=TimeSpan.FromSeconds(8)};
                    client.DefaultRequestHeaders.UserAgent.ParseAdd("Pad2Wheel/1.3");
                    using var response=await client.GetAsync("https://api.github.com/repos/jieliyyds/Pad2Wheel/issues/"+number);
                    if(closed)return;
                    if(!response.IsSuccessStatusCode){status.Text="未能核对公开 Issue；可能尚未提交或网络不可用。";return;}
                    using var json=JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                    var root=json.RootElement;
                    if(root.TryGetProperty("pull_request",out _) || !root.TryGetProperty("title",out var heading) || heading.GetString()!="[配置投稿] "+id)
                        {status.Text="Issue 已存在，但投稿编号不一致，不能确认本批。";return;}
                    string issueBody=root.TryGetProperty("body",out var issueText)?issueText.GetString()??"":"";
                    bool attachment=issueBody.Contains("https://github.com/user-attachments/files/",StringComparison.OrdinalIgnoreCase) && issueBody.Contains(".zip",StringComparison.OrdinalIgnoreCase);
                    status.Text=attachment?"已确认公开 Issue 编号匹配，正文有 ZIP 附件链接；文件内容仍待维护者核验。":"已确认公开 Issue 编号匹配；未检测到 ZIP 附件链接，请核对。";
                }
                catch(Exception){if(!closed)status.Text="网络核对失败；仍可在浏览器查看 Issue。";}

            });host.Children.Add(record);
            publicConsent.Checked+=(_,_)=>github.IsEnabled=id!=null;publicConsent.Unchecked+=(_,_)=>github.IsEnabled=false;
            host.Children.Add(Button("关闭",dialog.Close));
        }
        SelectGames();return dialog;
    }
}
