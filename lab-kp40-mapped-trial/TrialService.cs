using G7Probe;
using System.Diagnostics;
namespace Kp40Mapped.Trial;

internal sealed record TrialView(string Text,double Axis,byte LT,byte RT,bool Fresh,bool CanCenter,bool CanPlay,int Cue,bool Active,bool Output,long HostAt,string Stage,long Writes,long NonNeutralWrites,long Acquires,long Releases)
{
    internal static TrialView Idle=>new("等待开始",0,0,0,false,false,false,0,false,false,-1,"未开始 · 没有vJoy输出",0,0,0,0);
}

// Input metadata can block independently of both the sole serialized output
// controller and the driver's watchdog. No UI invoke or PnP enumeration on
// the output thread. All cross-thread objects are immutable reference snapshots.
internal sealed class TrialService
{
    private readonly GameTarget target;
    private readonly nint toolWindow;
    private readonly bool reverse;
    private readonly InputInvalidation invalidation=new();
    private readonly DriverWatch watch;
    private readonly Thread input,foreground,control,watchdog;
    private readonly InputMailbox mailbox;
    private Identity selectedIdentity;
    private ForegroundLease lease=ForegroundLease.None;
    private TrialView view=TrialView.Idle;
    private long ack;
    private int playPressed,stopPressed,finished,unsafeCleanup;
    private TargetLifetime? targetLifetime;
    private string endReason="用户停止。";
    private string? report;
    internal string? Report=>Volatile.Read(ref report);
    internal bool Finished=>Volatile.Read(ref finished)!=0;
    internal bool DriverBlocked=>watch.Blocked;
    internal bool CleanupUnconfirmed=>Volatile.Read(ref unsafeCleanup)!=0||watch.Unconfirmed;
    internal TrialView View=>Volatile.Read(ref view);
    internal TrialService(GameTarget target,nint toolWindow,bool reverse)
    {
        this.target=target;this.toolWindow=toolWindow;this.reverse=reverse;watch=new(invalidation);mailbox=new(invalidation);
        input=Worker(InputLoop,"KP40 input worker");
        foreground=Worker(ForegroundLoop,"KP40 foreground verifier");
        control=Worker(ControlLoop,"KP40 output controller");
        watchdog=Worker(WatchdogLoop,"KP40 driver watchdog");
    }
    private static Thread Worker(ThreadStart work,string name)=>new(work){Name=name,IsBackground=true};
    internal void Start(){input.Start();foreground.Start();watchdog.Start();control.Start();}
    internal void Play()=>Interlocked.Exchange(ref playPressed,1);
    internal void Ack(int cue)=>Interlocked.Exchange(ref ack,cue);
    internal void Stop(string reason="用户停止。")
    {
        if(Interlocked.Exchange(ref stopPressed,1)==0)Volatile.Write(ref endReason,reason);
        invalidation.Signal();
    }
    private bool Stopping=>Volatile.Read(ref stopPressed)!=0||invalidation.Generation!=0||watch.Blocked;
    private void InputLoop()
    {
        try
        {
            var reader=new WindowsReadOnly();
            while(!Stopping)
            {
                long generation=invalidation.Generation;
                ReadResult result=reader.Read();
                if(Stopping||generation!=invalidation.Generation)return;
                if(!mailbox.Publish(result,generation,why=>Stop(why)))return; // no auto rebind or retry
                Thread.Sleep(15);
            }
        }
        catch{Stop("输入读取异常；已停止。");}
    }
    private void ForegroundLoop()
    {
        try
        {
            while(!Stopping)
            {
                Volatile.Write(ref lease,ForegroundWindows.Observe(target));
                Thread.Sleep(25);
            }
        }
        catch{Stop("白名单进程核验异常；已停止。");}
    }
    private void WatchdogLoop()
    {
        while(!Finished)
        {
            watch.Check(WindowsReadOnly.Now);
            Thread.Sleep(5);
        }
    }
    private ForegroundProof CurrentGame(long now)=>targetLifetime?.Alive==true?
        ForegroundWindows.Current(Volatile.Read(ref lease),now,target):new("",false);
    private TrialSendResult CanSend(VirtualDemand demand)
    {
        long now=WindowsReadOnly.Now;
        if(Stopping||!CurrentGame(now).Matched)return TrialSendResult.Failed;
        var result=mailbox.Check(demand,selectedIdentity,now);
        return Stopping?TrialSendResult.Failed:result;
    }
    private bool ToolForeground()=>ForegroundWindows.GetForegroundWindow()==toolWindow;
    private bool ForegroundIsTargetPid()
    {
        nint hwnd=ForegroundWindows.GetForegroundWindow();
        return hwnd!=0&&ForegroundWindows.GetWindowThreadProcessId(hwnd,out uint pid)!=0&&pid==target.Pid;
    }
    private SendContext Context()
    {
        long now=WindowsReadOnly.Now;
        return new(CurrentGame(now),now,Stopping);
    }
    private void ControlLoop()
    {
        var session=new PreviewSession();
        MappingChallenge? challenge=null;
        FutureOutputGuard? gate=null;
        TrialOutputController? controller=null;
        Phase phase=Phase.Starting;
        long opened=WindowsReadOnly.Now,lastSequence=0,pendingAt=0,unrelatedAt=-1,cueAt=0;
        int cue=0,samples=0,menuBefore=0,menuDuring=0,viewBefore=0,viewDuring=0;
        long acceptedAt=-1,maxGap=0;bool cueAcknowledged=false,setupStarted=false,mappingConfirmed=false;
        var centerIntent=new CenterIntent();
        var centerEvidence=new CenterEvidence(CenterBlock.AwaitCue,0,0);
        var centerCounts=new int[Enum.GetValues<CenterBlock>().Length];
        long maxCenterHold=0;
        bool centerAccepted=false;
        ChallengeStage? directionStage=null;
        ChallengeBlock directionBlock=ChallengeBlock.AwaitCue;
        int directionSteps=0;
        CalibrationOutcome outcome=CalibrationOutcome.Stopped;
        static long Seconds(long ms)=>Math.Max(0,(ms+999)/1000);
        string DirectionGuide(long now)
        {
            string remain=$" 剩余{Seconds(MappingChallenge.StepTimeoutMs-(now-cueAt))}秒；尚未输出。";
            return challenge!.Block switch
            {
                ChallengeBlock.AwaitCue or ChallengeBlock.AwaitCenter when challenge.Stage is ChallengeStage.Right or ChallengeStage.Left
                    =>"先保持正中，等待「可以转动」提示。"+remain,
                ChallengeBlock.AwaitRight=>"可以转动 → 缓慢向右转至约15%以上，保持直到下一提示。"+remain,
                ChallengeBlock.AwaitLeft=>"可以转动 ← 缓慢向左转至约-15%以下，保持直到下一提示。"+remain,
                ChallengeBlock.Hold when challenge.Stage is ChallengeStage.Right or ChallengeStage.Left
                    =>$"已检测到正确方向，保持不动：{Math.Min(challenge.HeldCount,4)}/4份，{Math.Min(challenge.HeldMs,75)}/75ms。"+remain,
                ChallengeBlock.Hold=>"已返回中心，继续全松并停稳。"+remain,
                _=>"现在回到正中并停稳，松开两扳机和按键。"+remain
            };
        }
        string text="正在核对唯一北通接收器、普通输入与当前游戏；未获取vJoy。";
        string failure="";
        string CueText(ChallengeStage stage)=>stage switch
        {
            ChallengeStage.Right=>"下一步向右：先保持正中，等待「可以转动」提示。",
            ChallengeStage.RightReturn=>"现在回到中间并停稳，松开两扳机和按键。",
            ChallengeStage.Left=>"下一步向左：先保持正中，等待「可以转动」提示。",
            ChallengeStage.LeftReturn=>"现在回到中间并停稳，松开两扳机和按键。",
            _=>"映射方向已核对。"
        };
        void NewCue()
        {
            ++cue;cueAcknowledged=false;cueAt=WindowsReadOnly.Now;directionStage=challenge!.Stage;directionBlock=ChallengeBlock.AwaitCue;text=CueText(challenge.Stage);
        }
        void Publish(long now,bool output=false)
        {
            var value=session.View(now);
            string stage=phase switch
            {
                Phase.Starting=>"正在检查设备 · 未输出",
                Phase.Center=>"步骤 1/2：回正并全松 · 物理手柄预览，未输出",
                Phase.Challenge=>"步骤 2/2：按提示转向 · 未输出",
                Phase.Ready=>"验证完成 · 当前未输出",
                Phase.PendingGame=>"等待所选游戏前台 · 未输出",
                Phase.Playing when controller?.CurrentArmWrites>0=>"已输出到vJoy · 仅转向、油门、刹车",
                Phase.Playing=>"vJoy已中性确认 · 等待新输入",
                _=>"已停止 · 未输出"
            };
            Volatile.Write(ref view,new(text,value.Axis.Value,value.LT,value.RT,value.Present,
                false,
                phase==Phase.Ready&&value.CenterReady&&Math.Abs(value.Axis.Value)<=session.Deadzone,
                phase is Phase.Center or Phase.Challenge?cue:0,phase!=Phase.Ended,output,value.Present?session.Latest.At:-1,
                stage,controller?.ConfirmedWrites??0,controller?.NonNeutralWrites??0,controller?.ConfirmedAcquires??0,controller?.ConfirmedReleases??0));
        }
        try
        {
            targetLifetime=new(target);
            // No write or claim before calibration: detect busy/incompatible
            // driver early and pre-load notification DLL safely.
            VJoyTrialSink.Preflight(watch);
            opened=WindowsReadOnly.Now;
            while(!Stopping)
            {
                InputEnvelope? envelope=mailbox.Latest;
                long now=WindowsReadOnly.Now;
                bool updated=false;
                if(envelope!=null&&envelope.Sequence!=lastSequence)
                {
                    lastSequence=envelope.Sequence;
                    if(envelope.Generation!=invalidation.Generation||envelope.Read.Sample is not Snapshot sample)
                    { failure=envelope.Read.Failure.Length>0?envelope.Read.Failure:"设备身份或读取改变。";break; }
                    if(!setupStarted)
                    {
                        if(!ToolForeground()||!session.Start(sample.Identity,true,reverse)){failure="请保持工具窗口前台，并仅连接目标手柄。";break;}
                        selectedIdentity=sample.Identity;setupStarted=true;phase=Phase.Center;
                        ++cue;cueAcknowledged=false;cueAt=now;
                        text="已确认你要摆正：保持自然正中、松开全部扳机和按键，60秒内保持稳定即可自动进入下一步，不必再点按钮。";
                    }
                    // Setup requires our window. Running allows only the
                    // selected game or app while armed pending; actual send
                    // has its own exact foreground verification.
                    if(phase is Phase.Center or Phase.Challenge && !ToolForeground()){failure="校准时离开工具窗口，安全停止。";break;}
                    if(!session.Accept(sample,now)){failure="输入断流、时间或身份变化；已停止，需重新选择。";break;}
                    if(acceptedAt>=0)maxGap=Math.Max(maxGap,sample.At-acceptedAt);
                    acceptedAt=sample.At;++samples;updated=true;
                    if((sample.Keys&0x0010)!=0){if(phase==Phase.Playing)++menuDuring;else ++menuBefore;}
                    if((sample.Keys&0x0020)!=0){if(phase==Phase.Playing)++viewDuring;else ++viewBefore;}
                }
                if(targetLifetime?.Alive!=true){failure="所选游戏进程已退出或变化。";break;}
                if(!setupStarted)
                {
                    if(now-opened>5000){failure="未及时读到唯一合法目标，未获取vJoy。";break;}
                    Publish(now);Thread.Sleep(8);continue;
                }
                // Independent of input worker, which could be waiting on
                // synchronous Windows metadata. No stale controls reach vJoy.
                int allowed=phase==Phase.Center?250:100;
                if(!session.Fresh(now,allowed)){failure="输入采样超时，已回中并停止；没有自动续用。";break;}
                if(phase is Phase.Center or Phase.Challenge && !ToolForeground()){failure="校准时离开工具窗口，安全停止。";break;}
                if(phase==Phase.Center)
                {
                    if(!cueAcknowledged&&now-cueAt>1000)
                    {outcome=CalibrationOutcome.CenterCueTimeout;failure="中心提示未及时显示，已安全停止。";break;}
                    if(!cueAcknowledged&&Interlocked.Read(ref ack)==cue)
                    {
                        // Discard all pre-prompt center observations. Only
                        // subsequent real input samples may finish the hold.
                        session.BeginCenterWindow(now);centerIntent.Begin(now,true);cueAcknowledged=true;cueAt=now;
                    }
                    if(cueAcknowledged)
                    {
                        centerEvidence=session.CenterEvidenceAt(now);
                        if(updated&&session.Latest.At>cueAt&&centerEvidence.Block!=CenterBlock.AwaitCue)
                        {++centerCounts[(int)centerEvidence.Block];maxCenterHold=Math.Max(maxCenterHold,centerEvidence.HoldMs);}
                        if(!centerIntent.Waiting(now))
                        {outcome=CalibrationOutcome.CenterTimeout;failure="60秒内未完成中心确认，未获取vJoy。请保留报告，不必重复测试。";break;}
                    }
                    if(cueAcknowledged&&centerIntent.TryComplete(session,now,false))
                    {
                        centerAccepted=true;challenge=new(session);
                        if(!challenge.Start(now,true)){failure="无法开始映射方向核对。";break;}
                        gate=new(session,challenge);controller=new(gate,()=>new VJoyTrialSink(watch,CanSend));phase=Phase.Challenge;NewCue();
                    }
                    else if(!cueAcknowledged)
                        text="请保持正中，等待中心提示显示。尚未输出。";
                    else text=session.CenterGuide(now)+$" 剩余{Seconds(centerIntent.Remaining(now))}秒；稳定后自动推进。尚未输出。";
                }
                if(phase==Phase.Challenge)
                {
                    if(now-cueAt>(cueAcknowledged?MappingChallenge.StepTimeoutMs:1000)){outcome=cueAcknowledged?CalibrationOutcome.DirectionTimeout:CalibrationOutcome.DirectionCueTimeout;failure="方向步骤未及时完成，未获取vJoy。请保留报告。";break;}
                    if(!cueAcknowledged&&Interlocked.Read(ref ack)==cue)
                    {
                        if(!challenge!.Cue(challenge.Stage,now))
                        { outcome=CalibrationOutcome.DirectionCueRejected;failure="方向核对提示后的中心状态未确认。请勿提前转动；已安全停止。";break; }
                        cueAcknowledged=true;cueAt=now;
                    }
                    if(cueAcknowledged&&updated&&challenge!.Observe(now))
                    {
                        ++directionSteps;
                        if(challenge.Stage==ChallengeStage.Complete)
                        { mappingConfirmed=true;directionStage=ChallengeStage.Complete;directionBlock=ChallengeBlock.AwaitCue;outcome=CalibrationOutcome.MappingConfirmed;phase=Phase.Ready;text=$"本次映射方向已核对。虚拟输出死区 {session.Deadzone*100:F1}%（本轮中心波动）。点击「启动试玩」，30秒内切回所选游戏。"; }
                        else NewCue();
                    }
                    if(phase==Phase.Challenge&&cueAcknowledged)
                    {
                        directionBlock=challenge!.Block;
                        if(directionBlock==ChallengeBlock.OppositeDirection)
                        {outcome=CalibrationOutcome.OppositeDirection;failure="检测到持续反方向。若实际确实向提示方向转动，请开启/取消「反转映射方向」后从摆正重新开始；下一轮须重新采集全部证据，未获取vJoy。";break;}
                        if(challenge.Stage==ChallengeStage.Failed)
                        {outcome=CalibrationOutcome.DirectionEvidenceRejected;failure=directionBlock==ChallengeBlock.InputNotReleased?"方向核对中检测到扳机或按键未松开；已安全停止，未获取vJoy。":"本次映射转向证据不足，未获取vJoy。";break;}
                        text=DirectionGuide(now);
                    }
                }
                if(Interlocked.Exchange(ref playPressed,0)!=0&&phase==Phase.Ready)
                {
                    if(ToolForeground()&&session.Ready(now)&&Math.Abs(session.View(now).Axis.Value)<=session.Deadzone)
                    { phase=Phase.PendingGame;pendingAt=now;unrelatedAt=-1;text="已授权一次试玩：30秒内切回所选游戏，保持回正并松开所有输入。"; }
                    else text="请回到工具窗口，回正并松开全部输入后启动试玩。";
                }
                if(phase==Phase.PendingGame)
                {
                    var game=CurrentGame(now);
                    if(now-pendingAt>30000){phase=Phase.Ready;text="切换超时，未获取vJoy。需要重新点击启动。";}
                    else if(game.Matched&&session.Ready(now)&&Math.Abs(session.View(now).Axis.Value)<=session.Deadzone)
                    {
                        if(gate!.Arm(game,now,true,true))
                        {
                            if(controller!.Tick(Context)){phase=Phase.Playing;text="当前仅三轴输出；按键仍由物理手柄自己处理。非原生六轴。";}
                            else{failure=controller.CleanupUnconfirmed?"vJoy中性/释放未确认。":"vJoy不可用、已被占用或获取时状态改变，已安全停止。";break;}
                        }
                    }
                    else if(ToolForeground()||ForegroundIsTargetPid()||ForegroundWindows.IsShellTransition())unrelatedAt=-1;
                    else
                    {
                        if(unrelatedAt<0)unrelatedAt=now;
                        if(now-unrelatedAt>100){phase=Phase.Ready;text="切入其他窗口，已撤销试玩授权。";}
                    }
                }
                else if(phase==Phase.Playing)
                {
                    if(!CurrentGame(now).Matched)
                    {
                        controller!.Stop();
                        if(controller.CleanupUnconfirmed){failure="vJoy回中或释放未确认，停止试玩。";break;}
                        phase=Phase.Ready;text="已离开所选游戏，虚拟方向盘中性后释放；回来重新点击启动。";
                    }
                    else if(!controller!.Tick(Context))
                    { failure=controller.CleanupUnconfirmed?"vJoy回中或释放未确认。":"输出授权或新鲜度失效；已停止。";break; }
                }
                Publish(now,phase==Phase.Playing);
                Thread.Sleep(5);
            }
        }
        catch(Exception error)
        {
            failure=error is InvalidOperationException or UserIssue?error.Message:"Windows试玩控制异常，安全终止。";
        }
        finally
        {
            // Disallow any later selection before touching the released sink.
            Phase finalPhase=phase;
            invalidation.Signal();session.Stop(StopReason.Cancelled);
            controller?.Dispose();targetLifetime?.Dispose();
            if(controller?.CleanupUnconfirmed==true||watch.Unconfirmed)
            {Volatile.Write(ref unsafeCleanup,1);failure="Windows尚未确认vJoy中性或释放。请关闭游戏并检查设备；不要再次运行。";}
            else if(watch.Blocked)
                failure="vJoy调用超时，已停止后续写入；返回后尝试中性释放。请不要重复运行。";
            if(string.IsNullOrWhiteSpace(failure))failure=string.IsNullOrWhiteSpace(mailbox.Failure)?Volatile.Read(ref endReason):mailbox.Failure;
            phase=Phase.Ended;
            var summary=new TrialSummary(Path.GetFileName(target.FullPath),failure,samples,maxGap,mappingConfirmed,session.Deadzone,
                controller?.ConfirmedAcquires??0,controller?.ConfirmedWrites??0,controller?.NonNeutralWrites??0,controller?.SteeringWrites??0,controller?.PedalWrites??0,controller?.ConfirmedReleases??0,
                controller?.CleanupUnconfirmed==true||watch.Unconfirmed,watch.Blocked,menuBefore,menuDuring,viewBefore,viewDuring,
                new(finalPhase,centerAccepted,centerEvidence,centerCounts,maxCenterHold,directionStage,directionBlock,directionSteps,reverse,outcome));
            Volatile.Write(ref report,TrialReport.Build(summary));
            Volatile.Write(ref view,new(failure+(summary.Writes==0?" 本轮未写入vJoy；报告已生成。":" 本轮有成功vJoy写入；报告已生成。"),0,0,0,false,false,false,0,false,false,-1,
                "已停止 · 未输出",summary.Writes,summary.NonNeutralWrites,summary.Acquires,summary.Releases));
            Volatile.Write(ref finished,1);
        }
    }
}
