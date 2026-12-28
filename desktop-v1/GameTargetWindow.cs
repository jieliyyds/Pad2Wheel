using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace G7Pro;

internal sealed partial class MainWindow
{
    private string pendingGame;
    private void OpenGameTarget(GameProfile game,bool change=false)
    {
        if (!change && game.Platform != GamePlatform.Unknown) { Navigate(game.Id); return; }
        Navigate("game-setup",()=>{diagnosticsGameId=game.Id;pendingGame=game.Id;});
    }

    // Only the top-level game navigation uses the preference. An explicit
    // "add new game" or the wizard's back button always reaches the welcome.
    private void OpenGamePage()
    {
        if(store.Settings.SkipGameWelcome&&store.RememberedGame is { } last)
        {
            if(page!=last.Id)Navigate(last.Id);
            return;
        }
        if(page!="games")Navigate("games");
    }
    private void SkipGameWelcomeOnce()
    {
        if(store.RememberedGame is { } last){Navigate(last.Id);return;}
        GameChooser(true).ShowDialog();
    }

    private void GameLanding()
    {
        PitTitle("03","游戏配置","选择游戏，确认平台与路径");
        var existing=PitAction(canvas,"跳过本次 / 已有配置  ›",SkipGameWelcomeOnce,1320,35,238,43);
        existing.IsEnabled=store.Games.Any(g=>store.HasSavedGame(g.Id));
        if(!existing.IsEnabled)existing.ToolTip="尚无已保存游戏，请先搜索并完成一款游戏的配置。";
        ToolTipService.SetShowOnDisabled(existing,true);
        Identify(existing,"game-entry-existing");
        var panel=Panel(canvas,42,112,1516,690);
        Add(panel,Text("01  选择游戏",18,colors.Accent,strong:true),376,64,760);
        Add(panel,Text("想玩哪款游戏？",38,strong:true),376,102,760);
        Add(panel,Text("输入游戏名、英文、缩写或程序名。",16,colors.Muted),376,164,760);
        var input=Input("","搜索游戏名称",90);
        Identify(input,"game-entry-query");input.FontSize=18;
        Add(panel,input,376,211,760,52);
        var custom=Action("没找到？手动添加游戏程序  ›",AddGame);
        Identify(custom,"game-entry-manual");
        Add(panel,custom,376,595,760,44);
        var results=new StackPanel();
        void Filter()
        {
            results.Children.Clear();
            if(string.IsNullOrWhiteSpace(input.Text))
            {
                results.Children.Add(Text("开始搜索后显示匹配游戏。",14,colors.Muted));
                return;
            }
            foreach(var game in store.Games.Where(g=>GameCatalog.Search(g,input.Text.Trim())))
            {
                var labels=new StackPanel();
                labels.Children.Add(Text(game.Name,17,strong:true));
                labels.Children.Add(Text("控制："+GameCatalog.Status(game)+"  |  仪表："+GameCatalog.DashboardLabel(game),12,colors.Muted));
                var option=Action("",()=>OpenGameTarget(game));
                option.Content=labels;option.HorizontalContentAlignment=HorizontalAlignment.Left;
                option.Height=57;option.Margin=new Thickness(0,0,0,7);Identify(option,"game-entry-"+game.Id);
                results.Children.Add(option);
            }
            if(results.Children.Count==0)results.Children.Add(Text("没有匹配游戏，可手动添加。",14,colors.Muted));
        }
        input.TextChanged+=(_,_)=>Filter();
        Add(panel,Scroller(results),376,285,760,291);Filter();
        Add(panel,Text("只选游戏不会开启白名单；控制与真实仪表分开验证。",12,colors.Muted),376,651,390);
        var skip=new CheckBox{Content="下次直接打开上次配置，不再显示迎新",IsChecked=store.Settings.SkipGameWelcome,
            Foreground=colors.Ink,FontSize=14,VerticalContentAlignment=VerticalAlignment.Center};
        Identify(skip,"game-entry-skip-future");
        skip.ToolTip="只有存在已保存的游戏才会跳过；在游戏详细页点“添加新游戏”可随时回来。";
        bool resetting=false;
        void UpdateSkip()
        {
            if(resetting)return;
            try{store.Save(store.Settings with{SkipGameWelcome=skip.IsChecked==true});}
            catch(Exception error){resetting=true;skip.IsChecked=store.Settings.SkipGameWelcome;resetting=false;Banner(ConfigError(error));}
        }
        skip.Checked+=(_,_)=>UpdateSkip();
        skip.Unchecked+=(_,_)=>UpdateSkip();
        Add(panel,skip,780,645,515,28);
    }

    private void GameTargetPage()
    {
        var current=store.Games.FirstOrDefault(g=>g.Id==pendingGame);
        if(current is null){GameLanding();return;}
        PitTitle("03",Short(current.Name,22),"确认游戏版本 / 主程序");
        var panel=Panel(canvas,42,112,1516,690);
        Add(panel,Text("1. 选择发行平台",22,strong:true),36,30,1000);
        var platformChoices=new (GamePlatform Kind,string Name)[]{
            (GamePlatform.Steam,"Steam"),(GamePlatform.Xbox,"Xbox App / 微软商店"),
            (GamePlatform.Epic,"Epic Games"),(GamePlatform.Other,"其他 / 独立版")};
        RadioButton[] platforms=platformChoices.Select(choice=>new RadioButton{
            Content=choice.Name,Tag=choice.Kind,GroupName="GameTargetPlatform",FontSize=16,
            FontWeight=FontWeights.SemiBold,Foreground=colors.Ink,Background=colors.Recess,
            BorderBrush=colors.Edge,Template=(ControlTemplate)Templates["PlatformRadioFrame"],Cursor=Cursors.Hand,
            Focusable=true,IsTabStop=true,IsChecked=current.Platform==choice.Kind}).ToArray();
        for(int i=0;i<platforms.Length;i++)
        {
            Identify(platforms[i],"game-target-platform-"+platformChoices[i].Kind);
            Add(panel,platforms[i],36+i*334,74,316,44);
        }
        Add(panel,Text("请选择电脑上的游戏版本；不是 Xbox 主机。",13,colors.Muted),36,123,1320);
        Add(panel,Text("2. 确认游戏主程序",22,strong:true),36,147,1150);
        var candidates=new ListBox{Background=colors.Recess,Foreground=colors.Ink,BorderBrush=colors.Edge,
            Template=(ControlTemplate)Templates["GameCandidateListFrame"],DisplayMemberPath=nameof(GameExecutable.RunningProgram.Label)};
        Identify(candidates,"game-target-candidates");
        var candidateBox=new Grid();
        var emptyCandidates=Text("",16,colors.Muted,align:TextAlignment.Center);
        emptyCandidates.HorizontalAlignment=HorizontalAlignment.Center;
        emptyCandidates.VerticalAlignment=VerticalAlignment.Center;
        emptyCandidates.IsHitTestVisible=false;
        Identify(emptyCandidates,"game-target-candidates-empty");
        candidateBox.Children.Add(candidates);
        candidateBox.Children.Add(emptyCandidates);
        Add(panel,candidateBox,36,193,1320,170);
        var chosen=Text("未选择",14,colors.Muted);
        Add(panel,chosen,36,379,1330,35);
        var note=Text("",14,colors.Muted);
        Add(panel,note,36,468,1330,70);
        string path=current.Executable;
        CheckBox useName=null;
        GamePlatform Platform()=>platforms.FirstOrDefault(x=>x.IsChecked==true)?.Tag is GamePlatform value?value:GamePlatform.Unknown;
        void ShowPath()
        {
            chosen.Text=path??"未选择主程序；选择候选或浏览文件。";
            chosen.ToolTip=path;
        }
        void SelectPath(string file)
        {
            try
            {
                var actual=GameExecutable.SelectFile(file);
                if(!GameExecutable.IsTargetMatch(current,actual,Platform()))throw new InvalidOperationException(GameExecutable.TargetHelp(current));
                path=actual;ShowPath();note.Text="";
            }
            catch(Exception e){path=null; if(useName!=null)useName.IsChecked=false; ShowPath(); note.Text=ConfigError(e);}
        }
        HudTrace foundTrace=null;
        void ClearFoundTrace()
        {
            if(foundTrace==null)return;
            foundTrace.Clear();panel.Children.Remove(foundTrace);foundTrace=null;
        }
        Button scan=null;
        scan=Action("自动查找（当前平台）",()=>_ = Scan());
        Identify(scan,"game-target-scan");
        Add(panel,scan,36,422,253,38);
        var browse=Action("浏览游戏 EXE…",()=>{
            var picker=new OpenFileDialog{Filter="游戏程序 (*.exe)|*.exe",CheckFileExists=true,DereferenceLinks=false};
            if(picker.ShowDialog(this)==true){candidates.SelectedIndex=-1;SelectPath(picker.FileName);}
        });
        Identify(browse,"game-target-browse");
        Add(panel,browse,304,422,190,38);
        useName = new CheckBox{Content="路径不可读时，仅按已知进程名识别（仍需游戏中验证）",Foreground=colors.Ink, IsChecked=path==null && current.Platform!=GamePlatform.Unknown};
        Identify(useName,"game-target-name-only");
        Add(panel,useName,520,430,850,33);
        var allow=new CheckBox{Content="允许 Pad2Wheel 在本游戏前台输出（加入白名单）",Foreground=colors.Ink,FontSize=15,IsChecked=current.Allowed};
        Identify(allow,"game-target-allow-output");
        Add(panel,allow,36,538,1000,39);
        var save=Action("确认并进入配置",()=>{
            try
            {
                // Verify the current game and isolation again after the user has reviewed their selection.
                var baseline=Find(current.Id);
                if(Platform()==GamePlatform.Unknown)throw new InvalidOperationException("请先明确选择你的游戏平台。");
                if(path==null && useName.IsChecked!=true)throw new InvalidOperationException("请选择实际游戏主程序，或明确选择仅按进程名识别。");
                if(path!=null)path=GameExecutable.SelectFile(path);
                if(path!=null&&!GameExecutable.IsTargetMatch(baseline,path,Platform()))throw new InvalidOperationException(GameExecutable.TargetHelp(baseline));
                if(engine.Busy||isolationBusy)throw new InvalidOperationException("请先安全停止体感和防抢更改。");
                if(isolation.SavedFor(current.Id) && !string.Equals(path,baseline.Executable,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("先在旧游戏配置关闭该游戏防抢后再换路径。");
                var updated=baseline with{Platform=Platform(),Executable=path, Allowed=allow.IsChecked==true, SteamInputOff=baseline.Platform==Platform() && baseline.SteamInputOff};
                // Enabling output requires this explicit checkbox and final confirmation. Existing setting is presented as-is.
                if(SaveGame(updated,false))Navigate(updated.Id);
            }
            catch(Exception e){note.Text=ConfigError(e);}
        },true);
        Identify(save,"game-target-confirm");
        Add(panel,save,1140,600,230,54);
        var back=Action("返回查找",()=>Navigate("games"));
        Identify(back,"game-target-back");
        Add(panel,back,36,600,165,54);
        if(current.Platform!=GamePlatform.Unknown || IsolationState(current.Id,out _).Configured)Add(panel,Action("保留旧配置",()=>Navigate(current.Id)),218,600,185,54);
        candidates.SelectionChanged+=(_,_)=>{if(candidates.SelectedItem is GameExecutable.RunningProgram item){SelectPath(item.File);useName.IsChecked=false;}};
        void UpdateEmpty()
        {
            emptyCandidates.Text=Platform()==GamePlatform.Unknown
                ?"请先选择上方发行平台，再自动查找游戏程序。"
                :"点击自动查找，或浏览游戏 EXE。";
            emptyCandidates.Visibility=candidates.Items.Count==0?Visibility.Visible:Visibility.Collapsed;
        }
        void Update()
        {
            bool ready=Platform()!=GamePlatform.Unknown;
            scan.IsEnabled=browse.IsEnabled=useName.IsEnabled=save.IsEnabled=allow.IsEnabled=candidates.IsEnabled=ready;
            note.Text=ready?"自动查找只检查已运行游戏及该平台常见库；"+GameExecutable.TargetHelp(current):"先选择上方发行平台，才能查找或选择游戏程序。";
            UpdateEmpty();
        }
        void OutputLabel() => save.Content=allow.IsChecked==true?"允许输出并进入配置":"暂不输出，进入配置";
        allow.Checked+=(_,_)=>OutputLabel();
        allow.Unchecked+=(_,_)=>OutputLabel();
        foreach(var option in platforms)option.Checked+=(_,_)=>{ClearFoundTrace();candidates.ItemsSource=null;path=null;useName.IsChecked=false;ShowPath();Update();};
        ShowPath();Update();OutputLabel();
        void ShowDiscoveryTrace()
        {
            // Reflect the currently visible results only. Decorative failures
            // can't overwrite the successful real discovery message.
            try
            {
                if(!panel.IsLoaded||page!="game-setup"||pendingGame!=current.Id||
                    candidates.Items.Count<1||!CanAnimateCockpit())return;
                int selected=Array.FindIndex(platforms,opt=>opt.IsChecked==true);
                if(selected<0)return;
                ClearFoundTrace();
                var line=new LineGeometry(new System.Windows.Point(0,2),new System.Windows.Point(316,2));
                line.Freeze();
                var indication=foundTrace=new HudTrace(line,colors.Accent);
                Add(panel,indication,36+selected*334,118,316,6);
                _=Dispatcher.InvokeAsync(()=>
                {
                    if(ReferenceEquals(foundTrace,indication)&&panel.IsLoaded&&CanAnimateCockpit())
                        RegisterTrace(indication);
                },System.Windows.Threading.DispatcherPriority.Loaded);
            }
            catch(Exception error){System.Diagnostics.Debug.WriteLine(error);}
        }
        async Task Scan()
        {
            var platform=Platform();
            ClearFoundTrace();
            scan.IsEnabled=false;
            try
            {
                var found=await Task.Run(()=>GameExecutable.DiscoverTargets(current,platform));
                if(page!="game-setup"||pendingGame!=current.Id||Platform()!=platform)return;
                candidates.ItemsSource=found;UpdateEmpty();
                note.Text=found.Length==0?"未找到匹配主程序。"+GameExecutable.TargetHelp(current):"找到 "+found.Length+" 个候选；请核对来源及完整路径，再确认其中一个。";
                if(found.Length>0)
                    _=Dispatcher.InvokeAsync(()=>
                    {
                        if(ReferenceEquals(candidates.ItemsSource,found)&&Platform()==platform)ShowDiscoveryTrace();
                    },System.Windows.Threading.DispatcherPriority.Loaded);
            }
            catch(Exception error){if(page=="game-setup")note.Text=ConfigError(error);}
            finally{if(page=="game-setup"&&Platform()==platform)scan.IsEnabled=true;}
        }
    }
}
