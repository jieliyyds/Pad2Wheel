using Kp40Mapped;
using System.Collections.Concurrent;
using System.Diagnostics;

static class Verification
{
    private static int checks;
    private static readonly Identity Receiver=new(new string('A',64),new string('B',64),0,BindingProof.UniqueTopologyInference);
    private static void Must(bool condition,string message){++checks;if(!condition)throw new Exception(message);}
    private static Snapshot Sample(long at,short lx=0,byte lt=0,byte rt=0,ushort keys=0)
    {
        long ticks=(long)Math.Ceiling(at*(double)Stopwatch.Frequency/1000);
        return new(Receiver,WindowsReadOnly.Milliseconds(ticks),1,lx,lt,rt,keys,ticks);
    }
    private sealed class Fixture : IReadOnlyMappedInput,IDisposable
    {
        internal readonly BlockingCollection<ReadResult> Frames = new();
        internal readonly ManualResetEventSlim Entered = new(false);
        public ReadResult Read(){Entered.Set();return Frames.Take();}
        public void Dispose(){Frames.Dispose();Entered.Dispose();}
    }
    private static void Await(Func<bool> condition,string detail)
    {Must(SpinWait.SpinUntil(condition,5000),detail);}
    private static long now=1000;
    private static long Now()=>Interlocked.Read(ref now);
    private static void Set(long at)=>Interlocked.Exchange(ref now,at);
    private static Kp40Input Start(Fixture fixture,CancellationToken token=default)
    {
        var input=new Kp40Input(Receiver,fixture,Now);input.Open(token);
        Must(fixture.Entered.Wait(5000),"worker independently starts");
        return input;
    }
    private static void Post(Fixture fixture,ReadResult result,long at)
    {Set(at);fixture.Frames.Add(result);}
    private static void Retire(Kp40Input input,Fixture fixture)
    {
        var stopped=input.Stop();
        if(!stopped.IsCompleted)fixture.Frames.Add(new(null,"fixture release"));
        Must(stopped.Wait(5000)&&input.ClosingConfirmed&&input.Latest==null,"actual retirement completes only after native fixture returns");
    }
    internal static void Main()
    {
        try{_ = new Kp40Input(Receiver with {Proof=BindingProof.DirectPhysicalBinding});throw new Exception("false direct proof accepted");}
        catch(ArgumentException){++checks;}
        using(var f=new Fixture())
        using(var input=Start(f))
        {
            var a=Sample(1010,10000,235,255,0x1000);Post(f,new(a,""),1010);
            Await(()=>input.Latest==a,"all controls same immutable XInput snapshot");
            Must(input.Check()&&input.Validate(a,1010)==Kp40Validation.Current&&a.HostTicks>0,"exact source accepted");
            var b=Sample(1040,0);Post(f,new(b,""),1040);
            Await(()=>input.Latest==b,"released snapshot replaces old demand");
            Must(input.Validate(a,1030)==Kp40Validation.Superseded&&input.Validate(b,1040)==Kp40Validation.Current,
                "new snapshot after older caller now supersedes old throttle, no false timing failure");
            Must(input.RequireLiveContinuity(),"strict age after centering");
            Set(1141);Must(!input.Check()&&input.Revoked&&input.Fault==Kp40InputFault.Timing&&input.Latest==null,"100ms age fails closed");
            Retire(input,f);
        }
        Set(2000);
        using(var f=new Fixture())
        using(var input=Start(f))
        {
            var a=Sample(2010);Post(f,new(a,""),2010);Await(()=>input.Latest==a,"initial reading");
            var b=Sample(2250);Post(f,new(b,""),2250);Await(()=>input.Latest==b,"preview retains original 250ms gap");
            Must(input.RequireLiveContinuity(),"live now requires 100ms continuity");
            Post(f,new(Sample(2351),""),2351);Await(()=>input.Revoked,"latent gap cannot be erased by new fresh sample");
            Must(input.Fault==Kp40InputFault.Timing&&input.Latest==null,"latent gap terminal");
            Retire(input,f);
        }
        Set(3000);
        using(var f=new Fixture())
        using(var input=Start(f))
        {
            Post(f,new(Sample(3010),""),
                3010);Await(()=>input.Latest.HasValue,"identity regression first read");
            var swapped=Sample(3040) with {Identity=Receiver with{RootFingerprint=new string('C',64)}};
            Post(f,new(swapped,""),3040);Await(()=>input.Revoked,"same slot changed root fails");
            Must(input.Fault==Kp40InputFault.Identity&&input.Latest==null,"no old output");
            Retire(input,f);
        }
        Set(4000);
        using(var f=new Fixture())
        using(var input=Start(f))
        {
            var a=Sample(4010);Post(f,new(a,""),4010);Await(()=>input.Latest==a,"valid before metadata failure");
            Post(f,new(null,"XInput 槽缺失、冲突或读取失败"),4040);Await(()=>input.Revoked,"explicit fail revokes");
            Must(input.Validate(a,4040)==Kp40Validation.Revoked&&input.Fault==Kp40InputFault.Slot,"old demand denied after fail");
            Retire(input,f);
        }
        Set(5000);
        using(var f=new Fixture())
        using(var input=Start(f))
        {
            input.Invalidate(Kp40InputFault.DeviceChanged);Must(input.Revoked&&input.Latest==null&&!input.ClosingConfirmed,"event invalidates before blocked read returns");
            var close=input.Stop();Must(!close.IsCompleted,"stop must not claim blocked read retired");
            Post(f,new(Sample(5010),""),5010);Must(close.Wait(5000)&&input.ClosingConfirmed&&input.Latest==null,"late returned read never republish");
            Must(input.Fault==Kp40InputFault.DeviceChanged,"first true reason preserved");
        }
        Set(6000);
        using(var f=new Fixture())
        using(var cancelled=new CancellationTokenSource())
        using(var input=Start(f,cancelled.Token))
        {
            cancelled.Cancel();Must(input.Revoked&&input.Fault==Kp40InputFault.Cancelled&&!input.ClosingConfirmed,"token immediately revokes blocked worker");
            Retire(input,f);
        }
        Set(7000);
        using(var f=new Fixture())
        using(var input=Start(f))
        {
            Set(12001);Must(!input.Check()&&input.Fault==Kp40InputFault.StartTimeout&&input.Latest==null,"five-second startup gate independent of blocked metadata");
            Retire(input,f);
        }
        Set(13000);
        using(var f=new Fixture())
        using(var input=Start(f))
        {
            var a=Sample(13010);Post(f,new(a,""),13010);Await(()=>input.Latest==a,"snapshot before tampering");
            Must(input.Validate(a with{LT=255},13010)==Kp40Validation.Revoked&&input.Fault==Kp40InputFault.Identity,"same time/different data cannot authorize");
            Retire(input,f);
        }
        Set(14000);
        using(var f=new Fixture())
        using(var input=Start(f))
        {
            var a=Sample(14010) with {HostTicks=1};Post(f,new(a,""),14010);
            Await(()=>input.Revoked,"inconsistent real time pair");
            Must(input.Fault==Kp40InputFault.Timing,"never fake timestamp");
            Retire(input,f);
        }
        using(var input=new Kp40Input(Receiver))
        {
            Must(input.Stop().IsCompletedSuccessfully&&input.Revoked,"never-started stop confirmed");
            try{input.Open(default);throw new Exception("stopped instance reopened");}catch(InvalidOperationException){++checks;}
        }
        Console.WriteLine($"PASS {checks} integrated KP40 read-only worker checks; no Windows device, no driver, no process actions.");
    }
}
