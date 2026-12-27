#nullable enable
using System.Diagnostics;

namespace Kp40Mapped;

internal enum Kp40Validation { Current, Superseded, Revoked }
internal enum Kp40InputFault { None, Busy, Identity, Slot, Read, Timing, StartTimeout, Cancelled, DeviceChanged, PowerChanged, SessionChanged }

/// <summary>One explicitly selected, ordinary XInput receiver. No device writes,
/// vJoy, control profile changes, calibration or output side effects.
/// A background metadata/read worker publishes one immutable same-slot snapshot;
/// all consumers must use exactly that snapshot. A revoked instance cannot reopen.
/// Native metadata may block: stopping invalidates input immediately, but
/// Completion is confirmed only after the worker actually retires.</summary>
internal sealed class Kp40Input : IDisposable
{
    private sealed record Publication(Snapshot? Sample,Kp40InputFault Fault,string Failure,bool Live=false)
    {
        internal bool Revoked=>Fault!=Kp40InputFault.None;
    }
    private readonly Identity selected;
    private readonly IReadOnlyMappedInput input;
    private readonly Func<long> clock;
    private readonly TaskCompletionSource completion=new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Publication current=new(null,Kp40InputFault.None,"");
    private CancellationTokenRegistration registration;
    private long openedAt=-1;
    private int lifecycle;
    internal Kp40Input(Identity confirmed,IReadOnlyMappedInput? reader=null,Func<long>? clock=null)
    {
        // XInput supplies no hardware path. The best verified evidence is
        // an unambiguous physical root/interface and one logical input slot.
        // No caller may assert DirectPhysicalBinding from this adapter.
        if(!confirmed.Valid||confirmed.Proof!=BindingProof.UniqueTopologyInference)
            throw new ArgumentException("未确认唯一北通接收器及逻辑槽。",nameof(confirmed));
        selected=confirmed;
        input=reader??new WindowsReadOnly();
        this.clock=clock??(()=>WindowsReadOnly.Now);
    }
    internal Identity Selected=>selected;
    // Capture once, then Validate the exact immutable value before every
    // nonzero send. No PnP enumeration or reader call on the output thread.
    internal Snapshot? Latest=>Volatile.Read(ref current).Sample;
    internal Kp40InputFault Fault=>Volatile.Read(ref current).Fault;
    internal string Failure=>Volatile.Read(ref current).Failure;
    internal bool Revoked=>Volatile.Read(ref current).Revoked;
    internal Task Completion=>completion.Task;
    internal bool ClosingConfirmed=>Completion.IsCompletedSuccessfully;
    internal bool Opened=>Volatile.Read(ref lifecycle)==1;
    private static int MaxAge(Publication value)=>value.Live?PreviewSession.FutureOutputAgeMs:PreviewSession.PreviewAgeMs;

    // Returns immediately. The caller waits for fresh Latest and separately
    // verifies this session's real center/right/return/left/return; this
    // selection itself never authorizes a write or creates a motion Frame.
    internal void Open(CancellationToken token)
    {
        if(Interlocked.CompareExchange(ref lifecycle,1,0)!=0)
            throw new InvalidOperationException("北通输入实例已经打开或撤销。");
        try
        {
            Volatile.Write(ref openedAt,clock());
            if(Volatile.Read(ref openedAt)<0){Invalidate(Kp40InputFault.Timing);Finish();return;}
            registration=token.Register(()=>Invalidate(Kp40InputFault.Cancelled));
            if(Revoked){Finish();return;}
            new Thread(ReadLoop){IsBackground=true,Name="Pad2Wheel KP40 read-only input"}.Start();
        }
        catch
        {
            Invalidate(Kp40InputFault.Read);Finish();throw;
        }
    }

    // Called when mapping calibration/centering is confirmed. The existing
    // initial preview may tolerate <250 ms; all sends still require <=100 ms
    // and a stream once centered cannot silently fall back to preview timing.
    internal bool RequireLiveContinuity()
    {
        while(true)
        {
            var before=Volatile.Read(ref current);
            if(before.Revoked)return false;
            if(before.Live||ReferenceEquals(Interlocked.CompareExchange(ref current,before with {Live=true},before),before))break;
        }
        return Check();
    }

    // Check for any terminal/expired stream without waiting on the reader.
    // Read current first, then clock; this won't mistake a newly published
    // valid sample for a clock reversal just because the caller held old now.
    internal bool Check()
    {
        for(int tries=0;tries<2;++tries)
        {
            var value=Volatile.Read(ref current);
            if(value.Revoked||!Opened)return false;
            long now=clock();
            if(value.Sample is not Snapshot sample)
            {
                long started=Volatile.Read(ref openedAt);
                if(started>=0&&(now<started||now-started>5000))
                {
                    if(Expire(value,now<started?Kp40InputFault.Timing:Kp40InputFault.StartTimeout))return false;
                    continue; // a legitimate first sample won the race
                }
                return false;
            }
            if(now<sample.At||now-sample.At>MaxAge(value))
            {
                if(Expire(value,Kp40InputFault.Timing))return false;
                continue; // a newer publication could legitimately be fresh
            }
            // Invalidation may have won after the age check. Never act on
            // Check alone; Validate below checks the exact sample before send.
            return !Revoked;
        }
        return false;
    }

    internal Kp40Validation Validate(Snapshot expected,long now)
    {
        var value=Volatile.Read(ref current);
        if(value.Revoked||value.Sample is not Snapshot newest||!Opened)return Kp40Validation.Revoked;
        if(expected.Identity!=selected||newest.Identity!=selected||expected.At<0||
            expected.HostTicks<=0||WindowsReadOnly.Milliseconds(expected.HostTicks)!=expected.At||
            newest.At<expected.At||now<expected.At||now-expected.At>PreviewSession.FutureOutputAgeMs)
        {
            Invalidate(Kp40InputFault.Timing);return Kp40Validation.Revoked;
        }
        // A newer same-identity snapshot wins, including the case where
        // its timestamp is just after the now captured by the older caller.
        // We do NOT forward the earlier sample, and do not treat new valid
        // XInput input as a clock jump. Re-evaluate on the next control tick.
        if(newest.At>expected.At||newest.HostTicks>expected.HostTicks)
        {
            if(now>=newest.At&&now-newest.At>PreviewSession.FutureOutputAgeMs)
            {Expire(value,Kp40InputFault.Timing);return Kp40Validation.Revoked;}
            return Revoked?Kp40Validation.Revoked:Kp40Validation.Superseded;
        }
        if(newest!=expected)
        {
            Invalidate(Kp40InputFault.Identity);return Kp40Validation.Revoked;
        }
        // If publication or an event changed during validation, discard this
        // frame. A pure same-snapshot check never authorizes a future write.
        var check=Volatile.Read(ref current);
        if(check.Revoked)return Kp40Validation.Revoked;
        return ReferenceEquals(check,value)?Kp40Validation.Current:Kp40Validation.Superseded;
    }

    private void ReadLoop()
    {
        try
        {
            while(!Revoked)
            {
                ReadResult read=input.Read(); // may block: no held locks, never a device write
                if(Revoked)return;
                if(read.Sample is not Snapshot sample)
                {Invalidate(FaultFor(read.Failure));return;}
                if(!sample.Identity.Valid||sample.Identity!=selected)
                {Invalidate(Kp40InputFault.Identity);return;}
                while(true)
                {
                    var before=Volatile.Read(ref current);
                    if(before.Revoked)return;
                    long now=clock();
                    long started=Volatile.Read(ref openedAt);
                    int allowed=MaxAge(before);
                    if(sample.At<0||sample.At<started||sample.At>now||sample.HostTicks<=0||
                        WindowsReadOnly.Milliseconds(sample.HostTicks)!=sample.At||now-sample.At>allowed||
                        before.Sample is Snapshot prev&&(sample.At<=prev.At||sample.HostTicks<=prev.HostTicks||sample.At-prev.At>allowed))
                    {Invalidate(Kp40InputFault.Timing);return;}
                    if(before.Sample==null&&(now<started||now-started>5000))
                    {Invalidate(Kp40InputFault.StartTimeout);return;}
                    var next=new Publication(sample,Kp40InputFault.None,"",before.Live);
                    // Only this worker publishes samples. The other sole
                    // nonterminal update tightens Preview→Live continuity.
                    // If that update wins a race while the read is blocked,
                    // re-evaluate with its now stricter budget before any
                    // publication; it cannot be overwritten by an old age.
                    if(ReferenceEquals(Interlocked.CompareExchange(ref current,next,before),before))break;
                }
                Thread.Sleep(15);
            }
        }
        catch{Invalidate(Kp40InputFault.Read);}
        finally{Finish();}
    }

    // Uses CAS on the exact observed publication so a newer fresh sample
    // winning a race with an age check is not wrongly revoked as stale.
    private bool Expire(Publication expected,Kp40InputFault fault)
    {
        if(expected.Revoked)return true;
        return ReferenceEquals(Interlocked.CompareExchange(ref current,new Publication(null,fault,Label(fault),expected.Live),expected),expected);
    }
    internal void Invalidate(Kp40InputFault fault=Kp40InputFault.DeviceChanged)
    {
        if(fault==Kp40InputFault.None)fault=Kp40InputFault.Read;
        while(true)
        {
            var before=Volatile.Read(ref current);
            if(before.Revoked)return; // preserve the first actual failure
            if(ReferenceEquals(Interlocked.CompareExchange(ref current,new Publication(null,fault,Label(fault),before.Live),before),before))
                return;
        }
    }

    // The existing Windows reader's strings contain only fixed labels; map
    // them to stable anonymous fault classes, not raw paths or exceptions.
    private static Kp40InputFault FaultFor(string? text)
    {
        if(text?.Contains("先正常退出北通客户端")==true)return Kp40InputFault.Busy;
        if(text?.Contains("槽")==true)return Kp40InputFault.Slot;
        if(text?.Contains("拓扑")==true)return Kp40InputFault.Identity;
        return Kp40InputFault.Read;
    }
    private static string Label(Kp40InputFault fault)=>fault switch
    {
        Kp40InputFault.Busy=>"请先正常退出北通客户端、更新工具和其他 Pad2Wheel 实例；不强制结束。",
        Kp40InputFault.Identity=>"北通原装接收器、根/接口身份或逻辑槽未能安全确认。",
        Kp40InputFault.Slot=>"普通 XInput 槽缺失、冲突或读取失败。",
        Kp40InputFault.Timing=>"普通输入超过连续性或新鲜度门槛。需停止并重新连接、回中。",
        Kp40InputFault.StartTimeout=>"未在五秒内取得唯一北通接收器的合法输入。",
        Kp40InputFault.Cancelled=>"本轮输入已取消或停止。",
        Kp40InputFault.DeviceChanged=>"设备拓扑变化，已撤销此前输入授权。",
        Kp40InputFault.PowerChanged=>"系统电源状态变化，已撤销此前输入授权。",
        Kp40InputFault.SessionChanged=>"系统会话变化，已撤销此前输入授权。",
        _=>"Windows 只读设备读取或核对失败。"
    };

    private void Finish()
    {
        registration.Dispose();
        Interlocked.Exchange(ref lifecycle,2);
        completion.TrySetResult();
    }
    internal Task Stop()
    {
        Invalidate(Kp40InputFault.Cancelled);
        // A stopped instance never starts. If a worker was already started,
        // only its actual finally may confirm that the read has retired.
        if(Interlocked.CompareExchange(ref lifecycle,2,0)==0)completion.TrySetResult();
        return Completion;
    }
    public void Dispose()=>_ = Stop();
}
