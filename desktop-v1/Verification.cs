using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using G7Probe;
using Frame = G7Probe.Frame;

namespace G7Pro;

internal static partial class Verification
{
    // Build and exercise the production WPF chooser without a live engine, driver,
    // registry inspection, global hotkey, or real user configuration.
    internal static int VerifyGameCatalogUi(string folder)
    {
        Directory.CreateDirectory(folder);
        string result=Path.Combine(folder,"game-catalog-ui.txt");
        string scratch=Path.Combine(folder,"catalog-ui-"+Guid.NewGuid().ToString("N"));
        MainWindow window=null;
        Window dialog=null;
        try
        {
            Application.Current.ShutdownMode=ShutdownMode.OnExplicitShutdown;
            var store=new Profiles(scratch);
            var acKnown=store.Games.Single(g=>g.Id=="ac");
            string lib=Path.Combine(scratch,"SteamLibrary"),acFolder=Path.Combine(lib,"steamapps","common","Assetto Corsa");
            Directory.CreateDirectory(acFolder);
            foreach(string n in new[]{"acs.exe","acs_x86.exe"})File.WriteAllText(Path.Combine(acFolder,n),"fake game fixture");
            string other=Path.Combine(scratch,"Other","acs.exe");Directory.CreateDirectory(Path.GetDirectoryName(other));File.WriteAllText(other,"fake running fixture");
            var foundPaths=GameExecutable.DiscoverTargets(acKnown,GamePlatform.Steam,[lib],[new GameExecutable.RunningProgram("Other source",other)]);
            Require(foundPaths.Length==3&&foundPaths.Count(x=>x.Label.Contains("Steam 安装库候选"))==2&&
                foundPaths.Any(x=>x.File==other&&x.Label.Contains("平台待核对")&&x.Label.Contains(other)) &&
                GameExecutable.Discover(acKnown,[lib])==null,"multiple known Steam executables shown distinctly, running source not asserted as Steam");
            var deleteProbe=windowForDeleteBoundsFixture();
            deleteProbe.Close();
            Window windowForDeleteBoundsFixture()
            {
                var checkWindow=new MainWindow(store,true);
                var removeDialog=checkWindow.RemoveGameDialog(acKnown);
                var form=(Canvas)removeDialog.Content;
                var buttons=form.Children.OfType<Button>().Where(b=>Equals(b.Content,"删除配置")||Equals(b.Content,"取消")).OrderBy(Canvas.GetLeft).ToArray();
                Require(buttons.Length==2&&buttons.All(b=>Canvas.GetTop(b)+b.Height<=form.Height&&Canvas.GetLeft(b)+b.Width<=form.Width)&&
                    Canvas.GetLeft(buttons[0])+buttons[0].Width<Canvas.GetLeft(buttons[1]),"release CI delete confirmation is in view and not overlapping");
                removeDialog.Close();return checkWindow;
            }
            var acc=store.Games.Single(g=>g.Id=="acc");
            store.Save(acc with{Allowed=false});
            store=new Profiles(scratch);
            window=new MainWindow(store,forVerification:true);
            dialog=window.GameChooser();
            var body=(Canvas)dialog.Content;
            var search=body.Children.OfType<TextBox>().Single(x=>AutomationProperties.GetName(x)=="搜索游戏或程序名");
            var rows=(StackPanel)body.Children.OfType<ScrollViewer>().Single().Content;
            Button[] Choices()=>rows.Children.OfType<Button>().ToArray();
            string Label(Button b)=>((StackPanel)b.Content).Children.OfType<TextBlock>().First().Text;
            string Status(Button b)=>((StackPanel)b.Content).Children.OfType<TextBlock>().Last().Text;
            dialog.Show();
            body.UpdateLayout();
            Require(Choices().Length==44 && Choices().Length==store.Games.Count,"44 production game rows");
            search.Text="ACC";
            Require(Choices().Length==1 && Label(Choices()[0])==acc.Name && Status(Choices()[0]).Contains("已关闭") &&
                Status(Choices()[0]).Contains("未实测"),"ACC search and persisted disabled/unverified label");
            search.Text="AC2-Win64-Shipping.exe";
            Require(Choices().Length==1 && Label(Choices()[0])==acc.Name,"actual executable alias search");
            search.Text="nothing-matches-zz";
            Require(Choices().Length==0 && rows.Children.OfType<TextBlock>().Single().Text.Contains("未找到"),"empty search result");
            search.Text="";
            Require(Choices().Length==44,"clearing query restores 44 rows");
            search.Text="acs_x86.exe";
            Require(Choices().Length==1 && Label(Choices()[0])==store.Games.Single(g=>g.Id=="ac").Name,"AC alias finds one game");
            bool closed=false;
            dialog.Closed+=(_,_)=>closed=true;
            Choices()[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(closed && window.VerifyCurrentPage=="game-setup","actual button click navigates to platform confirmation");
            var targetPage=(Canvas)window.VerifyPage("game-setup",new Telemetry("未启动"));
            static IEnumerable<DependencyObject> WalkTarget(DependencyObject parent)
            {
                yield return parent;
                foreach(var child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>())
                    foreach(var node in WalkTarget(child))yield return node;
            }
            Render((FrameworkElement)window.Content,folder,"game-entry-02-platform-empty.png");
            var platform=WalkTarget(targetPage).OfType<RadioButton>().Where(x=>AutomationProperties.GetAutomationId(x).StartsWith("game-target-platform-")).ToArray();
            var confirm=WalkTarget(targetPage).OfType<Button>().Single(x=>AutomationProperties.GetAutomationId(x)=="game-target-confirm");
            var allowOutput=WalkTarget(targetPage).OfType<CheckBox>().Single(x=>AutomationProperties.GetAutomationId(x)=="game-target-allow-output");
            Require(platform.Length==4 && platform.All(x=>x.IsChecked==false && x.Focusable&&x.IsTabStop) && !confirm.IsEnabled && allowOutput.IsChecked==false,
                "all platform cards unselected and keyboard-focusable; no auto-confirm or implicit output");
            var candidates=WalkTarget(targetPage).OfType<ListBox>().Single(x=>AutomationProperties.GetAutomationId(x)=="game-target-candidates");
            var emptyList=WalkTarget(targetPage).OfType<TextBlock>().Single(x=>AutomationProperties.GetAutomationId(x)=="game-target-candidates-empty");
            candidates.ApplyTemplate();
            var listSurface=(Border)candidates.Template.FindName("Shape",candidates);
            Require(!candidates.IsEnabled && emptyList.Visibility==Visibility.Visible && emptyList.Text.Contains("先选择") &&
                listSurface.Background.ToString()==new Colorset(store.Settings).Recess.ToString(),
                "disabled process list retains theme surface and explains next step");
            platform.Single(x=>Equals(x.Tag,GamePlatform.Xbox)).IsChecked=true;
            Require(candidates.IsEnabled && platform.Count(x=>x.IsChecked==true)==1 &&
                emptyList.Visibility==Visibility.Visible && emptyList.Text.Contains("点击自动查找"),
                "selecting one platform enables only next step with empty-list hint");
            var nameOnly=WalkTarget(targetPage).OfType<CheckBox>().Single(x=>AutomationProperties.GetAutomationId(x)=="game-target-name-only");
            nameOnly.IsChecked=true;
            confirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(window.VerifyCurrentPage=="ac" && new Profiles(scratch).Games.Single(g=>g.Id=="ac") is {Platform:GamePlatform.Xbox,Allowed:false},"explicit platform persists without enabling");
            var entryPage=(Canvas)window.VerifyPage("games",new Telemetry("未启动"));
            Require(window.VerifyCurrentPage=="games","game landing stays unselected");
            var landingQuery=WalkTarget(entryPage).OfType<TextBox>().Single(x=>AutomationProperties.GetAutomationId(x)=="game-entry-query");
            Require(landingQuery.Text==""&&!WalkTarget(entryPage).OfType<Button>().Any(x=>AutomationProperties.GetAutomationId(x)=="game-entry-fh4"),"fresh landing has explicit empty search without FH4 assumption");
            Render((FrameworkElement)window.Content,folder,"game-entry-01-empty.png");
            landingQuery.Text="地平线4";
            var fh4Landing=WalkTarget(entryPage).OfType<Button>().Single(x=>AutomationProperties.GetAutomationId(x)=="game-entry-fh4");
            Require(Status(fh4Landing).Contains("控制：内置 · Steam 版曾实测") && Status(fh4Landing).Contains("仪表：已接入"),"first-add FH4 identifies independent control and integrated dashboard");
            Render((FrameworkElement)window.Content,folder,"game-entry-03-search-result.png");
            landingQuery.Text="地平线";
            Render((FrameworkElement)window.Content,folder,"game-entry-dashboard-comparison.png");
            foreach(var game in store.Games)
            {
                landingQuery.Text=game.Name;
                var resultRow=WalkTarget(entryPage).OfType<Button>().Single(x=>AutomationProperties.GetAutomationId(x)=="game-entry-"+game.Id);
                var statusBlock=((StackPanel)resultRow.Content).Children.OfType<TextBlock>().Last();
                Require(statusBlock.Text=="控制："+GameCatalog.Status(game)+"  |  仪表："+GameCatalog.DashboardLabel(game),"first-add status matches catalogue for "+game.Id);
                ((FrameworkElement)window.Content).UpdateLayout();
                var statusWidth=new FormattedText(statusBlock.Text,System.Globalization.CultureInfo.InvariantCulture,FlowDirection.LeftToRight,
                    new Typeface(statusBlock.FontFamily,statusBlock.FontStyle,statusBlock.FontWeight,statusBlock.FontStretch),
                    statusBlock.FontSize,statusBlock.Foreground,1).WidthIncludingTrailingWhitespace;
                Require(statusWidth+32<=760 && resultRow.Height==57,"first-add status fits existing card for "+game.Id);
            }
            foreach (var game in new[]{store.Games.Single(g=>g.Id=="fh4"),store.Games.Single(g=>g.Id=="fh5"),store.Games.Single(g=>g.Id=="ets2")})
            {
                var guide=window.DashboardGuide(game);
                try
                {
                    var guideBody=(Canvas)guide.Content;
                    var copyIds=WalkTarget(guideBody).OfType<Button>().Select(AutomationProperties.GetAutomationId).ToArray();
                    bool integrated=game.Id=="fh4";
                    Require(copyIds.Contains("dashboard-copy-ip")==integrated && copyIds.Contains("dashboard-copy-port")==integrated,
                        "only implemented game offers IP and port copying");
                    Require(WalkTarget(guideBody).OfType<TextBlock>().Any(x=>x.Text.Contains("127.0.0.1"))==integrated &&
                        WalkTarget(guideBody).OfType<TextBlock>().Any(x=>x.Text.Contains("31364"))==integrated,
                        "only implemented game shows endpoint");
                    RenderGameDialog(guide,folder,"game-entry-dashboard-guide-"+game.Id);
                }
                finally {guide.Close();}
            }
            landingQuery.Text="地平线4";
            var existing=window.GameChooser(true);
            var existingBody=(Canvas)existing.Content;
            var items=(StackPanel)existingBody.Children.OfType<ScrollViewer>().Single().Content;
            Require(items.Children.OfType<Button>().Count()==2,"existing config chooser lists only explicit saved games");
            var oldAc=items.Children.OfType<Button>().Single(b=>Label(b)==store.Games.Single(g=>g.Id=="ac").Name);
            oldAc.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(window.VerifyCurrentPage=="ac","existing explicit selection opens original detail directly");
            Render((FrameworkElement)window.Content,folder,"game-entry-04-existing-detail.png");
            // Switch edition through the actual WPF game-detail button. Previously
            // the Steam/Xbox edition switch inherited the previous checklist.
            var oldProfile=store.Games.Single(g=>g.Id=="ac") with{CheckedActions=["steer:x"],Done=7,Range=720};
            store.Save(oldProfile);
            var acDetail=(Canvas)window.VerifyPage("ac",new Telemetry("未启动"));
            WalkTarget(acDetail).OfType<Button>().Single(x=>Equals(x.Content,"修改平台 / 路径")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var editTarget=(Canvas)window.VerifyPage("game-setup",new Telemetry("未启动"));
            WalkTarget(editTarget).OfType<RadioButton>().Single(x=>Equals(x.Tag,GamePlatform.Steam)).IsChecked=true;
            WalkTarget(editTarget).OfType<CheckBox>().Single(x=>AutomationProperties.GetAutomationId(x)=="game-target-name-only").IsChecked=true;
            WalkTarget(editTarget).OfType<Button>().Single(x=>AutomationProperties.GetAutomationId(x)=="game-target-confirm").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(window.VerifyCurrentPage=="ac"&&new Profiles(scratch).Games.Single(g=>g.Id=="ac") is
                {Platform:GamePlatform.Steam,CheckedActions:null,Done:0,Range:720},"WPF edition change clears stale binding checklist, retains tuning");
            Require(!new Profiles(scratch).Games.Single(g=>g.Id=="acc").Allowed,"choosing a game never enables a disabled preset");
            entryPage=(Canvas)window.VerifyPage("games",new Telemetry("未启动"));
            WalkTarget(entryPage).OfType<TextBox>().Single(x=>AutomationProperties.GetAutomationId(x)=="game-entry-query").Text="地平线4";
            WalkTarget(entryPage).OfType<Button>().Single(x=>AutomationProperties.GetAutomationId(x)=="game-entry-fh4").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            targetPage=(Canvas)window.VerifyPage("game-setup",new Telemetry("未启动"));
            WalkTarget(targetPage).OfType<RadioButton>().Single(x=>AutomationProperties.GetAutomationId(x)=="game-target-platform-Steam").IsChecked=true;
            WalkTarget(targetPage).OfType<CheckBox>().Single(x=>AutomationProperties.GetAutomationId(x)=="game-target-name-only").IsChecked=true;
            WalkTarget(targetPage).OfType<CheckBox>().Single(x=>AutomationProperties.GetAutomationId(x)=="game-target-allow-output").IsChecked=true;
            WalkTarget(targetPage).OfType<Button>().Single(x=>AutomationProperties.GetAutomationId(x)=="game-target-confirm").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(window.VerifyCurrentPage=="fh4" && new Profiles(scratch).Games.Single(g=>g.Id=="fh4") is {Platform:GamePlatform.Steam,Allowed:true},"explicit enable checkbox plus final confirmation enters detail and allows only this game");
            VerifyFh5Steering(folder);
            foreach(string id in new[]{"fh5","fm2023"})
            {
                var page = (Canvas)window.VerifyPage(id,new Telemetry("未启动"));
                static IEnumerable<DependencyObject> Walk(DependencyObject parent)
                {
                    yield return parent;
                    foreach(var child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>())
                        foreach(var node in Walk(child))yield return node;
                }
                Require(Walk(page).OfType<Button>().Count(b=>AutomationProperties.GetAutomationId(b)=="game-input-conflict-help")==1 &&
                    Walk((Canvas)window.VerifyPage("acc",new Telemetry("未启动"))).OfType<Button>()
                        .Count(b=>AutomationProperties.GetAutomationId(b)=="game-input-conflict-help")==1,
                    "both reference and unverified game pages offer in-context double-input help");
                Require(Walk(page).OfType<Button>().Count(b=>AutomationProperties.GetAutomationId(b)=="forza-input-help")==1,
                    id+" game page shows dedicated input troubleshooting");
                if(id=="fh5")Require(Walk(page).OfType<Button>().Count(b=>AutomationProperties.GetAutomationId(b)=="fh5-steering-candidate")==1,"FH5 exposes distinct candidate export entrypoint");
                Require(!Walk(page).OfType<Button>().Any(b=>AutomationProperties.GetAutomationId(b)=="write-game-profile"),
                    id+" does not offer an unverified profile writer");
            }
            store.Save(store.Settings with { Light=true });
            entryPage=(Canvas)window.VerifyPage("games",new Telemetry("未启动"));
            WalkTarget(entryPage).OfType<TextBox>().Single(x=>AutomationProperties.GetAutomationId(x)=="game-entry-query").Text="勒芒终极赛";
            WalkTarget(entryPage).OfType<Button>().Single(x=>AutomationProperties.GetAutomationId(x)=="game-entry-lmu").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            targetPage=(Canvas)window.VerifyPage("game-setup",new Telemetry("未启动"));
            var lightCards=WalkTarget(targetPage).OfType<RadioButton>().Where(x=>AutomationProperties.GetAutomationId(x).StartsWith("game-target-platform-")).ToArray();
            Require(lightCards.Length==4&&lightCards.All(x=>x.IsChecked==false)&&
                lightCards.All(x=>Equals(x.Background.ToString(),new Colorset(store.Settings).Recess.ToString())),
                "platform cards inherit light theme; no platform selected");
            var lightList=WalkTarget(targetPage).OfType<ListBox>().Single(x=>AutomationProperties.GetAutomationId(x)=="game-target-candidates");
            lightList.ApplyTemplate();
            Require(!lightList.IsEnabled && ((Border)lightList.Template.FindName("Shape",lightList)).Background.ToString()
                ==new Colorset(store.Settings).Recess.ToString(),"light disabled candidate surface uses theme color");
            Render((FrameworkElement)window.Content,folder,"game-entry-05-platform-light.png");
            lightCards.Single(x=>Equals(x.Tag,GamePlatform.Epic)).IsChecked=true;
            Render((FrameworkElement)window.Content,folder,"game-entry-06-platform-light-selected.png");
            TestGameWelcome(scratch,folder);
            TestCockpitPolish(scratch,folder);
            TestInterfaceMotionV2(scratch,folder);
            TestDeviceDraftLeave(scratch,folder);
            TestGuideProgressNoBlue(scratch,folder);
            TestStartupUpdateNotice(scratch,folder);
            TestPhoneTheme(scratch,folder);
            string isolationScratch=Path.Combine(scratch,"isolation-fixtures");
            Directory.CreateDirectory(isolationScratch);
            var isolationChecks=new List<string>();
            TestIsolation(isolationScratch,isolationChecks);
            File.WriteAllText(result,"PASS: production WPF chooser (44 rows), title and alias search, disabled/unverified labels, empty and clear, click navigation, remembered game/skip once/skip future/restart/add/back/deletion/legacy migration, unchanged permission. Temporary configuration only.\n"+string.Join("\n",isolationChecks));
            return 0;
        }
        catch(Exception error){File.WriteAllText(result,"FAIL: "+error);return 1;}
        finally
        {
            if(dialog?.IsVisible==true)dialog.Close();
            window?.Close();
            if(Directory.Exists(scratch))Directory.Delete(scratch,true);
        }
    }

    internal static int Run(string folder, params string[] fixtures) => RunCore(folder,false,fixtures);
    internal static int RunAsciiShortcutFixture(string folder) => RunCore(folder,true,[]);
    private static int RunCore(string folder,bool asciiShortcutFixture,string[] fixtures)
    {
        Directory.CreateDirectory(folder);
        string result = Path.Combine(folder, "本机验收.txt");
        var checks = new List<string>();
        try
        {
            string scratch = Path.Combine(folder, "local-test-" + Guid.NewGuid().ToString("N"));
            var store = new Profiles(scratch);
            TestProfiles(store, scratch, checks);
            TestGameFiles(scratch, fixtures, checks);
            TestIsolation(scratch, checks);
            TestPaths(scratch, checks);
            TestMotion(checks);
            TestChannels(checks);
            TestKp40MappedCore(checks);
            TestPhone(checks);
            TestShutdown(checks);
            TestLibraryLifetime(scratch, checks);
            TestDiagnostics(scratch, checks);

            var demo = new Profiles(Path.Combine(scratch, "render"));
            var window = new MainWindow(demo, forVerification: true);
            var health = new Telemetry("已回中", 4, true, true, true, -450, 166, 64, 61.2, 61.2,
                "fh4", "forzahorizon4.exe", Stopwatch.GetTimestamp());
            if (asciiShortcutFixture) checks.Add("验收补跑：仅快捷方式创建夹具采用 ASCII；正式 Unicode 验收判定不变。");
            TestGameEditor(window, demo, health, folder, checks, asciiShortcutFixture);
            var full = (Canvas)window.VerifyPage("home", health);
            Render((FrameworkElement)window.Content, folder, "V1.2-实装-首页-满舵.png");
            TextBlock angle = full.Children.OfType<CutPanel>()
                .SelectMany(panel => ((Canvas)panel.Child).Children.OfType<TextBlock>()).First(x => x.Text == "-450.0°");
            Require(angle.ActualWidth >= 211 && angle.TextTrimming == TextTrimming.CharacterEllipsis, "满舵数字固定栏");
            var renderedText = new FormattedText(angle.Text, System.Globalization.CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight, new Typeface(angle.FontFamily, angle.FontStyle, angle.FontWeight, angle.FontStretch),
                angle.FontSize, angle.Foreground, 1);
            Require(renderedText.WidthIncludingTrailingWhitespace < angle.ActualWidth, "满舵角度排版无截断");
            window.VerifyPage("fh4", health);
            Render((FrameworkElement)window.Content, folder, "V1.2-实装-地平线4.png");
            window.VerifyPage("ets2", health);
            Render((FrameworkElement)window.Content, folder, "V1.2-实装-欧卡2.png");
            Require(MainWindow.MakeCode("https://192.168.1.15:38671/#EXAMPLE").PixelWidth > 100, "二维码编码");
            window.VerifyPage("devices", health);
            Render((FrameworkElement)window.Content, folder, "Stage1-设备与通道-G7.png");
            window.VerifyPage("devices-phone", health);
            Render((FrameworkElement)window.Content, folder, "Stage1-设备与通道-手机.png");
            var preview = health with { Stage = 3, Angle = 0, Live = false, Preview = -18.5, Recenter = true, Game = "" };
            var homePhone = (Canvas)window.VerifyPage("home-phone", preview);
            var model = homePhone.Children.OfType<CutPanel>().SelectMany(p => ((Canvas)p.Child).Children.OfType<Gauge>()).Single();
            Require(model.Angle == -18.5 && window.VerifyShell.OutputState.Text.Contains("等待手动回中"),
                "首页预览角和待回中状态同时可见");
            Render((FrameworkElement)window.Content, folder, "Stage1-首页-未回中预览.png");
            window.VerifyPage("pairing", preview);
            Render((FrameworkElement)window.Content, folder, "Stage1-首页-连接.png");
            var previous = demo.Devices;
            var pedal = new Extensions.Port("pipe","pedals",new(1,"pedals",[new("gas",0,4095),new("brake",0,1023)],[]));
            var demoRig = DeviceMap.Default.Add(Source.Phone).Assign(Role.Steering,Source.Phone).Assign(Role.Dashboard,Source.Phone)
                .Register([pedal]).Route(Role.Pedals,new Extensions.Binding(Role.Pedals,"pedals","gas",1),
                    new Extensions.Binding(Role.Pedals,"pedals","brake",2))
                .Route(Role.Auxiliary,new Extensions.Binding(Role.Auxiliary,"@pad","LT",3),new Extensions.Binding(Role.Auxiliary,"@pad","RT",2));
            demo.SaveDevices(demoRig);
            window.VerifyPage("devices",health);
            Render((FrameworkElement)window.Content,folder,"Stage2-独立通道.png");
            window.VerifyPage("home",health);
            Render((FrameworkElement)window.Content,folder,"Stage2-手机与外设.png");
            demo.SaveDevices(previous);
            TestDpi(window, health, folder, checks);
            demo.Save(demo.Settings with { Light = true });
            window.VerifyPage("settings", health);
            Render((FrameworkElement)window.Content, folder, "V1.2-实装-浅色设置.png");
            window.VerifyPage("home", health with { Angle = 24.8 });
            Render((FrameworkElement)window.Content, folder, "V1.2-实装-浅色首页.png");
            Require(GuideRow.Build(DeviceMap.Default,true).Length == 12 && GuideRow.Build(DeviceMap.Default,true)[6].Output.Origin == "手柄 X" &&
                GuideRow.Build(DeviceMap.Default,false).Length == 3, "绑定清单与按键区分");
            checks.Add("界面：用真实 WPF 渲染含两种来源的校验图。-450.0° 用固定宽度，文字实测宽度小于预留列。图内角度与频率为验收输入。");
            var env = EnvironmentCheck.Run();
            checks.Add($"本机只读自检：{env.Axes}，{env.Hats}，{env.Racing}。");

            File.WriteAllLines(result, checks.Prepend(asciiShortcutFixture
                ? "通过：Windows x64 本机补跑（仅快捷方式夹具采用 ASCII）"
                : "通过：Windows x64 本机验收"));
            return 0;
        }
        catch (Exception error)
        {
            File.WriteAllLines(result, checks.Append(error.ToString()).Prepend("失败：Windows x64 本机验收"));
            return 1;
        }
    }

    private static void TestGameEditor(MainWindow window, Profiles profiles, Telemetry health, string folder,
        List<string> checks,bool asciiShortcutFixture)
    {
        string filename = asciiShortcutFixture ? "test game.exe" : "测试 游戏.exe";
        string file = Path.Combine(profiles.Root, filename);
        Directory.CreateDirectory(profiles.Root);
        File.WriteAllText(file, "程序测试夹具");
        string lnk = Path.Combine(profiles.Root, asciiShortcutFixture ? "game shortcut.lnk" : "游戏快捷方式.lnk");
        CreateShortcut(lnk, file);
        Require(GameExecutable.SelectFileOrShortcut(lnk) == file, "真实 Windows 快捷方式指向游戏程序");
        string badLink = Path.Combine(profiles.Root, asciiShortcutFixture ? "invalid shortcut.lnk" : "无效快捷方式.lnk");
        CreateShortcut(badLink, Path.Combine(profiles.Root, "missing.exe"));
        RequireThrows(() => GameExecutable.SelectFileOrShortcut(badLink), "无效快捷方式可提示其它选择方式");
        RequireThrows(() => GameExecutable.SelectFileOrShortcut(Path.Combine(profiles.Root, "Steam.url")), "Steam 链接给出替代提示");

        bool closed = false;
        var editor = window.GameEditor(null);
        var form = (Canvas)editor.Content;
        var running = form.Children.OfType<ListBox>().Single(box => AutomationProperties.GetName(box) == "正在运行的程序");
        var add = form.Children.OfType<Button>().Single(button => Equals(button.Content, "添加游戏"));
        Require(!add.IsEnabled && form.Children.OfType<Button>().Any(button => Equals(button.Content, "浏览文件…")),
            "添加前必须选择主程序，浏览入口可见");
        form.Children.OfType<ComboBox>().Single(x=>AutomationProperties.GetAutomationId(x)=="custom-game-platform").SelectedItem=GamePlatform.Other;
        running.ItemsSource = new[] { new GameExecutable.RunningProgram("测试窗口", file) };
        running.SelectedIndex = 0;
        Require(add.IsEnabled && form.Children.OfType<TextBox>().Any(input => input.Text == "测试窗口") &&
            form.Children.OfType<TextBox>().Any(input => input.Text == filename), "选中窗口自动填标题和程序名");
        form.Children.OfType<ComboBox>().Single(x=>AutomationProperties.GetAutomationId(x)!="custom-game-platform").SelectedIndex = 1;
        Require(form.Children.OfType<CheckBox>().Single().IsChecked == false,"新增游戏不自动加入白名单");
        form.Children.OfType<CheckBox>().Single().IsChecked = true;
        Require(form.Children.OfType<TextBlock>().Any(label => Equals(label.ToolTip, file)), "完整程序路径可查看");
        RenderGameDialog(editor, folder, "V1.3-深色-添加游戏");
        editor.Closed += (_, _) => closed = true;
        add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var added = new Profiles(profiles.Root).Games.Single(game => Profiles.IsCustom(game.Id));
        Require(closed && added.Allowed && added.Executable == file && added.Range == 900, "添加按钮保存后重开路径、白名单和模板");

        var edit = window.GameEditor(added);
        var editForm = (Canvas)edit.Content;
        var second = Path.Combine(profiles.Root, "游戏 换盘.exe");
        File.WriteAllText(second, "程序测试夹具");
        var list = editForm.Children.OfType<ListBox>().Single();
        list.ItemsSource = new[] { new GameExecutable.RunningProgram("换盘后窗口", second) };
        list.SelectedIndex = 0;
        editForm.Children.OfType<TextBox>().Single(input => AutomationProperties.GetName(input) == "游戏名称").Text = "换盘后游戏";
        editForm.Children.OfType<Button>().Single(button => Equals(button.Content, "保存修改")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        added = new Profiles(profiles.Root).Games.Single(game => Profiles.IsCustom(game.Id));
        Require(added.Executable == second && added.Name == "换盘后游戏" && added.Range == 900, "修改名称和程序时沿用原设置");

        var gamePage = (Canvas)window.VerifyPage(added.Id, health);
        var upperActions = gamePage.Children.OfType<Button>().Where(button => Canvas.GetTop(button) == 35 && Canvas.GetLeft(button)>=1040).OrderBy(Canvas.GetLeft).ToArray();
        Require(upperActions.Select(button => button.Content).SequenceEqual(new[] { "修改名称与程序", "删除配置", "导出 JSON 配置" }) &&
            upperActions.Zip(upperActions.Skip(1)).All(pair => Canvas.GetLeft(pair.First) + pair.First.Width < Canvas.GetLeft(pair.Second)),
            "游戏页修改、删除、导出入口不重叠");
        Require(gamePage.Children.OfType<CutPanel>().SelectMany(panel => ((Canvas)panel.Child).Children.OfType<TextBlock>())
            .Any(block => block.Text == "已记住主程序：游戏 换盘.exe"), "保存后防抢区直接带入主程序");
        var cancelDialog = window.RemoveGameDialog(added);
        var cancelForm = (Canvas)cancelDialog.Content;
        cancelForm.Children.OfType<Button>().Single(button => Equals(button.Content, "取消"))
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Require(new Profiles(profiles.Root).Games.Contains(added), "取消删除保留配置");

        var removeDialog = window.RemoveGameDialog(added);
        var removeForm = (Canvas)removeDialog.Content;
        RenderGameDialog(removeDialog, folder, "V1.3-深色-删除配置");
        var deleteButtons=removeForm.Children.OfType<Button>().Where(b=>Equals(b.Content,"删除配置")||Equals(b.Content,"取消")).OrderBy(Canvas.GetLeft).ToArray();
        Require(deleteButtons.Length==2 && deleteButtons.All(b=>Canvas.GetTop(b)>=51 && Canvas.GetTop(b)+b.Height<=removeForm.Height &&
            Canvas.GetLeft(b)>=0 && Canvas.GetLeft(b)+b.Width<=removeForm.Width) &&
            Canvas.GetLeft(deleteButtons[0])+deleteButtons[0].Width<Canvas.GetLeft(deleteButtons[1]),
            "delete and cancel both within dialog and not overlapping");
        removeForm.Children.OfType<Button>().Single(button => Equals(button.Content, "删除配置"))
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Require(new Profiles(profiles.Root).Games.Count == 2+GameCatalog.Entries.Count, "删除按钮移除自建游戏，重开保留内置游戏");
        bool theme = profiles.Settings.Light;
        profiles.Save(profiles.Settings with { Light = true });
        window.VerifyPage("home", health);
        var lightEditor = window.GameEditor(null);
        RenderGameDialog(lightEditor, folder, "V1.3-浅色-添加游戏");
        lightEditor.Close();
        profiles.Save(profiles.Settings with { Light = theme });
        checks.Add("游戏管理：模拟选择窗口并添加、修改名称和程序、确认与取消删除，回读配置和防抢路径。真实 .lnk 及无效快捷方式检查通过。");
    }

    private static void CreateShortcut(string location, string target)
    {
        object shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", throwOnError: true));
        try
        {
            object shortcut = ((dynamic)shell).CreateShortcut(location);
            try
            {
                ((dynamic)shortcut).TargetPath = target;
                ((dynamic)shortcut).Save();
            }
            finally { Marshal.FinalReleaseComObject(shortcut); }
        }
        finally { Marshal.FinalReleaseComObject(shell); }
    }

    private static void RenderGameDialog(Window dialog, string folder, string name)
    {
        var body = (Canvas)dialog.Content;
        body.Width = dialog.Width;
        body.Height = dialog.Height;
        var size = new Size(dialog.Width, dialog.Height);
        body.Measure(size);
        body.Arrange(new Rect(size));
        body.UpdateLayout();
        foreach (double dpi in new[] { 96.0, 120.0, 144.0 })
        {
            Require(body.Children.OfType<FrameworkElement>().All(control =>
                Canvas.GetLeft(control) + control.ActualWidth <= body.Width + 0.01 &&
                Canvas.GetTop(control) + control.ActualHeight <= body.Height + 0.01), "游戏管理弹窗控件在可用范围内");
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(size.Width * dpi / 96), (int)Math.Ceiling(size.Height * dpi / 96), dpi, dpi, PixelFormats.Pbgra32);
            bitmap.Render(body);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var output = File.Create(Path.Combine(folder, $"{name}-{dpi / 96:P0}.png"));
            encoder.Save(output);
        }
    }

    private static void TestProfiles(Profiles settings, string path, List<string> proof)
    {
        var extra = new GameProfile(Guid.NewGuid().ToString("N"), "本地验收", "local-test.exe", true, 540, 2, "soft", true, 3, false);
        settings.Save(extra);
        settings.Save(settings.Settings with { Selected = extra.Id, Hotkey = "K", AutoSwitch = false });
        var reload = new Profiles(path);
        Require(reload.Games.Single(g => g.Id == extra.Id) == extra && reload.Settings.Hotkey == "K", "独立配置重启读回");
        File.WriteAllText(Path.Combine(path, "game-invalid.json"), "{nonsense");
        Require(new Profiles(path).Skipped == 1, "损坏文件隔离");
        bool blocked = false;
        try { settings.Save(extra with { Process = @"C:\Other\Game.exe" }); }
        catch (InvalidOperationException) { blocked = true; }
        Require(blocked && reload.Games.Count == 3+GameCatalog.Entries.Count, "拒绝路径作为白名单进程名");
        var rules = new Routing([Profiles.Forza, Profiles.Truck, extra], true, extra.Id);
        Require(rules.Match("FORZAHORIZON4.EXE")?.Id == "fh4" && rules.Match("") is null &&
            rules.Match("unlisted.exe") is null && (rules with { Auto = false }).Match("forzahorizon4.exe") is null &&
            (rules with { Auto = false }).Match("local-test.exe")?.Id == extra.Id, "白名单自动和手动切换");
        Require(extra.Output(270) == 1 && extra.Output(-270) == -1 && extra.Output(1.7) == 0, "满舵和死区输出");
        var localized = extra with { Id = Guid.NewGuid().ToString("N"), Process = "测试 赛车.exe",
            Executable = Path.Combine(path, "测试 赛车.exe") };
        var blank = localized with { Process = "", Executable = null, Allowed = false };
        settings.Save(blank);
        Require(new Profiles(path).Games.Contains(blank), "旧版空配置仍可打开");
        RequireThrows(() => GameExecutable.SelectFile(localized.Executable), "阻止选择不存在的程序");
        File.WriteAllText(localized.Executable, "程序测试夹具");
        Require(GameExecutable.SelectFile(localized.Executable) == localized.Executable, "可选择中文和空格路径");
        foreach (string app in new[] { "Pad2Wheel.exe", "G7Pro.exe", "G7Pro.Motion.exe", "Pad2Wheel.Matrix.exe" })
        {
            string otherPad2Wheel = Path.Combine(path, app);
            File.WriteAllText(otherPad2Wheel, "另一个安装目录的 Pad2Wheel 组件");
            RequireThrows(() => GameExecutable.SelectFile(otherPad2Wheel), "排除其他目录中的 Pad2Wheel 及其组件");
        }
        settings.Save(localized);
        Require(new Profiles(path).Games.Contains(localized), "中文和空格的主程序可保存并重读");
        var updated = rules with { Games = [.. rules.Games, localized] };
        Require(updated.Match(localized.Process, () => localized.Executable) == localized &&
            updated.Match(localized.Process, () => Path.Combine(path, "同名异目录", localized.Process)) is null &&
            updated.Match(localized.Process) is null, "新配置只匹配选中的程序路径");
        RequireThrows(() => settings.Save(localized with { Id = Guid.NewGuid().ToString("N") }), "拒绝重复添加");
        settings.Save(settings.Settings with { Selected = localized.Id });
        RequireThrows(() => settings.RemoveCustom(Profiles.Forza, () => { }), "内置配置不允许删除");
        RequireThrows(() => settings.RemoveCustom(localized, () => throw new InvalidOperationException()), "防抢撤回失败时停止删除");
        Require(new Profiles(path).Games.Contains(localized), "撤回失败保留游戏配置");
        settings.RemoveCustom(localized, () => { });
        var afterRemoval = new Profiles(path);
        Require(settings.Settings.Selected == Profiles.Forza.Id && afterRemoval.Settings.Selected == Profiles.Forza.Id &&
            !afterRemoval.Games.Contains(localized) && afterRemoval.Games.Contains(extra) && File.Exists(localized.Executable) &&
            File.ReadAllText(Directory.GetFiles(path, $"removed-{localized.Id}-*.json").Single()) == Profiles.Json(localized),
            "删除后重启仍移除、自动选择有效配置、原程序和其他配置保留");
        proof.Add("添加与删除：中文程序路径、同名异路径阻断、旧空配置补选、防抢失败保留和删除后重读通过。");
        proof.Add("配置：独立 JSON 写入和重读、损坏文件隔离、白名单拒绝路径、桌面/非名单阻断和满舵曲线通过。");
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern IntPtr GetModuleHandleW(string fileName);

    private static void TestLibraryLifetime(string scratch, List<string> proof)
    {
        string name = "G7ProModuleTest-" + Guid.NewGuid().ToString("N") + ".dll";
        string fixture = Path.Combine(scratch, name);
        File.Copy(Path.Combine(Environment.SystemDirectory, "version.dll"), fixture);

        IntPtr oldHandle = NativeLibrary.Load(fixture);
        NativeLibrary.Free(oldHandle);
        Require(GetModuleHandleW(name) == IntPtr.Zero, "对照：旧的加载后立即释放会卸载 DLL");

        int loads = 0;
        var retained = new DesktopVJoy(() =>
        {
            loads++;
            return NativeLibrary.Load(fixture);
        });
        try
        {
            Parallel.For(0, 12, _ =>
            {
                try { using var probe = retained.Open(false); }
                catch (UserIssue) { }
            });
            Require(loads == 1 && GetModuleHandleW(name) == retained.Module &&
                NativeLibrary.TryGetExport(retained.Module, "GetFileVersionInfoW", out _), "异常及多次访问后保留 DLL");
        }
        finally { NativeLibrary.Free(retained.Module); }

        int attempts = 0;
        var retry = new DesktopVJoy(() => ++attempts == 1 ? throw new UserIssue("模拟第一次加载失败") : new IntPtr(1));
        try { _ = retry.Module; }
        catch (UserIssue) { }
        Require(retry.Module == new IntPtr(1) && attempts == 2, "安装或修复后可重试加载");
        proof.Add("vJoy：真实 Windows 测试 DLL 对照确认旧模式卸载组件。新版并发探测仅加载一次，探测失败退出后 DLL 仍在，可在首次加载失败后重试。");
    }

    private static void TestDiagnostics(string scratch, List<string> proof)
    {
        Diagnostics.Write("verification phase", root: scratch);
        string xml = """
            <Event xmlns="http://schemas.microsoft.com/win/2004/08/events/event">
              <EventData>
                <Data Name="AppName">Pad2Wheel.exe</Data><Data Name="ModuleName">vJoyInterface.dll</Data>
                <Data Name="ExceptionCode">c0000005</Data><Data Name="FaultingOffset">0123</Data>
                <Data Name="AppPath">C:\Users\test\Pad2Wheel.exe</Data>
              </EventData>
            </Event>
            """;
        string report = Diagnostics.BuildReport(scratch);
        string fault = Diagnostics.FormatEvent(xml);
        Require(report.Contains("verification phase") && !report.Contains("读取 Windows 崩溃记录失败") &&
            fault.Contains("vJoyInterface.dll") && fault.Contains("c0000005") && !fault.Contains(@"C:\Users"), "只导出 Pad2Wheel 阶段与崩溃基本字段");
        proof.Add("诊断：实际读取 Windows 应用事件日志，解析模拟崩溃模块和异常码，输出排除事件中的应用路径。");
    }
    private static void Render(FrameworkElement view, string folder, string name)
    {
        const int width = 1600, height = 1000;
        view.Measure(new Size(width, height));
        view.Arrange(new Rect(0, 0, width, height));
        view.UpdateLayout();
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(view);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(Path.Combine(folder, name));
        encoder.Save(file);
    }

    private static void Require(bool condition, string label)
    {
        if (!condition) throw new InvalidOperationException("未通过：" + label);
    }
}
