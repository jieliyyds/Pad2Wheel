using Kp40Mapped;

namespace G7Pro;

// Separate mapped-position state: no Frame, IMU calibration, real angle or
// physical travel. The per-session center and direction evidence are the same
// verified pure rules used by the isolated KP40 V2 tool.
internal enum MappedCalibrationCode { AwaitBegin, AwaitCue, Center, CenterAccepted, Direction, Verified, CenterTimeout, CueTimeout, DirectionTimeout, OppositeDirection, InputNotReleased, InputOrFocus, CueRejected, Cancelled }
internal sealed record MappedCalibrationReceipt(MappedCalibrationCode Code, bool CenterAccepted,int DirectionSteps,ChallengeStage? DirectionStage,ChallengeBlock DirectionBlock,CenterBlock LastCenterBlock,int CenterSamples,long MaxHoldMs,long CenterHoldMs, bool Reversed,int[] BlockCounts)
{
    internal bool Valid=>Enum.IsDefined(Code)&&(!DirectionStage.HasValue||Enum.IsDefined(DirectionStage.Value))&&Enum.IsDefined(DirectionBlock)&&Enum.IsDefined(LastCenterBlock)&&
        DirectionSteps is >=0 and <=4&&CenterSamples>=0&&MaxHoldMs is >=0 and <=600&&CenterHoldMs is >=0 and <=600&&BlockCounts!=null&&BlockCounts.Length==Enum.GetValues<CenterBlock>().Length&&BlockCounts.All(n=>n>=0);
    internal string Label=>$"校准停止阶段={Code}；中心已确认={CenterAccepted}；方向完成={DirectionSteps}/4；方向阶段={DirectionStage?.ToString()??"未进入"}；方向阻碍={DirectionBlock}；最后中心阻碍={LastCenterBlock}；最后中心连续份数/时长={CenterSamples}/{CenterHoldMs}ms；最大连续静稳={MaxHoldMs}ms；反转={Reversed}；中心阻碍聚合={string.Join("；",Enum.GetValues<CenterBlock>().Select(b=>$"{b}={BlockCounts[(int)b]}"))}";
}
internal sealed class Kp40MappedSession(Identity selected,bool reverse)
{
    private PreviewSession session=NewSession(selected,reverse);
    private MappingChallenge challenge;
    private bool acknowledged;
    private long cueAt;
    private int cueCounter,completedSteps;
    private long maxHold;
    private CenterEvidence center=new(CenterBlock.AwaitCue,0,0);
    private readonly int[] centerCounts=new int[Enum.GetValues<CenterBlock>().Length];
    private ChallengeStage? directionStage;
    private ChallengeBlock directionBlock=ChallengeBlock.AwaitCue;
    private MappedCalibrationCode code=MappedCalibrationCode.AwaitBegin;
    internal MappedCalibrationReceipt Receipt=>new(code,Centered||directionStage.HasValue,completedSteps,directionStage,directionBlock,center.Block,center.Count,maxHold,center.HoldMs,reverse,centerCounts.ToArray());
    private static long Seconds(long ms)=>Math.Max(0,(ms+999)/1000);
    internal int Stage{get;private set;}
    internal int StageBeforeFailure{get;private set;}
    internal int Cue{get;private set;}
    internal bool Failed{get;private set;}
    internal bool Centered=>session.State==Status.Centered;
    internal bool Verified=>Stage==4&&!Failed&&session.State==Status.Centered;
    internal int CenterEpoch=>(int)session.Epoch;
    internal double Deadzone=>session.State==Status.Centered?session.Deadzone:0;
    internal Snapshot Latest=>session.Latest;
    internal bool Fresh(long now)=>!Failed&&session.Fresh(now,Centered?PreviewSession.FutureOutputAgeMs:PreviewSession.PreviewAgeMs);
    internal string Text{get;private set;}="点击「校准方向盘」完成本轮映射确认。当前未输出；不是原生六轴。";
    private static PreviewSession NewSession(Identity id,bool inverted)
    {
        var state=new PreviewSession();if(!state.Start(id,true,inverted))throw new InvalidOperationException("未确认本轮北通映射输入。");return state;
    }
    internal bool Accept(Snapshot sample,long now)
    {
        if(Failed||!session.Accept(sample,now)){Fail("真实映射输入失效，已撤销本次授权。请重新连接。",MappedCalibrationCode.InputOrFocus);return false;}
        return true;
    }
    internal double? Position(long now)=>Fresh(now)?session.View(now).Axis.Value:null;
    internal double? AxisForOutput(long now)=>Verified&&Fresh(now)?session.View(now).Axis.WithDeadzone(session.Deadzone).Value:null;
    internal bool CanArm(long now)=>Verified&&session.Ready(now)&&Math.Abs(session.View(now).Axis.Value)<=session.Deadzone&&Latest.Released;
    internal string ArmGuide(long now)
    {
        if(!Verified)return "先完成本次校准。";
        if(!Fresh(now))return "输入已过期；不得启用方向盘。";
        if(Latest.LT>3&&Latest.RT>3)return "请松开油门与刹车。";
        if(Latest.LT>3)return "请松开刹车。";
        if(Latest.RT>3)return "请松开油门。";
        if(Latest.Keys!=0)return "请松开全部物理按键。";
        if(Math.Abs(session.View(now).Axis.Value)>session.Deadzone)return "请摆正至本次映射中心区。";
        if(!session.Ready(now))return "请保持摆正并停稳半秒。";
        return "中心与左右方向已经确认。选择的游戏须已运行并在白名单；点击「完成校准并启用方向盘」，再切回游戏。";
    }
    internal bool Begin(long now,bool explicitClick,bool appForeground)
    {
        if(!explicitClick||!appForeground||!Fresh(now)||Stage is 1 or 2||Verified)return false;
        var current=session.Latest;session=NewSession(selected,reverse);challenge=null;
        if(!Accept(current,now))return false;
        completedSteps=0;maxHold=0;Array.Clear(centerCounts);center=new(CenterBlock.AwaitCue,0,0);directionStage=null;directionBlock=ChallengeBlock.AwaitCue;
        code=MappedCalibrationCode.AwaitCue;Stage=1;NewCue(now,"摆正，松开全部扳机和物理按键，保持静止。60秒内达到真实稳定门槛将自动进入下一步。");return true;
    }
    private void NewCue(long now,string text)
    {Cue=++cueCounter;cueAt=now;acknowledged=false;Text=text;}
    internal bool Ack(int cue,long now,bool appForeground)
    {
        if(Failed||!appForeground||Cue==0||cue!=Cue||acknowledged||!Fresh(now))return false;
        if(now-cueAt>1000){Fail("本轮提示未及时绘制。请保留诊断，不必重复。",MappedCalibrationCode.CueTimeout);return false;}
        if(Stage==1){session.BeginCenterWindow(now);code=MappedCalibrationCode.Center;}
        else if(Stage==2&&challenge?.Cue(challenge.Stage,now)!=true){Fail("方向提示后的真实中心未满足，请等到可以转动再转。已停止。",MappedCalibrationCode.CueRejected);return false;}
        else if(Stage!=2)return false;
        cueAt=now;acknowledged=true;return true;
    }
    internal bool Tick(long now,bool newSample,bool appForeground)
    {
        if(Failed)return false;
        if(Stage is not (1 or 2))return true;
        if(!appForeground||!Fresh(now)){Fail("映射确认时窗口或数据失效，未启用输出。",MappedCalibrationCode.InputOrFocus);return false;}
        if(!acknowledged)
        {
            if(now-cueAt>1000){Fail("本轮校准提示未确认绘制，已停止。",MappedCalibrationCode.CueTimeout);return false;}
            return true;
        }
        if(Stage==1)
        {
            center=session.CenterEvidenceAt(now);maxHold=Math.Max(maxHold,center.HoldMs);
            if(newSample&&session.Latest.At>cueAt&&center.Block!=CenterBlock.AwaitCue)++centerCounts[(int)center.Block];
            if(now-cueAt>60000){Fail("60秒内中心确认未通过；没有启动输出。请保留诊断。",MappedCalibrationCode.CenterTimeout);return false;}
            if(session.CanRecenter(now)&&session.Recenter(now,true))
            {
                challenge=new(session);
                if(!challenge.Start(now,true)){Fail("未通过中心门槛。",MappedCalibrationCode.CueRejected);return false;}
                code=MappedCalibrationCode.Direction;directionStage=challenge.Stage;Stage=2;NewCue(now,CueText(challenge.Stage));
            }
            else Text=session.CenterGuide(now)+$" 剩余{Seconds(60000-(now-cueAt))}秒；自动推进。尚未输出。";
        }
        else if(now-cueAt>MappingChallenge.StepTimeoutMs){Fail("方向步骤15秒未通过，未获取 vJoy。请保留诊断。",MappedCalibrationCode.DirectionTimeout);return false;}
        else if(newSample)
        {
            if(challenge.Observe(now))
            {
                ++completedSteps;directionStage=challenge.Stage;directionBlock=ChallengeBlock.AwaitCue;
                if(challenge.Stage==ChallengeStage.Complete)
                {code=MappedCalibrationCode.Verified;Stage=4;Cue=0;Text=ArmGuide(now);}
                else NewCue(now,CueText(challenge.Stage));
            }
            if(Stage==2&&acknowledged)
            {
                directionBlock=challenge.Block;
                if(directionBlock==ChallengeBlock.OppositeDirection){Fail("检测到持续反方向。若实际确实按提示转动，请重新连接时切换反转选项；未获取vJoy。",MappedCalibrationCode.OppositeDirection);return false;}
                if(challenge.Stage==ChallengeStage.Failed){Fail(directionBlock==ChallengeBlock.InputNotReleased?"方向确认时扳机或物理按键未松开，未获取vJoy。":"映射方向确认失效，未获取vJoy。",directionBlock==ChallengeBlock.InputNotReleased?MappedCalibrationCode.InputNotReleased:MappedCalibrationCode.InputOrFocus);return false;}
                string remain=$" 剩余{Seconds(MappingChallenge.StepTimeoutMs-(now-cueAt))}秒；尚未输出。";
                Text=directionBlock switch
                {
                    ChallengeBlock.AwaitCue or ChallengeBlock.AwaitCenter when challenge.Stage is ChallengeStage.Right or ChallengeStage.Left=>"先保持正中，等待「可以转动」。"+remain,
                    ChallengeBlock.AwaitRight=>"可以转动 → 缓慢右转至约+15%以上并保持。"+remain,
                    ChallengeBlock.AwaitLeft=>"可以转动 ← 缓慢左转至约-15%以下并保持。"+remain,
                    ChallengeBlock.Hold when challenge.Stage is ChallengeStage.Right or ChallengeStage.Left=>$"已检测到正确方向，保持：{Math.Min(challenge.HeldCount,4)}/4份，{Math.Min(challenge.HeldMs,75)}/75ms。"+remain,
                    _=>"回到正中并停稳、全部松开。"+remain
                };
            }
        }
        return !Failed;
    }
    // Explicit manual recentre only, with a released, stable actual neutral
    // window and the same uninterrupted identity. Does not re-arm a game.
    internal bool Recenter(long now)
    {
        if(!Verified||!Fresh(now)||Math.Abs(session.View(now).Axis.Value)>.10||!session.CanRecenter(now)||!session.Recenter(now,true))
        {Text="请先停稳、摆正、松开全部扳机和按键再回中。";return false;}
        Text="已重新确认本轮映射中心；如需继续，请启用方向盘并切回所选游戏。";return true;
    }
    internal void Fail(string why,MappedCalibrationCode outcome=MappedCalibrationCode.Cancelled){if(!Failed){code=outcome;StageBeforeFailure=Stage;}session.Stop(StopReason.Cancelled);Failed=true;Stage=0;Cue=0;Text=why;}
    private static string CueText(ChallengeStage stage)=>stage switch
    {
        ChallengeStage.Right=>"下一步向右：保持正中，等「可以转动」才转。",
        ChallengeStage.RightReturn=>"回正并停稳，松开两扳机和全部按键。",
        ChallengeStage.Left=>"下一步向左：保持正中，等「可以转动」才转。",
        ChallengeStage.LeftReturn=>"回正并停稳，松开两扳机和全部按键。",
        _=>"映射方向已确认。"
    };
}

// This is the same production gate invoked by the main Engine; tests can
// drive it with immutable snapshots and fake foreground/native-call results.
// No native I/O exists here and the Engine remains the single write owner.
internal static class Kp40MappedOutputPolicy
{
    internal static bool CanAcquire(bool authorized,bool matched,bool cancelled,Kp40MappedSession mapped,long now,Kp40Validation sample)
        => authorized&&matched&&!cancelled&&mapped.CanArm(now)&&sample==Kp40Validation.Current;
    internal static bool NewAfterAcquire(Snapshot sample,long acquiredAt,long lastWritten)
        => acquiredAt>=0&&sample.HostTicks>acquiredAt&&sample.HostTicks!=lastWritten;
    internal static bool FirstNeutral(Kp40MappedSession mapped,long now,Snapshot exact,Kp40Validation validity,G7Probe.LiveGate gate)
    {
        if(!mapped.CanArm(now)||mapped.Latest!=exact||validity!=Kp40Validation.Current){gate.Reset();return false;}
        return gate.Check(true,true,0,exact.RT,exact.LT);
    }
    internal static MappedFinalPhase Phase(bool opened,int stage,bool authorized,bool acquired,bool live)
        => !opened?MappedFinalPhase.Starting:live?MappedFinalPhase.Writing:acquired?MappedFinalPhase.WaitingFreshNeutral:authorized?MappedFinalPhase.PendingGame:stage switch
        {1=>MappedFinalPhase.Center,2=>MappedFinalPhase.Direction,4=>MappedFinalPhase.Ready,_=>MappedFinalPhase.AwaitCalibration};
}
// A click is correlated with monotonically increasing run counters. Neither
// a previous successful authorization nor a mere queued request may close
// the normal calibration dialog before the new target has actually been found.
internal enum MappedArmReceipt { Waiting, Accepted, Denied }
internal static class MappedRunUi
{
    internal static MappedArmReceipt ArmReceipt(Telemetry view,long previousRequests,long previousAccepted,long previousFound)
    {
        var r=view.MappedProgress;
        if(r==null||r.ArmRequests<=previousRequests)return MappedArmReceipt.Waiting;
        if(r.ArmsAccepted<=previousAccepted||!view.MappedArmed)return MappedArmReceipt.Denied;
        return r.UniqueTargetFinds>previousFound?MappedArmReceipt.Accepted:MappedArmReceipt.Waiting;
    }
    internal static string Caption(Telemetry view)
    {
        var r=view.MappedProgress;
        if(view.Live)return $"所选游戏已匹配 · vJoy 正在实际输出（{r?.Writes??0}次）";
        if(r?.Writes>0)return $"本轮已成功写入 vJoy {r.Writes} 次 · 当前暂停输出";
        if(!view.Running)return "官方映射实验 · 当前未输出";
        if(!view.Fresh)return "等待有效映射输入 · 当前未输出";
        if(view.Stage!=4)return "官方映射已读取 · 请完成校准";
        if(r?.Pending==MappedPendingCode.TargetNotFound)return "未检测到所选游戏 · 先打开游戏，再启用";
        if(r?.Authorization==MappedAuthCode.TargetRevoked||r?.Pending==MappedPendingCode.TargetUnavailable)
            return "所选游戏身份未确认 · 当前未输出";
        if(r?.Pending==MappedPendingCode.AuthorizationDenied)return "启用未确认 · 回正松开输入并核对白名单";
        if(r?.Pending==MappedPendingCode.SwitchTimeout)return "未及时切入所选游戏 · 可直接再次启用";
        if(r?.Pending==MappedPendingCode.OtherWindow)return "启用已撤销 · 可直接再次启用";
        if(!view.MappedArmed)return "映射已确认 · 请选择白名单游戏并启用方向盘";
        if(r?.Pending is MappedPendingCode.ReleaseOrCenter or MappedPendingCode.NewNeutralAfterAcquire or MappedPendingCode.FreshSampleChanged)
            return "已匹配所选游戏 · 回正并松开全部输入";
        if(r?.Pending==MappedPendingCode.SelectingGame)return "已启用 · 正在核对所选游戏";
        if(r?.Pending==MappedPendingCode.WaitingForegroundLease)return "已找到所选游戏窗口 · 等待真实前台确认";
        if(r?.Pending==MappedPendingCode.ForegroundUnavailable)return "已启用 · 等待真实前台窗口";
        return "已启用 · 请切回已选游戏（尚未输出）";
    }
    internal static string Status(Telemetry view)
    {
        if(view.Live)return "官方映射 · 三轴输出";
        if(view.MappedProgress?.Writes>0)return "本轮已输出 · 当前暂停";
        if(!view.Fresh)return "映射保护暂停";
        if(view.Stage!=4)return "映射待确认";
        if(view.MappedProgress?.Pending==MappedPendingCode.TargetNotFound)return "未找到所选游戏";
        if(!view.MappedArmed)return "映射已确认 · 未启用";
        return view.MappedProgress?.Pending is MappedPendingCode.ReleaseOrCenter or MappedPendingCode.NewNeutralAfterAcquire or MappedPendingCode.FreshSampleChanged?
            "已匹配 · 等待回中":"已启用 · 等待游戏";
    }
}
internal readonly record struct Kp40MappedDemand(double Turn,G7Probe.Pad Controls)
{
    internal static Kp40MappedDemand From(GameProfile profile,double ratio,Snapshot sample) => new(profile.OutputMapped(ratio),
        new G7Probe.Pad{Throttle=sample.RT<=3?(byte)0:sample.RT,Brake=sample.LT<=3?(byte)0:sample.LT,Buttons=0});
}
