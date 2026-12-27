using System.Diagnostics;
using G7Probe;
using Kp40Mapped;
namespace G7Pro;

internal sealed partial class Engine
{
    private Kp40Input mappedInput;
    private Kp40MappedDriver mappedWatch;
    private int mappedCleanupUnconfirmed;
    private long mappedEventEpoch;
    internal void InvalidateMapped(Kp40InputFault why){Interlocked.Increment(ref mappedEventEpoch);Volatile.Read(ref mappedInput)?.Invalidate(why);}
    private Telemetry ProtectMappedView(Telemetry view)
    {
        if(!view.MappedSteering||!view.Running)return view;
        var input=Volatile.Read(ref mappedInput);
        var watch=Volatile.Read(ref mappedWatch);
        double age=view.FrameAt>0?Frame.Seconds(Stopwatch.GetTimestamp(),view.FrameAt)*1000:-1;
        bool stale=view.Fresh&&(age<0||age>(view.Live||view.Stage>=2?100:250));
        return input?.Revoked==true||watch?.Blocked==true||stale ? view with{
            Message=watch?.Blocked==true?"vJoy调用已超时。停止进一步输出，等待实际中性释放；不要强关。":stale?"映射采样或显示已过期，等待安全停止。":input?.Failure??"映射输入已撤销。",
            Live=false,Fresh=false,MotionReady=false,PadReady=false,Throttle=0,Brake=0,OutputRate=0,MappedPosition=null,
            MappedCanArm=false,MappedArmed=false,ResumePending=true,SentTurn=0}:view;
    }

    // This branch runs under the same Engine worker and global control mutex.
    // No native gyro Frame, fake physical angle, service, second vJoy writer,
    // another list of games or additional game configuration is introduced.
    private StopReport RunMappedTrial(ChannelSetup setup,CancellationToken token)
    {
        const string Prefix="北通官方映射实验 · ";
        if(setup.HomeInput is not {Kind:HomeInputKind.Kp40Mapped,Product:0x5127,MappedIdentity:{ } id} ticket ||
            !id.Valid||id.Proof!=BindingProof.UniqueTopologyInference||ticket.Slot!=id.Slot||setup.Phone!=null||setup.Dashboard||setup.Rig!=null||
            setup.Pedals!=ChannelSetup.XInputTriggers||setup.Buttons!=ChannelSetup.Off)
        {
            inputReport?.Finish(InputPhase.ChannelBinding,InputFault.ChooseSource);
            Publish(new(Prefix+"未明确确认本轮唯一接收器和三轴临时方案。",MappedSteering:true));
            return new(true,true,true,"");
        }
        var input=new Kp40Input(id);var watch=new Kp40MappedDriver(input);
        Volatile.Write(ref mappedInput,input);Volatile.Write(ref mappedWatch,watch);
        var mapped=new Kp40MappedSession(id,ticket.MappedReverse);
        Kp40MappedForeground game=null;
        Task retiringGame=Task.CompletedTask;
        VJoy output=null;
        Snapshot? lastObserved=null;
        long armedAt=0,acquiredSample=-1,lastWritten=-1,acquires=0,writes=0,nonzero=0,steerWrites=0,pedalWrites=0,releases=0;
        string note="正在核对唯一北通原装接收器及同一逻辑槽；只读，尚未获取 vJoy。",result="";
        bool live=false,authorized=false,allowGate=false,reported=false,neutralConfirmed=true,releasedConfirmed=true,sourceOpened=false,openingFailed=false;
        var gate=new LiveGate();
        long samples=0,maxHostGap=0,previousInputAt=-1,startBefore=0,backBefore=0,startDuring=0,backDuring=0;
        bool mappingConfirmed=false;MappedAuthCode authorization=MappedAuthCode.None;
        MappedPendingCode pending=MappedPendingCode.None;
        long armRequests=0,armsAccepted=0,targetMatches=0,acquireAttempts=0,throttleWrites=0,brakeWrites=0,uniqueTargetFinds=0,acquirePermissions=0;
        var switchWindow=new Kp40PendingSwitch();
        MappedTargetCode targetCode=MappedTargetCode.NotArmed;
        bool targetSeen=false;
        long progressAt=-1;
        MappedAttemptSummary progress=null;
        var inputHz=new Rate();var outputHz=new Rate();
        var phase=InputPhase.ChannelBinding;InputFault fault=InputFault.None;
        GameProfile tuning=null;
        double sent=0;
        void RetireGame()
        {
            var old=game;game=null;authorized=false;allowGate=false;gate.Reset();tuning=null;reported=false;sent=0;switchWindow.Reset();targetSeen=false;
            if(old!=null)retiringGame=old.Stop();
        }
        void ReleaseOutput()
        {
            live=false;allowGate=false;gate.Reset();sent=0;
            if(output==null)return;
            // Never attempt a second writer or claim while the first call is blocked.
            var old=output;output=null;bool neutral=false,released=false;
            try{neutral=watch.Call(old.Neutral);}
            catch{watch.Uncertain();}
            finally
            {
                try{watch.Release(old);released=true;}catch{watch.Uncertain();}
            }
            neutralConfirmed&=neutral;releasedConfirmed&=released;if(neutral&&released)releases++;
            if(!neutral||!released)throw new UserIssue("Windows 未确认中性或释放；不能重新启动。请先检查设备。");
        }
        void Disarm(string message,MappedAuthCode code=MappedAuthCode.ForegroundLost)
        { ReleaseOutput();RetireGame();note=message;authorization=code;pending=code switch
            {MappedAuthCode.TargetRevoked=>MappedPendingCode.TargetUnavailable,MappedAuthCode.Timeout=>MappedPendingCode.SwitchTimeout,
             MappedAuthCode.OtherWindow=>MappedPendingCode.OtherWindow,MappedAuthCode.ForegroundLost=>MappedPendingCode.ForegroundLost,
             MappedAuthCode.SelectionDenied=>MappedPendingCode.AuthorizationDenied,_=>MappedPendingCode.ExplicitEnableRequired}; }
        MappedAttemptSummary SnapshotProgress(bool running,MappedFinalPhase currentPhase,bool cleanup=false,MappedStopCode stop=MappedStopCode.Unknown)
            =>new(acquires,writes,nonzero,steerWrites,pedalWrites,releases,cleanup,watch.Blocked,stop,
                samples,maxHostGap,startBefore,backBefore,startDuring,backDuring,mappingConfirmed,input.Fault,authorization,currentPhase,pending,
                sourceOpened?mapped.Receipt:null,armRequests,armsAccepted,targetMatches,acquireAttempts,throttleWrites,brakeWrites,
                uniqueTargetFinds,acquirePermissions,targetCode,running);
        void ObserveProgress(long now,bool force=false)
        {
            var currentPhase=Kp40MappedOutputPolicy.Phase(sourceOpened,mapped.Failed?mapped.StageBeforeFailure:mapped.Stage,authorized,output!=null,live);
            // Always publish decisions and stop/arm transitions immediately,
            // otherwise at most 10Hz. No disk I/O, no raw frames or paths.
            if(!force&&progress!=null&&now>=progressAt&&now-progressAt<100&&progress.FinalPhase==currentPhase&&
                progress.Pending==pending&&progress.Authorization==authorization&&progress.TargetCode==targetCode&&
                progress.ArmRequests==armRequests&&progress.ArmsAccepted==armsAccepted&&progress.Acquires==acquires&&
                progress.UniqueTargetFinds==uniqueTargetFinds&&progress.AcquirePermissions==acquirePermissions&&
                progress.AcquireAttempts==acquireAttempts&&progress.Blocked==watch.Blocked&&
                (progress.Writes!=0||writes==0))return;
            progress=SnapshotProgress(true,currentPhase);progressAt=now;
            inputReport?.ObserveMappedResult(progress);
        }
        void Show(long now,GameProfile profile=null)
        {
            ObserveProgress(now);
            bool fresh=lastObserved.HasValue&&mapped.Fresh(now)&&!input.Revoked&&!watch.Blocked;
            var sample=lastObserved.GetValueOrDefault();
            Publish(new Telemetry(note,mapped.Stage,true,live&&fresh,fresh,double.NaN,
                fresh?sample.RT:(byte)0,fresh?sample.LT:(byte)0,inputHz.Measure(Stopwatch.GetTimestamp()),live&&fresh?outputHz.Measure(Stopwatch.GetTimestamp()):0,
                authorized?profile?.Id??"":"",authorized&&profile!=null?profile.Process:"",
                fresh?sample.HostTicks:0,Recenter:mapped.Stage==3,ResumePending:!fresh&&mapped.Stage!=0,
                MotionReady:fresh,PadReady:fresh,CenterEpoch:mapped.CenterEpoch,SentTurn:live&&fresh?sent:0,
                MappedSteering:true,MappedPosition:fresh?mapped.Position(now):null,MappedDeadzone:mapped.Deadzone,
                MappedCue:mapped.Cue,MappedCanArm:mapped.CanArm(now)&&!authorized&&retiringGame.IsCompletedSuccessfully,
                MappedArmed:authorized,MappedProgress:progress));
        }
        try
        {
            inputReport?.At(phase);
            if(setup.MappedEventEpoch!=Interlocked.Read(ref mappedEventEpoch))input.Invalidate(Kp40InputFault.DeviceChanged);
            input.Open(token);
            watch.Start();
            while(!token.IsCancellationRequested)
            {
                remote.Cancel();
                long now=WindowsReadOnly.Now;
                if(!input.Check())
                {
                    if(output!=null)Disarm("输入核对未完成：已安全中性释放，需重新启用。");
                    if(input.Revoked)throw InputReport.Issue(InputFault.MotionPaused,input.Failure);
                    if(sourceOpened) {note="等待当前新鲜映射；尚未输出。";Show(now);}
                    else Show(now);
                    token.WaitHandle.WaitOne(5);continue;
                }
                bool updated=false;
                if(input.Latest is Snapshot sample && (!lastObserved.HasValue||sample.At>lastObserved.Value.At))
                {
                    now=WindowsReadOnly.Now;
                    if(!mapped.Accept(sample,now))throw InputReport.Issue(InputFault.MotionPaused,mapped.Text);
                    if(sourceOpened)
                    {
                        if(previousInputAt>=0)maxHostGap=Math.Max(maxHostGap,sample.At-previousInputAt);
                        previousInputAt=sample.At;samples++;
                        if((sample.Keys&0x0010)!=0){if(live)startDuring++;else startBefore++;}
                        if((sample.Keys&0x0020)!=0){if(live)backDuring++;else backBefore++;}
                    }
                    lastObserved=sample;updated=true;inputHz.Add();
                }
                if(!lastObserved.HasValue){Show(now);token.WaitHandle.WaitOne(5);continue;}
                if(!sourceOpened)
                {
                    // No source/driver claim for missing or ambiguous hardware.
                    phase=InputPhase.VJoyPreflight;inputReport?.At(phase);
                    watch.Call(()=>{using var probe=DesktopVJoy.Instance.Open(false);},2000);
                    if(watch.Blocked||!input.Check())throw InputReport.Issue(InputFault.MotionPaused,"检查期间输入或驱动失效，未获取 vJoy。");
                    inputReport?.CheckedVJoy();inputReport?.OpenedMotion();sourceOpened=true;phase=InputPhase.InputRunning;
                    note=mapped.Text;
                    // Discard the preflight-era snapshot; no center evidence is carried over.
                    mapped=new Kp40MappedSession(id,ticket.MappedReverse);lastObserved=null;
                    continue;
                }
                bool appForeground=Kp40MappedForeground.OwnForeground();
                while(requests.TryDequeue(out string request))
                {
                    now=WindowsReadOnly.Now;
                    if(request=="mapped-calibrate")
                    {
                        if(mapped.Verified){note=mapped.ArmGuide(now);continue;}
                        Disarm("重新确认映射，已取消此前输出授权。",MappedAuthCode.Recalibration);mappingConfirmed=false;
                        if(mapped.Begin(now,true,appForeground))note=mapped.Text;
                        else note="请在本窗口前台等待新鲜映射数据，再开始确认。";
                    }
                    else if(request=="mapped-cancel"&&mapped.Stage is 1 or 2)
                        throw InputReport.Issue(InputFault.MotionPaused,"映射确认已取消；未启用输出。");
                    else if(request.StartsWith("mapped-ack:",StringComparison.Ordinal)&&int.TryParse(request.AsSpan(11),out int cue))
                    {mapped.Ack(cue,now,appForeground);note=mapped.Text;}
                    else if(request=="center")
                    {
                        Disarm("已撤销此前游戏授权；等待回中。",MappedAuthCode.Recentred);
                        if(mapped.Stage==4)mapped.Recenter(now);
                        note=mapped.Text;
                    }
                    else if(request.StartsWith("mapped-arm:",StringComparison.Ordinal))
                    {
                        ++armRequests;string selected=request[11..];
                        // Explicit per-game start, not merely seeing a whitelist game.
                        if(!appForeground||!Kp40MappedForeground.OwnForeground()||!mapped.CanArm(now)||authorized||!retiringGame.IsCompletedSuccessfully||
                            !Volatile.Read(ref routing).Games.Any(p=>p.Id==selected&&p.Allowed))
                            {note="请在主程序窗口回正并全松输入，选择已启用的白名单游戏；上次关闭必须确认。";authorization=MappedAuthCode.SelectionDenied;pending=MappedPendingCode.AuthorizationDenied;continue;}
                        game=new Kp40MappedForeground(selected,()=>Volatile.Read(ref routing));game.Open(token);
                        ++armsAccepted;armedAt=now;switchWindow.Reset();targetSeen=false;targetCode=MappedTargetCode.Searching;authorized=true;authorization=MappedAuthCode.Pending;pending=MappedPendingCode.SelectingGame;allowGate=false;gate.Reset();reported=false;note="正在核对已选游戏，确认进程后30秒内切回游戏，保持正中、松开所有输入；当前未输出。";
                        ObserveProgress(now,true);
                    }
                }
                int beforeCalibration=mapped.Stage;
                if(!mapped.Tick(now,updated,appForeground))throw InputReport.Issue(InputFault.MotionPaused,mapped.Text);
                if(mapped.Centered&&!input.RequireLiveContinuity())throw InputReport.Issue(InputFault.MotionPaused,input.Failure);
                if(mapped.Stage is 1 or 2)note=mapped.Text;
                if(mapped.Stage==4&&beforeCalibration!=4){mappingConfirmed=true;pending=MappedPendingCode.ExplicitEnableRequired;if(!authorized)note=mapped.Text;}
                if(mapped.Stage==4&&!authorized&&pending==MappedPendingCode.ExplicitEnableRequired)note=mapped.ArmGuide(now);
                if(!input.Check()||watch.Blocked)throw InputReport.Issue(InputFault.MotionPaused,input.Failure);
                GameProfile matched=null;
                if(authorized&&game!=null)
                {
                    var rules=Volatile.Read(ref routing);var fg=game.Current(rules);now=WindowsReadOnly.Now;
                    targetCode=fg.WindowMissing&&!fg.Revoked?MappedTargetCode.ForegroundUnavailable:fg.Code;
                    if(fg.Target!=null&&!targetSeen){targetSeen=true;++uniqueTargetFinds;}
                    if(fg.Revoked){Disarm(fg.Failure,MappedAuthCode.TargetRevoked);if(fg.Code==MappedTargetCode.NoCandidate)pending=MappedPendingCode.TargetNotFound;}
                    else if(!live&&now-armedAt>30000){Disarm("切换游戏或获取后正中确认超时；已中性释放，可直接点「启用方向盘」，无需重新校准。",MappedAuthCode.Timeout);}
                    else if(!fg.Matched)
                    {
                        if(output==null)
                        {
                            pending=fg.WindowMissing?MappedPendingCode.ForegroundUnavailable:fg.Selecting?MappedPendingCode.SelectingGame:fg.TargetForeground?MappedPendingCode.WaitingForegroundLease:MappedPendingCode.SwitchToSelectedGame;
                            long remaining=Math.Max(0,(30000-(now-armedAt)+999)/1000);
                            note=pending switch
                            {
                                MappedPendingCode.SelectingGame=>"正在核对已选游戏是否正在运行；未获取vJoy。",
                                MappedPendingCode.WaitingForegroundLease=>"等待已选游戏的当前前台身份确认；未获取vJoy。",
                                MappedPendingCode.ForegroundUnavailable=>"Windows 正在交接前台窗口，等待真实所选游戏；当前未输出。",
                                _=>$"方向盘已启用，切回已选游戏（剩余{remaining}秒），摆正并松开全部输入；尚未输出。"
                            };
                        }
                        if(output!=null)Disarm("已离开所选游戏。输出中性并释放，回到主程序后才能再次启用。");
                        else if(!switchWindow.Keep(fg,now,fg.Selecting&&now-armedAt<2000))
                            Disarm(fg.WindowMissing?"前台窗口交接未确认；已取消授权，可直接重新启用。":"切入无关窗口；已取消尚未输出的方向盘授权；可直接重新启用，无需校准。",MappedAuthCode.OtherWindow);
                    }
                    else if(fg.Profile!=null)
                    {
                        matched=fg.Profile;switchWindow.Reset();++targetMatches;
                        if(output==null&&!mapped.CanArm(now))
                        {pending=MappedPendingCode.ReleaseOrCenter;note="已匹配所选游戏；"+mapped.ArmGuide(now)+" 尚未获取vJoy。";}
                        if(output==null&&mapped.CanArm(now))
                        {
                            var start=lastObserved.Value;
                            pending=MappedPendingCode.FreshSampleChanged;note="已匹配游戏，等待同一输入的新鲜稳定样本；尚未获取vJoy。";
                            if(Kp40MappedOutputPolicy.CanAcquire(authorized,game.Current(Volatile.Read(ref routing)).Matched,token.IsCancellationRequested,mapped,now,input.Validate(start,now)))
                            {
                                ++acquirePermissions;
                                phase=InputPhase.VJoyAcquire;inputReport?.MatchedGame(matched.Id,matched.Platform);
                                ObserveProgress(WindowsReadOnly.Now,true);
                                bool entering=false;
                                try
                                {
                                    output=watch.Call(()=>
                                    {
                                        if(token.IsCancellationRequested||watch.Blocked||!game.Current(Volatile.Read(ref routing)).Matched||
                                            input.Validate(start,WindowsReadOnly.Now)!=Kp40Validation.Current)return null;
                                        entering=true;++acquireAttempts;
                                        // Publish actual entry before the native open can block.
                                        // Immutable reference only: no file or window IO here.
                                        if(progress!=null){progress=progress with{AcquireAttempts=acquireAttempts};inputReport?.ObserveMappedResult(progress);}
                                        return DesktopVJoy.Instance.Open(true);
                                    });
                                }
                                catch{if(entering){openingFailed=true;watch.Uncertain();}throw;}
                                if(output!=null)
                                {
                                    acquires++;authorization=MappedAuthCode.Acquired;pending=MappedPendingCode.NewNeutralAfterAcquire;acquiredSample=Stopwatch.GetTimestamp();lastWritten=-1;allowGate=false;gate.Reset();
                                    if(watch.Blocked||!input.Check())throw InputReport.Issue(InputFault.MotionPaused,"驱动获取期间映射已超时：只进行停止清理。");
                                    note="vJoy 已中性确认。等待获取后新的正中、全松输入；尚未输出。";
                                }
                            }
                        }
                        if(output!=null&&lastObserved is Snapshot exact&&Kp40MappedOutputPolicy.NewAfterAcquire(exact,acquiredSample,lastWritten))
                        {
                            // Start from a fresh neutral state AFTER acquisition.
                            // A newer pressed snapshot cannot inherit an old gate.
                            now=WindowsReadOnly.Now;
                            if(!allowGate)
                            {
                                allowGate=Kp40MappedOutputPolicy.FirstNeutral(mapped,now,exact,input.Validate(exact,now),gate);
                                if(!allowGate){pending=MappedPendingCode.NewNeutralAfterAcquire;note="vJoy已中性确认；等待获取后新的正中、全松输入。";}
                            }
                            if(allowGate&&mapped.AxisForOutput(now) is double axis)
                            {
                                // Preserve the selected curve shape only. Physical travel and degree deadzone have no meaning here.
                                if(tuning==null||tuning.Id!=matched.Id||exact.Released&&Math.Abs(axis)<=.001)tuning=matched;
                                var demand=Kp40MappedDemand.From(tuning,axis,exact);
                                double turn=demand.Turn;var pad=demand.Controls;
                                phase=InputPhase.VJoyOutput;
                                var permission=watch.Call(()=>
                                {
                                    if(token.IsCancellationRequested||watch.Blocked||!game.Current(Volatile.Read(ref routing)).Matched)return Kp40Validation.Revoked;
                                    var valid=input.Validate(exact,WindowsReadOnly.Now);
                                    if(valid==Kp40Validation.Current)
                                    {
                                        // Sole native write, exact current sample, no raw keys copied.
                                        output.Send(turn,pad);
                                    }
                                    return valid;
                                });
                                if(permission==Kp40Validation.Revoked)
                                {
                                    if(input.Revoked||watch.Blocked)throw InputReport.Issue(InputFault.MotionPaused,"映射或驱动已失效，停止输出。");
                                    Disarm("前台、白名单或本轮授权已撤销；需重新启用。");
                                }
                                else if(permission==Kp40Validation.Current)
                                {
                                    lastWritten=exact.HostTicks;writes++;if(turn!=0||pad.Throttle!=0||pad.Brake!=0)nonzero++;
                                    if(turn!=0)steerWrites++;if(pad.Throttle!=0||pad.Brake!=0)pedalWrites++;if(pad.Throttle!=0)throttleWrites++;if(pad.Brake!=0)brakeWrites++;outputHz.Add();
                                    if(watch.Blocked||input.Revoked)throw InputReport.Issue(InputFault.MotionPaused,"驱动调用后映射或时效已撤销；停止清理。");
                                    if(!reported){inputReport?.WroteGameOutput();reported=true;}
                                    if(!game.Current(Volatile.Read(ref routing)).Matched||token.IsCancellationRequested)
                                        Disarm("前台或本轮授权已撤销；已安全中性释放。");
                                    else {sent=turn;live=true;authorization=MappedAuthCode.Live;pending=MappedPendingCode.Sending;note="当前仅官方映射转向比例与油刹三轴输出；所有物理按键继续交给原手柄。";}
                                }
                                // Superseded is not a write, and a not-yet-used gate must not pass a held input.
                                else if(!live){allowGate=false;gate.Reset();}
                            }
                        }
                    }
                }
                phase=InputPhase.InputRunning;Show(WindowsReadOnly.Now,matched);token.WaitHandle.WaitOne(5);
            }
        }
        catch(OperationCanceledException) when(token.IsCancellationRequested){}
        catch(Exception error){fault=InputReport.Classify(error,phase);result=Friendly(error);ControlTrace("mapped trial stopped",error);}
        finally
        {
            // Input and target authorization revoked first, then the same sole
            // driver writer retires to neutral / release; no competing cleanup.
            var finalPhase=Kp40MappedOutputPolicy.Phase(sourceOpened,mapped.Failed?mapped.StageBeforeFailure:mapped.Stage,authorized,output!=null,live);
            var calibration=mapped.Receipt;
            remote.Cancel();input.Invalidate(Kp40InputFault.Cancelled);mapped.Fail("本轮已停止。");
            try{ReleaseOutput();}catch(Exception e){result=Join(result,Friendly(e));}
            RetireGame();
            var retiringInput=input.Stop();Volatile.Write(ref externalClosed,Task.WhenAll(retiringInput,retiringGame));
            bool closed=false;
            try{Volatile.Read(ref externalClosed).WaitAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult();closed=input.ClosingConfirmed;}
            catch{result=Join(result,"北通只读连接尚未确认退出；请关闭程序后检查，不要再次启动。");}
            if(watch.Blocked)result=Join(result,"驱动调用超时，后续写入已撤销。");
            if(watch.Unconfirmed||openingFailed)result=Join(result,"Windows 尚未确认中性或释放；不要重复启动。");
            watch.Dispose();input.Dispose();
            neutralConfirmed&=!watch.Unconfirmed;releasedConfirmed&=!watch.Unconfirmed;
            if(!closed||!neutralConfirmed||!releasedConfirmed||watch.Blocked)Interlocked.Exchange(ref mappedCleanupUnconfirmed,1);
            MappedStopCode why=!closed||!neutralConfirmed||!releasedConfirmed?MappedStopCode.Cleanup:watch.Blocked||phase is InputPhase.VJoyAcquire or InputPhase.VJoyOutput or InputPhase.VJoyPreflight&&fault!=InputFault.None?MappedStopCode.Driver:
                token.IsCancellationRequested&&fault==InputFault.None?MappedStopCode.UserStop:
                input.Fault is not (Kp40InputFault.None or Kp40InputFault.Cancelled)?MappedStopCode.DeviceOrTiming:
                mapped.Failed&&fault==InputFault.MotionPaused?MappedStopCode.CenterOrDirection:MappedStopCode.Unknown;
            var terminal=SnapshotProgress(false,finalPhase,closed&&neutralConfirmed&&releasedConfirmed&&!watch.Blocked,why) with{Calibration=calibration};
            inputReport?.FinishMapped(fault==InputFault.None?InputPhase.Shutdown:phase,
                fault!=InputFault.None?fault:closed&&neutralConfirmed&&releasedConfirmed&&!watch.Blocked?InputFault.None:InputFault.Cleanup,terminal);
            string summary=$"北通官方映射实验结束：vJoy获取 {acquires}，成功写入 {writes}，非零转向 {steerWrites}，油门 {throttleWrites}，刹车 {brakeWrites}，确认释放 {releases}。"+(writes==0?"本轮未有vJoy实际写入；无需重复校准诊断，详见输入报告。":"不是实测游戏响应结论。");
            Publish(new(result.Length==0?summary:result+"\n"+summary,MappedSteering:true,MappedProgress:terminal));
            Volatile.Write(ref mappedInput,null);Volatile.Write(ref mappedWatch,null);
        }
        return new(neutralConfirmed,!ReleasingExternal&&input.ClosingConfirmed,releasedConfirmed&&!watch.Blocked,result);
    }
}
