using Kp40Mapped;
using System.Runtime.InteropServices;

static class Test
{
    private static int checks;
    private static readonly Identity Receiver=new(new string('A',64),new string('B',64),0,BindingProof.UniqueTopologyInference);
    private static readonly ForegroundProof A=new("game-A-path-proof",true), B=new("game-B-path-proof",true), No=new("",false);
    private static void Must(bool yes,string why){++checks;if(!yes)throw new Exception("FAIL: "+why);}
    private sealed class MockSlot : ISlotReader
    {
        internal readonly uint[] Result=[1167,1167,1167,1167];
        internal readonly SlotState[] Data=new SlotState[4];
        internal readonly int[] Calls=new int[4];
        public uint Get(uint i,out SlotState s){Calls[i]++;s=Data[i];return Result[i];}
    }
    private sealed class SyntheticSource : IReadOnlyMappedInput
    {
        internal Snapshot? Sample;
        internal Action? DuringRead;
        public ReadResult Read(){DuringRead?.Invoke();return new(Sample,Sample.HasValue?"":"synthetic absent");}
    }
    private sealed class FakeSink(List<string> calls) : ITrialSink
    {
        internal bool FailSend,FailNeutral,ThrowSend,SkipSend;
        internal VirtualDemand Last;
        public bool Send(VirtualDemand value){calls.Add("send");Last=value;if(ThrowSend)throw new Exception();return !FailSend;}
        public TrialSendResult TrySend(VirtualDemand value)=>SkipSend?TrialSendResult.Superseded:Send(value)?TrialSendResult.Sent:TrialSendResult.Failed;
        public bool Neutral(){calls.Add("neutral");return !FailNeutral;}
        public void Dispose(){calls.Add("release");}
    }
    private static Snapshot Frame(long t,short lx=0,byte lt=0,byte rt=0,ushort keys=0,Identity? identity=null)=>
        new(identity??Receiver,t,(uint)(t/10),lx,lt,rt,keys);
    private static PreviewSession Session()
    {
        var s=new PreviewSession();Must(s.Start(Receiver,true),"start explicit");return s;
    }
    private static void Hold(PreviewSession s,ref long t,short lx=0,int count=18,byte lt=0,byte rt=0,ushort keys=0)
    {
        for(int i=0;i<count;++i){t+=33;Must(s.Accept(Frame(t,lx,lt,rt,keys),t),"accept real synthetic time");}
    }
    private static void Center(PreviewSession s,ref long t)
    {
        Hold(s,ref t,-790);Must(s.Ready(t),"center hold duration/count");Must(!s.Recenter(t,false),"no implicit calibration");
        Must(s.Recenter(t,true)&&s.Center==-790,"explicit center");
    }
    private static MappingChallenge Challenge(PreviewSession s,ref long t,bool reverse=false)
    {
        var c=new MappingChallenge(s);Must(!c.Start(t,false),"no implicit trial");Must(c.Start(t,true),"explicit challenge");
        var steps=new[]{ ChallengeStage.Right,ChallengeStage.RightReturn,ChallengeStage.Left,ChallengeStage.LeftReturn };
        short[] lx=reverse?[(short)-25598,-790,7157,-790]:[7157,-790,-25598,-790];
        for(int i=0;i<4;++i)
        {
            Must(c.Cue(steps[i],t),"cue "+steps[i]);
            bool advanced=false;
            if(i is 0 or 2)
            {
                t+=33;Must(s.Accept(Frame(t,-790),t),"neutral after cue");Must(!c.Observe(t),"initial postcue center arms, not proof");
            }
            for(int k=0;k<30&&!advanced;++k)
            {
                t+=33;Must(s.Accept(Frame(t,lx[i]),t),"actual direction/return sample");
                advanced=c.Observe(t);
            }
            Must(advanced,"advance actual stage "+steps[i]);
        }
        Must(c.Confirmed(t),"confirmed both directions and stable returns");
        return c;
    }

    static void Main(string[] args)
    {
        if(args.SequenceEqual(new[]{"--verify-no-device-entry"}))
        {
            if(!OperatingSystem.IsWindows())throw new Exception("Windows-only no-device fixture");
            var sentinel=new MockSlot();var r=new WindowsReadOnly(sentinel).Read();
            Must(!r.Sample.HasValue && sentinel.Calls.All(x=>x==0),"no-target Windows metadata entry must not read any ordinary input");
            Console.WriteLine("PASS Windows no-target entry; no device input or output");return;
        }
        // Baseline data points are synthesized to exercise V8 aggregate bounds;
        // these are NOT replayed real samples or hardware results.
        Must(FutureOutputGuard.MapKeys(0x0010)==(1u<<6)&&FutureOutputGuard.MapKeys(0x0020)==(1u<<7),"historic START/BACK bit mapping, not used by axes-only trial");
        Must(NormalizedSteering.From(700).WithDeadzone(.03).Value==0&&NormalizedSteering.From(32767).WithDeadzone(.12).Value==1,"percent deadzone no jitter/full endpoint");
        Must(NormalizedSteering.From(-32768).Value==-1 && NormalizedSteering.From(32767).Value==1,"axis endpoints");
        Must(NormalizedSteering.From(-790,-790).Value==0&&NormalizedSteering.From(-32768,-790).Value==-1&&
             NormalizedSteering.From(32767,-790).Value==1,"offset asymmetric endpoints");
        Must(NormalizedSteering.From(32767,0,true).Value==-1&&NormalizedSteering.From(-32768,0,true).Value==1,"reverse explicit");
        Must(Marshal.SizeOf<SlotState>()==16,"full XINPUT_STATE layout");
        var slot=new MockSlot();slot.Result[1]=0;slot.Data[1]=new(){LX=-2580,LT=235,RT=255,Keys=0x1000,Packet=99};
        Must(UniqueSlot.Read(slot,()=>123,out int index,out var state,out long at)&&index==1&&at==123,"single slot");
        Must(state.LX==-2580&&state.LT==235&&state.RT==255&&state.Keys==0x1000&&state.Packet==99,"same immutable source values");
        Must(slot.Calls.SequenceEqual(new[]{1,1,1,1}),"each slot exactly once");
        slot.Result[2]=0;Must(!UniqueSlot.Read(slot,()=>123,out index,out state,out at)&&index==-1&&state.LX==0&&at==-1,"multi-slot zero");
        slot.Result[2]=1;Must(!UniqueSlot.Read(slot,()=>123,out index,out state,out at),"slot error fails closed");
        Must(slot.Calls.SequenceEqual(new[]{3,3,3,3}),"fault still scans four once");

        const string root=@"USB\VID_20BC&PID_5127\PHYSICAL-FIXTURE";
        const string mi0=@"USB\VID_20BC&PID_5127&MI_00\C0";
        const string mi1=@"USB\VID_20BC&PID_5127&MI_01\C1";
        const string low=@"USB\VID_20BC&PID_5127\ALIAS";
        const string hub=@"USB\ROOT_HUB30\FIXTURE";
        string[] hw=[@"USB\VID_20BC&PID_5127&REV_0100"];
        NodeEvidence[] nodes=[new(root,root,"USBCCGP"),new(mi0,root,"XUSB22"),new(mi1,root,"HIDUSB"),new(low,root,"HIDUSB")];
        Must(ExactTopology.PhysicalRoot([low,mi1,root,hub])==root,"highest physical root, not lower alias");
        Must(ExactTopology.PhysicalRoot([low,mi1,root])==null,"real USB boundary required");
        Must(ExactTopology.PhysicalRoot([low,low,hub])==null,"loop fails");
        Must(!ExactTopology.Model(@"USB\VID_20BC&PID_51270\FIXTURE"),"no PID prefix guess");
        Must(ExactTopology.Select(nodes,hw,out string found)&&found==root,"exact root and stock MI0/MI1");
        Must(!ExactTopology.Select(nodes,["USB\\VID_20BC&PID_5127&REV_9999"],out _),"exact revision");
        Must(!ExactTopology.Select(nodes.Where(n=>n.Id!=mi0).ToArray(),hw,out _),"missing MI0");
        Must(!ExactTopology.Select([..nodes,new(mi0,root,"XUSB22")],hw,out _),"duplicate MI0");
        Must(!ExactTopology.Select([..nodes,new(@"USB\VID_20BC&PID_5127\OTHER",root+"2","")],hw,out _),"two roots");
        Must(!ExactTopology.Select([..nodes,new(@"ROOT\VIGEMBUS\1","","VIGEMBUS")],hw,out _),"virtual Xbox veto");
        Must(!ExactTopology.Select([..nodes,new(@"USB\VID_3537&PID_1004\1","","")],hw,out _),"other known pad veto");
        var bad=nodes.ToArray();bad[1]=bad[1] with {Service="HIDUSB"};
        Must(!ExactTopology.Select(bad,hw,out _),"wrong stock service");
        Must(!ExactTopology.Select([..nodes,new(@"USB\VID_9999&PID_1234\A","","XUSB")],hw,out _),"other gaming service veto");
        Must(!ExactTopology.Select([..nodes,new(@"HID\VID_9999&PID_1234&IG_00\A","","")],hw,out _),"explicit unknown controller metadata cannot be treated safe");
        Must(!ExactTopology.Select([..nodes,new(@"XUSB\VID_9999&PID_1234\A","","")],hw,out _),"explicit unknown XUSB controller veto");

        var idle=new PreviewSession();Must(!idle.Start(Receiver,false)&&!idle.Start(default,true),"explicit identity");
        Must(!idle.Accept(Frame(100),100)&&!idle.View(100).Present,"no unsolicited preview");
        long t=0;var s=Session();
        Hold(s,ref t,lt:235);Must(!s.Ready(t)&&!s.Recenter(t,true),"held trigger cannot center");
        Hold(s,ref t,keys:1);Must(!s.Ready(t),"held key cannot center");
        Hold(s,ref t,12000);Must(!s.Ready(t),"off center cannot arm");
        Center(s,ref t);
        var c=new MappingChallenge(s);Must(c.Start(t,true)&&c.Cue(ChallengeStage.Right,t),"early pose fixture");
        for(int i=0;i<10;i++){t+=33;Must(s.Accept(Frame(t,7157),t),"early sample");Must(!c.Observe(t),"already side before first postcue neutral not proof");}
        Must(!c.Confirmed(t),"early never grants trial");

        t=0;s=Session();Center(s,ref t);c=Challenge(s,ref t);
        var guard=new FutureOutputGuard(s,c);
        Must(!guard.Arm(A,t,false,true)&&!guard.Arm(A,t,true,false)&&!guard.Arm(No,t,true,true),"explicit authorized whitelist required");
        Must(guard.Arm(A,t,true,true),"only qualified explicit trial");
        var calls=new List<string>();var fake=new FakeSink(calls);
        using(var controller=new TrialOutputController(guard,()=>{calls.Add("acquire");return fake;}))
        {
            Must(controller.Tick(()=>new(A,t,false))&&calls.SequenceEqual(new[]{"acquire","neutral"}),"acquire and initial neutral");
            Must(controller.Tick(()=>new(A,t,false))&&calls.SequenceEqual(new[]{"acquire","neutral"}),"no send from acquisition sample");
            t+=33;Must(s.Accept(Frame(t,7000,235),t),"superseded demand fixture");
            fake.SkipSend=true;Must(controller.Tick(()=>new(A,t,false))&&calls.SequenceEqual(new[]{"acquire","neutral"}),"superseded snapshot does not write or disarm");fake.SkipSend=false;
            t+=33;Must(s.Accept(Frame(t,32767,235,255,0x1000),t),"live same snapshot");
            Must(controller.Tick(()=>new(A,t,false))&&controller.ConfirmedAcquires==1&&controller.ConfirmedWrites==1&&controller.NonNeutralWrites==1,"eligible fake axes send and actual confirmation counts");
            Must(fake.Last.Axis.Value==1&&fake.Last.Throttle==255&&fake.Last.Brake==235&&fake.Last.Buttons==0&&!fake.Last.PhysicalReleased,"typed actual mapped axes only; physical keys retained solely for release evidence");
            Must(calls.SequenceEqual(new[]{"acquire","neutral","send"}),"acquire then send");
            Must(controller.Tick(()=>new(A,t,false))&&calls.SequenceEqual(new[]{"acquire","neutral","send"}),"same host snapshot not resent");
            Must(!controller.Tick(()=>new(B,t,false)),"A to B denied without center/explicit arm");
            Must(calls.SequenceEqual(new[]{"acquire","neutral","send","neutral","release"})&&controller.ConfirmedReleases==1,"A to B neutral first/release confirmation");
            Must(!controller.Tick(()=>new(A,t,false)),"A return not rearmed");
        }
        t=0;s=Session();Center(s,ref t);c=Challenge(s,ref t);guard=new(s,c);Must(guard.Arm(A,t,true,true),"fresh trial");
        calls.Clear();fake=new(calls);
        using(var controller=new TrialOutputController(guard,()=>{calls.Add("acquire");return fake;}))
        {
            int reads=0;
            Must(!controller.Tick(()=>new(++reads==1?A:B,t,false)),"recheck foreground after acquire");
            Must(calls.SequenceEqual(new[]{"acquire","neutral","release"}),"never send after acquisition race");
        }
        t=0;s=Session();Center(s,ref t);c=Challenge(s,ref t);guard=new(s,c);Must(guard.Arm(A,t,true,true),"movement before acquire fixture");
        calls.Clear();fake=new(calls);
        using(var controller=new TrialOutputController(guard,()=>{calls.Add("acquire");return fake;}))
        {
            t+=33;Must(s.Accept(Frame(t,7157,235),t),"moved before acquire");Must(!controller.Tick(()=>new(A,t,false))&&calls.Count==0,"non-neutral never acquires");
        }
        t=0;s=Session();Center(s,ref t);c=Challenge(s,ref t);guard=new(s,c);Must(guard.Arm(A,t,true,true),"rearm existing sink fixture");
        calls.Clear();fake=new(calls);
        using(var controller=new TrialOutputController(guard,()=>fake))
        {
            Must(controller.Tick(()=>new(A,t,false)),"old sink neutral");
            Must(guard.Arm(B,t,true,true),"direct consumer attempts replacement authorization");
            Must(!controller.Tick(()=>new(B,t,false))&&calls.SequenceEqual(new[]{"neutral","neutral","release"}),"arm generation never reuses old acquisition");
        }
        t=0;s=Session();Center(s,ref t);c=Challenge(s,ref t);guard=new(s,c);Must(guard.Arm(A,t,true,true),"physical key release fixture");
        calls.Clear();fake=new(calls);
        using(var controller=new TrialOutputController(guard,()=>{calls.Add("acquire");return fake;}))
        {t+=33;Must(s.Accept(Frame(t,-790,keys:0x0010),t),"start key is physically held");
         Must(!controller.Tick(()=>new(A,t,false))&&calls.Count==0,"axis-only zero virtual keys cannot bypass held physical key");}
        t=0;s=Session();Center(s,ref t);c=Challenge(s,ref t);guard=new(s,c);Must(guard.Arm(A,t,true,true),"fresh trial again");
        calls.Clear();fake=new(calls);
        using(var controller=new TrialOutputController(guard,()=>fake))
        {
            Must(controller.Tick(()=>new(A,t,false)),"initial neutral before send failure");
            fake.FailSend=fake.FailNeutral=true;t+=33;Must(s.Accept(Frame(t,10000),t),"new sample for failing send");
            Must(!controller.Tick(()=>new(A,t,false))&&controller.CleanupUnconfirmed,"failed send/neutral latches");
            Must(calls.SequenceEqual(new[]{"neutral","send","neutral","release"}),"failure attempts both cleanup steps");
            Must(!controller.Tick(()=>new(A,t,false)),"unconfirmed cleanup prevents new writes");
        }
        t=0;s=Session();Center(s,ref t);c=Challenge(s,ref t);guard=new(s,c);Must(guard.Arm(A,t,true,true),"throw fixture");
        calls.Clear();fake=new(calls);
        using(var controller=new TrialOutputController(guard,()=>fake))
        {Must(controller.Tick(()=>new(A,t,false)),"initial neutral before throw");
         fake.ThrowSend=true;t+=33;Must(s.Accept(Frame(t,10000),t),"new sample for throw");
         Must(!controller.Tick(()=>new(A,t,false))&&!controller.CleanupUnconfirmed,"send exception still cleans up");
         Must(calls.SequenceEqual(new[]{"neutral","send","neutral","release"}),"send exception neutral and release");}
        t=0;s=Session();Center(s,ref t);c=Challenge(s,ref t);guard=new(s,c);Must(guard.Arm(A,t,true,true),"disconnect fixture");
        t+=33;Must(!s.Accept(Frame(t,0,identity:Receiver with {RootFingerprint=new string('C',64)}),t),"same slot, changed root");
        Must(!guard.Demand(A,t).Eligible&&!s.View(t).Present&&s.State==Status.Ended,"stale/zero after identity change");
        Must(!s.Accept(Frame(t+33),t+33),"same slot auto-return not accepted");
        t=0;s=Session();Center(s,ref t);c=Challenge(s,ref t);guard=new(s,c);Must(guard.Arm(A,t,true,true),"gap fixture");
        t+=101;Must(!s.Accept(Frame(t),t)&&s.State==Status.Ended&&!guard.Demand(A,t).Eligible,"hidden >100ms output gap cannot be erased by fresh read");
        t=0;s=Session();Center(s,ref t);c=Challenge(s,ref t);guard=new(s,c);Must(guard.Arm(A,t,true,true),"old snapshot fixture");
        Must(!guard.Demand(A,t+101).Eligible,"stale demand");
        Must(!guard.Demand(A,t).Eligible,"clock/old sample cannot resurrect disarmed lane");
        t=0;s=Session();Center(s,ref t);c=Challenge(s,ref t);guard=new(s,c);Must(guard.Arm(A,t,true,true),"cancel fixture");
        Must(!guard.Demand(A,t,true).Eligible&&!guard.Demand(A,t,false).Eligible,"cancel disarms even if later flag clears");
        s.Stop(StopReason.DeviceChanged);Must(!s.View(t).Present,"PnP notification hides data");
        t=0;s=Session();Center(s,ref t);Must(!s.View(t,false).Present&&s.State==Status.Ended,"UI focus loss ends preview");
        t=0;s=new();Must(s.Start(Receiver,true,true),"reversed explicit");Center(s,ref t);c=Challenge(s,ref t,true);Must(c.Confirmed(t),"reversed mapping confirmed");
        var wrong=new PreviewSession();Must(wrong.Start(Receiver,true),"invalid clock fixture");Must(wrong.Accept(Frame(100),100),"first time");Must(!wrong.Accept(Frame(99),101),"time reversal rejected");

        // End-to-end core composition with a single fake input source and fake
        // sink, including a device event during a blocked read.
        long now=100;var events=new InputInvalidation();var input=new SyntheticSource{Sample=Frame(now)};
        calls.Clear();fake=new(calls);
        using(var runner=new MappedTrialRunner(input,()=>fake,()=>now,events))
        {
            Must(!runner.Start(false)&&runner.Start(true),"whole runner explicit selection");
            for(int i=0;i<18;++i){now+=33;input.Sample=Frame(now,-790);Must(runner.Poll(),"whole runner center samples");}
            Must(runner.Center(true)&&runner.ConfirmMapping(true),"whole runner center/consent");
            var stages=new[]{ChallengeStage.Right,ChallengeStage.RightReturn,ChallengeStage.Left,ChallengeStage.LeftReturn};
            short[] lx=[7157,-790,-25598,-790];
            for(int i=0;i<4;++i)
            {
                Must(runner.Cue(stages[i]),"whole runner actual cue");
                now+=33;input.Sample=Frame(now,-790);Must(runner.Poll(),"post-cue sample");runner.ObserveChallenge();
                bool next=false;for(int k=0;k<30&&!next;++k){now+=33;input.Sample=Frame(now,lx[i]);Must(runner.Poll(),"whole runner sample");next=runner.ObserveChallenge();}
                Must(next,"whole runner direction or return");
            }
            Must(runner.Arm(A,true,true)&&runner.Drive(()=>A),"whole runner arm and initial neutral");
            now+=33;input.Sample=Frame(now,7157,235,255,0x1000);Must(runner.Poll()&&runner.Drive(()=>A),"whole runner mapped fake output");
            now+=33;input.Sample=Frame(now,7157);input.DuringRead=events.Signal;
            Must(!runner.Poll()&&runner.State==Status.Ended&&!runner.Preview().Present,"hotplug during input read retires session");
            Must(calls.SequenceEqual(new[]{"neutral","send","neutral","release"}),"whole runner hardware event cleans before any new send");
            Must(!runner.Start(true),"runner cannot silently reuse same slot");
        }
        var exceptionEvents=new InputInvalidation();var exceptionSource=new SyntheticSource{Sample=Frame(100),DuringRead=()=>throw new Exception()};
        using(var runner=new MappedTrialRunner(exceptionSource,()=>throw new Exception(),()=>100,exceptionEvents))
        {Must(!runner.Start(true)&&runner.State==Status.Ended,"source exception closes selection");}
        Console.WriteLine($"PASS {checks} synthetic checks; ordinary same-slot normalized input, identity and trial gates, simulated output only. hardware_verified=false publication=false");
    }
}
