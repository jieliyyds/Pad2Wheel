using System.Diagnostics;
using G7Probe;
using G7Pro.Extensions;

namespace G7Pro;

// Contract for NEW, empirically verified six-axis providers. Never put raw
// vendor counts into this type. Axes use one right-handed controller frame:
// +X toward player's right, +Y toward top of controller, +Z out of face.
// Positive gyro follows the right-hand rule; acceleration is specific force
// including gravity (at rest its magnitude is about 9.80665 m/s²).
// Clock is the local host Stopwatch clock at sample acquisition, not a
// device timestamp or the time a queue was drained. Sequence is consecutive
// within an epoch; a reconnect changes epoch, never fakes a continuous stream.
internal readonly record struct PhysicalMotionSample(long At,long Sequence,long Epoch,SourceHealth Health,
    Vec DegreesPerSecond,Vec MetresPerSecondSquared);

// One proper (determinant +1) signed axis permutation for BOTH vectors. A
// reflection is not a physical rotation and is rejected. Protocol-specific
// scale/handedness/signs must be established from instrumented motion first.
internal readonly record struct MotionAxisMap(int X,int Y,int Z)
{
    internal static MotionAxisMap Identity=>new(1,2,3);
    internal bool Valid
    {
        get
        {
            if(X is < -3 or > 3 || Y is < -3 or > 3 || Z is < -3 or > 3 || X==0 || Y==0 || Z==0)return false;
            int a=Math.Abs(X),b=Math.Abs(Y),c=Math.Abs(Z);
            return a!=b&&a!=c&&b!=c&&Math.Sign(X)*Math.Sign(Y)*Math.Sign(Z)*((a-b)*(a-c)*(b-c)<0?1:-1)==1;
        }
    }
    internal Vec Apply(Vec v)
    {
        if(!Valid)throw new ArgumentException("Motion axis map must preserve handedness.");
        double Get(int k)=>Math.Sign(k)*(Math.Abs(k) switch{1=>v.X,2=>v.Y,3=>v.Z,_=>throw new ArgumentException()});
        return new(Get(X),Get(Y),Get(Z));
    }
}

// A future device-specific implementation owns I/O on a worker and drains
// bounded, ordered immutable physical samples without blocking the drive loop.
// Must return false for discontinuity/overflow; Check throws on disconnection.
// Never changes input mapping, calibration or vJoy itself.
internal interface IPhysicalMotionFeed : IDisposable
{
    string Name { get; }
    void Open(CancellationToken token);
    void Heartbeat(long now);
    void Check();
    bool Drain(Action<PhysicalMotionSample> consume);
}

// Compatibility bridge only: the existing hand-held DriveSession calibrates
// a legacy-scaled Frame rather than SI. Reference scaling is the SAME as the
// synthetic 125-Hz calibration fixture (14 rotational units per deg/s,
// nominal 7600 acceleration units per g), NOT a claim about G7 hardware
// protocol units. Keep it here; do not change G7/phone/absolute providers,
// legacy Frame, service ABI, DriveSession or vJoy. A new brand must still pass
// independent real motion/scale/axis/latency tests before exposing a route.
internal sealed class PhysicalMotionAdapter(IPhysicalMotionFeed feed,MotionAxisMap axisMap,
    Func<long> clock=null) : IMotionSource
{
    internal const double Gravity=9.80665, LegacyGyroReference=14, LegacyAccelReference=7600;
    internal const int MaxDrain=128;
    private readonly Func<long> now=clock??Stopwatch.GetTimestamp;
    private long epoch,lastSequence,lastAt;
    private bool opened,faulted,disposed;
    public string Name=>feed.Name;
    public void Open(CancellationToken token)
    {
        if(opened||disposed||!axisMap.Valid)throw new UserIssue("体感适配器轴向无效或已使用；请重新连接。");
        opened=true;feed.Open(token);
    }
    public void Heartbeat(long tick)=>feed.Heartbeat(tick);
    public void Check()
    {
        if(faulted)throw new UserIssue("体感样本异常或连接中断；请重新连接并校准。");
        feed.Check();
    }
    internal static bool TryFrame(PhysicalMotionSample s,MotionAxisMap map,long tick,out Frame result)
    {
        result=default;
        // No guessed units: data must be in the documented finite range. Late
        // queued samples, future timestamps, invalid health and frame IDs fail.
        if(!map.Valid||s.Health!=SourceHealth.Ready||s.At<=0||s.At>tick||Frame.Seconds(tick,s.At)>=Steering.Timeout||s.Sequence<=0||s.Epoch<=0||
            !(s.DegreesPerSecond.Length<=4000)||!(s.MetresPerSecondSquared.Length<=200))return false;
        result=new(s.At,map.Apply(s.DegreesPerSecond)*LegacyGyroReference,map.Apply(s.MetresPerSecondSquared)*(LegacyAccelReference/Gravity));return true;
    }
    public bool Drain(Action<Frame> consume)
    {
        if(faulted||!opened||disposed)return false;
        var batch=new List<PhysicalMotionSample>();bool overflow=false;
        // Validate the COMPLETE batch before exposing any frame to DriveSession.
        bool complete=feed.Drain(s=>{if(batch.Count<MaxDrain)batch.Add(s);else overflow=true;});
        if(!complete||overflow){faulted=true;return false;}
        var frames=new List<Frame>(batch.Count);long tick=now();
        foreach(var s in batch)
        {
            if(!TryFrame(s,axisMap,tick,out var f)|| (epoch!=0&&(s.Epoch!=epoch||s.Sequence!=lastSequence+1||s.At<=lastAt||Frame.Seconds(s.At,lastAt)>=Steering.Timeout)))
            {faulted=true;return false;}
            epoch=s.Epoch;lastSequence=s.Sequence;lastAt=s.At;frames.Add(f);
        }
        foreach(var f in frames)consume(f);
        return true;
    }
    public void Dispose(){if(disposed)return;disposed=true;feed.Dispose();}
}
