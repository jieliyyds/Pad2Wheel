using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace G7Pro;

internal sealed partial class MainWindow
{
    // Export only; original player config and game installation stay untouched.
    private void OpenFh5SteeringCandidate(GameProfile game)
    {
        if(game.Platform is not (GamePlatform.Steam or GamePlatform.Xbox))
        {Banner("请先为地平线5选择实际版本（Steam 或 Xbox App）。");return;}
        if(engine.Busy||GameCatalog.ProcessNames(game).Any(GameConfig.Running))
        {Banner("请先退出游戏并停止输出，再选玩家布局文件。");return;}
        try
        {
            string[] found=game.Platform==GamePlatform.Steam?Fh5SteeringCandidate.DiscoverSteam(GameConfig.SteamRoots()):[];
            var dialog=Dialog("地平线 5 · 转向候选",840,500);
            var body=(Canvas)dialog.Content;
            Add(body,Text("现有方向盘自定义布局（不是 Xbox 原生手柄预设）",20,strong:true),24,60,780,36);
            Add(body,Text(GameCatalog.PlatformName(game.Platform)+" · 只导出候选和原件备份，不会覆盖游戏文件。",14,colors.Muted),24,99,780,27);
            var paths=new ListBox{ItemsSource=found,Background=colors.Recess,Foreground=colors.Ink,BorderBrush=colors.Edge,FontSize=13};
            Identify(paths,"fh5-player-profiles");
            ScrollViewer.SetHorizontalScrollBarVisibility(paths,ScrollBarVisibility.Auto);
            Add(body,paths,24,134,790,103);
            var note=Text(found.Length>0?"请选实际账号的输入文件。":"未自动找到玩家布局；可手动选择本人保存/导出的 Profiles 文件。Xbox App 位置未实机确认，不选存档。",13,colors.Muted);
            Add(body,note,24,283,790,102);
            var slots=new ComboBox{DisplayMemberPath=nameof(Fh5Choice.Label),FontSize=14};
            Identify(slots,"fh5-steering-slots");
            Add(body,slots,24,389,790,34);
            Fh5SteeringCandidate.Preview preview=null;
            var export=Action("导出候选和备份…",()=>
            {
                if(preview==null||slots.SelectedItem is not Fh5Choice chosen)return;
                if(MessageBox.Show(dialog,"仅修改选定自定义方向盘 "+chosen.Plan.Slot+" 的转向轴，保留同一文件其余绑定。不会恢复 Xbox 原生按键。游戏是否接受仍需实机。\n\n确认只导出候选和原件 ZIP？","核对候选",MessageBoxButton.OKCancel,MessageBoxImage.Information)!=MessageBoxResult.OK)return;
                try
                {
                    var picker=new SaveFileDialog{Filter="候选和原件备份|*.zip",DefaultExt=".zip",AddExtension=true,FileName="FH5-Pad2Wheel-Steering-Candidate.zip",OverwritePrompt=true};
                    if(picker.ShowDialog(dialog)!=true)return;
                    Fh5SteeringCandidate.Export(picker.FileName,preview,chosen.Plan);
                    note.Text="已导出候选和原始备份。没有修改任何游戏文件。请按压缩包内说明和本人的同版本布局进行测试。";
                }
                catch(Exception error){note.Text=ConfigError(error);}
            },true);
            Identify(export,"fh5-steering-export");
            export.IsEnabled=false;
            slots.SelectionChanged+=(_,_)=>export.IsEnabled=preview!=null&&slots.SelectedItem is Fh5Choice;
            void LoadSelected()
            {
                preview=null;slots.ItemsSource=null;export.IsEnabled=false;
                if(paths.SelectedItem is not string path)return;
                try
                {
                    preview=Fh5SteeringCandidate.Read(path,game.Platform);
                    slots.ItemsSource=preview.Plans.Select(p=>new Fh5Choice(p,$"自定义方向盘 {p.Slot}：vJoy 转向轴 Index {p.OldIndex} → 0（X）")).ToArray();
                    note.Text=preview.Plans.Length==0?(preview.AlreadyCorrect>0?"已发现转向绑定在 vJoy X；无效方向盘配置应检查必填动作，不重复改写。":"没有明确兼容的 vJoy 自定义方向盘布局。请先到游戏内轮盘布局页用键盘左右键创建/选择布局并补齐必填动作；不要套用 FH4 或安装文件。"):
                        "请选择要处理的已保存方向盘布局。转向以外的现有绑定不变，原始文件完整保留；不等于 Xbox 原生默认键位。";
                }
                catch(Exception error){note.Text=ConfigError(error);}
            }
            paths.SelectionChanged+=(_,_)=>LoadSelected();
            var manual=Action("手动选择输入文件…",()=>
            {
                var picker=new OpenFileDialog{Filter="FH5 玩家输入 Profiles|InputTranslationManager.Profiles;InputTranslationManager_Profiles.Profiles;Profiles",CheckFileExists=true,DereferenceLinks=false};
                if(found.Length==1)picker.InitialDirectory=Path.GetDirectoryName(found[0]);
                if(picker.ShowDialog(dialog)!=true)return;
                paths.ItemsSource=found.Append(picker.FileName).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                paths.SelectedItem=picker.FileName;
            });
            Identify(manual,"fh5-player-manual");
            Add(body,manual,24,243,181,34);
            Add(body,export,612,439,202,38);
            if(found.Length==1)paths.SelectedIndex=0;
            ShowOwnedDimmed(dialog);
        }
        catch(Exception error){Banner(ConfigError(error));}
    }
    private sealed record Fh5Choice(Fh5SteeringCandidate.Plan Plan,string Label);
}
