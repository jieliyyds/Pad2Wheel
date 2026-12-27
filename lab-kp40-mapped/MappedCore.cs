// Internal read-only experiment. Ordinary XInput axis, not native IMU,
// physical angle, a synthetic motion Frame, or a vJoy command.
namespace Kp40Mapped;

internal enum BindingProof { None, UniqueTopologyInference, DirectPhysicalBinding }

internal readonly record struct Identity(string RootFingerprint, string InterfaceFingerprint, int Slot, BindingProof Proof)
{
    private static bool Fingerprint(string? s)=>s is { Length:64 } && s.All(c=>c is >= '0' and <= '9' or >= 'A' and <= 'F');
    internal bool Valid => Slot is >= 0 and < 4 && Fingerprint(RootFingerprint) && Fingerprint(InterfaceFingerprint) &&
        Proof is BindingProof.UniqueTopologyInference or BindingProof.DirectPhysicalBinding;
}

// One logical XInput slot's one successful GetState, no cross-read mixing.
// Times use the caller's monotonic milliseconds, not device sample time.
internal readonly record struct Snapshot(Identity Identity, long At, uint Packet, short LX, byte LT, byte RT, ushort Keys)
{
    internal bool Released => LT <= 3 && RT <= 3 && Keys == 0;
}
internal readonly record struct NormalizedSteering
{
    internal double Value { get; }
    private NormalizedSteering(double value) => Value = value;
    internal static NormalizedSteering Neutral => new(0);
    internal NormalizedSteering WithDeadzone(double fraction)
    {
        if(!double.IsFinite(fraction)||fraction<0||fraction>.12)throw new ArgumentOutOfRangeException(nameof(fraction));
        double magnitude=Math.Clamp((Math.Abs(Value)-fraction)/(1-fraction),0,1);
        return new(Math.CopySign(magnitude,Value));
    }
    internal static NormalizedSteering From(short lx, short center = 0, bool reversed = false)
    {
        if (Math.Abs((int)center) > 7000) throw new ArgumentOutOfRangeException(nameof(center));
        int delta = lx - center;
        double denominator = delta < 0 ? 32768 + (int)center : 32767 - (int)center;
        return new(Math.Clamp((reversed ? -1 : 1) * delta / denominator, -1, 1));
    }
}
internal enum Status { Idle, Observing, Centered, Ended }
internal enum StopReason { None, Selection, Identity, Clock, Gap, Focus, Cancelled, Metadata, DeviceChanged }
internal readonly record struct Observation(bool Present, NormalizedSteering Axis, byte LT, byte RT, ushort Keys, bool CenterReady, bool Centered)
{
    internal static Observation Empty => new(false, NormalizedSteering.Neutral, 0, 0, 0, false, false);
}

internal enum CenterBlock { AwaitCue, Freshness, BothTriggers, LeftTrigger, RightTrigger, Buttons, OutsideCenter, Hold, Noise, Ready }
internal readonly record struct CenterEvidence(CenterBlock Block,int Count,long HoldMs);

internal sealed class PreviewSession
{
    internal const int PreviewAgeMs = 250, FutureOutputAgeMs = 100, CenterHoldMs = 500, CenterCount = 8;
    internal Status State { get; private set; }
    internal StopReason Reason { get; private set; }
    internal Identity Identity { get; private set; }
    internal Snapshot Latest { get; private set; }
    internal long Epoch { get; private set; }
    internal short Center { get; private set; }
    internal double Deadzone { get; private set; }=.03;
    private bool reversed, hasLatest;
    private readonly Queue<Snapshot> neutral = new();
    private long centerNotBefore=-1;

    // Caller serializes observations and explicit input/UI events on one control
    // thread; lost-device/PnP/power/session events must invoke Stop immediately.
    // Never reuse a stopped selection even if a device reappears in its slot.

    internal bool Start(Identity identity, bool explicitSelection, bool reverse = false)
    {
        if (State is Status.Observing or Status.Centered || !explicitSelection || !identity.Valid)
            return false;
        ++Epoch; Identity = identity; State = Status.Observing; Reason = StopReason.None;
        hasLatest = false; Latest = default; Center = 0; Deadzone=.03; reversed = reverse; neutral.Clear();centerNotBefore=-1;
        return true;
    }
    internal void Stop(StopReason reason)
    {
        if (State != Status.Ended) ++Epoch;
        State = Status.Ended; Reason = reason; hasLatest = false; Latest = default; neutral.Clear();
    }
    internal bool Accept(Snapshot sample, long now, bool sameForeground = true)
    {
        if (State is not (Status.Observing or Status.Centered)) return false;
        if (!sameForeground) { Stop(StopReason.Focus); return false; }
        if (!sample.Identity.Valid || sample.Identity != Identity) { Stop(StopReason.Identity); return false; }
        if (now < 0 || sample.At < 0 || sample.At > now || (hasLatest && sample.At <= Latest.At))
        { Stop(StopReason.Clock); return false; }
        int maxAge=State==Status.Centered?FutureOutputAgeMs:PreviewAgeMs;
        if (now - sample.At > maxAge || (hasLatest && sample.At - Latest.At > maxAge))
        { Stop(StopReason.Gap); return false; }
        Latest = sample; hasLatest = true;
        // Real host receive times, continuously released within a bounded small
        // neutral interval. Repeated packet values do not prove new device data.
        if (sample.At<=centerNotBefore||!sample.Released || Math.Abs((int)sample.LX) > 7000)
            neutral.Clear();
        else
        {
            if (neutral.Count != 0 && sample.At - neutral.Last().At > FutureOutputAgeMs) neutral.Clear();
            neutral.Enqueue(sample);
            // Keep a newest time window plus its earliest edge; not a
            // cherry-picked historical window or synthetic interpolated frame.
            while (neutral.Count > 1 && sample.At - neutral.Peek().At > CenterHoldMs + FutureOutputAgeMs)
                neutral.Dequeue();
            if (neutral.Max(s => (int)s.LX) - neutral.Min(s => (int)s.LX) > 5000)
            {
                neutral.Clear(); neutral.Enqueue(sample);
            }
        }
        return true;
    }
    internal bool Fresh(long now, int age = PreviewAgeMs) =>
        (State is Status.Observing or Status.Centered) && hasLatest && now >= Latest.At && now - Latest.At <= age;
    // Called only after the actual center instruction was painted and
    // acknowledged. Prior preview measurements are not reused.
    internal void BeginCenterWindow(long actualCueAt){neutral.Clear();centerNotBefore=actualCueAt;}
    internal CenterEvidence CenterEvidenceAt(long now)
    {
        long duration=neutral.Count==0?0:Latest.At-neutral.Peek().At;
        CenterBlock block=!Fresh(now,FutureOutputAgeMs)?CenterBlock.Freshness:
            Latest.At<=centerNotBefore?CenterBlock.AwaitCue:
            Latest.LT>3&&Latest.RT>3?CenterBlock.BothTriggers:
            Latest.LT>3?CenterBlock.LeftTrigger:Latest.RT>3?CenterBlock.RightTrigger:
            Latest.Keys!=0?CenterBlock.Buttons:Math.Abs((int)Latest.LX)>7000?CenterBlock.OutsideCenter:
            !Ready(now)?CenterBlock.Hold:!CanRecenter(now)?CenterBlock.Noise:CenterBlock.Ready;
        return new(block,neutral.Count,duration);
    }
    internal string CenterGuide(long now)
    {
        var e=CenterEvidenceAt(now);
        return e.Block switch
        {
            CenterBlock.AwaitCue=>"等待提示后的新输入。",
            CenterBlock.Freshness=>"等待新鲜输入。",
            CenterBlock.BothTriggers=>"检测到两扳机未松开，请全部松开。",
            CenterBlock.LeftTrigger=>"检测到左扳机未松开，请松开刹车。",
            CenterBlock.RightTrigger=>"检测到右扳机未松开，请松开油门。",
            CenterBlock.Buttons=>"检测到物理按键仍按下，请全部松开。",
            CenterBlock.OutsideCenter=>"映射转向超出中心允许范围，请回到自然正中。",
            CenterBlock.Hold=>$"保持正中不动：{Math.Min(e.Count,CenterCount)}/{CenterCount}份；稳定 {Math.Clamp(e.HoldMs,0,CenterHoldMs)}/{CenterHoldMs}ms。",
            CenterBlock.Noise=>"中心波动过大，继续保持正中不动；等待更稳定的输入。",
            _=>"中心静稳证据已满足。"
        };
    }
    internal bool Ready(long now) => Fresh(now, FutureOutputAgeMs) && neutral.Count >= CenterCount &&
        Latest.Released && Latest.At - neutral.Peek().At >= CenterHoldMs;
    private bool TryComputeCenter(long now,out short candidate,out double deadzone)
    {
        candidate=0;deadzone=.03;
        if(!Ready(now))return false;
        short mean=(short)Math.Round(neutral.Average(s => (int)s.LX));
        double noise=neutral.Max(s=>Math.Abs(NormalizedSteering.From(s.LX,mean).Value));
        if(noise+.01>.12)return false;
        candidate=mean;deadzone=Math.Max(.03,noise+.01);return true;
    }
    // UI/auto/manual center must all use the same existing fit thresholds.
    // Ready alone is intentionally retained for established return/arm gates.
    internal bool CanRecenter(long now)=>TryComputeCenter(now,out _,out _);
    internal bool Recenter(long now, bool explicitClick)
    {
        if(!explicitClick||!TryComputeCenter(now,out short candidate,out double deadzone))return false;
        Center=candidate;Deadzone=deadzone;
        ++Epoch; State = Status.Centered; return true;
    }
    internal Observation View(long now, bool foreground = true)
    {
        if (!foreground && (State is Status.Observing or Status.Centered)) Stop(StopReason.Focus);
        if (!Fresh(now))
        {
            if ((State is Status.Observing or Status.Centered) && hasLatest) Stop(StopReason.Gap);
            return Observation.Empty;
        }
        return new(true, NormalizedSteering.From(Latest.LX, State == Status.Centered ? Center : (short)0, reversed),
            Latest.LT, Latest.RT, Latest.Keys, State==Status.Observing?CanRecenter(now):Ready(now), State == Status.Centered);
    }
}

// A future explicit setup can corroborate the one surviving topology/slot
// with actual post-cue right/left mapped-axis motion, and stable return.
// This still DOES NOT prove direct XInput-to-USB-path ownership or native IMU.
internal enum ChallengeStage { Right, RightReturn, Left, LeftReturn, Complete, Failed }
internal enum ChallengeBlock { AwaitCue, AwaitCenter, AwaitRight, AwaitLeft, AwaitReturn, Hold, OppositeDirection, InputNotReleased, TimingOrBinding }
internal sealed class MappingChallenge(PreviewSession session)
{
    private Identity identity;
    private long epoch=-1, cue=-1, last=-1, hold=-1;
    private int count;
    internal const int StepTimeoutMs=15000;
    private bool begun, armed;
    private long oppositeHold=-1;
    private int oppositeCount;
    internal ChallengeBlock Block {get;private set;}=ChallengeBlock.AwaitCue;
    internal bool Armed=>armed;
    internal int HeldCount=>count;
    internal long HeldMs=>hold<0?0:Math.Max(0,last-hold);
    internal ChallengeStage Stage { get; private set; }
    internal bool Start(long now,bool explicitSelectionAndMappingConfirmation)
    {
        if (begun || !explicitSelectionAndMappingConfirmation || session.State!=Status.Centered || !session.Ready(now)) return false;
        identity=session.Identity;epoch=session.Epoch;Stage=ChallengeStage.Right;begun=true;
        return true;
    }
    // Caller acknowledges that the specified cue was actually presented.
    internal bool Cue(ChallengeStage stage,long now)
    {
        if (!Bound() || stage!=Stage || Stage is ChallengeStage.Complete or ChallengeStage.Failed ||
            !session.Fresh(now,PreviewSession.FutureOutputAgeMs) || now<0 || now<=cue) return false;
        if (stage is ChallengeStage.Right or ChallengeStage.Left && !session.Ready(now)) return false;
        cue=now; hold=-1; count=0; armed=false;oppositeHold=-1;oppositeCount=0;Block=ChallengeBlock.AwaitCue;return true;
    }
    private bool Bound()=>begun&&identity==session.Identity&&epoch==session.Epoch&&session.State==Status.Centered;
    internal bool Observe(long now)
    {
        if (!Bound() || cue<0 || !session.Fresh(now,PreviewSession.FutureOutputAgeMs) || now-cue>StepTimeoutMs)
        { Block=ChallengeBlock.TimingOrBinding;Stage=ChallengeStage.Failed; return false; }
        Snapshot s=session.Latest;
        if(s.At<=cue || s.At<=last)return false; // never credit an old value
        if(last>=cue&&s.At-last>PreviewSession.FutureOutputAgeMs){Block=ChallengeBlock.TimingOrBinding;Stage=ChallengeStage.Failed;return false;}
        last=s.At;
        if(!s.Released){Block=ChallengeBlock.InputNotReleased;Stage=ChallengeStage.Failed;return false;}
        double axis=session.View(now).Axis.Value;
        bool side=Stage is ChallengeStage.Right or ChallengeStage.Left;
        if(side&&!armed)
        { if(Math.Abs(axis)<=Math.Max(.10,session.Deadzone))armed=true;else {Block=ChallengeBlock.AwaitCenter;return false;}
          Block=Stage==ChallengeStage.Right?ChallengeBlock.AwaitRight:ChallengeBlock.AwaitLeft;return false; }
        bool opposite=side&&(Stage==ChallengeStage.Right?axis<=-.15:axis>=.15);
        if(opposite){if(oppositeHold<0)oppositeHold=s.At;++oppositeCount;}
        else{oppositeHold=-1;oppositeCount=0;}
        // Corrective guidance only, no direction inference/auto reversal.
        if(opposite&&oppositeCount>=4&&s.At-oppositeHold>=75)
        {hold=-1;count=0;Block=ChallengeBlock.OppositeDirection;return false;}
        bool target=Stage switch
        {
            ChallengeStage.Right=>axis>=.15,
            ChallengeStage.Left=>axis<=-.15,
            ChallengeStage.RightReturn or ChallengeStage.LeftReturn=>Math.Abs(axis)<=Math.Max(.10,session.Deadzone)&&session.Ready(now),
            _=>false
        };
        if(!target){hold=-1;count=0;Block=Stage==ChallengeStage.Right?ChallengeBlock.AwaitRight:Stage==ChallengeStage.Left?ChallengeBlock.AwaitLeft:ChallengeBlock.AwaitReturn;return false;}
        Block=ChallengeBlock.Hold;
        if(hold<0)hold=s.At;
        if(++count<4||s.At-hold<75)return false;
        Stage=Stage switch
        {
            ChallengeStage.Right=>ChallengeStage.RightReturn,
            ChallengeStage.RightReturn=>ChallengeStage.Left,
            ChallengeStage.Left=>ChallengeStage.LeftReturn,
            ChallengeStage.LeftReturn=>ChallengeStage.Complete,
            _=>ChallengeStage.Failed
        };
        cue=-1;count=0;hold=-1;armed=false;Block=ChallengeBlock.AwaitCue;return true;
    }
    internal bool Confirmed(long now)=>Bound()&&Stage==ChallengeStage.Complete&&session.Fresh(now,PreviewSession.FutureOutputAgeMs);
}

// Future routing contract ONLY. The actual program does not consume this
// contract yet. Explicit trial authorization and real per-session corroboration
// are required even when topology and a single XInput slot are inferred.
internal readonly record struct ForegroundProof(string Key, bool Matched);
internal readonly record struct VirtualDemand(bool Eligible, NormalizedSteering Axis, byte Throttle, byte Brake, uint Buttons, bool PhysicalReleased, long HostAt, long Epoch, long ArmGeneration)
{
    internal static VirtualDemand Neutral => new(false, NormalizedSteering.Neutral, 0, 0, 0,false,-1,-1,-1);
}
internal sealed class FutureOutputGuard(PreviewSession session,MappingChallenge challenge)
{
    private string? foreground;
    private long epoch = -1,lastNow=-1,armGeneration;
    private bool trial;
    internal void Disarm() { foreground = null; epoch = -1; trial=false;lastNow=-1; }
    internal bool Arm(ForegroundProof target, long now, bool explicitClick,bool explicitTrialConsent)
    {
        Disarm();
        if (!explicitClick || !explicitTrialConsent || !target.Matched || string.IsNullOrWhiteSpace(target.Key) ||
            !challenge.Confirmed(now) || session.State != Status.Centered || !session.Ready(now) ||
            Math.Abs(session.View(now).Axis.Value)>session.Deadzone)
            return false;
        foreground=target.Key;epoch=session.Epoch;trial=true;lastNow=now;++armGeneration;return true;
    }
    internal VirtualDemand Demand(ForegroundProof target, long now, bool cancelled = false)
    {
        if (cancelled || now<lastNow || !trial || foreground is null || !target.Matched || target.Key!=foreground || epoch!=session.Epoch ||
            !challenge.Confirmed(now) || session.State!=Status.Centered || !session.Fresh(now, PreviewSession.FutureOutputAgeMs))
        { Disarm(); return VirtualDemand.Neutral; }
        lastNow=now;Observation sample=session.View(now);
        return sample.Present ? new(true,sample.Axis.WithDeadzone(session.Deadzone),sample.RT<=3?(byte)0:sample.RT,sample.LT<=3?(byte)0:sample.LT,0,session.Latest.Released,session.Latest.At,session.Epoch,armGeneration) : VirtualDemand.Neutral;
    }
    // Historic exact original XInput flag mapping, retained ONLY for
    // education/source tests. This standalone axes-only route never uses
    // it for a demand; physical buttons remain with the original controller.
    internal static uint MapKeys(ushort keys)
    {
        ushort[] masks=[0x1000,0x2000,0x4000,0x8000,0x0100,0x0200,0x0010,0x0020,0x0040,0x0080,0x0001,0x0002,0x0004,0x0008];
        uint output=0;for(int i=0;i<masks.Length;i++)if((keys&masks[i])!=0)output|=1u<<i;return output;
    }
}

// Buildable adapter seam for a future engine integration; production vJoy is
// deliberately not linked. Only a synthetic test target implements this
// interface in this branch. Always neutral then relinquish on any failure.
internal enum TrialSendResult { Sent, Superseded, Failed }
internal interface ITrialSink : IDisposable
{
    bool Send(VirtualDemand demand);
    TrialSendResult TrySend(VirtualDemand demand)=>Send(demand)?TrialSendResult.Sent:TrialSendResult.Failed;
    bool Neutral();
}
internal readonly record struct SendContext(ForegroundProof Target,long Now,bool Cancelled);
internal sealed class TrialOutputController(FutureOutputGuard guard, Func<ITrialSink> acquire) : IDisposable
{
    private ITrialSink? sink;
    private bool disposed;
    private long lastSentAt=-1,lastSentEpoch=-1,ownedArm=-1;
    internal bool CleanupUnconfirmed { get; private set; }
    internal long ConfirmedAcquires { get; private set; }
    internal long ConfirmedWrites { get; private set; }
    internal long CurrentArmWrites { get; private set; }
    internal long NonNeutralWrites { get; private set; }
    internal long SteeringWrites { get; private set; }
    internal long PedalWrites { get; private set; }
    internal long ConfirmedReleases { get; private set; }
    internal bool OwnedNeutralConfirmed => sink!=null&&ownedArm>=0;
    internal bool Tick(Func<SendContext> current)
    {
        if(CleanupUnconfirmed||disposed)return false;
        VirtualDemand sample;
        try
        {
            var context=current();sample=guard.Demand(context.Target,context.Now,context.Cancelled);
            if(!sample.Eligible){Stop();return false;}
            bool initial=sink is null;long expectedArm=initial?sample.ArmGeneration:ownedArm;
            if(!initial&&sample.ArmGeneration!=ownedArm){Stop();return false;}
            if(initial)
            {
                // Never acquire or begin writing at a nonzero requested
                // state. The actual runtime must enter the game centered
                // and with all controls released.
                if(!Released(sample)){Stop();return false;}
                sink=acquire();
            }
            // Recheck latest actual epoch/freshness/foreground AFTER acquiring
            // and immediately before handing a typed normalized demand to sink.
            // No lock crosses any possible driver call.
            context=current();sample=guard.Demand(context.Target,context.Now,context.Cancelled);
            if(!sample.Eligible || sample.ArmGeneration!=expectedArm || initial&&!Released(sample)){Stop();return false;}
            if(initial)
            {
                // The first operation after acquisition is neutral; only a
                // strictly later host observation may issue a demand.
                bool neutral=false;
                try{neutral=sink!.Neutral();}catch{}
                if(!neutral){CleanupUnconfirmed=true;Close(false);return false;}
                ownedArm=sample.ArmGeneration;lastSentEpoch=sample.Epoch;lastSentAt=sample.HostAt;++ConfirmedAcquires;CurrentArmWrites=0;
                context=current();var afterNeutral=guard.Demand(context.Target,context.Now,context.Cancelled);
                if(!afterNeutral.Eligible||afterNeutral.ArmGeneration!=ownedArm){Stop();return false;}
                return true;
            }
            if(sample.Epoch==lastSentEpoch && sample.HostAt==lastSentAt)return true; // no duplicate handoff from one snapshot
            if(sample.Epoch==lastSentEpoch && sample.HostAt<lastSentAt){Stop();return false;}
            var result=sink!.TrySend(sample);
            if(result==TrialSendResult.Failed){Stop();return false;}
            if(result==TrialSendResult.Sent)
            {
                lastSentEpoch=sample.Epoch;lastSentAt=sample.HostAt;++ConfirmedWrites;++CurrentArmWrites;
                if(sample.Axis.Value!=0||sample.Throttle!=0||sample.Brake!=0)++NonNeutralWrites;
                if(sample.Axis.Value!=0)++SteeringWrites;
                if(sample.Throttle>3||sample.Brake>3)++PedalWrites;
            }
            // A newer same-identity snapshot before the call supersedes this
            // demand. A skipped frame is not a driver failure; do not mark
            // it sent or acquire again. Next control tick accepts the newest.
            // A device/foreground event during the call cannot be undone,
            // but terminate and neutralize immediately on return.
            context=current();
            var afterSend=guard.Demand(context.Target,context.Now,context.Cancelled);
            if(!afterSend.Eligible||afterSend.ArmGeneration!=ownedArm){Stop();return false;}
            return true;
        }
        catch {Stop();return false;}
    }
    private static bool Released(VirtualDemand sample)=>sample.PhysicalReleased&&sample.Axis.Value==0&&sample.Throttle<=3&&sample.Brake<=3&&sample.Buttons==0;
    internal void Stop()=>Close(true);
    private void Close(bool neutral)
    {
        guard.Disarm();lastSentEpoch=lastSentAt=ownedArm=-1;CurrentArmWrites=0;
        ITrialSink? previous=sink;sink=null;
        if(previous is null)return;
        bool verifiedNeutral=false,verifiedRelease=false;
        if(neutral){try{verifiedNeutral=previous.Neutral();if(!verifiedNeutral)CleanupUnconfirmed=true;}
        catch{CleanupUnconfirmed=true;}}
        try{previous.Dispose();verifiedRelease=true;}catch{CleanupUnconfirmed=true;}
        if(verifiedNeutral&&verifiedRelease)++ConfirmedReleases;
    }
    public void Dispose(){disposed=true;Stop();}
}

// API-level composition, not connected to the formal engine. UI/host event
// notifications bump the signal without blocking on OS/driver I/O. All state
// and sink calls run on a serialized control thread. A caller must dispatch
// urgent invalidation promptly, e.g. on PnP/power/session/cancel events.
internal sealed class InputInvalidation
{
    private long value;
    internal long Generation=>Interlocked.Read(ref value);
    internal void Signal()=>Interlocked.Increment(ref value);
}
internal interface IReadOnlyMappedInput { ReadResult Read(); }

internal sealed class MappedTrialRunner(IReadOnlyMappedInput input,Func<ITrialSink> simulatedSink,
    Func<long> clock,InputInvalidation events) : IDisposable
{
    private readonly PreviewSession session=new();
    private MappingChallenge? challenge;
    private FutureOutputGuard? gate;
    private TrialOutputController? output;
    private long generation=-1;
    internal bool CleanupUnconfirmed=>output?.CleanupUnconfirmed==true;
    internal Status State=>session.State;
    private bool Invalidated=>generation!=events.Generation;
    // A stopped runner can never re-select or automatically bind a new slot.
    internal bool Start(bool explicitSelection,bool reverse=false)
    {
        if(!explicitSelection||session.State!=Status.Idle)return false;
        generation=events.Generation;
        try
        {
            ReadResult result=input.Read();
            if(Invalidated||result.Sample is not Snapshot sample||!session.Start(sample.Identity,true,reverse)||
                !session.Accept(sample,clock()))
            { Stop(StopReason.Metadata);return false; }
            challenge=new(session);gate=new(session,challenge);output=new(gate,simulatedSink);return true;
        }
        catch{Stop(StopReason.Metadata);return false;}
    }
    internal bool Poll(bool permittedForeground=true)
    {
        if(HandleInvalidation())return false;
        if(!permittedForeground){Stop(StopReason.Focus);return false;}
        if(session.State is not (Status.Observing or Status.Centered))return false;
        try
        {
            ReadResult result=input.Read();
            if(Invalidated||result.Sample is not Snapshot sample||!session.Accept(sample,clock()))
            { Stop(Invalidated?StopReason.DeviceChanged:StopReason.Metadata);return false; }
            return true;
        }
        catch{Stop(StopReason.Metadata);return false;}
    }
    // Schedule promptly on the serialized control thread, independently of
    // UI drawing. This mock contract alone cannot guarantee a deadline when
    // native metadata/driver calls block; production needs a watchdog.
    internal bool HandleInvalidation()
    {
        if(!Invalidated||generation==-1)return false;
        Stop(StopReason.DeviceChanged);return true;
    }
    internal Observation Preview()
    {
        if(HandleInvalidation())return Observation.Empty;
        try
        {
            var result=session.View(clock());
            if(session.State==Status.Ended)output?.Stop();
            return result;
        }
        catch{Stop(StopReason.Clock);return Observation.Empty;}
    }
    private bool Control(Func<bool> operation)
    {
        if(HandleInvalidation())return false;
        try{return operation();}
        catch{Stop(StopReason.Clock);return false;}
    }
    internal bool Center(bool explicitClick)=>Control(()=>
    {if(!explicitClick)return false;output?.Stop();return !CleanupUnconfirmed&&session.Recenter(clock(),true);});
    internal bool ConfirmMapping(bool explicitGestureConsent)=>Control(()=>challenge?.Start(clock(),explicitGestureConsent)==true);
    internal bool Cue(ChallengeStage stage)=>Control(()=>challenge?.Cue(stage,clock())==true);
    internal bool ObserveChallenge()=>Control(()=>challenge?.Observe(clock())==true);
    internal bool Arm(ForegroundProof target,bool explicitClick,bool explicitTrialConsent)=>Control(()=>
    {
        if(!explicitClick||!explicitTrialConsent)return false;
        output?.Stop(); // retire the old acquisition before any new explicit authorization
        return !CleanupUnconfirmed&&gate?.Arm(target,clock(),true,true)==true;
    });
    internal bool Drive(Func<ForegroundProof> foreground,Func<bool>? cancelled=null)
    {
        try
        {
            if(HandleInvalidation())return false;
            if(cancelled?.Invoke()==true){Stop(StopReason.Cancelled);return false;}
            bool sent=output?.Tick(()=>new(foreground(),clock(),Invalidated||cancelled?.Invoke()==true))==true;
            if(HandleInvalidation())return false;
            if(cancelled?.Invoke()==true){Stop(StopReason.Cancelled);return false;}
            return sent;
        }
        catch{Stop(StopReason.Cancelled);return false;}
    }
    internal void Stop(StopReason reason){session.Stop(reason);output?.Stop();}
    public void Dispose()=>Stop(StopReason.Cancelled);
}
