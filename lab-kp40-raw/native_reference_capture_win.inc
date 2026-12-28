// Included after guarded NativeStream. This is not a new vendor command path.
static bool CollectInternalReference(NativeStream& stream,std::wostringstream& log){
    using namespace kp40_ref;
    using namespace kp40_v5;
    #ifdef KP40_REFERENCE_PLAYER_APPROX
    if(!stream.FullGuard()||!StageVisible(L"纸质十字准备好，正常竖握，顶部朝上，面朝自己。松开所有键，看到下一条提示再动。")||
#else
    if(!stream.FullGuard()||!StageVisible(L"开发方内部采集：独立角度夹具和时间参考已启动。保持竖握中心；准备后才开始。")||
#endif
       !stream.IdleUntil(QpcMs()+1500)||!stream.FullGuard())return false;
    double last=-1;
    for(unsigned i=0;i<Plan.size();++i){
        stream.reference.Begin((int)i);
        auto abort=[&](const char* why){stream.reference.End(QpcMs(),why);return stream.budget.stopped?false:stream.Halt(L"InternalReference_"+WidenAscii(why));};
        if(!stream.FullGuard())return abort("identity_guard");
        unsigned reserve=0,remaining=0;
        for(unsigned j=i;j<Plan.size();++j){reserve+=CountFor(Plan[j].duration);remaining+=Plan[j].duration+100;}
        // Do not widen old query budget or time limit, even for a reference
        // run. Reserve all still-unexecuted bounded phase requests.
        double now=QpcMs();
        if(stream.budget.attempts+reserve>MaxRequests||stream.budget.first<0||
           now-stream.budget.first+remaining+4000>=MaxSessionMs)return abort("remaining_budget");
        const auto spec=Plan[i];
        const double began=QpcMs();double ack=-1;
        auto serial=OfferStage(std::to_wstring(i+1)+L"/"+std::to_wstring(Plan.size())+L" "+spec.cue);
        if(!serial)return abort("cue_not_queued");
        Block block;bool cue=false;
        for(unsigned n=0;n<CountFor(spec.duration);++n){
            if(!stream.AckCapture(true,serial,began,ack))return abort("cue_late");
            if(ack>=0&&!cue){cue=true;stream.reference.Cue(ack,ack+spec.duration);}
            if(ack>=0&&QpcMs()>=ack+spec.duration)break;
            Sample sample{};
            if(!stream.Query(MinPeriodMs,55,sample,last<0?-1:last+MaxGapMs))return abort("guarded_query_stopped");
            last=sample.ms;
            if(!RawValid(sample.raw))return abort("raw_saturation");
            if(sample.lt>3||sample.rt>3)return abort("trigger_pressed");
            if(!stream.AckCapture(true,serial,began,ack))return abort("cue_late");
            if(ack>=0&&!cue){cue=true;stream.reference.Cue(ack,ack+spec.duration);}
            if(ack>=0&&sample.ms>=ack&&sample.ms<=ack+spec.duration&&!block.Add(sample))return abort("sample_clock");
        }
        const double observed=QpcMs();
        if(!cue)return abort("cue_missing");
        block.windowStart=ack;block.windowEnd=ack+spec.duration;
        const char* result=spec.hold?StaticReason(stream.QuietReference(),block,ack,observed):
            kp40_v7::WindowReason(kp40_v7::CheckWindow(block,ack,ack+spec.duration,observed,30,700));
        const bool ok=strcmp(result,spec.hold?"PASS":"OK")==0;
        stream.reference.End(observed,ok?"PASS":result);
        LogBlock(spec.hold?L"内部独立参考静置":L"内部独立参考动作",block,log);
        if(!ok)return stream.Halt(L"InternalReferenceWindow_"+WidenAscii(result));
    }
    return true;
}
