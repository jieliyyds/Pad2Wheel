using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using G7Probe;

namespace G7Pro;

internal sealed partial class MainWindow
{
    private bool Prepare109CControls(HomeInputTicket selected)
    {
        try
        {
            using var source=G7GameInput.Open(default,allowUnmapped:true);
            if(source.Fingerprint!=selected.Root)throw new UserIssue("所选 G7 Pro 接收器已经改变。未启动。");
            if(!source.NeedsCapture)return true;
            string[] names=["A","B","X","Y","LB","RB","View（左小键）","Menu（右小键）","左摇杆按下（LS）","右摇杆按下（RS）","十字键上","十字键下","十字键左","十字键右"];
            int[] codes=new int[14];
            int position=0, neutral=-1, previous=-1, count=0;
            bool waitRelease=true, completed=false;
            int acceptedCode=-1;
            var dialog=new Window{Owner=this,Title="G7 Pro 首次按键识别",Width=520,Height=260,WindowStartupLocation=WindowStartupLocation.CenterOwner,ResizeMode=ResizeMode.NoResize};
            var panel=new StackPanel{Margin=new Thickness(24)};
            var prompt=new TextBlock{Text="先松开手柄所有按键、方向键和扳机。",FontSize=22,TextWrapping=TextWrapping.Wrap};
            var note=new TextBlock{Text="跟随提示依次按下并松开14个按键。成功后保存在本机，下次无需重复；识别期间无输出。",FontSize=14,Margin=new Thickness(0,18,0,18),TextWrapping=TextWrapping.Wrap};
            var cancel=new Button{Content="取消（不启动）",Width=160,Height=34,HorizontalAlignment=HorizontalAlignment.Right};
            panel.Children.Add(prompt);panel.Children.Add(note);panel.Children.Add(cancel);dialog.Content=panel;
            cancel.Click+=(_,_)=>dialog.Close();
            var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(45)};
            int failures=0;
            timer.Tick+=(_,_)=>
            {
                if(!source.TryCaptureSample(out var buttons,out int state))
                {
                    count=0;previous=-1;acceptedCode=-1;waitRelease=true;
                    if(++failures>=100){timer.Stop();prompt.Text="输入已断开、变化或扳机未释放。请取消，本次未启动。";}
                    return;
                }
                failures=0;
                if(neutral<0)
                {
                    if(buttons.Any(b=>b!=0)){count=0;previous=-1;return;}
                    if(previous!=state){previous=state;count=0;}
                    if(++count<8)return;
                    neutral=state;count=0;previous=-1;waitRelease=false;prompt.Text=$"1/14 只按 {names[0]}，保持一下。";return;
                }
                int code=GameInputGenericLayout.CaptureCode(buttons,state,neutral,position>=10);
                // An overlap or a second input before release invalidates this step.
                // Never slide from a chord into accepting the last held button.
                if(code==-2 || (waitRelease && acceptedCode>=0 && code>=0 && code!=acceptedCode))
                {
                    acceptedCode=-1;waitRelease=true;count=0;previous=-2;
                    prompt.Text=$"请完全松开，再单独按 {names[position]}。";return;
                }
                if(code!=previous){previous=code;count=0;}
                if(++count<5)return;
                if(waitRelease && code==-1)
                {
                    if(acceptedCode>=0)
                    {
                        codes[position++]=acceptedCode;
                        acceptedCode=-1;
                        if(position==14)
                        {
                            try
                            {
                                if(GameInputGenericLayout.FromCapture(codes,neutral)==null)
                                    throw new UserIssue("按键或方向键未能明确区分。");
                                source.RememberCapture(codes,neutral);
                                completed=true;dialog.Close();
                            }
                            catch(Exception error){timer.Stop();prompt.Text=Engine.Friendly(error)+" 未启动。";}
                            return;
                        }
                    }
                    waitRelease=false;count=0;
                    prompt.Text=$"{position+1}/14 只按 {names[position]}，保持一下。";
                }
                else if(!waitRelease && code>=0)
                {
                    if(codes.Take(position).Contains(code))
                    {
                        acceptedCode=-1;waitRelease=true;count=0;
                        prompt.Text=$"{position+1}/14 此输入已记录，请松开后按 {names[position]}。";return;
                    }
                    acceptedCode=code;waitRelease=true;count=0;prompt.Text="已识别，请完全松开。";
                }
            };
            dialog.Closed+=(_,_)=>timer.Stop();
            dialog.Loaded+=(_,_)=>timer.Start();
            dialog.ShowDialog();
            if(!completed)Banner("按键识别尚未完成，未启动。");
            return completed;
        }
        catch(Exception error){Banner(Engine.Friendly(error));return false;}
    }
}
