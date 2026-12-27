using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Kp40Mapped;
namespace G7Pro;

internal sealed partial class MainWindow
{
    private bool ConfirmMappedExperiment(Window parent,out bool reverse)
    {
        reverse=false;var dialog=Dialog("北通鲲鹏40 · 官方映射实验",610,386);dialog.Owner=parent;
        var body=(Canvas)dialog.Content;
        Add(body,Text("这不是原生六轴，先核对一次本轮设备",20,strong:true),24,66,562,35);
        Add(body,Text("仅原装 2.4G 接收器 20BC:5127 / USB REV0100。保持已启用的官方体感→左摇杆；正常退出北通客户端、更新程序和其他试验工具。仅输出映射比例及油刹，原物理按键不复制。",14,colors.Muted),24,108,556,88);
        var confirm=new CheckBox{Content=new TextBlock{Text="已确认手柄固件 1.2.2 / 接收器 1.1.8，官方体感→左摇杆、原装 2.4G",TextWrapping=TextWrapping.Wrap,Width=520},Foreground=colors.Ink,FontSize=13};
        Add(body,confirm,24,204,560,38);Identify(confirm,"kp40-experiment-confirm");
        var inverted=new CheckBox{Content="官方映射方向相反时才勾选反转",Foreground=colors.Ink,FontSize=14};
        Add(body,inverted,24,242,555,32);Identify(inverted,"kp40-experiment-reverse");
        Add(body,Text("临时实验，不改已保存方案、不改厂商配置、不自动隐藏手柄。真实游戏输出尚待验证。",13,colors.Warm),24,281,560,30);
        bool accepted=false;var go=Action("检测本轮设备",()=>{if(confirm.IsChecked==true){accepted=true;dialog.Close();}},true);go.IsEnabled=false;
        confirm.Checked+=(_,_)=>go.IsEnabled=true;confirm.Unchecked+=(_,_)=>go.IsEnabled=false;
        Add(body,Action("取消",dialog.Close),327,326,104,39);Add(body,go,441,326,144,39);Identify(go,"kp40-experiment-accept");
        dialog.ShowDialog();reverse=accepted&&inverted.IsChecked==true;return accepted;
    }
    private Func<Telemetry> mappedDialogFixture;
    private Action<string> mappedDialogRequestFixture;
    internal void VerifyMappedDialog(Func<Telemetry> read,Action<string> send)
    {
        if(!verifying)throw new InvalidOperationException();
        mappedDialogFixture=read;mappedDialogRequestFixture=send;
        try{OpenMappedCalibration();}finally{mappedDialogFixture=null;mappedDialogRequestFixture=null;}
    }
    internal void VerifyMappedProfilePage(){if(!verifying)throw new InvalidOperationException();Navigate("fh4");}
    internal void VerifyRestorePhysicalGauge()
    {
        if(!verifying)throw new InvalidOperationException();sampleMap=DeviceMap.Default;
    }
    private void OpenMappedCalibration()
    {
        bool fixture=verifying&&mappedDialogFixture!=null&&mappedDialogRequestFixture!=null;
        if((!fixture&&!engine.Busy)||!Map.IsKp40Trial){Banner("先明确连接本轮北通官方映射实验。");return;}
        Telemetry Read()=>fixture?mappedDialogFixture():engine.State;
        void Send(string request){if(fixture)mappedDialogRequestFixture(request);else engine.Request(request);}
        var dialog=Dialog("北通映射确认 · 仅本次",620,392);if(IsVisible)dialog.Owner=this;var body=(Canvas)dialog.Content;
        Add(body,Text("官方映射  /  非真实物理角度",21,strong:true),24,67,568,35);
        var step=Text("等待映射输入…",15,colors.Ready,strong:true);Add(body,step,24,110,570,28);
        var prompt=Text("先摆正，松开全部输入。",17,colors.Ink,strong:true);Add(body,prompt,24,148,568,99);
        var position=Text("映射比例 —",15,colors.Muted);Add(body,position,24,252,568,27);
        var gameHint=Text("",13,colors.Muted);Add(body,gameHint,24,286,568,42);
        bool armPending=false;
        long oldRequests=0,oldAccepted=0,oldFound=0,submittedAt=0;
        // A closed/abandoned pending request may not become a delayed output authorization.
        // Revocation is immediate and read-only; the ordinary Engine owns cleanup.
        void AbortPending()
        {
            if(!armPending)return;
            armPending=false;
            if(!fixture)engine.InvalidateMapped(Kp40InputFault.Cancelled);
        }
        var cancel=Action("返回",()=>{AbortPending();dialog.Close();});Add(body,cancel,24,342,98,38);
        var start=Action("开始校准",()=>Send("mapped-calibrate"),true);Add(body,start,135,342,176,38);Identify(start,"kp40-mapped-calibrate");
        Button arm=null;
        arm=Action("完成校准并启用方向盘",()=>
        {
            var view=Read();if(armPending||!view.MappedCanArm||!Current.Allowed)return;
            oldRequests=view.MappedProgress?.ArmRequests??0;oldAccepted=view.MappedProgress?.ArmsAccepted??0;oldFound=view.MappedProgress?.UniqueTargetFinds??0;
            armPending=true;submittedAt=System.Diagnostics.Stopwatch.GetTimestamp();arm.IsEnabled=false;
            // Keep the actual modal in the foreground until the Engine acknowledges
            // this specific click and retains the unique selected game lifetime.
            Send("mapped-arm:"+Current.Id);
        },true);Add(body,arm,323,342,271,38);Identify(arm,"kp40-mapped-arm");
        dialog.Closing+=(_,_)=>AbortPending();
        bool alive=true;int shownCue=0;EventHandler rendering=null;
        void Unhook(){if(rendering!=null){CompositionTarget.Rendering-=rendering;rendering=null;}}
        var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(50)};
        void Update()
        {
            var s=Read();
            step.Text=s.Stage switch{1=>"01  确认中心",2=>"02  确认真实左右方向",4=>"03  已确认映射 · 非六轴",_=>"等待本次实验确认"};
            prompt.Text=s.Message;
            position.Text=s.Fresh&&s.MappedPosition is double p?$"映射比例 {(p>.02?"右 →":p<-.02?"← 左":"居中")} {p:+0.0%;-0.0%;0.0%}  ·  当前{(s.Live?"正在输出":"未输出")}":"映射比例 —  ·  未输出";
            gameHint.Text=Current.Allowed?$"所选游戏：{Current.Name} · 请先运行；完成校准启用后切回游戏。物理按键保留。":$"所选游戏：{Current.Name} · 未加白名单。可先返回游戏页启用；中心验证不会丢失。";
            if(armPending)
            {
                var receipt=MappedRunUi.ArmReceipt(s,oldRequests,oldAccepted,oldFound);
                if(receipt==MappedArmReceipt.Accepted)
                {
                    armPending=false;dialog.Close();return;
                }
                if(receipt==MappedArmReceipt.Denied)
                    armPending=false; // No extra calibration or automatic retry.
                else if(!s.Running||!s.Fresh||((s.MappedProgress?.ArmRequests??0)<=oldRequests&&
                    (System.Diagnostics.Stopwatch.GetTimestamp()-submittedAt)/(double)System.Diagnostics.Stopwatch.Frequency>5))
                {
                    AbortPending();prompt.Text="未及时确认本轮启用，已安全撤销。请查看状态，不会自动输出。";
                }
                else if((s.MappedProgress?.ArmsAccepted??0)<=oldAccepted)
                    prompt.Text="正在确认本次启用请求，请保持摆正并松开输入。";
                else prompt.Text="已接受启用请求，正在核对所选游戏；尚未输出。";
            }
            cancel.Content=armPending?"取消本轮":"返回";
            start.IsEnabled=!armPending&&s.Running&&s.Fresh&&!s.Live&&!s.MappedArmed&&s.Stage==0;
            arm.Content=armPending?"正在确认所选游戏…":"完成校准并启用方向盘";
            arm.IsEnabled=!armPending&&s.Running&&s.MappedCanArm&&Current.Allowed;
            if(s.MappedCue==shownCue)return;
            shownCue=s.MappedCue;Unhook();if(shownCue==0)return;
            int cue=shownCue;
            // The actual modal and its current cue must be laid out and rendered.
            // A later cue, focus change or closed modal cannot acknowledge this one.
            rendering=(_,_)=>
            {
                Unhook();dialog.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(()=>
                {if(alive&&dialog.IsVisible&&dialog.IsActive&&shownCue==cue&&Read().MappedCue==cue)
                    Send("mapped-ack:"+cue); }));
            };
            CompositionTarget.Rendering+=rendering;
        }
        timer.Tick+=(_,_)=>Update();dialog.Loaded+=(_,_)=>{Update();timer.Start();};
        dialog.Closed+=(_,_)=>{alive=false;timer.Stop();Unhook();if(Read().Stage is 1 or 2)Send("mapped-cancel");};
        dialog.ShowDialog();
    }

    [StructLayout(LayoutKind.Sequential)] private struct MappedDeviceFilter{internal int Size,Type,Reserved;internal Guid Class;internal short Name;}
    [DllImport("hid.dll",ExactSpelling=true)] private static extern void HidD_GetHidGuid(out Guid guid);
    [DllImport("user32.dll",EntryPoint="RegisterDeviceNotificationW",ExactSpelling=true)] private static extern nint RegisterDeviceNotification(nint recipient,ref MappedDeviceFilter filter,uint flags);
    [DllImport("user32.dll",ExactSpelling=true)] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool UnregisterDeviceNotification(nint handle);
    [DllImport("wtsapi32.dll",ExactSpelling=true)] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool WTSRegisterSessionNotification(nint hwnd,uint flags);
    [DllImport("wtsapi32.dll",ExactSpelling=true)] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool WTSUnRegisterSessionNotification(nint hwnd);
    private nint mappedNotification,mappedSessionHwnd;
    private bool EnableMappedNotifications()
    {
        if(verifying)return true; // normal verification never opens an actual source or driver
        if(mappedNotification!=0&&mappedSessionHwnd!=0)return true;
        if(hook==null)return false;
        try
        {
            HidD_GetHidGuid(out Guid guid);var filter=new MappedDeviceFilter{Size=Marshal.SizeOf<MappedDeviceFilter>(),Type=5,Class=guid};
            mappedNotification=RegisterDeviceNotification(hook.Handle,ref filter,0);
            if(WTSRegisterSessionNotification(hook.Handle,0))mappedSessionHwnd=hook.Handle;
            if(mappedNotification==0||mappedSessionHwnd==0){DisableMappedNotifications();return false;}
            return true;
        }
        catch{DisableMappedNotifications();return false;}
    }
    private void DisableMappedNotifications()
    {
        if(mappedNotification!=0){UnregisterDeviceNotification(mappedNotification);mappedNotification=0;}
        if(mappedSessionHwnd!=0){WTSUnRegisterSessionNotification(mappedSessionHwnd);mappedSessionHwnd=0;}
    }
    private void MappedWindowMessage(int msg,IntPtr wParam)
    {
        if(mappedNotification==0&&!Map.IsKp40Trial)return;
        long w=wParam.ToInt64();
        if(msg==0x0219&&w is 7 or 0x8000 or 0x8004)engine.InvalidateMapped(Kp40InputFault.DeviceChanged);
        if(msg==0x0218&&w is 4 or 7 or 18)engine.InvalidateMapped(Kp40InputFault.PowerChanged);
        if(msg==0x02b1&&w is 2 or 4 or 6 or 7)engine.InvalidateMapped(Kp40InputFault.SessionChanged);
    }
}
