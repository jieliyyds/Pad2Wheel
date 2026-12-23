using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using G7Probe;

namespace G7Pro;

internal sealed partial class MainWindow
{
    internal delegate bool G7CaptureRead(out float[] axes,out byte[] buttons,out int state);
    private bool PrepareG7Controls(HomeInputTicket selected)
    {
        try
        {
            using var source=G7GameInput.Open(default,allowUnmapped:true,product:selected.Product);
            if(source.Fingerprint!=selected.Root||source.ReceiverProduct!=selected.Product)
                throw new UserIssue("所选 G7 Pro 接收器已经改变。未启动。");
            if(!source.NeedsCapture)return true;
            bool completed=ShowG7Capture(source.NeedsAxisCapture,source.TryCaptureRaw,
                (codes,neutral,left,right)=>source.RememberCapture(codes,neutral,left,right));
            if(!completed)Banner("输入识别尚未完成，未启动。");
            return completed;
        }
        catch(Exception error){Banner(Engine.Friendly(error));return false;}
    }

    internal Action<Window> VerifyG7CaptureOpened {get;set;}
    internal bool ShowG7Capture(bool learnAxes,G7CaptureRead read,
        Action<int[],int,GameInputGenericLayout.TriggerAxis?,GameInputGenericLayout.TriggerAxis?> persist)
    {
        var session=new G7InputCapture(learnAxes);
        bool completed=false;
        var dialog=Dialog(learnAxes?"G7 Pro 首次输入识别（1004）":"G7 Pro 首次按键识别",620,300);
        var body=(Canvas)dialog.Content;
        var prompt=Text(session.Prompt,21,strong:true);Add(body,prompt,24,68,570,82);
        var note=Text(learnAxes?"先识别左右扳机，再依次按下并松开 14 个按键。成功后保存在本机，下次不必重复；此过程中不输出游戏。":
            "依次按下并松开 14 个按键。成功后保存在本机，下次不必重复；此过程中不输出游戏。",14,colors.Muted);
        Add(body,note,24,158,570,68);
        Add(body,Action("取消（不启动）",dialog.Close),424,243,170,36);
        var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(45)};
        int failures=0;
        timer.Tick+=(_,_) =>
        {
            if(!read(out var axes,out var buttons,out int state))
            {
                session.Missing();
                if(++failures>=100){timer.Stop();prompt.Text="输入已断开或发生变化。请取消，本次未启动。";}
                return;
            }
            failures=0;session.Sample(axes,buttons,state);prompt.Text=session.Prompt;
            if(!session.Complete)return;
            try
            {
                if(GameInputGenericLayout.FromCapture(session.Codes,session.Neutral,session.Left.Index,session.Right.Index,session.Left.Invert,session.Right.Invert)==null)
                    throw new UserIssue("扳机、按键或方向键未能明确区分。");
                persist(session.Codes,session.Neutral,learnAxes?session.Left:null,learnAxes?session.Right:null);
                completed=true;dialog.Close();
            }
            catch(Exception error){timer.Stop();prompt.Text=Engine.Friendly(error)+" 未启动。";}
        };
        dialog.Closed+=(_,_)=>timer.Stop();
        dialog.Loaded+=(_,_)=>timer.Start();
        if(verifying)VerifyG7CaptureOpened?.Invoke(dialog);
        ShowOwnedDimmed(dialog);
        return completed;
    }
}
