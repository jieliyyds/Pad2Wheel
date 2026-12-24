using System.IO;
using System.IO.Compression;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace G7Pro;

internal static partial class Verification
{
    internal static int VerifyGameProfileShareUi(string folder)
    {
        Directory.CreateDirectory(folder);
        string result=Path.Combine(folder,"game-profile-share.txt");
        string scratch=Path.Combine(folder,"game-share-"+Guid.NewGuid().ToString("N"));
        MainWindow window=null;
        try
        {
            Application.Current.ShutdownMode=ShutdownMode.OnExplicitShutdown;
            GameShareChecks.Run(Path.Combine(scratch,"rules"),Require);
            Directory.CreateDirectory(scratch);
            var store=new Profiles(Path.Combine(scratch,"app"));
            window=new MainWindow(store,forVerification:true);
            string fixture=Path.Combine(scratch,"controls.ini"), exported=Path.Combine(scratch,"share.zip");
            File.WriteAllText(fixture,"[STEER]\nAXIS=0");
            Exception uiError=null; bool completed=false;
            window.VerifyShareWindow=game=>
            {
                Require(game.Id=="ac","share entry uses selected game");
                var dialog=window.GameProfileShareDialog(game,[],()=>fixture,()=>exported);
                dialog.Loaded+=(_,_) =>
                {
                    try
                    {
                        var canvas=(Canvas)dialog.Content;
                        var preview=canvas.Children.OfType<TextBox>().Single(b=>AutomationProperties.GetName(b)=="导出内容预览");
                        var consent=canvas.Children.OfType<CheckBox>().Single(b=>AutomationProperties.GetName(b)=="确认分享选择的输入配置");
                        var save=canvas.Children.OfType<Button>().Single(b=>AutomationProperties.GetName(b)=="导出游戏输入配置 ZIP");
                        Require(!save.IsEnabled && !File.Exists(exported),"no export until preview");
                        var manual=canvas.Children.OfType<Button>().Single(b=>Equals(b.Content,"手动选择…"));
                        manual.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Require(preview.Text.Contains("AXIS=0") && !save.IsEnabled,"manual pick previews and does not enable save");
                        consent.IsChecked=true;
                        Require(save.IsEnabled,"consent enables local export");
                        var community=canvas.Children.OfType<Button>().Single(b=>AutomationProperties.GetName(b)=="导出社区投稿 ZIP");
                        var platform=canvas.Children.OfType<ComboBox>().Single(b=>AutomationProperties.GetName(b)=="社区发行平台");
                        var version=canvas.Children.OfType<TextBox>().Single(b=>AutomationProperties.GetName(b)=="社区游戏版本");
                        var played=canvas.Children.OfType<CheckBox>().Single(b=>AutomationProperties.GetName(b)=="确认真实游戏成功");
                        Require(!community.IsEnabled,"local consent is not community consent");
                        platform.SelectedIndex=0;
                        version.Text="unknown";
                        Require(!community.IsEnabled,"community requires real play confirmation");
                        played.IsChecked=true;
                        Require(community.IsEnabled,"community requires explicit platform version and play confirmation");
                        File.WriteAllText(fixture,"[STEER]\nAXIS=4");
                        community.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        using(var zip=ZipFile.OpenRead(exported))
                        using(var reader=new StreamReader(zip.GetEntry("input/controls.ini").Open()))
                            Require(reader.ReadToEnd().Contains("AXIS=0"),"actual save click exports same frozen preview");
                        using(var zip=ZipFile.OpenRead(exported))
                        using(var reader=new StreamReader(zip.GetEntry("说明.txt").Open()))
                        {
                            string manifest=reader.ReadToEnd();
                            Require(manifest.Contains("Steam") && manifest.Contains("unknown") && manifest.Contains("待维护者审核"),"community metadata is explicit, self-reported");
                        }
                        Require(!save.IsEnabled && File.ReadAllText(fixture).Contains("AXIS=4"),"export leaves source unchanged and consent resets");
                        completed=true;
                    }
                    catch(Exception error){uiError=error;}
                    finally{dialog.Close();}
                };
                return dialog;
            };

            static IEnumerable<DependencyObject> Walk(DependencyObject root)
            {
                yield return root;
                foreach(var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
                    foreach(var desc in Walk(child))yield return desc;
            }
            var acePage=window.VerifyPage("acevo",new Telemetry("未启动"));
            var aceText=string.Join(" ",Walk(acePage).OfType<TextBlock>().Select(t=>t.Text));
            Require(aceText.Contains("保留原生按键") && aceText.Contains("优先只绑定 vJoy X 转向") &&
                aceText.Contains("混合控制未实测") && aceText.Contains("不写游戏文件"),
                "ACE EVO actual page retains Xbox controls and explicitly marks unverified mixed input");
            Require(!Walk(acePage).OfType<Button>().Any(b=>AutomationProperties.GetAutomationId(b)=="write-game-profile") &&
                Walk(acePage).OfType<Button>().Any(b=>AutomationProperties.GetAutomationId(b)=="share-game-profile"),
                "ACE EVO can share, but cannot write unverified binary configuration");
            var confirmedShare=window.GameProfileShareDialog(store.Games.Single(g=>g.Id=="ac") with {Platform=GamePlatform.Steam},[],()=>fixture,()=>exported);
            var confirmedBody=(Canvas)confirmedShare.Content;
            Require(confirmedBody.Children.OfType<ComboBox>().Single(x=>AutomationProperties.GetName(x)=="社区发行平台").SelectedItem as string=="Steam" &&
                !confirmedBody.Children.OfType<Button>().Single(x=>AutomationProperties.GetName(x)=="导出社区投稿 ZIP").IsEnabled,
                "known platform is suggested but does not imply public consent or actual play");
            confirmedShare.Close();

            // Actual game-page button and dialog, inject only read-only fixture paths.
            var player=new GameConfigLocations.Location(fixture,"玩家输入配置","INI","测试");
            var resource=new GameConfigLocations.Location(scratch,"安装原生资源目录（只读）","XML","测试");
            for(int scenario=0;scenario<3;scenario++)
            {
                int current=scenario;
                store.Save(store.Settings with {Light=scenario==2});
                window.VerifyLocationData=game=>current switch
                {
                    0=>([resource,player],[]),
                    1=>([player,player with {Path=Path.Combine(scratch,"another.ini")}],[]),
                    _=>([],[])
                };
                string opened=null; bool locationDone=false;
                window.VerifyLocationOpenFolder=dir=>opened=dir;
                window.VerifyLocationOpened=dlg=>dlg.Loaded+=(_,_)=>{
                    try
                    {
                        var box=(Canvas)dlg.Content;
                        var list=box.Children.OfType<ListBox>().Single(b=>AutomationProperties.GetAutomationId(b)=="config-location-results");
                        var open=box.Children.OfType<Button>().Single(b=>AutomationProperties.GetAutomationId(b)=="config-location-open");
                        var copy=box.Children.OfType<Button>().Single(b=>AutomationProperties.GetAutomationId(b)=="config-location-copy");
                        if(current==0)
                        {
                            Require(Equals(list.SelectedItem,player)&&open.IsEnabled&&copy.IsEnabled,"single player location is selected, not install");
                            open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                            Require(opened==scratch,"actual open click uses verified local folder");
                        }
                        else if(current==1)
                            Require(list.SelectedItem==null&&!open.IsEnabled&&!copy.IsEnabled,"multiple player files require selection");
                        else
                        {
                            list.ApplyTemplate();
                            Require(!list.IsEnabled&&list.Items.Count==0&&!open.IsEnabled&&!copy.IsEnabled&&
                                ((Border)list.Template.FindName("Shape",list)).Background.ToString()==new Colorset(store.Settings).Recess.ToString(),
                                "empty locator inherits light candidate surface and disables actions");
                        }
                        Require(box.Children.OfType<Button>().Any(b=>Equals(b.Content,"手动选择并分享…")),"manual action makes sharing explicit");
                        RenderSupportDialog(dlg,folder,"config-locator-"+current+".png");
                        locationDone=true;
                    }
                    catch(Exception error){uiError=error;}
                    finally{dlg.Close();}
                };
                var actualPage=window.VerifyPage("ac",new Telemetry("未启动"));
                var locate=Walk(actualPage).OfType<Button>().Single(b=>AutomationProperties.GetAutomationId(b)=="locate-game-config");
                locate.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if(uiError!=null)throw uiError;
                Require(locationDone,"actual locator route completed");
            }
            window.VerifyLocationData=null;window.VerifyLocationOpened=null;window.VerifyLocationOpenFolder=null;
            var page=window.VerifyPage("ac",new Telemetry("未启动"));
            var entry=Walk(page).OfType<Button>().SingleOrDefault(b=>AutomationProperties.GetAutomationId(b)=="share-game-profile");
            Require(entry!=null,"actual game page contains share entry");
            entry.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(uiError!=null)throw uiError;
            Require(completed,"actual share dialog completed");
            string second=Path.Combine(scratch,"truck","controls.sii"),batch=Path.Combine(scratch,"batch.zip"),privateBatch=Path.Combine(scratch,"private-batch.zip"),evoBatch=Path.Combine(scratch,"input_devices.inputdeviceconfiguration");
            File.WriteAllBytes(evoBatch,[10,3,8,1,16]);
            Directory.CreateDirectory(Path.GetDirectoryName(second));
            File.WriteAllText(second,"SiiNunit{config_lines[0]: steer}");
            var games=new[]{store.Games.Single(x=>x.Id=="ac"),store.Games.Single(x=>x.Id=="ets2"),store.Games.Single(x=>x.Id=="acevo")};
            var launches=new List<string>();
            bool guidedDone=false;Exception guidedError=null;
            window.VerifyCommunityDialog=(all,currentGame)=>{
            Require(all.Length>=44&&currentGame.Id=="ac","actual guided page includes full catalog and current game");
            int saved=0;
            var guided=window.GuidedCommunityDialog(all,currentGame,g=>[],g=>g.Id=="ac"?fixture:g.Id=="acevo"?evoBatch:second,()=>saved++==0?batch:privateBatch,launches.Add);
            guided.Loaded+=(_,_)=>{
                try
                {
                    var tree=(Canvas)guided.Content;
                    T Named<T>(string name) where T:DependencyObject=>Walk(tree).OfType<T>().Single(x=>AutomationProperties.GetName(x)==name);
                    void Click(string label)=>Named<Button>(label).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    RenderSupportDialog(guided,folder,"community-share-01-select.png");
                    Named<CheckBox>(games[1].Name).IsChecked=true;Named<CheckBox>(games[2].Name).IsChecked=true;
                    Click("下一步");
                    foreach(var game in games)
                    {
                        var next=Named<Button>("确认这款，继续");
                        Require(!next.IsEnabled,"unconfirmed game cannot be included");
                        Click("手动选择配置文件…");
                        Named<ComboBox>("本次发行平台").SelectedIndex=0;
                        Named<TextBox>("本次游戏版本").Text="unknown";
                        foreach(var text in new[]{"游戏已找到并能正常启动","基础配置已完成","已核对这份具体配置的预览"})Named<CheckBox>(text).IsChecked=true;
                        Require(!next.IsEnabled,"mere detection/config does not prove playability");
                        Named<CheckBox>("已在实际游戏里成功游玩").IsChecked=true;
                        Require(next.IsEnabled,"per-game eligible input can continue, even if private only");
                        Named<TextBox>("本次游戏版本").Text="";
                        Require(!next.IsEnabled&&Walk(tree).OfType<TextBlock>().Any(x=>x.Text.Contains("可填 unknown")),"blocking version reason is visible");
                        Named<TextBox>("本次游戏版本").Text="unknown";
                        Require(next.IsEnabled,"valid version restores continue");
                        if(game.Id=="ac")RenderSupportDialog(guided,folder,"community-share-02-review.png");
                        Click("确认这款，继续");
                    }
                    Require(!Named<Button>("打开 GitHub 投稿页（手动附 ZIP）").IsEnabled && launches.Count==0,"no upload before export and public consent");
                    RenderSupportDialog(guided,folder,"community-share-03-batch.png");
                    Click("保存公开投稿 ZIP");
                    using(var zip=ZipFile.OpenRead(batch))
                    {
                        Require(zip.Entries.Count==3 && zip.GetEntry("input/ac/controls.ini")!=null && zip.GetEntry("input/ets2/controls.sii")!=null,"batch contains only successful two exact attachments");
                        Require(zip.GetEntry("input/acevo/input_devices.inputdeviceconfiguration")==null,"private-only successful game excluded from public ZIP");
                    }
                    Require(!Named<Button>("打开 GitHub 投稿页（手动附 ZIP）").IsEnabled,"ZIP is offline by default");
                    Named<CheckBox>("我已核对全部内容，同意 GitHub 公开附件（拖入网页即上传）").IsChecked=true;
                    Click("打开 GitHub 投稿页（手动附 ZIP）");Require(launches.Count==1 && launches[0].StartsWith("https://github.com/jieliyyds/Pad2Wheel/issues/new?"),"explicit public handoff only; no live network");
                    Require(!Named<Button>("保存全部已确认的私下 ZIP").IsEnabled,"private ZIP requires separate approval");
                    Named<CheckBox>("我已核对全部内容，同意私下分享（可能含设备及个人标识）").IsChecked=true;
                    Click("保存全部已确认的私下 ZIP");
                    using(var zip=ZipFile.OpenRead(privateBatch))
                        Require(zip.Entries.Count==4&&zip.GetEntry("input/acevo/input_devices.inputdeviceconfiguration")!=null,"private batch contains all three confirmed games");
                    Click("没有 GitHub？打开私下邮件草稿");Require(launches.Count==2 && launches[1].StartsWith("mailto:abu20@dotmail.com"),"private email draft fallback");
                    Require(Walk(tree).OfType<TextBlock>().Any(x=>x.Text.Contains(privateBatch)),"manual attachment path visible");
                    guidedDone=true;
                }catch(Exception error){guidedError=error;}finally{guided.Close();}
            };
            return guided;
            };
            var communityEntry=Walk(window.VerifyPage("ac",new Telemetry("未启动"))).OfType<Button>()
                .Single(b=>AutomationProperties.GetAutomationId(b)=="share-game-profile");
            communityEntry.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.VerifyCommunityDialog=null;
            if(guidedError!=null)throw guidedError;
            Require(guidedDone,"actual batch workflow completed");
            var cancel=window.GuidedCommunityDialog(games,games[0],g=>[],g=>fixture,()=>Path.Combine(scratch,"cancel.zip"),launches.Add);
            cancel.Loaded+=(_,_)=>Walk((Canvas)cancel.Content).OfType<Button>().Single(b=>AutomationProperties.GetName(b)=="取消").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            cancel.ShowDialog();
            Require(!File.Exists(Path.Combine(scratch,"cancel.zip")) && launches.Count==2,"cancel never writes or launches");
            SupportAnswer failure=null;
            var failDialog=window.GuidedCommunityDialog(games,games[0],g=>[],g=>fixture,()=>Path.Combine(scratch,"fail.zip"),launches.Add,a=>failure=a);
            failDialog.Loaded+=(_,_)=>Walk((Canvas)failDialog.Content).OfType<Button>()
                .Single(b=>AutomationProperties.GetName(b)=="没玩通？生成诊断并反馈").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            failDialog.ShowDialog();
            Require(failure?.Category==SupportCategory.Game&&failure.GameId=="ac"&&launches.Count==2&&!File.Exists(Path.Combine(scratch,"fail.zip")),
                "failed game routes to guided diagnostic and never directly sends mail or ZIP");
            var seenFailures=new List<SupportAnswer>();
            var preserved=window.GuidedCommunityDialog(games,games[0],g=>[],g=>fixture,()=>Path.Combine(scratch,"preserved.zip"),launches.Add,a=>seenFailures.Add(a));
            Exception preserveError=null;
            preserved.Loaded+=(_,_)=>{
                try{
                    var tree=(Canvas)preserved.Content;
                    T Named<T>(string label) where T:DependencyObject=>Walk(tree).OfType<T>().Single(x=>AutomationProperties.GetName(x)==label);
                    void Click(string label)=>Named<Button>(label).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Named<CheckBox>(games[1].Name).IsChecked=true;Named<CheckBox>(games[2].Name).IsChecked=true;Click("下一步");
                    Click("手动选择配置文件…");
                    Named<ComboBox>("本次发行平台").SelectedIndex=0;
                    Named<TextBox>("本次游戏版本").Text="unknown";
                    foreach(var text in new[]{"游戏已找到并能正常启动","基础配置已完成","已核对这份具体配置的预览","已在实际游戏里成功游玩"})Named<CheckBox>(text).IsChecked=true;
                    Click("确认这款，继续");Click("这款未成功，继续");Click("这款未成功，继续");
                    foreach(var game in games.Skip(1))Click(game.Name+"：生成诊断并反馈（保留批次）");
                    Require(seenFailures.Select(x=>x.GameId).SequenceEqual(games.Skip(1).Select(x=>x.Id)),"each failed game preserves its context, batch remains open");
                    Click("保存公开投稿 ZIP");
                    using var zip=ZipFile.OpenRead(Path.Combine(scratch,"preserved.zip"));
                    Require(zip.GetEntry("input/ac/controls.ini")!=null&&zip.Entries.Count==2,"successful batch preserved after two feedback requests");
                }catch(Exception e){preserveError=e;}finally{preserved.Close();}
            };
            preserved.ShowDialog();if(preserveError!=null)throw preserveError;
            var privateDialog=window.GameProfileShareDialog(games[0],[GameProfileShare.Manual(games[0],fixture)],()=>fixture,
                ()=>Path.Combine(scratch,"private.zip"),privateOnly:true,preferredPath:fixture);
            var priv=(Canvas)privateDialog.Content;
            Require(priv.Children.OfType<Button>().Single(x=>AutomationProperties.GetName(x)=="导出社区投稿 ZIP").Visibility==Visibility.Collapsed&&
                priv.Children.OfType<TextBox>().Single(x=>AutomationProperties.GetName(x)=="导出内容预览").Text.Contains("AXIS="),
                "locator-selected private export retains exact preview and hides duplicate public route");
            RenderSupportDialog(privateDialog,folder,"community-share-04-private.png");
            privateDialog.Close();

            File.WriteAllText(result,"PASS: WPF actual locator, multi-game guided share, private export, categorized failure route, manual pick, frozen preview, consent gate, actual ZIP and format/privacy fixtures; no real game files touched.");
            return 0;
        }
        catch(Exception error){File.WriteAllText(result,"FAIL: "+error);return 1;}
        finally
        {
            window?.Close();
            if(Directory.Exists(scratch))Directory.Delete(scratch,true);
        }
    }
}
