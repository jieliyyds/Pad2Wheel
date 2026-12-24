using System.IO;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
namespace G7Pro;
internal sealed partial class MainWindow
{
    private bool locatingConfig;
    internal Func<GameProfile,(GameConfigLocations.Location[] Items,GameConfigLocations.Location[] Hints)> VerifyLocationData {get;set;}
    internal Action<Window> VerifyLocationOpened {get;set;}
    internal Action<string> VerifyLocationOpenFolder {get;set;}
    private async void OpenConfigLocations(GameProfile game)
    {
        if(locatingConfig)return;
        locatingConfig=true;
        try
        {
            var data=verifying&&VerifyLocationData!=null?VerifyLocationData(game):await Task.Run(()=>
            {
                var found=GameConfigLocations.Discover(game);
                return (found,GameConfigLocations.MissingPlayerHints(found,()=>GameConfigLocations.Hints(game)));
            });
            var items=data.Item1.OrderByDescending(x=>x.Player).ToArray();
            var hints=data.Item2;
            int foundCount=items.Count(x=>!x.Hint);
            int playerCount=items.Count(x=>x.Player&&!x.Hint);
            var rows=items.Concat(hints).DistinctBy(x=>x.Path,StringComparer.OrdinalIgnoreCase).ToArray();
            if(closing)return;
            var dialog=Dialog("游戏配置位置 · "+game.Name,850,465);
            var body=(Canvas)dialog.Content;
            Add(body,Text(GameConfigLocations.Status(game),14,colors.Muted),24,60,800,50);
            Add(body,Text(foundCount==0?"未自动找到。先在游戏主页确认版本和安装主程序，再尝试；在游戏内保存配置后重试，或手动分享可识别输入文件。":playerCount==0?"找到 "+foundCount+" 项资源或线索，但没有确认玩家输入配置。下方仍保留位置提示；先在游戏内保存配置再重试。":"已找到 "+foundCount+" 项。本页仅定位，不会写入、上传或假装安装资源是玩家配置。",14),24,112,800,52);
            var list=new ListBox{ItemsSource=rows,DisplayMemberPath=nameof(GameConfigLocations.Location.Label),Background=colors.Recess,Foreground=colors.Ink,BorderBrush=colors.Edge,Template=(ControlTemplate)Templates["GameCandidateListFrame"],IsEnabled=rows.Length>0};
            ScrollViewer.SetHorizontalScrollBarVisibility(list,ScrollBarVisibility.Auto);
            Identify(list,"config-location-results");
            Add(body,list,24,170,802,215);
            var copy=Action("复制所选路径",()=>{if(list.SelectedItem is GameConfigLocations.Location location)Clipboard.SetText(location.Path);});
            var open=Action("打开所在目录",()=>
            {
                if(list.SelectedItem is not GameConfigLocations.Location l || GameConfigLocations.ExistingFolder(l.Path) is not string dir)return;
                try {if(verifying&&VerifyLocationOpenFolder!=null)VerifyLocationOpenFolder(dir);
                    else Process.Start(new ProcessStartInfo(dir){UseShellExecute=true});}
                catch(Exception error){Banner(ConfigError(error));}
            });
            Identify(copy,"config-location-copy");Identify(open,"config-location-open");
            copy.IsEnabled=open.IsEnabled=false;
            list.SelectionChanged+=(_,_)=>{
                copy.IsEnabled=list.SelectedItem!=null;
                open.IsEnabled=list.SelectedItem is GameConfigLocations.Location l && GameConfigLocations.ExistingFolder(l.Path)!=null;
            };
            var players=items.Where(x=>x.Player).Take(2).ToArray();
            if(players.Length==1)list.SelectedItem=players[0];
            Add(body,copy,24,400,170,38);
            Add(body,open,207,400,170,38);
            Add(body,Action("手动选择并分享…",()=>{
                string path=list.SelectedItem is GameConfigLocations.Location l&&l.Player&&GameConfigLocations.Safe(l.Path)&&File.Exists(l.Path)?l.Path:null;
                dialog.Close();OpenGameProfileShare(game,path);
            },tip:"仅私下导出本地 ZIP；所选玩家输入文件会带入预览，不会提交公开投稿。"),390,400,170,38);
            Add(body,Action("关闭",()=>dialog.Close()),656,400,170,38);
            if(verifying)VerifyLocationOpened?.Invoke(dialog);
            ShowOwnedDimmed(dialog);
        }
        catch(Exception error){Banner(ConfigError(error));}
        finally{locatingConfig=false;}
    }
}
