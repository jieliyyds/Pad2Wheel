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
                        var preview=canvas.Children.OfType<TextBox>().Single();
                        var consent=canvas.Children.OfType<CheckBox>().Single();
                        var save=canvas.Children.OfType<Button>().Single(b=>AutomationProperties.GetName(b)=="导出游戏输入配置 ZIP");
                        Require(!save.IsEnabled && !File.Exists(exported),"no export until preview");
                        var manual=canvas.Children.OfType<Button>().Single(b=>Equals(b.Content,"手动选择…"));
                        manual.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Require(preview.Text.Contains("AXIS=0") && !save.IsEnabled,"manual pick previews and does not enable save");
                        consent.IsChecked=true;
                        Require(save.IsEnabled,"consent enables export");
                        File.WriteAllText(fixture,"[STEER]\nAXIS=4");
                        save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        using(var zip=ZipFile.OpenRead(exported))
                        using(var reader=new StreamReader(zip.GetEntry("input/controls.ini").Open()))
                            Require(reader.ReadToEnd().Contains("AXIS=0"),"actual save click exports same frozen preview");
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
