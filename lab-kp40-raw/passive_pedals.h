#ifndef KP40_PASSIVE_PEDALS_H
#define KP40_PASSIVE_PEDALS_H
// Independent XInput evidence. This file contains no interface, HID frames,
// device requests, output, or native-motion interpretation.
#include "stream.h"
#include <array>
#include <cstdint>
#include <sstream>

namespace kp40_v6 {
using kp40_v5::Block;
using kp40_v5::RampSpec;
inline bool FinalCoverageOnly(const Block& b,RampSpec r){
    if(r.period!=kp40_v5::MinPeriodMs||r.count!=50||r.responseMax!=55||b.s.size()!=r.count||
       !b.Continuous(30,700)||!std::isfinite(b.Coverage())||!(b.Coverage()>1950))return false;
    for(size_t i=0;i<b.s.size();++i){
        const auto& s=b.s[i];
        if(!std::isfinite(s.ms)||!std::isfinite(s.responseMs)||s.responseMs<0||s.responseMs>55||s.lt>3||s.rt>3||
           (i&&s.ms<=b.s[i-1].ms))return false;
    }
    return !kp40_v5::RampPassed(b,r);
}
struct ExitEvidence{
    bool coverageOnly{},closed{},cancelled{},poisoned{},approved{},inflight{},stopped{};
    unsigned attempts{},writes{},replies{},unexpected{},rejected{};
};
inline bool PermitPassive(ExitEvidence e){
    unsigned expected=0;for(const auto& rung:kp40_v5::Ramps)expected+=rung.count;
    return e.coverageOnly&&e.closed&&!e.cancelled&&!e.poisoned&&e.approved&&!e.inflight&&e.stopped&&
           e.attempts==expected&&e.writes==expected&&e.replies==expected&&!e.unexpected&&!e.rejected;
}
// Pure host-only timing restrictions. A retired successful write bounds its
// actual OS invocation above. Waiting from retirement is conservative and
// does not add an unconditional delay after the response.
inline double HostTarget(double logical,double lastWriteComplete){
    return lastWriteComplete>=0?std::max(logical,lastWriteComplete+kp40_v5::MinPeriodMs):logical;
}
inline bool HostWriteAllowed(double current,double lastWriteComplete){
    return std::isfinite(current)&&current>=0&&std::isfinite(lastWriteComplete)&&
           (lastWriteComplete<0||current-lastWriteComplete>=kp40_v5::MinPeriodMs);
}
inline bool WallBudgetOpen(bool started,uint64_t first,uint64_t now){
    return !started||(now>=first&&now-first<kp40_v5::MaxSessionMs);
}
constexpr uint64_t PassiveGapMs=250;
struct InputSample{uint64_t ms{};int lt{},rt{};};
struct InputWindow{
    uint64_t begin{},end{},duration{};
    std::vector<InputSample> s;
    bool completed{};
    bool Add(InputSample p){
        if(p.lt<0||p.lt>255||p.rt<0||p.rt>255||p.ms<begin||
           (s.empty()?p.ms-begin>PassiveGapMs:p.ms<=s.back().ms||p.ms-s.back().ms>PassiveGapMs))return false;
        s.push_back(p);return true;
    }
    bool Good()const{
        if(!completed||s.size()<4||duration<300||end<begin||end-begin<duration||end-begin>duration+PassiveGapMs||
           s.front().ms<begin||s.front().ms-begin>PassiveGapMs||
           end<s.back().ms||end-s.back().ms>PassiveGapMs)return false;
        for(size_t i=1;i<s.size();++i)if(s[i].ms<=s[i-1].ms||s[i].ms-s[i-1].ms>PassiveGapMs)return false;
        return true;
    }
};
struct PedalEvidence{
    bool timing{},valid{},overlapQualified{};int leftPeak{},rightPeak{},leftMiddle{},rightMiddle{},initialRelease{},tailRelease{};
    unsigned overlapLongest{},overlapCount{};uint64_t overlapLongestMs{};
};
inline PedalEvidence IndependentPedal(const InputWindow& initial,const InputWindow& action,const InputWindow& release,int phase){
    PedalEvidence p;
    if(phase<0||phase>2)return p;
    p.timing=initial.Good()&&action.Good()&&release.Good();
    std::array<bool,256> l{},r{};unsigned streak=0;uint64_t first=0;
    for(const auto& x:initial.s)p.initialRelease=std::max({p.initialRelease,x.lt,x.rt});
    for(const auto& x:action.s){
        if(x.lt<0||x.lt>255||x.rt<0||x.rt>255)return p;
        p.leftPeak=std::max(p.leftPeak,x.lt);p.rightPeak=std::max(p.rightPeak,x.rt);
        if(x.lt>=16&&x.lt<=239)l[(size_t)x.lt]=true;
        if(x.rt>=16&&x.rt<=239)r[(size_t)x.rt]=true;
        if(x.lt>=220&&x.rt>=220){if(!streak)first=x.ms;++streak;++p.overlapCount;
            p.overlapLongest=std::max(p.overlapLongest,streak);
            if(x.ms>=first){
                p.overlapLongestMs=std::max(p.overlapLongestMs,x.ms-first);
                if(streak>=4&&x.ms-first>=75)p.overlapQualified=true;
            }
        }else streak=0;
    }
    unsigned tail=0;
    for(const auto& x:release.s)if(x.ms<=release.end&&release.end-x.ms<=300){
        ++tail;p.tailRelease=std::max({p.tailRelease,x.lt,x.rt});}
    for(bool x:l)p.leftMiddle+=x;
    for(bool x:r)p.rightMiddle+=x;
    if(!p.timing||p.initialRelease>3||p.tailRelease>3||tail<2)return p;
    if(phase==0)p.valid=p.leftPeak>=220&&p.leftMiddle>=3&&p.rightPeak<=3;
    if(phase==1)p.valid=p.rightPeak>=220&&p.rightMiddle>=3&&p.leftPeak<=3;
    if(phase==2)p.valid=p.leftPeak>=220&&p.rightPeak>=220&&p.leftMiddle>=3&&p.rightMiddle>=3&&
                         p.overlapQualified;
    return p;
}
inline void LogIndependentPedal(std::wostream& log,int phase,const InputWindow& baseline,
                                const InputWindow& action,const InputWindow& release,const PedalEvidence& p){
    const wchar_t* names[]={L"左扳机",L"右扳机",L"双扳机"};
    log<<L"独立只读XInput "<<names[phase]<<L"：三个窗口样本数="<<baseline.s.size()<<L"/"<<action.s.size()<<L"/"<<release.s.size()
       <<L"；完整时序="<<(p.timing?L"是":L"否")<<L"；LT/RT峰值="<<p.leftPeak<<L"/"<<p.rightPeak
       <<L"；不同中间值数="<<p.leftMiddle<<L"/"<<p.rightMiddle<<L"；起始/释放末段峰值="<<p.initialRelease<<L"/"<<p.tailRelease
       <<L"；双满连续样本数/时长分别最大值="<<p.overlapLongest<<L"/"<<p.overlapLongestMs
       <<L"；同一连续段同时满足4样本和75ms="<<(phase!=2?L"本段不要求":p.overlapQualified?L"是":L"否")
       <<L"；独立模拟多级动作证据="<<(p.valid?L"达标（非线性精度）":L"未证实")
       <<L"；未验证原生六轴与扳机同时工作。\r\n";
}
}
#endif
