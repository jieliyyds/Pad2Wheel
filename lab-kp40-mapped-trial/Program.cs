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
        #if KP40_UI_FIXTURE
        if(args.Length==2&&args[0]=="--verify-ui-fixtures")
        {
            ApplicationConfiguration.Initialize();return TrialWindow.VerifyVisualFixtures(args[1]);
        }
#endif
        if(args.Length!=0)return 4;
        ApplicationConfiguration.Initialize();
        using var window=new TrialWindow();
        Application.Run(window);return 0;
    }
}
internal sealed class TrialWindow : Form
{
    private static readonly Color Background=Color.FromArgb(23,30,39),Panel=Color.FromArgb(49,65,81),
        TextLight=Color.FromArgb(242,247,252),Blue=Color.FromArgb(120,211,255),Amber=Color.FromArgb(255,214,117),
        Green=Color.FromArgb(127,237,174),Red=Color.FromArgb(255,140,140);
    private readonly ComboBox games=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=470,BackColor=Color.White,ForeColor=Color.FromArgb(18,25,32)};
    private readonly Button refresh=new(){Text="刷新游戏",AutoSize=true};
    private readonly CheckBox versions=new(){Text="已启用官方体感→左摇杆，原装2.4G，版本未改变（手柄1.2.2 / 接收器1.1.8）",AutoSize=true};
    private readonly CheckBox reverse=new(){Text="反转映射方向（官方方向相反时才选）",AutoSize=true};
    private readonly Button start=new(){Text="1  摆正后开始",AutoSize=true};
    private readonly Button play=new(){Text="2  启动试玩",AutoSize=true,Enabled=false};
    private readonly Button stop=new(){Text="停止并保存报告",AutoSize=true,Enabled=false};
    private readonly Button open=new(){Text="打开报告",AutoSize=true,Enabled=false};
    private readonly Button copy=new(){Text="复制报告",AutoSize=true,Enabled=false};
    private readonly Label stage=new(){AutoSize=false,Height=45,Dock=DockStyle.Fill,Font=new Font("Microsoft YaHei UI",17,FontStyle.Bold)};
    private readonly Label status=new(){AutoSize=false,Height=91,Dock=DockStyle.Fill,ForeColor=TextLight,Font=new Font("Microsoft YaHei UI",12)};
    private readonly Label axis=new(){AutoSize=false,Height=39,Dock=DockStyle.Fill,ForeColor=Blue,Font=new Font("Microsoft YaHei UI",15)};
    private readonly Label counts=new(){AutoSize=false,Height=34,Dock=DockStyle.Fill,ForeColor=TextLight};
    private readonly Label reportStatus=new(){AutoSize=false,Height=40,Dock=DockStyle.Fill,ForeColor=TextLight};
    private readonly ProgressBar left=new(){Minimum=0,Maximum=255,Dock=DockStyle.Fill};
    private readonly ProgressBar right=new(){Minimum=0,Maximum=255,Dock=DockStyle.Fill};
    private readonly System.Windows.Forms.Timer timer=new(){Interval=33};
    private TrialService? service;
    private nint notification;
    private bool sessionNotification,closing,reportHandled,reportCloseWarned;
    private string? savedReport,reportText;
    private int displayedCue;
    private static void Style(Button b)
    {
        b.Font=new Font("Microsoft YaHei UI",12,FontStyle.Bold);
        b.FlatStyle=FlatStyle.Flat;b.UseVisualStyleBackColor=false;b.BackColor=Panel;b.ForeColor=TextLight;
        b.FlatAppearance.BorderColor=Color.FromArgb(119,157,187);b.FlatAppearance.MouseOverBackColor=Color.FromArgb(73,96,115);
        b.Padding=new Padding(12,6,12,6);b.MinimumSize=new Size(110,44);
    }
    internal TrialWindow()
    {
        Text="北通鲲鹏40 · 官方映射试玩 V3（三轴实验）";
        StartPosition=FormStartPosition.CenterScreen;MinimumSize=new(780,690);Size=new(880,770);
        Font=new Font("Microsoft YaHei UI",10);BackColor=Background;ForeColor=TextLight;
        var layout=new TableLayoutPanel{Dock=DockStyle.Fill,Padding=new Padding(18),ColumnCount=1,RowCount=14,AutoScroll=true};
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        Label note=new(){AutoSize=false,Dock=DockStyle.Fill,Height=55,Text="官方映射试玩：只输出方向、油门、刹车到现有 vJoy，按键仍由物理手柄直接交给游戏。不是原生六轴或900°。全程不改配置、不安装驱动、不自动防抢。"};
        layout.Controls.Add(note);
        FlowLayoutPanel select=new(){AutoSize=true,Dock=DockStyle.Fill,WrapContents=false};
        Style(refresh);select.Controls.Add(games);select.Controls.Add(refresh);layout.Controls.Add(select);
        versions.ForeColor=reverse.ForeColor=TextLight;layout.Controls.Add(versions);layout.Controls.Add(reverse);
        FlowLayoutPanel buttons=new(){AutoSize=true,Dock=DockStyle.Fill,WrapContents=false};
        foreach(var b in new[]{start,play,stop}){Style(b);buttons.Controls.Add(b);}
        layout.Controls.Add(buttons);layout.Controls.Add(stage);layout.Controls.Add(status);layout.Controls.Add(axis);layout.Controls.Add(counts);
        layout.Controls.Add(PedalRow("左扳机 / 刹车",left));layout.Controls.Add(PedalRow("右扳机 / 油门",right));
        FlowLayoutPanel reportButtons=new(){AutoSize=true,Dock=DockStyle.Fill};
        Style(open);Style(copy);reportButtons.Controls.Add(open);reportButtons.Controls.Add(copy);
        layout.Controls.Add(reportButtons);layout.Controls.Add(reportStatus);
        Controls.Add(layout);
        stage.Text="未开始 · 没有vJoy输出";stage.ForeColor=Amber;
        status.Text="先打开游戏，再刷新并选中游戏。保持原有映射，退出北通客户端及旧Pad2Wheel；自然摆正，全松输入后点击「1 摆正后开始」。";
        reportStatus.Text="停止后会在EXE同目录自动保存匿名TXT报告；可以一键打开或复制。";
        counts.Text="实际vJoy写入：0";
        refresh.Click+=(_,_)=>RefreshGames();start.Click+=(_,_)=>Begin();play.Click+=(_,_)=>service?.Play();
        stop.Click+=(_,_)=>service?.Stop();copy.Click+=(_,_)=>CopyReport();open.Click+=(_,_)=>OpenReport();
        timer.Tick+=(_,_)=>Render();timer.Start();Shown+=(_,_)=>RefreshGames();
    }
    private static Control PedalRow(string text,ProgressBar progress)
    {
        var row=new TableLayoutPanel{AutoSize=true,ColumnCount=2,Dock=DockStyle.Fill};
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,125));row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        row.Controls.Add(new Label{Text=text,AutoSize=true,ForeColor=TextLight});progress.Height=22;row.Controls.Add(progress);return row;
    }
    internal bool VerifyIdleNoDevice()
    {
        games.SelectedIndex=-1;versions.Checked=false;Begin();
        return service==null&&!play.Enabled&&!open.Enabled&&!copy.Enabled&&stage.Text.Contains("未开始")&&
            start.ForeColor!=start.BackColor&&games.ForeColor!=games.BackColor;
    }
    private void RefreshGames()
    {
        if(service is {Finished:false})return;
        var candidates=ForegroundWindows.Running();games.Items.Clear();foreach(var candidate in candidates)games.Items.Add(candidate);
        if(games.Items.Count==1)games.SelectedIndex=0;
        if(games.Items.Count==0)status.Text="没有发现运行中的白名单游戏。请先启动游戏，再刷新。本工具不会启动或修改任何游戏。";
    }
    private void Begin()
    {
        if(service is {Finished:false})return;
        if(service?.DriverBlocked==true||service?.CleanupUnconfirmed==true){status.Text="上一轮清理未确认或驱动超时。不要重复启动，请保留现有报告后关闭工具。";return;}
        if(notification==0||!sessionNotification){status.Text="Windows设备或会话事件订阅失败，拒绝开始。";return;}
        if(games.SelectedItem is not GameTarget game||!game.Whitelisted||!versions.Checked)
        {status.Text="请选择正在运行的白名单游戏，并确认原有映射及版本。";return;}
        if(MessageBox.Show(this,"现在请把手柄自然摆正，同时松开两个扳机及全部按键。点击「是」即明确确认本轮回中；工具会等待最多60秒，真实静稳后自动推进。请等待「可以转动」再按方向提示操作，每步最多15秒。\n本次实验仅映射转向、油门、刹车；物理按键由游戏自己读取。只有明确启动并进入选中游戏前台才会使用空闲vJoy 1号。继续吗？","确认摆正并同意本次实验",MessageBoxButtons.YesNo,MessageBoxIcon.Question)!=DialogResult.Yes)return;
        displayedCue=0;reportHandled=reportCloseWarned=false;savedReport=reportText=null;open.Enabled=copy.Enabled=false;
        reportStatus.Text="停止后自动保存本次匿名报告。";
        service=new(game,Handle,reverse.Checked);service.Start();Render();
    }
    private void CopyReport()
    {
        if(reportText==null)return;
        try{Clipboard.SetText(reportText);reportStatus.Text="匿名报告已复制，可直接粘贴发送，无须再次测试。";}
        catch{reportStatus.Text="复制失败，请点击打开报告或发送当前状态截图。";}
    }
    private void OpenReport()
    {
        if(savedReport==null)return;
        try{Process.Start(new ProcessStartInfo(savedReport){UseShellExecute=true});}
        catch{reportStatus.Text="打开失败，请复制报告；无需再次测试。";}
    }
    private void ApplyView(TrialView v,bool active,bool fresh,bool blocked,bool uncertain)
    {
        bool live=fresh&&v.Output;
        stage.Text=blocked?"驱动调用阻塞 · 清理未确认":uncertain?"清理未确认 · 禁止再次运行":
            v.Output&&!fresh?"输入已过期 · 正在安全停机":v.Stage;
        stage.ForeColor=blocked||uncertain||v.Output&&!fresh?Red:live?Green:Amber;
        status.Text=blocked&&active?"已撤销进一步输出，等待Windows返回并确认中性释放；不要强关或再次启动。":v.Text;
        axis.Text=fresh?$"物理映射转向 {(v.Axis>.02?"右 →":v.Axis<-.02?"← 左":"居中")} {v.Axis*100:+0.0;-0.0;0.0}%   ·   {(live?"当前vJoy会话":"仅物理预览 / 未输出")}":"物理映射转向 ―   ·   输入未验证或失效";
        counts.Text=$"本次累计 vJoy：获取/中性确认 {v.Acquires} | 实际写入 {v.Writes} | 非零三轴 {v.NonNeutralWrites} | 中性确认后释放 {v.Releases}";
        left.Value=fresh?v.LT:0;right.Value=fresh?v.RT:0;
        play.Enabled=active&&fresh&&!closing&&v.CanPlay;
        stop.Enabled=active;start.Enabled=!active&&!closing&&!blocked&&!uncertain;
    }
    private void Render()
    {
        var current=service;
        bool active=current is {Finished:false};
        refresh.Enabled=games.Enabled=versions.Enabled=reverse.Enabled=start.Enabled=!active&&!closing&&
            !(current?.DriverBlocked==true||current?.CleanupUnconfirmed==true);
        stop.Enabled=active;play.Enabled=false;
        if(current==null)return;
        var v=current.View;
        long now=WindowsReadOnly.Now;
        bool fresh=v.Fresh&&!current.DriverBlocked&&!current.CleanupUnconfirmed&&v.HostAt>=0&&now>=v.HostAt&&
            now-v.HostAt<=(v.Output?100:250);
        ApplyView(v,active,fresh,current.DriverBlocked,current.CleanupUnconfirmed);
        if(active&&v.Cue!=0&&v.Cue!=displayedCue)
        {
            stage.Refresh();status.Refresh(); // exact displayed controls, not human perception
            displayedCue=v.Cue;current.Ack(v.Cue);
        }
        if(current.Finished&&!reportHandled)
        {
            reportHandled=true;reportText=current.Report;
            if(!string.IsNullOrWhiteSpace(reportText))
            {
                savedReport=TrialReport.SaveUnique(AppContext.BaseDirectory,reportText);
                open.Enabled=savedReport!=null;copy.Enabled=true;
                reportStatus.Text=savedReport!=null?$"已自动保存到EXE同目录：{Path.GetFileName(savedReport)}（点打开或复制）":
                    "同目录保存未成功；点击「复制报告」即可，不用再次测试。";
            }
            else reportStatus.Text="报告不可用，请发送本窗口最终状态截图；不要再次测试。";
            if(closing){closing=false;status.Text+=" 已停止。报告入口在下方，可再次关闭窗口。";}
        }
    }

#if KP40_UI_FIXTURE
    // This code is compiled into a separate internal fixture only. The
    // production single EXE has no mock input/output entrypoint.
    internal static int VerifyVisualFixtures(string directory)
    {
        Directory.CreateDirectory(directory);
        using var window=new TrialWindow();
        window.Show();Application.DoEvents();window.timer.Stop();
        if(!window.VerifyIdleNoDevice())return 7;
        var samples=new (string,TrialView,bool,bool)[]
        {
            ("01-idle",new("先启动游戏，选中后摆正手柄再开始。",0,0,0,false,false,false,0,false,false,-1,"未开始 · 没有vJoy输出",0,0,0,0),false,false),
            ("02-real-center",new("保持正中不动：8/8份；稳定330/500ms。剩余49秒；自动推进。",.02,0,0,true,false,false,1,true,false,10,"步骤 1/2：回正并全松 · 物理手柄预览，未输出",0,0,0,0),true,true),
            ("03-direction",new("可以转动 → 缓慢向右转，保持直到下一提示。剩余12秒；尚未输出。",.45,0,0,true,false,false,2,true,false,10,"步骤 2/2：按提示转向 · 未输出",0,0,0,0),true,true),
            ("04-ready",new("映射已验证。点击启动试玩，30秒切回游戏。",0,0,0,true,false,true,0,true,false,10,"验证完成 · 当前未输出",0,0,0,0),true,true),
            ("05-waiting-game",new("等待所选游戏前台，回正并松开全部输入。",0,0,0,true,false,false,0,true,false,10,"等待所选游戏前台 · 未输出",0,0,0,0),true,true),
            ("06-writing-axes",new("当前仅三轴输出；按键由物理手柄自己处理。",-.43,180,125,true,false,false,0,true,true,10,"已输出到vJoy · 仅转向、油门、刹车",35,19,1,0),true,true),
            ("08-center-blocked",new("检测到右扳机未松开，请松开油门。剩余48秒；稳定后自动推进。尚未输出。",.01,0,155,true,false,false,1,true,false,10,"步骤 1/2：回正并全松 · 物理手柄预览，未输出",0,0,0,0),true,true),
            ("09-direction-wait",new("下一步向左：先保持正中，等待「可以转动」提示。",0,0,0,true,false,false,3,true,false,10,"步骤 2/2：按提示转向 · 未输出",0,0,0,0),true,true),
            ("07-stopped",new("用户停止：中性受理后释放；匿名报告已保存。",0,0,0,false,false,false,0,false,false,-1,"已停止 · 未输出",35,19,1,1),false,false)
        };
        foreach(var (name,v,active,fresh) in samples)
        {
            window.ApplyView(v,active,fresh,false,false);
            window.status.Text="【内部视觉夹具模拟状态 · 无真实设备输出】 "+v.Text;
            window.open.Enabled=window.copy.Enabled=name=="07-stopped";
            window.reportStatus.Text=name=="07-stopped"?"模拟：报告已自动保存（打开/复制）。":"模拟状态仅用于截图检查。";
            window.PerformLayout();window.Refresh();Application.DoEvents();
            using var bitmap=new Bitmap(window.Width,window.Height);
            window.DrawToBitmap(bitmap,new Rectangle(Point.Empty,bitmap.Size));
            bitmap.Save(Path.Combine(directory,name+".png"));
            if(window.stage.Text.Length==0||window.start.ForeColor==window.start.BackColor||
                window.play.ForeColor==window.play.BackColor||window.stage.Bounds.Bottom>window.ClientSize.Height)return 8;
        }
        return 0;
    }
#endif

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
        // The worker may finish just after the previous timer tick. Do not
        // let closing the window lose this session's already-final report.
        if(service is {Finished:true}&&!reportHandled)Render();
        if(service is {Finished:true}&&savedReport==null&&!reportCloseWarned)
        {
            e.Cancel=true;reportCloseWarned=true;
            reportStatus.Text=reportText!=null?"报告不能自动保存；先点击「复制报告」，再关闭即可，无须再次测试。":
                "报告不可用，请先保存最终状态截图；再次关闭即可，无须再次测试。";
            return;
        }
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
