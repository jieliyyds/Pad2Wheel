using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using G7Probe;

namespace G7Pro;

// A short, opt-in observation only. Never starts the engine, claims vJoy,
// changes a pairing or stores mappings. No individual samples are exported.
internal sealed class ActiveDiagnosticSummary
{
    internal int Samples {get;private set;}
    private double[] min,max;
    private uint seenButtons;
    internal void Add(double[] values,uint buttons=0)
    {
        if(values.Any(v=>!double.IsFinite(v)))return;
        if(min==null){min=values.ToArray();max=values.ToArray();}
        if(values.Length!=min.Length)return;
        for(int i=0;i<values.Length;i++){min[i]=Math.Min(min[i],values[i]);max[i]=Math.Max(max[i],values[i]);}
        Samples++;seenButtons|=buttons;
    }
    internal string Changes(double threshold) => Samples<2?"未取得足够读数":string.Join(",",min.Select((v,i)=>max[i]-v>=threshold?(i+1).ToString():null).Where(v=>v!=null).DefaultIfEmpty("未见明显变化"));
    internal string Buttons => Samples==0?"未知":System.Numerics.BitOperations.PopCount(seenButtons).ToString();
    internal string Span(int channel,double threshold)=>Samples<2||channel>=min.Length?"未知":max[channel]-min[channel]>=threshold?"有变化":"未见明显变化";
}

internal sealed partial class MainWindow
{
    private static bool OffersActiveDiagnostic(SupportAnswer answer)=>answer?.Category is SupportCategory.Device or SupportCategory.Motion or SupportCategory.Controls or SupportCategory.Other;
    private Window ActiveDiagnosticDialog(SupportAnswer answer,Action<string[]> accepted,
        Func<IProgress<string>,CancellationToken,Task<string[]>> fixture=null,
        Func<Kp40OfficialMapping,IProgress<string>,CancellationToken,Task<string[]>> officialFixture=null)
    {
        bool motion=answer.Category==SupportCategory.Motion;
        var dialog=Dialog("可选 · 输入动作检测",660,motion?570:370);
        var body=(Canvas)dialog.Content;
        Add(body,Text("一次检测，按屏幕提示转动手柄、按扳机和按键。",19,strong:true),24,69,610,36);
        Add(body,Text("先退出游戏；只保留本次要测的手柄。检测不会启动方向盘输出，也不会保存按键映射。仅保存变化摘要。北通鲲鹏40候选只读采样，不向设备发送命令；唯一 8K 接收器仍使用原有临时心跳探测。",14,colors.Muted),24,112,610,65);
        var status=Text(motion?"北通鲲鹏40请选择下方官方对照（约 40 秒）；其他手柄可用普通检测。":"约 15–35 秒，只测可读输入，也可直接跳过。",15);
        Add(body,status,24,motion?402:192,610,83);
        var cancel=new CancellationTokenSource();bool running=false,closePending=false;
        Button startButton=null,skipButton=null,officialButton=null;
        ComboBox mapping=null;
        async Task Start(Kp40OfficialMapping? official)
        {
            running=true;startButton.IsEnabled=false;skipButton.IsEnabled=false;
            if(officialButton!=null)officialButton.IsEnabled=false;
            if(mapping!=null)mapping.IsEnabled=false;
            if(official.HasValue)dialog.Topmost=true;
            var progress=new Progress<string>(s=>{if(running&&!closePending)status.Text=s;});
            string[] evidence;
            try {
                // A connected phone is only observed through its existing immutable snapshot.
                var phone=phoneHost?.Steering==true&&phoneHost.Connected?phoneHost.Input:null;
                bool phoneSteering=phone!=null||Map.Steering==Source.Phone;
                if(official.HasValue)
                    evidence=officialFixture!=null?await officialFixture(official.Value,progress,cancel.Token):
                        await Task.Run(()=>CollectOfficialObservation(official.Value,phoneSteering,progress,cancel.Token));
                else evidence=fixture!=null?await fixture(progress,cancel.Token):await Task.Run(()=>CollectActiveDiagnostic(answer,phone,progress,cancel.Token));
            } catch(OperationCanceledException){evidence=[(official.HasValue?"Probe4":"主动动作检测")+"：玩家取消；没有完成。"];}
            catch(Exception e){evidence=[(official.HasValue?"Probe4":"主动动作检测")+"：读取未完成（"+e.GetType().Name+"）；未启动游戏输出。"];}
            finally{running=false;dialog.Topmost=false;}
            accepted(evidence);dialog.Close();
        }
        startButton=Action("开始动作检测",async()=>await Start(null),!motion);
        // Local functions capture the controls; initialized before any click.
        skipButton=Action("跳过，继续生成报告",()=>{accepted(["主动动作检测：未执行（玩家选择跳过）。"]);dialog.Close();});
        AutomationProperties.SetAutomationId(startButton,"active-diagnostic-start");
        AutomationProperties.SetAutomationId(skipButton,"active-diagnostic-skip");
        if(motion)
        {
            Add(body,Text("北通鲲鹏40 · 官方软件对照（推荐本次北通玩家使用）",16,strong:true),24,184,610,29);
            Add(body,Text("只保留已连接的鲲鹏40 2.4G 接收器。停止 Pad2Wheel 方向盘输出、关闭手机转向。打开北通 iControl 的普通体感页面，不进入工厂/测试模式；若已有体感映射可选择并记下目标。不改变固件、配对或连接模式。",14,colors.Muted),24,213,610,80);
            Add(body,Text("选择当前官方页面状态（未确认前不能开始）：",14),24,300,610,24);
            mapping=new ComboBox{ItemsSource=Kp40OfficialObservation.MappingLabels,SelectedIndex=-1};
            AutomationProperties.SetAutomationId(mapping,"kp40-official-mapping");
            Add(body,mapping,24,329,610,36);
            Add(body,Text("将两个窗口并排，开始后 6 秒内切回北通页面，让它保持前台，并按本窗口提示操作。",13,colors.Muted),24,371,610,26);
            officialButton=Action("北通官方对照检测",async()=>{if(mapping.SelectedIndex>=0&&!running)await Start((Kp40OfficialMapping)mapping.SelectedIndex);},true);
            officialButton.IsEnabled=false;
            AutomationProperties.SetAutomationId(officialButton,"kp40-official-start");
            mapping.SelectionChanged+=(_,_)=>officialButton.IsEnabled=!running&&mapping.SelectedIndex>=0;
            Add(body,skipButton,24,504,220,40);Add(body,startButton,260,504,155,40);Add(body,officialButton,429,504,204,40);
        }
        else {Add(body,skipButton,24,304,250,40);Add(body,startButton,408,304,225,40);}
        dialog.Closing+=(_,e)=>{if(running){e.Cancel=true;closePending=true;cancel.Cancel();status.Text="正在结束检测，请稍候…";}};
        dialog.Closed+=(_,_)=>cancel.Dispose();
        return dialog;
    }
    private string[] RequestActiveDiagnostic(SupportAnswer answer)
    {
        if(!OffersActiveDiagnostic(answer))return [];
        string[] result=["主动动作检测：未执行（关闭）。"];
        ActiveDiagnosticDialog(answer,items=>result=items).ShowDialog();return result;
    }
    internal Window VerifyActiveDiagnosticWindow(SupportAnswer answer,Action<string[]> result,Func<IProgress<string>,CancellationToken,Task<string[]>> fixture)
        =>ActiveDiagnosticDialog(answer,result,fixture);
    internal Window VerifyOfficialObservationDialog(Action<string[]> result,Func<Kp40OfficialMapping,IProgress<string>,CancellationToken,Task<string[]>> fixture)
        =>ActiveDiagnosticDialog(new(SupportCategory.Motion),result,(_,_)=>throw new InvalidOperationException("Ordinary route used"),fixture);

    private string[] CollectOfficialObservation(Kp40OfficialMapping mapping,bool phone,IProgress<string> prompt,CancellationToken token)
    {
        // A dedicated session must never fall through to another controller's
        // active handshake, even with no receiver or when the service is busy.
        if(engine.Busy||phone)return ["Probe4：请先停止方向盘输出并关闭手机转向；本次未读取。"];
        using var lockout=new Mutex(false,@"Global\OpenBot.G7ProWheelM1.Control");
        if(!TryTake(lockout))return ["Probe4：另一方向盘实例正在使用设备；本次未读取。"];
        try
        {
            if(engine.Busy)return ["Probe4：体感服务已启动；本次未读取。"];
            var scan=HomeInputScan.Read(token,gameInput:false);
            return BetopMotionDiagnostic.TryRun(scan,phone,prompt,token,()=>engine.Busy,mapping)??
                ["Probe4：没有可确认的目标接收器；本次未读取。"];
        }
        finally{lockout.ReleaseMutex();}
    }

    private string[] CollectActiveDiagnostic(SupportAnswer answer,PhoneInput phone,IProgress<string> prompt,CancellationToken token)
    {
        if(engine.Busy)
        {
            // If already running, read its published immutable snapshots only. Abort immediately if it is sending output.
            // This does not acquire a second HID handle or invoke a service command.
            if(engine.State.Live)return ["主动动作检测：程序正在输出游戏。请先退出游戏再反馈；本次未采样。"];
            return CollectPhases(prompt,token,"当前体感服务快照（仅观察，未启动或改变服务）",()=>{
                var t=engine.State;
                if(t.Live||!engine.Busy)throw new InvalidOperationException();
                return (t.MotionReady&&t.FrameAt>0&&G7Probe.Frame.Seconds(Stopwatch.GetTimestamp(),t.FrameAt)<.5?(double?)t.DisplayAngle:null,t.PadReady&&!t.Ambiguous?new Pad{Throttle=t.Throttle,Brake=t.Brake,Buttons=t.Buttons}:null,null,0u);
            });
        }
        using var lockout=new Mutex(false,@"Global\OpenBot.G7ProWheelM1.Control");
        if(!TryTake(lockout))return ["主动动作检测：其他方向盘实例正在使用设备，本次未测。"];
        G7GameInput source=null;
        try
        {
            if(engine.Busy)return ["主动动作检测：体感程序已启动，本次未测。"];
            var scan=HomeInputScan.Read(token);
            if(answer.Category==SupportCategory.Motion)
            {
                // Separate opt-in experiment; the route is read-only and never selects a
                // steering or pedal provider. A matched candidate returns only evidence.
                var betop=BetopMotionDiagnostic.TryRun(scan,phone!=null,prompt,token,()=>engine.Busy);
                if(betop!=null)return betop;
            }
            var selected=scan.G7();
            string[] motionEvidence=[];
            if(answer.Category==SupportCategory.Motion && scan.Complete && scan.Receivers is [{Product:0x10FC} eightK])
            {
                // Explicit opt-in to the already guarded, time-bounded 8K diagnostic. Its report contains only aggregate candidate frames.
                motionEvidence=G7EightKProbe.Run(eightK.Root,prompt,token).Split('\n',StringSplitOptions.RemoveEmptyEntries);
            }
            string route;
            int slot=-1;
            if(selected?.UsesGameInput==true){source=G7GameInput.Open(token,allowUnmapped:true,product:selected.Product);if(source.Fingerprint!=selected.Root)throw new InvalidOperationException();route=$"接收器 3537:{selected.Product:X4} GameInput（同接收器验证）";}
            else if(scan.XInputComplete&&scan.Slots.Length==1&&scan.Receivers.Length<=1){slot=scan.Slots[0];route="单一 XInput 逻辑输入（不证明实体型号/连接方式）";}
            else route="未发现唯一可读手柄输入（未猜测设备）";
            if(slot<0&&source==null&&phone==null)return [..motionEvidence,"主动动作检测："+route+"；未采集手柄按键动态数据。不支持的其他体感接口不主动打开。"];
            bool raw=source?.NeedsCapture==true;
            if(phone!=null)route+="；已连接手机的现有转向数据";
            else route+="；未启动任何体感服务，若手柄体感尚不能读取，保留未知";
            return [..motionEvidence,..CollectPhases(prompt,token,route,()=>{
                if(engine.Busy)throw new InvalidOperationException();
                Pad? p=null;double[] axes=null;uint bits=0;
                if(source!=null){if(raw){if(source.TryCaptureRaw(out var a,out var b,out int hat)){axes=a.Select(v=>(double)v).ToArray();for(int i=0;i<b.Length;i++)if(b[i]>0)bits|=1u<<i;}} else if(source.TryRead(out var v))p=v;}
                else if(slot>=0){if(Pad.Single(Pad.ReadSlot,out var v)!=slot)throw new InvalidOperationException();p=v;}
                var phoneSample=phone?.Diagnostic;
                double? angle=phoneSample is { } s&&G7Probe.Frame.Seconds(Stopwatch.GetTimestamp(),s.At)<.5?s.Angle:null;
                return (angle,p,axes,bits);
            })];
        }
        finally{try{source?.Dispose();}finally{lockout.ReleaseMutex();}}
    }
    private static string[] CollectPhases(IProgress<string> prompt,CancellationToken token,string route,
        Func<(double? Angle,Pad? Pad,double[] Generic,uint Buttons)> read)
    {
        var lines=new List<string>{"主动动作检测（玩家按提示操作；未新启动游戏输出）：", "读取通道："+route};
        string[] names=["静止，松开全部按键和扳机", "像方向盘一样左右转动手柄或当前选择的手机", "反复按下、松开左扳机 LT", "反复按下、松开右扳机 RT", "依次按下、松开 A、B、方向键"];
        for(int phase=0;phase<names.Length;phase++)
        {
            prompt.Report($"{phase+1}/{names.Length}　{names[phase]}（3 秒）");
            var watch=Stopwatch.StartNew();var angles=new ActiveDiagnosticSummary();var pad=new ActiveDiagnosticSummary();var raw=new ActiveDiagnosticSummary();
            while(watch.ElapsedMilliseconds<3000)
            {
                token.ThrowIfCancellationRequested();var v=read();
                if(v.Angle is double a)angles.Add([a]);
                if(v.Pad is Pad p)pad.Add([p.Brake,p.Throttle],p.Buttons);
                if(v.Generic!=null)raw.Add(v.Generic,v.Buttons);
                if(token.WaitHandle.WaitOne(100))token.ThrowIfCancellationRequested();
            }
            lines.Add($"动作 {phase+1}（{names[phase]}）：角度样本={angles.Samples}，变化={angles.Span(0,3)}；手柄样本={pad.Samples}，LT={pad.Span(0,8)}，RT={pad.Span(1,8)}，观察到的按键种数={pad.Buttons}；原始接口未映射样本={raw.Samples}，变化轴（1起始）={raw.Changes(.05)}，观察到的按键种数={raw.Buttons}。");
        }
        lines.Add("样本仅表示软件观察到的输入；未核对实际游戏、动作是否准确或未变化的接口原因。未收集设备路径、序列号、原始逐帧按键值或网络数据。");return [..lines];
    }
}
