using Kp40Mapped;

namespace G7Pro;

// Separate mapped-position state: no Frame, IMU calibration, real angle or
// physical travel. The per-session center and direction evidence are the same
// verified pure rules used by the isolated KP40 V2 tool.
internal sealed class Kp40MappedSession(Identity selected,bool reverse)
{
    private PreviewSession session=NewSession(selected,reverse);
    private MappingChallenge challenge;
    private bool acknowledged;
    private long cueAt;
    private int cueCounter;
    internal int Stage{get;private set;}
    internal int Cue{get;private set;}
    internal bool Failed{get;private set;}
    internal bool Centered=>session.State==Status.Centered;
    internal bool Verified=>Stage==4&&!Failed&&session.State==Status.Centered;
    internal int CenterEpoch=>(int)session.Epoch;
    internal double Deadzone=>session.State==Status.Centered?session.Deadzone:0;
    internal Snapshot Latest=>session.Latest;
    internal bool Fresh(long now)=>!Failed&&session.Fresh(now,Centered?PreviewSession.FutureOutputAgeMs:PreviewSession.PreviewAgeMs);
    internal string Text{get;private set;}="点击「映射中心 / 方向确认」。本轮未输出；不是原生六轴。";
    private static PreviewSession NewSession(Identity id,bool inverted)
    {
        var state=new PreviewSession();if(!state.Start(id,true,inverted))throw new InvalidOperationException("未确认本轮北通映射输入。");return state;
    }
    internal bool Accept(Snapshot sample,long now)
    {
        if(Failed||!session.Accept(sample,now)){Fail("真实映射输入失效，已撤销本次授权。请重新连接。");return false;}
        return true;
    }
    internal double? Position(long now)=>Fresh(now)?session.View(now).Axis.Value:null;
    internal double? AxisForOutput(long now)=>Verified&&Fresh(now)?session.View(now).Axis.WithDeadzone(session.Deadzone).Value:null;
    internal bool CanArm(long now)=>Verified&&session.Ready(now)&&Math.Abs(session.View(now).Axis.Value)<=session.Deadzone&&Latest.Released;
    internal bool Begin(long now,bool explicitClick,bool appForeground)
    {
        if(!explicitClick||!appForeground||!Fresh(now))return false;
        var current=session.Latest;session=NewSession(selected,reverse);challenge=null;
        if(!Accept(current,now))return false;
        Stage=1;NewCue(now,"摆正，松开全部扳机和物理按键，保持静止半秒。等待当前提示后的真实数据。");return true;
    }
    private void NewCue(long now,string text)
    {Cue=++cueCounter;cueAt=now;acknowledged=false;Text=text;}
    internal bool Ack(int cue,long now,bool appForeground)
    {
        if(Failed||!appForeground||Cue==0||cue!=Cue||acknowledged||!Fresh(now))return false;
        if(Stage==1)session.BeginCenterWindow(now);
        else if(Stage==2&&challenge?.Cue(challenge.Stage,now)!=true){Fail("方向提示后的真实中心未满足。已停止。");return false;}
        else if(Stage!=2)return false;
        cueAt=now;acknowledged=true;return true;
    }
    internal bool Tick(long now,bool newSample,bool appForeground)
    {
        if(Failed)return false;
        if(Stage is not (1 or 2))return true;
        if(!appForeground||!Fresh(now)){Fail("映射确认时窗口或数据失效，未启用输出。");return false;}
        if(!acknowledged)
        {
            if(now-cueAt>(Stage==1?3000:1000)){Fail("本轮校准提示未确认绘制，已停止。");return false;}
            return true;
        }
        if(Stage==1)
        {
            if(now-cueAt>30000){Fail("中心确认超时；没有启动输出。");return false;}
            if(session.CanRecenter(now)&&session.Recenter(now,true))
            {
                challenge=new(session);
                if(!challenge.Start(now,true)){Fail("未通过中心门槛。");return false;}
                Stage=2;NewCue(now,CueText(challenge.Stage));
            }
            else Text=session.CenterGuide(now)+"  仍未输出。";
        }
        else if(now-cueAt>5000){Fail("方向或回中证据不足，未获取 vJoy。");return false;}
        else if(newSample)
        {
            if(challenge.Observe(now))
            {
                if(challenge.Stage==ChallengeStage.Complete)
                {Stage=4;Cue=0;Text="映射中心和正反方向已确认；非真实物理角度。选择当前白名单游戏并显式启用一次试玩。";}
                else NewCue(now,CueText(challenge.Stage));
            }
            if(challenge.Stage==ChallengeStage.Failed){Fail("映射方向确认失败，未获取 vJoy。");return false;}
        }
        return !Failed;
    }
    // Explicit manual recentre only, with a released, stable actual neutral
    // window and the same uninterrupted identity. Does not re-arm a game.
    internal bool Recenter(long now)
    {
        if(!Verified||!Fresh(now)||Math.Abs(session.View(now).Axis.Value)>.10||!session.CanRecenter(now)||!session.Recenter(now,true))
        {Text="请先停稳、摆正、松开全部扳机和按键再回中。";return false;}
        Text="已重新确认本轮映射中心；若要输出，需要再次显式启用试玩。";return true;
    }
    internal void Fail(string why){session.Stop(StopReason.Cancelled);Failed=true;Stage=0;Cue=0;Text=why;}
    private static string CueText(ChallengeStage stage)=>stage switch
    {
        ChallengeStage.Right=>"缓慢向右转，看到下一提示再回正。保持所有物理按键和扳机松开。",
        ChallengeStage.RightReturn=>"回正并停稳，松开两扳机和全部按键。",
        ChallengeStage.Left=>"缓慢向左转，看到下一提示再回正。保持所有物理按键和扳机松开。",
        ChallengeStage.LeftReturn=>"回正并停稳，松开两扳机和全部按键。",
        _=>"映射方向已确认。"
    };
}

internal readonly record struct Kp40MappedDemand(double Turn,G7Probe.Pad Controls)
{
    internal static Kp40MappedDemand From(GameProfile profile,double ratio,Snapshot sample) => new(profile.OutputMapped(ratio),
        new G7Probe.Pad{Throttle=sample.RT<=3?(byte)0:sample.RT,Brake=sample.LT<=3?(byte)0:sample.LT,Buttons=0});
}
