using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
namespace Kp40Mapped.Trial;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        // Explicit read-only actual driver API smoke; no Acquire or Update.
        // Never invoke this in a normal player launch or a no-driver CI.
        if(args.SequenceEqual(new[]{"--verify-vjoy-readonly"}))
        {
            try
            {
                using var guard=new Mutex(false,@"Global\OpenBot.G7ProWheelM1.Control");
                bool held;try{held=guard.WaitOne(0);}catch(AbandonedMutexException){held=true;}
                if(!held)return 2;
                try{Console.WriteLine(VJoyTrialSink.ProbeReadOnly());return 0;}
                finally{guard.ReleaseMutex();}
            }
            catch(Exception e){Console.WriteLine(e.Message);return 3;}
        }
        if(args.SequenceEqual(new[]{"--verify-idle-no-device"}))
        {
            ApplicationConfiguration.Initialize();
            using var fixture=new TrialWindow();fixture.Show();Application.DoEvents();
            return fixture.VerifyIdleNoDevice()?0:5;
        }
        if(args.Length!=0)return 4;
        ApplicationConfiguration.Initialize();
        using var window=new TrialWindow();
        Application.Run(window);return 0;
    }
}
internal sealed class TrialWindow : Form
{
    private readonly ComboBox games=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=560};
    private readonly Button refresh=new(){Text="刷新运行中的游戏",AutoSize=true};
    private readonly CheckBox versions=new(){Text="已启用官方体感→左摇杆，原装2.4G，版本未改变（手柄1.2.2 / 接收器1.1.8）",AutoSize=true};
    private readonly CheckBox reverse=new(){Text="反转映射方向（如果官方方向相反）",AutoSize=true};
    private readonly Button start=new(){Text="开始一次验证",AutoSize=true};
    private readonly Button center=new(){Text="确认回中",AutoSize=true,Enabled=false};
    private readonly Button play=new(){Text="启动试玩",AutoSize=true,Enabled=false};
    private readonly Button stop=new(){Text="停止",AutoSize=true,Enabled=false};
    private readonly Label status=new(){AutoSize=false,Height=66,Dock=DockStyle.Fill,ForeColor=Color.White};
    private readonly Label axis=new(){AutoSize=false,Height=45,Dock=DockStyle.Fill,ForeColor=Color.FromArgb(120,211,255),Font=new Font("Segoe UI",18)};
    private readonly ProgressBar left=new(){Minimum=0,Maximum=255,Dock=DockStyle.Fill};
    private readonly ProgressBar right=new(){Minimum=0,Maximum=255,Dock=DockStyle.Fill};
    private readonly System.Windows.Forms.Timer timer=new(){Interval=33};
    private TrialService? service;
    private nint notification;
    private bool sessionNotification,closing;
    private int displayedCue;
    internal TrialWindow()
    {
        Text="北通鲲鹏40 · 官方映射试玩（实验）";
        StartPosition=FormStartPosition.CenterScreen;MinimumSize=new(750,495);Size=new(850,560);
        Font=new Font("Microsoft YaHei UI",10);
        BackColor=Color.FromArgb(23,30,39);ForeColor=Color.White;
        var layout=new TableLayoutPanel{Dock=DockStyle.Fill,Padding=new Padding(22),ColumnCount=1,RowCount=10,AutoScroll=true};
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        Label note=new(){AutoSize=false,Dock=DockStyle.Fill,Height=70,Text="实验功能：读取官方映射摇杆百分比及普通油刹，再映射到现有 vJoy。不是原生六轴、不是物理转角或900°。只允许选定的游戏前台输出；不要在正式Pad2Wheel运行时使用。无需修改驱动或防抢规则。"};
        layout.Controls.Add(note);
        FlowLayoutPanel select=new(){AutoSize=true,Dock=DockStyle.Fill,WrapContents=true};
        select.Controls.Add(games);select.Controls.Add(refresh);layout.Controls.Add(select);
        layout.Controls.Add(versions);layout.Controls.Add(reverse);
        FlowLayoutPanel buttons=new(){AutoSize=true,Dock=DockStyle.Fill};
        foreach(var button in new[]{start,center,play,stop})buttons.Controls.Add(button);
        layout.Controls.Add(buttons);layout.Controls.Add(status);layout.Controls.Add(axis);
        layout.Controls.Add(new Label{Text="左扳机 / 刹车",AutoSize=true});layout.Controls.Add(left);
        layout.Controls.Add(new Label{Text="右扳机 / 油门",AutoSize=true});layout.Controls.Add(right);
        Controls.Add(layout);
        status.Text="先打开想试玩的白名单游戏，然后在这里刷新并选择。退出官方客户端和旧Pad2Wheel；原有映射保持不变。";
        refresh.Click+=(_,_)=>RefreshGames();start.Click+=(_,_)=>Begin();
        center.Click+=(_,_)=>service?.Center();play.Click+=(_,_)=>service?.Play();
        stop.Click+=(_,_)=>service?.Stop();
        timer.Tick+=(_,_)=>Render();timer.Start();
        Shown+=(_,_)=>RefreshGames();
    }
    // Actual window entrypoint smoke: no selection, no confirmation,
    // no device acquisition and no hidden test input.
    internal bool VerifyIdleNoDevice()
    {
        games.SelectedIndex=-1;versions.Checked=false;Begin();
        return service==null&&!play.Enabled&&!center.Enabled;
    }
    private void RefreshGames()
    {
        if(service is {Finished:false})return;
        var candidates=ForegroundWindows.Running();games.Items.Clear();foreach(var candidate in candidates)games.Items.Add(candidate);
        if(games.Items.Count==1)games.SelectedIndex=0;
        if(games.Items.Count==0)status.Text="没有发现运行中的白名单游戏。请先启动游戏，再刷新；本工具不会启动或修改任何游戏。";
    }
    private void Begin()
    {
        if(service is {Finished:false})return;
        if(service?.DriverBlocked==true||service?.CleanupUnconfirmed==true){status.Text="上一轮驱动调用超时；请关闭本工具再检查vJoy，不要在当前实例重复启动。";return;}
        if(notification==0||!sessionNotification){status.Text="Windows设备或会话事件订阅失败，拒绝开始。";return;}
        if(games.SelectedItem is not GameTarget game||!game.Whitelisted||!versions.Checked)
        {status.Text="请选择正在运行的白名单游戏，并确认原有映射及版本。";return;}
        if(MessageBox.Show(this,"这是独立实验试玩。只能使用官方映射百分比，不代表原生六轴，也不证明游戏兼容。\n程序不会修改配置、固件、HidHide、驱动；只在该游戏前台并明确启动后使用空闲 vJoy 1号。是否继续？","明确同意实验",MessageBoxButtons.YesNo,MessageBoxIcon.Question)!=DialogResult.Yes)return;
        displayedCue=0;service=new(game,Handle,reverse.Checked);service.Start();Render();
    }
    private void Render()
    {
        var current=service;
        bool active=current is {Finished:false};
        refresh.Enabled=games.Enabled=versions.Enabled=reverse.Enabled=start.Enabled=!active&&!closing&&!(current?.DriverBlocked==true||current?.CleanupUnconfirmed==true);
        stop.Enabled=active;center.Enabled=play.Enabled=false;
        if(current!=null)
        {
            var v=current.View;
            status.Text=current.DriverBlocked&&!current.Finished?
                "vJoy调用尚未返回；已撤销进一步输出。请等待Windows返回以中性释放，勿强制关闭或重复启动。":v.Text;
            long now=WindowsReadOnly.Now;
            bool fresh=v.Fresh&&!current.DriverBlocked&&!current.CleanupUnconfirmed&&v.HostAt>=0&&now>=v.HostAt&&now-v.HostAt<=250;
            bool live=fresh&&v.Output&&now-v.HostAt<=100;
            axis.Text=fresh?$"映射转向 {v.Axis*100:+0.0;-0.0;0.0}%   ·   {(live?"输出中（实验）":"未输出")}":"映射转向 ―   ·   输入未验证或失效";
            left.Value=fresh?v.LT:0;right.Value=fresh?v.RT:0;
            center.Enabled=active&&fresh&&!closing&&v.CanCenter;play.Enabled=active&&fresh&&!closing&&v.CanPlay;
            if(active&&v.Cue!=0&&v.Cue!=displayedCue)
            {
                status.Refresh(); // cue actually dispatched and painted, not human perception
                displayedCue=v.Cue;current.Ack(v.Cue);
            }
            if(current.Finished&&closing){timer.Stop();BeginInvoke(Close);}
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Filter { internal int Size,Type,Reserved;internal Guid Class;internal short Name;}
    [DllImport("hid.dll",ExactSpelling=true)] private static extern void HidD_GetHidGuid(out Guid guid);
    [DllImport("user32.dll",EntryPoint="RegisterDeviceNotificationW",ExactSpelling=true)]
    private static extern nint RegisterDeviceNotification(nint recipient,ref Filter filter,uint flags);
    [DllImport("user32.dll",ExactSpelling=true)]
    [return:MarshalAs(UnmanagedType.Bool)] private static extern bool UnregisterDeviceNotification(nint handle);
    [DllImport("wtsapi32.dll",ExactSpelling=true)]
    [return:MarshalAs(UnmanagedType.Bool)] private static extern bool WTSRegisterSessionNotification(nint hwnd,uint flags);
    [DllImport("wtsapi32.dll",ExactSpelling=true)]
    [return:MarshalAs(UnmanagedType.Bool)] private static extern bool WTSUnRegisterSessionNotification(nint hwnd);
    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);HidD_GetHidGuid(out Guid guid);
        var filter=new Filter{Size=Marshal.SizeOf<Filter>(),Type=5,Class=guid};
        notification=RegisterDeviceNotification(Handle,ref filter,0);
        sessionNotification=WTSRegisterSessionNotification(Handle,0);
    }
    protected override void WndProc(ref Message m)
    {
        const int WM_DEVICECHANGE=0x0219,WM_POWERBROADCAST=0x0218,WM_WTSSESSION_CHANGE=0x02B1;
        long w=m.WParam.ToInt64();
        if(m.Msg==WM_DEVICECHANGE&&w is 0x0007 or 0x8000 or 0x8004)
            service?.Stop("设备拓扑发生变化，已撤销输出。");
        if(m.Msg==WM_POWERBROADCAST&&w is 4 or 7 or 18)
            service?.Stop("系统休眠/恢复，已撤销输出。");
        if(m.Msg==WM_WTSSESSION_CHANGE&&w is 2 or 4 or 6 or 7)
            service?.Stop("系统会话变化，已撤销输出。");
        base.WndProc(ref m);
    }
    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if(service is {Finished:false}){e.Cancel=true;closing=true;service.Stop("关闭工具，等待中性释放。");status.Text="正在结束，等待确认中性及释放。";return;}
        base.OnFormClosing(e);
    }
    protected override void OnHandleDestroyed(EventArgs e)
    {
        service?.Stop("窗口关闭。");
        if(notification!=0){UnregisterDeviceNotification(notification);notification=0;}
        if(sessionNotification){WTSUnRegisterSessionNotification(Handle);sessionNotification=false;}
        base.OnHandleDestroyed(e);
    }
}
