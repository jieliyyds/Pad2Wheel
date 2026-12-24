using System.IO;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
namespace G7Pro;
internal sealed partial class MainWindow
{
    private bool locatingConfig;
    private async void OpenConfigLocations(GameProfile game)
    {
        if(locatingConfig)return;
        locatingConfig=true;
        try
        {
            var items=await Task.Run(()=>GameConfigLocations.Discover(game));
            var hints=items.Length==0?await Task.Run(()=>GameConfigLocations.Hints(game)):Array.Empty<GameConfigLocations.Location>();
            if(closing)return;
            var dialog=Dialog("游戏配置位置 · "+game.Name,850,465);
            var body=(Canvas)dialog.Content;
            Add(body,Text(GameConfigLocations.Status(game),14,colors.Muted),24,60,800,50);
            Add(body,Text(items.Length==0?"未自动找到。先在游戏主页确认版本和安装主程序，再尝试；在游戏内保存配置后重试，或手动分享可识别输入文件。":"已找到 "+items.Length+" 项。本页仅定位，不会写入、上传或假装安装资源是玩家配置。",14),24,112,800,52);
            var list=new ListBox{ItemsSource=items.Length==0?hints:items,DisplayMemberPath=nameof(GameConfigLocations.Location.Label),Background=colors.Recess,Foreground=colors.Ink,BorderBrush=colors.Edge};
            ScrollViewer.SetHorizontalScrollBarVisibility(list,ScrollBarVisibility.Auto);
            Identify(list,"config-location-results");
            Add(body,list,24,170,802,215);
            var copy=Action("复制所选路径",()=>{if(list.SelectedItem is GameConfigLocations.Location location)Clipboard.SetText(location.Path);});
            var open=Action("打开所在目录",()=>
            {
                if(list.SelectedItem is not GameConfigLocations.Location l || GameConfigLocations.ExistingFolder(l.Path) is not string dir)return;
                try {Process.Start(new ProcessStartInfo(dir){UseShellExecute=true});}
                catch(Exception error){Banner(ConfigError(error));}
            });
            copy.IsEnabled=open.IsEnabled=false;
            list.SelectionChanged+=(_,_)=>{
                copy.IsEnabled=list.SelectedItem!=null;
                open.IsEnabled=list.SelectedItem is GameConfigLocations.Location l && GameConfigLocations.ExistingFolder(l.Path)!=null;
            };
            Add(body,copy,24,400,170,38);
            Add(body,open,207,400,170,38);
            Add(body,Action("手动选配置…",()=>{dialog.Close();OpenGameProfileShare(game);}),390,400,170,38);
            Add(body,Action("关闭",()=>dialog.Close()),656,400,170,38);
            ShowOwnedDimmed(dialog);
        }
        catch(Exception error){Banner(ConfigError(error));}
        finally{locatingConfig=false;}
    }
}
