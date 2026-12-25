#ifndef KP40_PREFLIGHT_H
#define KP40_PREFLIGHT_H
#include <array>
#include <algorithm>
#include <cstdlib>
#include <cstddef>
#include <cstdint>
#include <sstream>
#include <string>

namespace kp40_preflight {
struct AxisStats{
    int n{};std::array<int,6> lo{},hi{};std::array<long long,6> sum{};
    void Add(const std::array<int,6>& p){
        for(size_t i=0;i<p.size();++i){lo[i]=n?std::min(lo[i],p[i]):p[i];hi[i]=n?std::max(hi[i],p[i]):p[i];sum[i]+=p[i];}++n;
    }
    int Span(size_t i)const{return n?hi[i]-lo[i]:0;}
    int Mean(size_t i)const{return n?(int)(sum[i]/n):0;}
};
constexpr int StaticSpanMax=5000,StaticCenterMax=7000,DirectionMin=5000,TriggerMax=3,RightStickSpanMax=3000,DrainMotionSpanMin=2000;
constexpr int StableWindowMax=7, PreflightCycleMax=2;
constexpr uint64_t SampleGapMaxMs=250;
constexpr unsigned StableWindowMs=1300,DirectionRightMs=2500,DirectionLeftMs=3000;
enum Issue:unsigned {
    None=0,Samples=1u<<0,LXSpan=1u<<1,LXCenter=1u<<2,LTActive=1u<<3,RTActive=1u<<4,RXSpan=1u<<5,RYSpan=1u<<6,
    RightWeak=1u<<7,LeftWeak=1u<<8,NotOpposite=1u<<9,DrainMotion=1u<<10,SampleGap=1u<<11
};
inline unsigned CommonIssues(const AxisStats& s,int minSamples=4){
    unsigned issues=s.n<minSamples?Samples:None;
    if(s.hi[0]>TriggerMax)issues|=LTActive;
    if(s.hi[1]>TriggerMax)issues|=RTActive;
    if(s.Span(4)>RightStickSpanMax)issues|=RXSpan;
    if(s.Span(5)>RightStickSpanMax)issues|=RYSpan;
    return issues;
}
inline unsigned StaticIssues(const AxisStats& s){
    unsigned issues=CommonIssues(s);
    if(s.Span(2)>StaticSpanMax)issues|=LXSpan;
    if(std::abs(s.Mean(2))>StaticCenterMax)issues|=LXCenter;
    return issues;
}
inline AxisStats Merge(const AxisStats& a,const AxisStats& b){
    if(!a.n)return b;
    if(!b.n)return a;
    AxisStats out;
    out.n=a.n+b.n;
    for(size_t i=0;i<a.sum.size();++i){
        out.lo[i]=std::min(a.lo[i],b.lo[i]);out.hi[i]=std::max(a.hi[i],b.hi[i]);out.sum[i]=a.sum[i]+b.sum[i];
    } return out;
}
struct SamplingTiming{
    uint64_t begin{},end{},first{},last{},maxGap{};bool sampled{};
    void Add(uint64_t t){
        if(!sampled){first=t;sampled=true;}
        else if(t>=last)maxGap=std::max(maxGap,t-last);
        else maxGap=UINT64_MAX;
        last=t;
    }
    bool Pass(uint64_t duration)const{
        return sampled&&end>=begin&&end-begin>=duration&&first>=begin&&last>=first&&end>=last&&
            first-begin<=SampleGapMaxMs&&end-last<=SampleGapMaxMs&&maxGap<=SampleGapMaxMs;
    }
};
inline bool Adjacent(const SamplingTiming& previous,const SamplingTiming& current){
    return previous.sampled&&current.sampled&&current.first>=previous.last&&current.first-previous.last<=SampleGapMaxMs;
}
struct StabilityStep {unsigned currentIssues{},jointIssues{};bool jointChecked{},accepted{};};
struct StabilityTracker{
    int observed{};bool hasPrevious{},accepted{};AxisStats previous{},baseline{};
    StabilityStep Push(const AxisStats& s,bool timely=true,bool adjacent=true){
        StabilityStep result{};
        if(accepted||observed>=StableWindowMax){result.currentIssues=Samples;return result;}
        ++observed;result.currentIssues=StaticIssues(s);
        if(!timely)result.currentIssues|=SampleGap;
        if(hasPrevious){result.jointChecked=true;result.jointIssues=StaticIssues(Merge(previous,s));if(!adjacent)result.jointIssues|=SampleGap;}
        if(hasPrevious&&!result.currentIssues&&!result.jointIssues){
            baseline=s;accepted=result.accepted=true;return result;
        }
        // Only adjacent, individually stable windows can be candidates.
        hasPrevious=!result.currentIssues;
        if(hasPrevious)previous=s;
        return result;
    }
};
struct MappingCheck{
    unsigned baseIssues{},rightIssues{},leftIssues{},directionIssues{};
    int rightDelta{},leftDelta{};
    bool Pass()const{return !(baseIssues|rightIssues|leftIssues|directionIssues);}
};
inline MappingCheck EvaluateMapping(const AxisStats& base,const AxisStats& right,const AxisStats& left){
    MappingCheck m;
    m.baseIssues=StaticIssues(base);m.rightIssues=CommonIssues(right);m.leftIssues=CommonIssues(left);
    m.rightDelta=right.Mean(2)-base.Mean(2);m.leftDelta=left.Mean(2)-base.Mean(2);
    if(std::abs(m.rightDelta)<DirectionMin)m.directionIssues|=RightWeak;
    if(std::abs(m.leftDelta)<DirectionMin)m.directionIssues|=LeftWeak;
    if(!((m.rightDelta>0&&m.leftDelta<0)||(m.rightDelta<0&&m.leftDelta>0)))m.directionIssues|=NotOpposite;
    return m;
}
inline unsigned DrainIssues(const AxisStats& movement){
    auto issues=CommonIssues(movement,3);
    if(movement.Span(2)<DrainMotionSpanMin)issues|=DrainMotion;
    return issues;
}
inline bool IsReadOnlyMotionTimingIssue(unsigned issues){
    constexpr unsigned allowed=Samples|DrainMotion|SampleGap;
    return issues&&(issues&~allowed)==0;
}
inline bool MayRecoverFirstDrain(bool motionTimingOnly,int attempts,bool alreadyRecovered,bool cancelled){
    return motionTimingOnly&&attempts==0&&!alreadyRecovered&&!cancelled;
}
inline std::wstring IssueNames(unsigned issues){
    if(!issues)return L"PASS";
    struct Named{unsigned bit;const wchar_t* label;};
    static const Named names[]={
        {Samples,L"SamplesInsufficient"},{LXSpan,L"StaticLXSpanOver5000"},{LXCenter,L"StaticLXCenterOver7000"},
        {LTActive,L"LTActive"},{RTActive,L"RTActive"},{RXSpan,L"RXSpanOver3000"},{RYSpan,L"RYSpanOver3000"},
        {RightWeak,L"RightLXChangeBelow5000"},{LeftWeak,L"LeftLXChangeBelow5000"},{NotOpposite,L"LXDirectionNotOpposite"},
        {DrainMotion,L"DrainLXMovementBelow2000"},{SampleGap,L"SampleGapOver250msOrWindowTooShort"}};
    std::wstring result;
    for(const auto& n:names)if(issues&n.bit){if(!result.empty())result+=L",";result+=n.label;}
    return result;
}
inline std::wstring Aggregate(const AxisStats& s,unsigned issues){
    std::wostringstream o;
    o<<L"n="<<s.n<<L" LX均值="<<s.Mean(2)<<L" LX跨度="<<s.Span(2)
      <<L" LT峰值="<<s.hi[0]<<L" RT峰值="<<s.hi[1]<<L" RX跨度="<<s.Span(4)<<L" RY跨度="<<s.Span(5)<<L" 判定="<<IssueNames(issues);
    return o.str();
}
}
#endif
