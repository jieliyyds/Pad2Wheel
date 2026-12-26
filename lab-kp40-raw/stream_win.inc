// Included by the single Win32 entry point after V4 safety primitives.
// Only the exact V4 Request() write is reachable. No HID configuration or
// different command, no concurrent write, no repeat after uncertain result.
static std::wstring WidenAscii(const char* s){std::wstring out;while(*s)out.push_back((wchar_t)(unsigned char)*s++);return out;}
static const wchar_t* PoseName(int pose){switch(pose){
    case 3:return L"按键面朝天（平放）";case -3:return L"按键面朝地（翻面）";
    case 2:return L"顶边朝天（充电口在上）";case -2:return L"底边朝天（充电口在下）";
    case 1:return L"右握把一侧朝天";case -1:return L"左握把一侧朝天";
    default:return L"未知朝向";}}
static void LogBlock(const wchar_t* label,const kp40_v5::Block& b,std::wostringstream& log){
    log<<label<<L"：帧数="<<b.s.size()<<L"；实际覆盖ms="<<b.Coverage()<<L"；间隔p50/p95/max="
       <<b.Percentile(.5)<<L"/"<<b.Percentile(.95)<<L"/"<<b.MaxGap()<<L"；请求至主机响应p50/p95="
       <<b.Percentile(.5,true)<<L"/"<<b.Percentile(.95,true)<<L"；六字段变化次数="<<b.Changes()
       <<L"；GYR三元组自身变化次数="<<b.GyroChanges()<<L"；提示绘制确认延迟ms="<<b.cueDelayMs<<L"；XInput状态包变化次数="<<b.PacketChanges()<<L"。\r\n";
    if(b.windowStart>=0&&b.windowEnd>=b.windowStart){
       if(!b.windowCompleted)log<<L"  正式动作窗口未完成；固定窗口统计未计算。\r\n";
       else{
          log<<L"  正式窗口：最少1250ms帧数=";
          if(b.windowEnd-b.windowStart>=1250)log<<b.MinWindowCount(1250);else log<<L"不适用";
          log<<L"；末450ms间隔数=";
          if(b.windowEnd-b.windowStart>=450)log<<b.TailIntervals(450);else log<<L"不适用";
          log<<L"。\r\n";
       }
    }else if(b.Coverage()>=1250){
        auto shadow=b;shadow.windowStart=b.s.front().ms;shadow.windowEnd=b.s.back().ms;
        log<<L"  主机响应首尾影子窗口（仅描述，不作准入）：最少1250ms帧数="<<shadow.MinWindowCount(1250)
           <<L"；末450ms间隔数="<<shadow.TailIntervals(450)<<L"。正式动作窗口未建立。\r\n";}
    else log<<L"  正式动作窗口未建立；不足1250ms，不计算长期窗口帧数。\r\n";
    if(!b.s.empty()){
      auto metrics=[&](const wchar_t* title,auto select,size_t first=0){std::vector<double> vals;
        for(size_t k=first;k<b.s.size();++k){const double v=select(b.s[k],k);if(v>=0&&std::isfinite(v))vals.push_back(v);}
        log<<L" "<<title<<L"("<<vals.size()<<L"/"<<b.s.size()-first<<L")=";
        if(vals.empty()){log<<L"未计算";return;}
        std::sort(vals.begin(),vals.end());log<<vals[(size_t)(.5*(vals.size()-1))]
           <<L"/"<<vals[(size_t)(.95*(vals.size()-1))]<<L"/"<<vals.back();};
      log<<L"  已结构接受请求的主机耗时ms（有效数/适用数；p50/p95/max；分段可能重叠，并非可相加）：";
      metrics(L"请求起点晚于计划",[](auto& x,size_t){return x.timing.overshoot;});
      metrics(L"进程全扫描",[](auto& x,size_t){return x.timing.scan;});
      metrics(L"全部四槽检查合计",[](auto& x,size_t){return x.timing.slots;});
      metrics(L"静默读取消退役合计",[](auto& x,size_t){return x.timing.retire;});
      metrics(L"相邻请求逻辑起点",[](auto& x,size_t){return x.timing.writeInterval;},1);
      metrics(L"逻辑请求起点至完整写退役",[](auto& x,size_t){return x.timing.writeCompletion;});
      metrics(L"上次完整写退役至本次逻辑起点",[](auto& x,size_t){return x.timing.sinceLastWriteComplete;},1);
      metrics(L"逻辑请求起点至主机响应",[](auto& x,size_t){return x.responseMs;});log<<L"。\r\n";
    }
    auto g=b.Span(true),a=b.Span(false);
    log<<L"  GYR差分跨度="<<g[0]<<L","<<g[1]<<L","<<g[2]<<L"；ACC差分跨度="<<a[0]<<L","<<a[1]<<L","<<a[2]<<L"。\r\n";
}
class NativeStream {
    const Identity& id;
    HANDLE h;
    QuietTimer timer;
    kp40_v5::QueryCost cost{};
    double lastWriteRetiredMs{-1};
    ULONGLONG wallFirst{};
    bool wallStarted{};
public:
    kp40_v5::Budget budget{};
    unsigned priorOther{},responseOther{},priorUnexpected{},rejected{};double lastEmptyMs{-1};bool coverageOnlyStop{};
    explicit NativeStream(const Identity& i,HANDLE handle,bool precise=true):id(i),h(handle),timer(precise){}
    bool Precise()const{return timer.Precise();}
    bool Halt(const std::wstring& why){budget.Stop();return Fail(why);}
    bool Measure(double begin,double& total){
        double done=QpcMs();
        if(!std::isfinite(begin)||!std::isfinite(done)||begin<0||done<begin||!std::isfinite(total+done-begin))
            return Halt(L"PerformanceClockUnavailable");
        total+=done-begin;return true;
    }
    bool FastGuard(XINPUT_GAMEPAD* pad=nullptr,DWORD* packet=nullptr,bool processes=true){
        if(!kp40_v6::WallBudgetOpen(wallStarted,wallFirst,GetTickCount64()))return Halt(L"SessionWallTimeLimit");
        if(Cancelled()||!approved.load()||!IsWindowVisible(mainWindow)||IsIconic(mainWindow)||GetForegroundWindow()!=mainWindow)return Halt(L"StreamCancelledOrWindowHidden");
        if(!std::isfinite(QpcMs())||QpcMs()<0)return Halt(L"PerformanceClockUnavailable");
        DWORD slot{};double phase=QpcMs();if(!SingleSlot(slot,pad,&lastGate,packet))return Halt(lastGate);if(!Measure(phase,cost.slots))return false;
        if(id.slot!=slot)return Halt(L"TargetSlotChanged");
        if(processes){phase=QpcMs();if(BusyPrograms(&lastGate))return Halt(lastGate);if(!Measure(phase,cost.scan))return false;}
        if(Cancelled())return Halt(L"CancelledOrPnpChanged");
        return true;
    }
    bool FullGuard(){if(budget.stopped)return false;if(!Recheck(id,h))return Halt(lastGate);return FastGuard();}
    // A read while idle is never attributed to a later request. Before every
    // write we observe even a zero-remaining interval (at least one bounded
    // read). A late cancellation winner is classified, not discarded.
    bool IdleUntil(double deadline){
        using namespace kp40_v5;
        QuietGate quiet;unsigned frames=0;const double hardEnd=std::max(QpcMs(),deadline)+40;
        for(;;){
            if(!FastGuard(nullptr,nullptr,false))return false;
            double now=QpcMs();
            if(budget.first>=0&&now-budget.first>=MaxSessionMs)return Halt(L"SessionTimeLimit");
            if(now>=hardEnd)return Halt(L"IdleQueueNeverObservedEmpty");
            if(quiet.Ready(now,deadline))return true;
            double remaining=deadline-now;
            DWORD wait=(DWORD)std::max(1.0,std::min(25.0,std::ceil(remaining)));
            QuietReadEvidence proof{};DWORD n{};Report p{};Six sample{};
            auto io=Transfer(h,p,false,wait,n,&timer,std::max(1.0,std::min(25.0,remaining)),&proof);
            if(io==Io::Timeout){quiet.Observe(IdleObservation::Empty);lastEmptyMs=proof.requestedCancel;cost.retire+=proof.retirementMs;continue;}
            if(io!=Io::Complete)return Halt(L"IdleReadFaultOrCancelled");
            if(++frames>256)return Halt(L"IdleUnexpectedExcess");
            auto type=Decode(p,n,sample);
            if(type!=Reply::Other){quiet.Observe(IdleObservation::Unsafe);++priorUnexpected;++rejected;return Halt(type==Reply::Sensor||type==Reply::EchoOrZero||type==Reply::BadStatus?L"IdlePrior35":L"IdleUnexpectedReport");}
            quiet.Observe(IdleObservation::Ordinary);++priorOther;
            // Last observed frame being Other never proves queue empty. Continue
            // bounded passive reads until a real cancellation-retired timeout.
        }
    }
    bool Query(unsigned period,unsigned deadlineMs,kp40_v5::Sample& out,double expectedLatest=-1){
        if(budget.stopped)return false;
        cost={};
        // Process check first, then monitor the no-in-flight interval. No
        // queued write while a different command is in flight.
        if(!FastGuard(nullptr,nullptr,false))return false;
        const double logical=budget.lastStart<0?QpcMs():budget.lastStart+std::max(period,kp40_v5::MinPeriodMs);
        // Never assume the timestamp before WriteFile is the actual kernel
        // invocation; the last successful write retirement bounds it above.
        // This is not an extra sleep after a response: only a stricter minimum.
        const double target=kp40_v6::HostTarget(logical,lastWriteRetiredMs);
        // Long pacing is passive. Expensive process enumeration is before the
        // final proven empty observation; only slot/cancel/visibility follow it.
        if(target-QpcMs()>25&&!IdleUntil(target-15))return false;
        if(!FastGuard(nullptr,nullptr,true))return false;
        if(!IdleUntil(target))return false;
        if(!FastGuard(nullptr,nullptr,false))return false;
        double start=QpcMs();
        if(lastEmptyMs<0||start<lastEmptyMs||start-lastEmptyMs>10)return Halt(L"FinalQuietEvidenceAgedBeforeWrite");
        if(expectedLatest>=0&&start>=expectedLatest)return Halt(L"StreamGapBeforeWrite");
        if(!std::isfinite(start)||!std::isfinite(target)||target<0||start<target)return Halt(L"PerformanceClockUnavailable");
        cost.overshoot=start-target;cost.writeInterval=budget.lastStart<0?-1:start-budget.lastStart;
        if(!kp40_v6::HostWriteAllowed(start,lastWriteRetiredMs))return Halt(L"WriteRetirementMinimumGuard");
        cost.sinceLastWriteComplete=lastWriteRetiredMs<0?-1:start-lastWriteRetiredMs;
        if(!kp40_v6::WallBudgetOpen(wallStarted,wallFirst,GetTickCount64()))return Halt(L"SessionWallTimeLimit");
        if(!budget.Begin(start,approved.load(),!Cancelled()))return Halt(L"QueryBudgetOrClockGuard");
        if(!wallStarted){wallStarted=true;wallFirst=GetTickCount64();}
        queryAttempted=true;
        DWORD n{};auto data=Request();
        const DWORD writeTimeout=(DWORD)std::min(50u,deadlineMs);
        if(Transfer(h,data,true,writeTimeout,n)!=Io::Complete||n!=64){++rejected;return Halt(L"StreamWriteFailedOrUncertain");}
        if(!budget.Wrote())return Halt(L"InternalSingleInflightGuard");
        const double completed=QpcMs();
        if(!std::isfinite(completed)||completed<start)return Halt(L"PerformanceClockUnavailable");
        lastWriteRetiredMs=completed;cost.writeCompletion=completed-start;
        for(unsigned reads=0;reads<64;++reads){
          if(!FastGuard(nullptr,nullptr,false))return false;
          double elapsed=QpcMs()-start;
          const double remaining=(double)deadlineMs-elapsed;
          if(elapsed<0||remaining<=0){++rejected;return Halt(L"StreamReplyDeadline");}
          Report p{};Six sample{};
          auto io=Transfer(h,p,false,(DWORD)std::max(1.0,std::ceil(remaining)),n);
          if(io==Io::Timeout){++rejected;return Halt(L"StreamReplyTimeout");}
          if(io!=Io::Complete){++rejected;return Halt(L"StreamReplyReadError");}
          double now=QpcMs();auto type=Decode(p,n,sample);
          if(now-start>deadlineMs){++rejected;return Halt(L"StreamLateReply");}
          if(type==Reply::Other){++responseOther;continue;}
          if(type!=Reply::Sensor){++rejected;return Halt(type==Reply::EchoOrZero?L"StreamEchoOrAllZero":type==Reply::BadStatus?L"StreamBadMode":L"StreamMalformedOrUnexpected");}
          XINPUT_GAMEPAD pad{};DWORD packet{};
          if(!FastGuard(&pad,&packet,false))return false;
          if(!budget.Reply(Dec(p[14]),now)){++rejected;return Halt(L"StreamReplyModeOrBudgetChanged");}
          if(expectedLatest>=0&&now>expectedLatest){++rejected;return Halt(L"StreamGapAfterReply");}
          out={now,now-start,sample,pad.bLeftTrigger,pad.bRightTrigger,packet,cost};return true;
        }
        ++rejected;return Halt(L"StreamResponseExcess");
    }
    bool Ramp(std::wostringstream& log){
        using namespace kp40_v5;
        for(size_t index=0;index<Ramps.size();++index){
            const auto r=Ramps[index];Block block{};
            if(!FullGuard())return false;
            if(!StageVisible(L"通信检查 "+std::to_wstring(index+1)+L"/5：手柄保持平放，松开所有按键。"))return Halt(L"RampPromptNotPresented");
            if(!IdleUntil(QpcMs()+300))return false;
            for(unsigned k=0;k<r.count;++k){
              if(index==0){DrainObservation d{};
                auto prior=DrainPrior(id,h,L"第一阶段：请保持平放，不触碰按键。",false,d);
                if(prior!=QueryResult::Valid){LogBlock(L"保守级部分证据",block,log);return Halt(L"BaselineDualDrainRejected:"+std::to_wstring((int)prior)+L" "+lastGate);}
              }
              Sample sample{};double latest=index==4&&!block.s.empty()?block.s.back().ms+MaxGapMs:-1;
              if(!Query(r.period,r.responseMax,sample,latest)||!block.Add(sample)){LogBlock(L"阶梯部分证据",block,log);return Halt(lastGate.empty()?L"RampSampleClock":lastGate);}
              if(sample.lt>3||sample.rt>3){LogBlock(L"阶梯部分证据",block,log);return Halt(L"RampTriggerPressed");}
            }
            if(!FullGuard()||!IdleUntil(QpcMs()+250)){LogBlock(L"阶梯部分证据",block,log);return false;}
            const bool ok=RampPassed(block,r);
            std::wstring label=L"阶梯"+std::to_wstring(index+1)+L" 请求起始间隔至少"+std::to_wstring(r.period)+L"ms "+(ok?L"PASS":L"未通过");
            LogBlock(label.c_str(),block,log);
            if(!ok){
                coverageOnlyStop=index+1==Ramps.size()&&kp40_v6::FinalCoverageOnly(block,r);
                return Halt(L"RampQualityInsufficient_NoNextLevel");
            }
        }
        return true;
    }
    bool Capture(const std::wstring& cue,unsigned ms,kp40_v5::Block& block,kp40_v5::Block* previous=nullptr,bool settle=false){
        using namespace kp40_v5;
        // No potentially multi-second UI wait in an already continuous leg.
        // At a transition, keep reading at the same bounded cadence while the
        // acknowledged cue becomes visible. A delayed cue is a distinct fault;
        // settling samples belong to the preceding motion, not the static block.
        const bool transition=previous!=nullptr;
        unsigned long serial=0;
        if(transition){serial=OfferStage(cue);if(!serial)return Halt(L"CaptureCueNotQueued");}
        else if(!StageVisible(cue))return Halt(L"CaptureCueNotPresented");
        const double begin=QpcMs();const unsigned settleMs=settle?200u:0u;
        const double stopAt=begin+ms+settleMs;block.windowStart=begin+settleMs;block.windowEnd=stopAt;
        const unsigned maxCount=(ms+settleMs+MinPeriodMs-1)/MinPeriodMs+1;
        double actualAck=transition?-1:begin;unsigned count=0;
        while(QpcMs()<stopAt&&count<maxCount){
           double now=QpcMs();
           if(transition&&actualAck<0&&stagePresented.load()==serial)actualAck=stagePaintMs.load();
           if(actualAck<0&&now-begin>=100)return Halt(L"CaptureCueLate_NotCommunicationFault");
           Block* target=settle&&now<begin+settleMs?previous:&block;
           const Sample* previousSample=!target->s.empty()?&target->s.back():
               (!block.s.empty()?&block.s.back():(previous&&!previous->s.empty()?&previous->s.back():nullptr));
           double latest=previousSample?previousSample->ms+MaxGapMs:begin+MaxGapMs;
           Sample sample{};if(!Query(MinPeriodMs,55,sample,latest))return false;++count;
           if(transition&&actualAck<0&&stagePresented.load()==serial)actualAck=stagePaintMs.load();
           if(actualAck<0&&QpcMs()-begin>=100)return Halt(L"CaptureCueLate_NotCommunicationFault");
           if(actualAck>=0&&actualAck-begin>100)return Halt(L"CaptureCueLate_NotCommunicationFault");
           if(!target->Add(sample))return Halt(L"CaptureClockOrValueError");
        }
        const double activeBegin=begin+settleMs;
        block.cueDelayMs=std::max(0.0,actualAck-begin);
        if(actualAck<0)return Halt(L"CaptureCueNotPresented");
        if(block.s.empty()||block.s.front().ms-activeBegin>MaxGapMs||QpcMs()-block.s.back().ms>MaxGapMs||
           !block.Continuous(ms==MoveMs?30:ms==StillMs?30:8,ms==StillMs?700:ms==MoveMs?700:200))
            return Halt(L"CaptureCountOrTimeGap");
        block.windowCompleted=QpcMs()>=stopAt;
        return true;
    }
    bool BeginPhase(const std::wstring& cue){
        if(!FullGuard()||!StageVisible(cue))return Halt(lastGate.empty()?L"PhaseCueNotPresented":lastGate);
        // This interval is passive. It prevents request bursts from merging
        // and lets the player settle before the next timed phase.
        if(!IdleUntil(QpcMs()+1500))return false;
        return FullGuard();
    }
    void Totals(std::wostringstream& log)const{
        log<<L"主机静默读取节拍="<<(Precise()?L"高精度一次性定时器":L"兼容等待")<<L"。\r\n";
        log<<L"请求尝试/完整写入/结构接受="<<budget.attempts<<L"/"<<budget.writes<<L"/"<<budget.replies
           <<L"；无在途普通状态="<<priorOther<<L"；有在途普通状态="<<responseOther<<L"；无在途异常="<<priorUnexpected
           <<L"；拒绝/不确定="<<rejected<<L"；最大预算="<<kp40_v5::MaxRequests<<L"次/"<<kp40_v5::MaxSessionMs/1000
           <<L"秒；请求起始间隔不小于25ms，且上次完整写退役至本次逻辑起点不少于25ms。\r\n";
    }
};
static bool QuietDuring(const kp40_v5::Block& b){for(const auto& s:b.s)if(s.lt>3||s.rt>3)return false;return true;}
static bool AppendBlock(kp40_v5::Block& to,const kp40_v5::Block& from){for(const auto& sample:from.s)if(!to.Add(sample))return false;return true;}
static void LogCalibration(const kp40_v5::Calibration& c,std::wostringstream& log){
    log<<L"物理标定候选判定="<<WidenAscii(c.why)<<L"；重力端点最大残差g="<<c.maxGravityResidual
       <<L"；六轴候选量纲：仅在当前配置不变及后续实机复验前提下可用。\r\n";
    if(c.map.valid){
      log<<L"加速度候选raw→物理XYZ=";
      for(int j=0;j<3;++j)log<<(j?L",":L"")<<(c.map.sign[j]>0?L"+":L"-")<<L"raw"<<c.map.rawAxis[j]+1;
      log<<L"；det="<<c.map.Det()<<L"；ACC每g各raw计数="<<c.map.scale[0]<<L","<<c.map.scale[1]<<L","<<c.map.scale[2]
         <<L"；估计ACC各raw零偏="<<c.map.bias[0]<<L","<<c.map.bias[1]<<L","<<c.map.bias[2]<<L"。\r\n";
    }
    for(size_t i=0;i<c.angleDeg.size();++i)if(c.angleDeg[i]>0){
      log<<L"转动"<<i+1<<L"：重力端点角估计="<<c.angleDeg[i]<<L"°；积分计数/°="<<c.gain[i]
         <<L"；轴一致度="<<c.axisConsistency[i]<<L"；交叉轴积分泄漏="<<c.gyroLeak[i]<<L"。\r\n";
    }
    if(c.countsPerDps>0)log<<L"GYR公共比例估计counts/(°/s)="<<c.countsPerDps<<L"；各方向比例最大差="<<100*c.maxScaleError<<L"%；同批最大端点角拟合残差="<<c.maxAngleDifference<<L"°；逐段留一同批估计最大残差="<<c.maxLeaveOneAngleDifference<<L"°；均不是独立精度验证。\r\n"
       <<L"GYR平均静置零偏raw="<<c.gyroBias[0]<<L","<<c.gyroBias[1]<<L","<<c.gyroBias[2]<<L"。\r\n";
}
static bool CollectCalibration(NativeStream& stream,std::vector<kp40_v5::Leg>& legs,std::wostringstream& log){
    using namespace kp40_v5;
    for(size_t k=0;k+1<PoseOrder.size();++k){
      Leg l{};l.from=PoseOrder[k];l.to=PoseOrder[k+1];const std::wstring prefix=L"体感 "+std::to_wstring(k+1)+L"/8：";
      auto partial=[&](){LogBlock(L"起始静置",l.before,log);LogBlock(L"翻转动作",l.move,log);LogBlock(L"结束静置",l.after,log);};
      if(!stream.BeginPhase(prefix+L"准备：保持"+PoseName(l.from)+L"。下一个动作将翻到"+PoseName(l.to)+L"；等开始提示。"))return false;
      if(!stream.Capture(prefix+L"保持"+PoseName(l.from)+L"，不动，等待翻转提示。",StillMs,l.before)){partial();return false;}
      if(!QuietDuring(l.before)){partial();return stream.Halt(L"UnexpectedTriggerDuringCalibration");}
      if(!stream.Capture(prefix+L"现在缓慢翻到："+PoseName(l.to)+L"，翻完就保持，不要拧其他方向。",MoveMs,l.move,&l.before)){partial();return false;}
      if(!QuietDuring(l.move)){partial();return stream.Halt(L"UnexpectedTriggerDuringCalibration");}
      if(!stream.Capture(prefix+L"保持"+PoseName(l.to)+L"，完全不动。",StillMs,l.after,&l.move,true)){partial();return false;}
      if(!QuietDuring(l.after)){partial();return stream.Halt(L"UnexpectedTriggerDuringCalibration");}
      if(!stream.FullGuard()||!stream.IdleUntil(QpcMs()+200)){partial();return false;}
      if(!LegTiming(l)){partial();return stream.Halt(L"PhysicalLegContinuousTimingFailed");}
      log<<L"体感阶段"<<k+1<<L"/8："<<PoseName(l.from)<<L" → "<<PoseName(l.to)<<L"。\r\n";partial();
      auto aDelta=sub(l.after.Mean(false),l.before.Mean(false));
      auto bias=mul(add(l.before.Mean(true),l.after.Mean(true)),.5);Vec integrated{};const Sample* prev=nullptr;
      for(auto block:{&l.before,&l.move,&l.after})for(auto& sm:block->s){
        if(prev){double dt=(sm.ms-prev->ms)/1000;integrated=add(integrated,mul(sub(add(gyro(prev->raw),gyro(sm.raw)),mul(bias,2)),dt*.5));}
        prev=&sm;
      }
      log<<L"  本腿ACC端点差="<<aDelta[0]<<L","<<aDelta[1]<<L","<<aDelta[2]<<L"；GYR去静置偏移有符号积分count*s="<<integrated[0]<<L","<<integrated[1]<<L","<<integrated[2]<<L"。\r\n";
      legs.push_back(std::move(l));
    }
    return true;
}
static bool CollectPedals(NativeStream& stream,const kp40_v5::Calibration& cal,const std::vector<kp40_v5::Leg>& legs,bool& pedalsOk,std::wostringstream& log){
    using namespace kp40_v5;pedalsOk=true;
    const wchar_t* names[]={L"只按左扳机",L"只按右扳机",L"同时按两扳机"};
    const wchar_t* move[]={L"只把 LT 从松开慢慢压到最底，RT 不动。",L"只把 RT 从松开慢慢压到最底，LT 不动。",L"同时慢慢压满 LT+RT，保持两只扳机，再轻轻左右转动手柄。"};
    for(int k=0;k<3;++k){
      std::wstring prefix=L"油刹 "+std::to_wstring(k+1)+L"/3：";
      if(!stream.BeginPhase(prefix+L"摆正，松开两扳机。下一动作："+names[k]+L"；等开始提示。"))return false;
      Block start{},motion{},release{},combined{};
      auto partial=[&](){LogBlock(L"扳机起始",start,log);LogBlock(L"扳机动作",motion,log);LogBlock(L"扳机释放",release,log);};
      if(!stream.Capture(prefix+L"先保持松开两扳机，等待提示。",650,start)){partial();return false;}
      if(!stream.Capture(prefix+move[k],k==2?4000:2800,motion,&start)){partial();return false;}
      if(!stream.Capture(prefix+L"松开两扳机，手柄回正、停住。",1000,release,&motion,true)){partial();return false;}
      if(!AppendBlock(combined,start)||!AppendBlock(combined,motion)||!AppendBlock(combined,release)||!stream.FullGuard()||!stream.IdleUntil(QpcMs()+200)){partial();return stream.Halt(lastGate.empty()?L"PedalCombinedClock":lastGate);}
      auto p=Pedal(combined,k);unsigned overlapMotion=0,motionStreak=0,longestMotionStreak=0;double motionFirst=-1,longestMotionMs=0;
      if(k==2&&cal.valid&&!legs.empty()){
       auto bias=legs.back().after.Mean(true);
       for(const auto& sample:motion.s){if(sample.lt>=220&&sample.rt>=220&&norm(sub(gyro(sample.raw),bias))/cal.countsPerDps>=15){++overlapMotion;if(!motionStreak)motionFirst=sample.ms;++motionStreak;longestMotionStreak=std::max(longestMotionStreak,motionStreak);longestMotionMs=std::max(longestMotionMs,sample.ms-motionFirst);}else{motionStreak=0;motionFirst=-1;}}
      }
      bool concurrent=k==2&&cal.valid&&longestMotionStreak>=4&&longestMotionMs>=75;
      bool ok=p.valid&&(k!=2||concurrent);
      pedalsOk&=ok;LogBlock(names[k],combined,log);
      log<<L"  LT/RT峰值="<<p.ltMax<<L"/"<<p.rtMax<<L"；不同中间值个数="<<p.ltMiddle<<L"/"<<p.rtMiddle
         <<L"；起始/末段未释放峰值="<<p.initialRelease<<L"/"<<p.maxRelease<<L"；双扳机同时≥220帧数="<<p.overlap
         <<L"；双满最长连续帧数/ms="<<p.overlapLongest<<L"/"<<p.overlapLongestMs
         <<L"；双扳机同时按满且GYR候选≥15°/s帧数="<<overlapMotion<<L"；并行最长连续帧数/ms="<<longestMotionStreak<<L"/"<<longestMotionMs
         <<L"；模拟多级扳机判定（非线性精度）="<<(p.valid?L"动作证据达标":L"未证实")<<L"；同时体感并行判定="<<(k!=2?L"本段不要求":concurrent?L"短时证据达标":L"未证实")<<L"。\r\n";
    }
    return true;
}
