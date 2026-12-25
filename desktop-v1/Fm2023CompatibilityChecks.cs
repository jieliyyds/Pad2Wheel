using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using static G7Pro.Fm2023Compatibility;
namespace G7Pro;

internal static class Fm2023CompatibilityChecks
{
    internal static bool Verify(MainWindow win,Profiles lab)
    {
        State[] states=[new(false,-1,Ffb.Unknown),new(true,3,Ffb.Unknown),new(true,2,Ffb.Off),
            new(true,1,Ffb.Unknown),new(true,0,Ffb.Off),new(true,1,Ffb.Off),new(true,1,Ffb.On)];
        if(states.Select(OfferFfb).Where((x,i)=>x!=(i==4||i==5)).Any()||
            states.Select(Stage).Distinct().Count()!=6||
            !Repair(states[5]).Contains("仅当游戏没有方向盘入口")||!Repair(states[5]).Contains("不点 Reset All")||
            Repair(states[6]).Contains("Configure vJoy"))return false;
        var game=lab.Games.Single(g=>g.Id=="fm2023");
        if(!GameSteps(game with{Platform=GamePlatform.Steam}).Contains("本游戏属性 → 控制器禁用 Steam 输入")||
           !GameSteps(game with{Platform=GamePlatform.Xbox}).Contains("不需要 Steam Input")||
           GameSteps(game with{Platform=GamePlatform.Xbox}).Contains("属性 → 控制器禁用")||
           !Classic.Contains("B 升挡、X 降挡")||!Classic.Contains("不会改写"))return false;
        static IEnumerable<DependencyObject> Walk(DependencyObject parent)
        {
            yield return parent;
            foreach(var child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>())
                foreach(var node in Walk(child))yield return node;
        }
        static T Find<T>(DependencyObject p,string id) where T:DependencyObject=>
            Walk(p).OfType<T>().Single(x=>AutomationProperties.GetAutomationId(x)==id);
        bool passed=false;
        Exception failure=null;
        int reads=0;
        try
        {
            // Click the actual game's help button. Only the inspection source is
            // replaced; window construction, click handlers and recheck are real.
            win.VerifyFmHelpWindow=g=>{
                var d=win.Fm2023HelpDialog(g,()=>reads++==0 ? states[5] : states[6]);
                d.Loaded+=(_,_)=>d.Dispatcher.BeginInvoke(DispatcherPriority.Normal,new Action(()=>{
                    try
                    {
                        var body=(DependencyObject)d.Content;
                        var status=Find<TextBlock>(body,"fm-status");
                        var repair=Find<TextBlock>(body,"fm-repair");
                        passed=status.Text.Contains("关闭")&&repair.Text.Contains("Configure vJoy")&&reads==1;
                        Find<Button>(body,"fm-recheck").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        passed=passed&&reads==2&&status.Text.Contains("已开启")&&!repair.Text.Contains("Configure vJoy");
                    }
                    catch(Exception e){failure=e;}
                    finally{d.Close();}
                }));
                return d;
            };
            var page=win.VerifyPage("fm2023",new Telemetry("未启动"));
            Find<Button>(page,"forza-input-help").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        finally{win.VerifyFmHelpWindow=null;}
        if(failure!=null)throw failure;
        return passed;
    }
}
