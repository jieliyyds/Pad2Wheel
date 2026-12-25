using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace G7Pro;

internal sealed partial class MainWindow
{
    private Window BuildSupportSurveyWindow(Action<SupportAnswer> receive, SupportAnswer initial=null)
    {
        var dialog=Dialog("Pad2Wheel · 使用反馈",760,674);
        var body=(Canvas)dialog.Content;
        string group=Guid.NewGuid().ToString("N");
        Add(body,Text("你现在遇到什么情况？",24,strong:true),24,70,712,36);
        Add(body,Text("选最主要的一项即可，系统会自动整理相关诊断。",14,colors.Muted),24,109,712,29);
        SupportSurvey.Topic current=null;
        var categories=new List<RadioButton>();
        var observations=new List<RadioButton>();
        RadioButton Card(object value,string caption,string id,string groupName,int size=15)
        {
            var radio=new RadioButton {Content=caption,Tag=value,GroupName=groupName,
                FontSize=size,FontWeight=FontWeights.SemiBold,Foreground=colors.Ink,Background=colors.Recess,BorderBrush=colors.Edge,
                Template=(ControlTemplate)Templates["PlatformRadioFrame"],Cursor=Cursors.Hand,Focusable=true,IsTabStop=true};
            AutomationProperties.SetAutomationId(radio,id);
            return radio;
        }
        // The optional details are rebuilt after category changes, avoiding old answers from a different question.
        var detail=Text("选择上方情况，会出现一项补充问题。",17,colors.Muted,strong:true);
        Add(body,detail,24,339,712,30);
        var details=new Canvas{Width=712,Height=134};
        Add(body,details,24,377,712,134);
        var gamePanel=new Canvas{Width=712,Height=98,Visibility=Visibility.Collapsed};
        Add(body,gamePanel,24,518,712,98);
        Add(gamePanel,Text("反馈的是哪款游戏？（可不选）",14,colors.Muted),0,0,348,24);
        Add(gamePanel,Text("发行平台（可不选）",14,colors.Muted),364,0,348,24);
        ComboBox game=new(){FontSize=14,Foreground=SystemColors.WindowTextBrush,Background=SystemColors.WindowBrush,BorderBrush=colors.Edge,
            Padding=new Thickness(8,0,8,0),DisplayMemberPath="Label",SelectedValuePath="Id",IsEditable=false};
        var names=new List<SupportGameChoice>{new(null,"未选择 / 不确定")};
        names.AddRange(new[]{Profiles.Forza,Profiles.Truck}.Concat(GameCatalog.Entries.Select(x=>x.Profile))
            .Select(g=>new SupportGameChoice(g.Id,g.Name)));
        game.ItemsSource=names;game.SelectedIndex=0;
        AutomationProperties.SetAutomationId(game,"support-feedback-game");
        Add(gamePanel,game,0,28,348,42);
        ComboBox platform=new(){FontSize=14,Foreground=SystemColors.WindowTextBrush,Background=SystemColors.WindowBrush,BorderBrush=colors.Edge,
            Padding=new Thickness(8,0,8,0),DisplayMemberPath="Label",SelectedValuePath="Id",IsEditable=false};
        platform.ItemsSource=Enum.GetValues<GamePlatform>().Select(p=>new SupportPlatformChoice(p,GameCatalog.PlatformName(p)));
        platform.SelectedIndex=0;
        AutomationProperties.SetAutomationId(platform,"support-feedback-platform");
        Add(gamePanel,platform,364,28,348,42);
        var structure=new CheckBox{Content="自愿检查 Forza 安装配置结构（不导出文件）",Foreground=colors.Ink,FontSize=13,Visibility=Visibility.Collapsed};
        AutomationProperties.SetAutomationId(structure,"support-forza-structure");
        Add(gamePanel,structure,0,71,445,25);
        string localProfile=null;
        var chooseProfile=Action("可选：指定玩家布局…",()=>{
            var pick=new Microsoft.Win32.OpenFileDialog {Filter="输入 XML 或 Profiles (*.xml;*.Profiles)|*.xml;*.Profiles",CheckFileExists=true,Multiselect=false};
            if(pick.ShowDialog(dialog)==true){localProfile=pick.FileName;structure.IsChecked=true;}
        });
        AutomationProperties.SetAutomationId(chooseProfile,"support-forza-profile");
        Add(gamePanel,chooseProfile,455,71,257,25);
        void UpdateStructure()
        {
            bool available=current!=null&&ForzaSupportProfile.Available(current.Id,game.SelectedValue as string,
                platform.SelectedValue is GamePlatform p?p:GamePlatform.Unknown);
            structure.Visibility=chooseProfile.Visibility=available?Visibility.Visible:Visibility.Collapsed;
            if(!available){structure.IsChecked=false;localProfile=null;}
        }
        game.SelectionChanged+=(_,_)=>{structure.IsChecked=false;localProfile=null;UpdateStructure();};
        platform.SelectionChanged+=(_,_)=>{structure.IsChecked=false;localProfile=null;UpdateStructure();};
        var next=Action("生成并预览诊断  ›",()=>{
            if(current==null)return;
            var observation=observations.FirstOrDefault(x=>x.IsChecked==true)?.Tag is SupportObservation o?o:SupportObservation.Unknown;
            receive(SupportSurvey.Normalize(new(current.Id,observation,
                current.GameContext && game.SelectedItem is SupportGameChoice g?g.Id:null,
                current.GameContext && platform.SelectedItem is SupportPlatformChoice p?p.Id:GamePlatform.Unknown,structure.IsChecked==true,localProfile)));
            dialog.Close();
        },true);
        AutomationProperties.SetAutomationId(next,"support-feedback-next");
        next.IsEnabled=false;
        Add(body,Action("取消",dialog.Close),24,621,94,40);
        Add(body,next,485,621,251,40);
        void Pick(SupportSurvey.Topic topic)
        {
            if(current?.Id==topic.Id)return;
            current=topic;
            detail.Foreground=colors.Ink;detail.Text=topic.Question;
            details.Children.Clear();observations.Clear();
            var choices=topic.Choices.Append(new SupportSurvey.Choice(SupportObservation.Unknown,"不确定 / 未核对")).ToArray();
            for(int i=0;i<choices.Length;i++)
            {
                var c=choices[i];
                var card=Card(c.Id,c.Label,"support-observation-"+c.Id,group+"-observation",14);
                observations.Add(card);
                Add(details,card,i%2*364,i/2*45,348,39);
            }
            observations.Last().IsChecked=true;
            game.SelectedIndex=0;platform.SelectedIndex=0;
            gamePanel.Visibility=topic.GameContext?Visibility.Visible:Visibility.Collapsed;
            UpdateStructure();next.IsEnabled=true;
        }
        for(int i=0;i<SupportSurvey.Topics.Count;i++)
        {
            var item=SupportSurvey.Topics[i];
            var card=Card(item.Id,item.Label,"support-category-"+item.Id,group+"-category");
            card.Checked+=(_,_)=>Pick(item);
            categories.Add(card);
            Add(body,card,24+i%2*364,145+i/2*46,348,41);
        }
        // When returning from the preview restore only the previously accepted finite choices.
        if(SupportSurvey.Normalize(initial) is { } previous)
        {
            categories.Single(b=>Equals(b.Tag,previous.Category)).IsChecked=true;
            observations.Single(b=>Equals(b.Tag,previous.Observation)).IsChecked=true;
            if(previous.GameId!=null)game.SelectedValue=previous.GameId;
            platform.SelectedValue=previous.Platform;
            structure.IsChecked=previous.ShareForzaStructure;localProfile=previous.ForzaLocalFile;
        }
        return dialog;
    }

    private sealed record SupportGameChoice(string Id,string Label);
    private sealed record SupportPlatformChoice(GamePlatform Id,string Label);
    internal Window VerifySupportSurveyWindow(Action<SupportAnswer> receive, SupportAnswer initial=null) =>
        BuildSupportSurveyWindow(receive,initial);
}
