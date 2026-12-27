using System.IO;
using Kp40Mapped;
namespace G7Pro;
internal static partial class Verification
{
    internal static void TestKp40MappedCore(List<string> proof)
    {
        var id=new Identity(new string('A',64),new string('B',64),0,BindingProof.UniqueTopologyInference);
        var other=id with{RootFingerprint=new string('C',64)};
        var mapped=DeviceMap.Kp40Trial;
        Require(mapped.IsKp40Trial&&mapped.Valid&&mapped.CanStart&&mapped.Pedals==Source.Pad&&mapped.Buttons==Source.None&&mapped.Dashboard==Source.None,
            "KP40 only explicit temporary three-axis map; no phone or virtual keys");
        Require(DeviceMap.Default.Steering==Source.G7&&DeviceMap.Default.Bind(null).Steering==ChannelSetup.G7ProMotion&&
            mapped.Bind(null).Steering==ChannelSetup.Kp40MappedMotion,"old G7 source remains physical; separate normalized lane");
        var empty=new HomeInputScan([],[],true,null,false);
        Require(ConnectionPlan.Resolve(ConnectPlan.Kp40MappedExperiment,mapped,empty)==null&&
            ConnectionPlan.Resolve(ConnectPlan.Kp40MappedExperiment,mapped,empty with{MappedProof=id with{Proof=BindingProof.DirectPhysicalBinding}})==null,
            "absent input or claimed direct binding does not authorize mapped route");
        var ticket=ConnectionPlan.Resolve(ConnectPlan.Kp40MappedExperiment,mapped,empty with{MappedProof=id,MappedReverse=true});
        Require(ticket is {Kind:HomeInputKind.Kp40Mapped,Product:0x5127,Slot:0,MappedReverse:true}&&ticket.MappedIdentity==id&&
            ConnectionPlan.Resolve(ConnectPlan.Saved,mapped,empty with{MappedProof=id,Slots=[0]})==null,
            "explicit typed same-root inference only; saved plan cannot silently select mapped trial");
        string scratch=Path.Combine(Path.GetTempPath(),"kp40-map-fixture-"+Guid.NewGuid().ToString("N"));
        try
        {
            var store=new Profiles(scratch);store.SaveDevices(DeviceMap.Default);
            byte[] before=File.ReadAllBytes(Path.Combine(scratch,"devices.json"));bool refused=false;
            try{store.SaveDevices(mapped);}catch(InvalidOperationException){refused=true;}
            Require(refused&&new Profiles(scratch).Devices==DeviceMap.Default&&File.ReadAllBytes(Path.Combine(scratch,"devices.json")).SequenceEqual(before),
                "mapped temporary selection never persists or overwrites existing device scheme");
            var report=new InputReport(store);report.Begin(InputRunRoute.Kp40MappedExperiment,ticket);
            var receipt=new MappedCalibrationReceipt(MappedCalibrationCode.Verified,true,4,ChallengeStage.Complete,ChallengeBlock.AwaitCue,CenterBlock.Ready,22,550,525,false,new int[Enum.GetValues<CenterBlock>().Length]);
            report.CaptureMappedResult(1,4,3,2,1,1,true,false,MappedStopCode.UserStop,finalPhase:MappedFinalPhase.Writing,pending:MappedPendingCode.Sending,
                calibration:receipt,armRequests:1,armsAccepted:1,targetMatches:3,acquireAttempts:1,throttleWrites:1,brakeWrites:1);
            string text=new InputReport(new Profiles(scratch)).Preview(InputRunRoute.G7,new Telemetry("未运行"));
            Require(text.Contains("真实成功写入=4")&&text.Contains("非零转向=2")&&text.Contains("停止分类=UserStop")&&
                text.Contains("停止前阶段=Writing")&&text.Contains("有效油门写入=1")&&text.Contains("有效刹车写入=1")&&text.Contains("方向完成=4/4")&&
                !text.Contains(id.RootFingerprint)&&!text.Contains(id.InterfaceFingerprint),"anonymous receipt persists through restart and ordinary diagnostic export");
            // Reproduce the V2 ambiguity without replaying or inventing a real trace.
            foreach(var (phase,pending,arms) in new[]{(MappedFinalPhase.Ready,MappedPendingCode.ExplicitEnableRequired,0L),(MappedFinalPhase.PendingGame,MappedPendingCode.SwitchToSelectedGame,1L)})
            {
                report.Begin(InputRunRoute.Kp40MappedExperiment,ticket);
                report.CaptureMappedResult(0,0,0,0,0,0,true,false,MappedStopCode.UserStop,mappingConfirmed:true,finalPhase:phase,pending:pending,
                    calibration:receipt,armRequests:arms,armsAccepted:arms);
                string zero=new InputReport(new Profiles(scratch)).Preview(InputRunRoute.G7,new Telemetry("未运行"));
                Require(zero.Contains("停止前阶段="+phase)&&zero.Contains("最后等待原因="+pending)&&zero.Contains("收到启用请求="+arms)&&
                    zero.Contains("本轮没有vJoy实际写入")&&zero.Contains("映射验证=True")&&!zero.Contains(id.RootFingerprint),"anonymous ready/pending distinct zero output receipt");
            }
        }finally{if(Directory.Exists(scratch))Directory.Delete(scratch,true);}

        long now=10;var session=new Kp40MappedSession(id,false);
        Snapshot Sample(short x=0,byte lt=0,byte rt=0,ushort keys=0)=>new(id,now,(uint)now,x,lt,rt,keys,now*1000);
        void Feed(short x=0,byte lt=0,byte rt=0,ushort keys=0)
        {now+=25;Require(session.Accept(Sample(x,lt,rt,keys),now),"fresh mapping sample");Require(session.Tick(now,true,true),"mapping tick");}
        Require(session.Accept(Sample(),now)&&!session.Verified&&!session.CanArm(now),"read-only preview cannot arm");
        Require(!session.Begin(now,false,true)&&!session.Begin(now,true,false)&&session.Begin(now,true,true),"explicit begin in our foreground only");
        for(int i=0;i<25;i++)Feed();
        Require(session.Stage==1&&!session.CanArm(now),"prior and pre-cue samples never count as center");
        Require(!session.Ack(session.Cue+1,now,true)&&session.Ack(session.Cue,now,true),"exact displayed cue acknowledgement");
        for(int i=0;i<240;i++)Feed(rt:4);
        Require(session.Stage==1&&session.Receipt.LastCenterBlock==CenterBlock.RightTrigger&&session.Receipt.BlockCounts[(int)CenterBlock.RightTrigger]>0,"V2-style >5s throttle hold remains in bounded center");
        Feed(lt:4);Require(session.Receipt.LastCenterBlock==CenterBlock.LeftTrigger,"brake blocker specified");
        Feed(keys:1);Require(session.Receipt.LastCenterBlock==CenterBlock.Buttons,"key blocker specified");
        Feed(9000);Require(session.Receipt.LastCenterBlock==CenterBlock.OutsideCenter,"LX blocker specified");
        for(int i=0;i<19;i++)Feed();
        Require(session.Stage==1&&!session.Centered,"less than500ms cannot confirm center");
        for(int i=0;i<3;i++)Feed();
        Require(session.Stage==2&&session.Centered&&!session.CanArm(now),"stable center alone cannot arm output");
        int right=session.Cue;Require(session.Ack(right,now,true),"right cue acknowledged");
        Feed(12000);Require(session.Text.Contains("等待")&&session.Cue==right,"early turn not credited");
        Feed();Require(session.Text.Contains("可以转动"),"post-cue center explicitly arms right");
        for(int i=0;i<240;i++)Feed();
        Require(session.Stage==2&&session.Cue==right,"direction remains bounded but not old 5s timeout");
        for(int i=0;i<6&&session.Cue==right;i++)Feed(12000);
        Require(session.Cue!=right&&session.Stage==2,"right motion followed by real return cue");
        int rightReturn=session.Cue;Require(session.Ack(rightReturn,now,true),"right return cue");
        for(int i=0;i<30&&session.Cue==rightReturn;i++)Feed();
        Require(session.Cue!=rightReturn,"stable return required before left cue");
        int left=session.Cue;Require(session.Ack(left,now,true),"left cue acknowledged");
        Feed();for(int i=0;i<6&&session.Cue==left;i++)Feed(-12000);
        int leftReturn=session.Cue;Require(leftReturn!=left&&session.Ack(leftReturn,now,true),"left real motion after actual cue");
        for(int i=0;i<30&&!session.Verified;i++)Feed();
        Require(session.Verified&&session.CanArm(now)&&session.Position(now)==0,"both directions plus final actual stable return required");
        Require(session.Receipt.DirectionSteps==4&&session.Receipt.CenterAccepted&&session.Receipt.Valid,"four-stage calibration receipt");
        // Production policy (same methods used by Engine) drives an inert
        // fake native boundary; all semantic gates remain actual.
        int acquisitions=0,successfulWrites=0;
        Require(Kp40MappedOutputPolicy.Phase(true,4,false,false,false)==MappedFinalPhase.Ready&&
            !Kp40MappedOutputPolicy.CanAcquire(false,true,false,session,now,Kp40Validation.Current),"verified Ready cannot acquire without explicit main enable");
        Require(Kp40MappedOutputPolicy.Phase(true,4,true,false,false)==MappedFinalPhase.PendingGame&&
            !Kp40MappedOutputPolicy.CanAcquire(true,false,false,session,now,Kp40Validation.Current)&&
            !Kp40MappedOutputPolicy.CanAcquire(true,true,false,session,now,Kp40Validation.Superseded)&&
            !Kp40MappedOutputPolicy.CanAcquire(true,true,true,session,now,Kp40Validation.Current),"PendingGame wrong foreground/stale/cancelled still no acquire");
        if(Kp40MappedOutputPolicy.CanAcquire(true,true,false,session,now,Kp40Validation.Current))++acquisitions;
        long claimAt=session.Latest.HostTicks;
        Require(acquisitions==1&&successfulWrites==0&&Kp40MappedOutputPolicy.Phase(true,4,true,true,false)==MappedFinalPhase.WaitingFreshNeutral&&
            !Kp40MappedOutputPolicy.NewAfterAcquire(session.Latest,claimAt,-1),"confirmed initial neutral isn't a game write; old sample rejected");
        var liveGate=new G7Probe.LiveGate();
        Feed(rt:190);Require(Kp40MappedOutputPolicy.NewAfterAcquire(session.Latest,claimAt,-1)&&
            !Kp40MappedOutputPolicy.FirstNeutral(session,now,session.Latest,Kp40Validation.Current,liveGate),"new held input cannot inherit neutral gate");
        for(int i=0;i<26;i++)Feed();
        Require(Kp40MappedOutputPolicy.NewAfterAcquire(session.Latest,claimAt,-1)&&
            Kp40MappedOutputPolicy.FirstNeutral(session,now,session.Latest,Kp40Validation.Current,liveGate),"new exact stable post-acquire neutral authorizes first simulated write");
        var game=Profiles.Forza;
        var first=Kp40MappedDemand.From(game,session.AxisForOutput(now).GetValueOrDefault(),session.Latest);
        Require(first.Turn==0&&first.Controls.Throttle==0&&first.Controls.Brake==0&&first.Controls.Buttons==0,"first post-acquire demand neutral");
        ++successfulWrites;long lastWrite=session.Latest.HostTicks;
        Require(!Kp40MappedOutputPolicy.NewAfterAcquire(session.Latest,claimAt,lastWrite),"no duplicate host write");
        Feed(14000,lt:65,rt:198,keys:0x0010);
        var active=Kp40MappedDemand.From(game,session.AxisForOutput(now).GetValueOrDefault(),session.Latest);
        Require(Kp40MappedOutputPolicy.NewAfterAcquire(session.Latest,claimAt,lastWrite)&&active.Turn>0&&active.Controls.Brake==65&&active.Controls.Throttle==198&&active.Controls.Buttons==0,"fresh three-axis simulated actual production demand, no virtual menu key");
        ++successfulWrites;Require(successfulWrites==2&&Kp40MappedOutputPolicy.Phase(true,4,true,true,true)==MappedFinalPhase.Writing,"distinct confirmed first and nonzero simulated writes");
        var curved=game with{Range=360,Deadzone=80,Curve="soft"};
        Feed(16384,48,190,0xffff);var axis=session.AxisForOutput(now);
        Require(axis.HasValue&&axis.Value>0&&axis.Value<.6&&!session.CanArm(now),"held physical controls cannot arm; mapped position remains ratio");
        var demand=Kp40MappedDemand.From(curved,axis.Value,session.Latest);
        Require(demand.Controls.Buttons==0&&demand.Controls.Brake==48&&demand.Controls.Throttle==190&&
            demand.Turn==Math.Pow(Math.Abs(axis.Value),1.35)&&demand.Turn==Kp40MappedDemand.From(curved with{Range=900,Deadzone=1.5},axis.Value,session.Latest).Turn,
            "exact independent LT/RT; no copied physical keys; curve shape depends on ratio, not physical-range degrees");
        Require(!session.Recenter(now),"held physical input cannot re-center");
        for(int i=0;i<26;i++)Feed();Require(session.Recenter(now)&&session.Verified,"explicit stable recentre on same uninterrupted route");
        Require(!session.Fresh(now+101)&&session.AxisForOutput(now+101)==null,"100ms mapped output expires without inventing input");
        // Bounded timeout and opposite sign never enable output. A fresh
        // session is required, no implicit reversal or reused evidence.
        var delayed=new Kp40MappedSession(id,false);
        long late=100;Snapshot Late(short x=0,byte lt=0)=>new(id,late,(uint)late,x,lt,0,0,late*1000);
        Require(delayed.Accept(Late(),late)&&delayed.Begin(late,true,true)&&delayed.Ack(delayed.Cue,late,true),"late center fixture");
        for(int i=0;i<=2400;i++){late+=25;Require(delayed.Accept(Late(0,4),late),"actual held sample");if(!delayed.Tick(late,true,true))break;}
        Require(delayed.Failed&&delayed.Receipt.Code==MappedCalibrationCode.CenterTimeout&&!delayed.Verified,"60s hard expiry no output");
        var opposite=new Kp40MappedSession(id,false);late+=10;
        Require(opposite.Accept(Late(),late)&&opposite.Begin(late,true,true)&&opposite.Ack(opposite.Cue,late,true),"opposite fixture");
        for(int i=0;i<23;i++){late+=25;Require(opposite.Accept(Late(),late)&&opposite.Tick(late,true,true),"fresh center");}
        Require(opposite.Ack(opposite.Cue,late,true),"opposite direction cue");
        late+=25;Require(opposite.Accept(Late(),late)&&opposite.Tick(late,true,true),"post cue center");
        for(int i=0;i<4;i++){late+=25;Require(opposite.Accept(Late(-12000),late),"real opposite sample");opposite.Tick(late,true,true);}
        Require(opposite.Failed&&opposite.Receipt.Code==MappedCalibrationCode.OppositeDirection&&!opposite.Verified,"sustained opposite fails; cannot auto-reverse");
        var directionExpiry=new Kp40MappedSession(id,false);late+=10;
        Require(directionExpiry.Accept(Late(),late)&&directionExpiry.Begin(late,true,true)&&directionExpiry.Ack(directionExpiry.Cue,late,true),"direction expiry fixture");
        for(int i=0;i<23;i++){late+=25;Require(directionExpiry.Accept(Late(),late)&&directionExpiry.Tick(late,true,true),"actual center");}
        Require(directionExpiry.Ack(directionExpiry.Cue,late,true),"direction expiry cue");
        for(int i=0;i<=600;i++){late+=25;Require(directionExpiry.Accept(Late(),late),"continuous neutral without motion");if(!directionExpiry.Tick(late,true,true))break;}
        Require(directionExpiry.Failed&&directionExpiry.Receipt.Code==MappedCalibrationCode.DirectionTimeout&&!directionExpiry.Verified,"15s direction limit without evidence fails closed");
        var bad=new Kp40MappedSession(id,false);Require(!bad.Accept(Sample() with{Identity=other},now)&&bad.Failed&&!bad.Verified,"different root in same slot fails closed");
        // Exact lifetime lease, independent of current name matching. Windows
        // additionally exercises the real Routing/GameExecutable path check.
        var target=new Kp40MappedTarget(game.Id,112,"C:\\Games\\ForzaHorizon4.exe",9999);
        // Actual Engine entry with a missing explicit identity: it must stop
        // before creating any native reader or driver. This also exercises the
        // default-on and mode-mismatch boundary independent of the WPF fixture.
        var refusedEngine=new Engine();
        refusedEngine.Start(true,mapped.Bind(null));
        var refusedStop=refusedEngine.Stop().GetAwaiter().GetResult();
        Require(refusedStop.Confirmed&&!refusedEngine.State.Live&&refusedEngine.State.MappedPosition==null,
            "actual Engine start without explicit mapped ticket rejects before I/O");
        var lease=new Kp40ForegroundLease(target,1,100);
        Require(Kp40MappedForeground.CheckLease(lease,target,1,112,200,true,true)&&
            !Kp40MappedForeground.CheckLease(lease,target,1,112,201,true,true)&&
            !Kp40MappedForeground.CheckLease(lease,target,1,113,150,true,true)&&
            !Kp40MappedForeground.CheckLease(lease,target,1,112,150,false,true)&&
            !Kp40MappedForeground.CheckLease(lease,target,1,112,150,true,false),"strict exact foreground HWND/PID lifetime lease and expiry");
        if(OperatingSystem.IsWindows())
        {
            Require(Kp40MappedForeground.Match(new Routing([game],true,game.Id),target)==game&&
                Kp40MappedForeground.Match(new Routing([game with{Allowed=false}],true,game.Id),target)==null,
                "main routing whitelist actual Windows path match, disabled target denied");
        }
        proof.Add("北通官方映射实验：显式临时方案/错绑定拒绝/配置不写/匿名报告、真实cue后500ms中心及左右回正、100ms到期、同槽换根、零虚拟键、独立油刹及无量纲曲线、所选进程租约、60秒中心/15秒方向、明确启用/前台/新样本后首个中性及三轴、Ready/Pending零写原因和独立油刹计数；纯合成，无真实设备或vJoy输出。");
    }
}
