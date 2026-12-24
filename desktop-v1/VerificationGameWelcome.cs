using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
namespace G7Pro;
internal static partial class Verification
{
    private static void TestGameWelcome(string root,string folder)
    {
        var store=new Profiles(Path.Combine(root,"game-welcome-flow"));
        MainWindow win=null;
        static IEnumerable<DependencyObject> Walk(DependencyObject value)
        {
            yield return value;
            foreach(var child in LogicalTreeHelper.GetChildren(value).OfType<DependencyObject>())
                foreach(var nested in Walk(child))yield return nested;
        }
        static T Find<T>(DependencyObject parent,string id) where T:DependencyObject=>
            Walk(parent).OfType<T>().Single(x=>AutomationProperties.GetAutomationId(x)==id);
        static void Click(Button b)=>b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        FrameworkElement Page(string id)=>win.VerifyPage(id,new Telemetry("未启动"));
        void GameNav()=>Click(Find<Button>(win.VerifyShell.Navigation,"nav-games"));
        FrameworkElement Current()=>Page(win.VerifyCurrentPage);
        GameProfile First()=>store.Games.First(g=>g.Id=="ac");
        string firstId="ac";
        string customId=Guid.NewGuid().ToString("N");
        void PickSaved(string id)
        {
            var game=store.Games.Single(g=>g.Id==id);
            var choice=win.GameChooser(true);
            var items=Walk((DependencyObject)choice.Content).OfType<Button>().Where(b=>b.Content is StackPanel).ToArray();
            Click(items.Single(b=>((StackPanel)b.Content).Children.OfType<TextBlock>().First().Text==game.Name));
        }
        void Reopen()
        {
            win?.Close();
            store=new Profiles(store.Root);
            win=new MainWindow(store,forVerification:true);
            Page("home");
        }
        try
        {
            Reopen();
            GameNav();
            Require(win.VerifyCurrentPage=="games"&&!Find<Button>(Current(),"game-entry-existing").IsEnabled,
                "new player cannot skip to an unsaved game");
            Find<CheckBox>(Current(),"game-entry-skip-future").IsChecked=true;
            Reopen();GameNav();
            Require(store.Settings.SkipGameWelcome&&win.VerifyCurrentPage=="games"&&store.RememberedGame==null,
                "persisted preference still opens welcome without saved games");
            Find<CheckBox>(Current(),"game-entry-skip-future").IsChecked=false;
            store.Save(First() with{Platform=GamePlatform.Steam,Allowed=false});
            store.Save(new GameProfile(customId,"验证自定义游戏","P2WTestRace.exe",false,720,2,"linear",false,0,false,Platform:GamePlatform.Other));
            string driveSelection=store.Settings.Selected;
            PickSaved(firstId);
            Require(win.VerifyCurrentPage==firstId&&store.Settings.LastViewedGame==firstId,"view saved configuration persists last-view");
            Page("home");GameNav();
            Require(win.VerifyCurrentPage=="games"&&!store.Settings.SkipGameWelcome,"viewing saved config alone does not disable welcome");
            Click(Find<Button>(Current(),"game-entry-existing"));
            Require(win.VerifyCurrentPage==firstId&&!store.Settings.SkipGameWelcome,"skip once opens remembered detail without changing future preference");
            Page("home");GameNav();
            Find<CheckBox>(Current(),"game-entry-skip-future").IsChecked=true;
            Reopen();GameNav();
            Require(win.VerifyCurrentPage==firstId&&store.Settings.LastViewedGame==firstId&&store.Settings.Selected==driveSelection&&
                store.Games.All(g=>!g.Allowed),"remembered game survives app restart independently of routing and permissions");
            Click(Find<Button>(Current(),"game-add-new"));
            Require(win.VerifyCurrentPage=="games","explicit add bypasses skip preference");
            var addPage=Current();
            Find<TextBox>(addPage,"game-entry-query").Text="地平线4";
            Click(Find<Button>(addPage,"game-entry-fh4"));
            Require(win.VerifyCurrentPage=="game-setup","new game opens full platform wizard");
            Click(Find<Button>(Current(),"game-target-back"));
            Require(win.VerifyCurrentPage=="games","wizard back returns to search, never jumps to previous game");
            addPage=Current();
            Find<TextBox>(addPage,"game-entry-query").Text="地平线4";
            Click(Find<Button>(addPage,"game-entry-fh4"));
            var target=Current();
            Find<RadioButton>(target,"game-target-platform-Steam").IsChecked=true;
            Find<CheckBox>(target,"game-target-name-only").IsChecked=true;
            Click(Find<Button>(target,"game-target-confirm"));
            Require(win.VerifyCurrentPage=="fh4"&&store.Settings.LastViewedGame=="fh4"&&!store.Games.Single(g=>g.Id=="fh4").Allowed,
                "newly saved game becomes last viewed without enabling output");
            Reopen();GameNav();
            Require(win.VerifyCurrentPage=="fh4"&&store.Settings.Selected==driveSelection&&store.Games.All(g=>!g.Allowed),
                "later navigation opens last new configuration");
            var choose=win.GameChooser(true,true);
            Click(Find<Button>((DependencyObject)choose.Content,"game-list-add"));
            Require(win.VerifyCurrentPage=="games","saved game list add also bypasses future-skip preference");
            PickSaved(customId);
            var removed=store.Games.Single(g=>g.Id==customId);
            store.RemoveCustom(removed,()=>{});
            Require(store.Settings.LastViewedGame==null,"deleting last-viewed game invalidates memory without changing other saved games");
            Reopen();GameNav();
            Require(win.VerifyCurrentPage=="games"&&store.Settings.SkipGameWelcome&&store.RememberedGame==null&&
                store.Games.Any(g=>g.Id==firstId&&store.HasSavedGame(g.Id)),"deleted last viewed item falls back to welcome rather than a guessed game");
            Render((FrameworkElement)win.Content,folder,"game-entry-07-return-preference.png");
        }
        finally{win?.Close();}
        string legacy=Path.Combine(root,"game-welcome-legacy");
        Directory.CreateDirectory(legacy);
        File.WriteAllText(Path.Combine(legacy,"settings.json"),"""{"Schema":1,"Preferences":{"Hotkey":"R","Selected":"ets2","AutoSwitch":false}}""");
        store=new Profiles(legacy);
        var old=store.Settings;
        Require(!old.SkipGameWelcome&&old.LastViewedGame==null&&old.Selected=="ets2"&&old.Hotkey=="R"&&!old.AutoSwitch,
            "legacy preferences default to welcome but preserve existing driving preferences");
        try
        {
            win=new MainWindow(store,forVerification:true);
            Page("home");GameNav();
            Require(win.VerifyCurrentPage=="games"&&!Find<Button>(Current(),"game-entry-existing").IsEnabled,
                "legacy implied whitelist is not mistaken for explicitly saved game");
        }
        finally{win?.Close();}
    }
}
