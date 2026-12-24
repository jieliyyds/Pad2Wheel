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
            File.WriteAllText(result,"PASS: game page share action, manual pick, frozen preview, consent gate, actual ZIP export and format/privacy fixtures; no real game files touched.");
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
