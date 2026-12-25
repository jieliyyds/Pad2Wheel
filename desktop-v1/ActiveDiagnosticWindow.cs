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
        Func<IProgress<string>,CancellationToken,Task<string[]>> fixture=null,Action<bool> consentFixture=null)
    {
        var dialog=Dialog("可选 · 输入动作检测",660,438);
        var body=(Canvas)dialog.Content;
        Add(body,Text("一次检测，按屏幕提示转动手柄、按扳机和按键。",19,strong:true),24,69,610,36);
        Add(body,Text("先退出游戏；只保留本次要测的手柄。检测不会启动方向盘输出，也不会保存按键映射。仅保存变化摘要。北通候选默认仅被动采样；唯一 8K 接收器仍使用原有临时心跳探测。",14,colors.Muted),24,112,610,65);
        var status=Text("约 15–35 秒。北通鲲鹏40用户请先停止方向盘输出，并关闭手机转向以免混淆。其他手柄若尚未开启体感，只测可读按键；可跳过。",15);
        Add(body,status,24,192,610,83);
        var queryConsent=new CheckBox{Content="我同意向鲲鹏40发送有限次数的已知传感器查询（不改设置、配对或固件）",Foreground=colors.Ink,FontSize=14,Visibility=answer.Category==SupportCategory.Motion?Visibility.Visible:Visibility.Collapsed};
        AutomationProperties.SetAutomationId(queryConsent,"kp40-query-consent");
        Add(body,queryConsent,24,278,610,44);
        var cancel=new CancellationTokenSource();bool running=false,closePending=false;
        Button startButton=null,skipButton=null;
        startButton=Action("开始动作检测",async()=>{
            running=true;startButton.IsEnabled=false;skipButton.IsEnabled=false;queryConsent.IsEnabled=false;
            bool kp40Query=queryConsent.IsChecked==true && answer.Category==SupportCategory.Motion;
            consentFixture?.Invoke(kp40Query);
            var progress=new Progress<string>(s=>{if(running&&!closePending)status.Text=s;});
            string[] evidence;
            try {
                // A connected phone is only observed through its existing immutable snapshot.
                var phone=phoneHost?.Steering==true&&phoneHost.Connected?phoneHost.Input:null;
                evidence=fixture!=null?await fixture(progress,cancel.Token):await Task.Run(()=>CollectActiveDiagnostic(answer,phone,progress,cancel.Token,kp40Query));
            } catch(OperationCanceledException){evidence=["主动动作检测：玩家取消；没有完成。"];}
            catch(Exception e){evidence=["主动动作检测：读取未完成（"+e.GetType().Name+"）；未启动游戏输出。"];}
            finally{running=false;}
            accepted(evidence);dialog.Close();
        },true);
        // Local functions capture the controls; initialized before any click.
        skipButton=Action("跳过，继续生成报告",()=>{accepted(["主动动作检测：未执行（玩家选择跳过）。"]);dialog.Close();});
        AutomationProperties.SetAutomationId(startButton,"active-diagnostic-start");
        AutomationProperties.SetAutomationId(skipButton,"active-diagnostic-skip");
        Add(body,skipButton,24,365,250,40);Add(body,startButton,408,365,225,40);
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
    internal Window VerifyActiveDiagnosticWindow(SupportAnswer answer,Action<string[]> result,Func<IProgress<string>,CancellationToken,Task<string[]>> fixture,Action<bool> consentFixture=null)
        =>ActiveDiagnosticDialog(answer,result,fixture,consentFixture);

    private string[] CollectActiveDiagnostic(SupportAnswer answer,PhoneInput phone,IProgress<string> prompt,CancellationToken token,bool kp40Query)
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
                var betop=BetopMotionDiagnostic.TryRun(scan,phone!=null,prompt,token,()=>engine.Busy,kp40Query);
                if(betop!=null)return betop;
                if(kp40Query)return ["北通定向查询：找不到目标，未发送查询。"];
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
