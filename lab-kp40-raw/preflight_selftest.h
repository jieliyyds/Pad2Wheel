#ifndef KP40_PREFLIGHT_SELFTEST_H
#define KP40_PREFLIGHT_SELFTEST_H
#include "preflight.h"
namespace kp40_preflight {
inline AxisStats Constant(int v,int n=28,int lt=0,int rt=0,int rx=0,int ry=0){
    AxisStats s;for(int i=0;i<n;++i)s.Add({lt,rt,v,0,rx,ry});return s;
}
inline AxisStats PlayerShape(bool persistent,int center=0){
    AxisStats s;
    for(int i=0;i<28;++i){
        int offset=persistent?((i%2)?5398:-5398):(i==0?-5398:i==1?5398:0);
        s.Add({0,0,center+offset,0,0,0});
    }
    return s;
}
inline unsigned RunPreflightSelftest(){
    auto center=Constant(0),right=Constant(22286),left=Constant(-9460);
    auto single=PlayerShape(false),persistent=PlayerShape(true);
    auto raw1=EvaluateMapping(single,right,left),raw2=EvaluateMapping(persistent,right,left);
    if(single.Mean(2)!=0||single.Span(2)!=10796||raw1.rightDelta!=22286||raw1.leftDelta!=-9460||
       raw1.baseIssues!=LXSpan||raw2.baseIssues!=LXSpan||raw1.Pass()||raw2.Pass())return 1;
    StabilityTracker transient;
    if(transient.Push(single).accepted||transient.Push(center).accepted||!transient.Push(center).accepted||
       !EvaluateMapping(transient.baseline,right,left).Pass())return 2;
    StabilityTracker jitter;
    for(int i=0;i<StableWindowMax;++i)if(jitter.Push(persistent).accepted)return 3;
    if(jitter.Push(center).accepted||jitter.observed!=StableWindowMax)return 4;
    StabilityTracker drift;
    if(drift.Push(Constant(-4000)).accepted)return 5;
    auto cross=drift.Push(Constant(4000));
    if(cross.accepted||cross.currentIssues||!cross.jointChecked||!(cross.jointIssues&LXSpan))return 6;
    if(!drift.Push(Constant(4000)).accepted)return 7;
    auto biased=EvaluateMapping(PlayerShape(false,9000),Constant(31286),Constant(-460));
    if(biased.rightDelta!=22286||biased.leftDelta!=-9460||!(biased.baseIssues&LXCenter)||biased.Pass())return 8;
    if(EvaluateMapping(center,Constant(22286,28,4),left).rightIssues!=LTActive)return 9;
    if(EvaluateMapping(center,right,Constant(-9460,28,0,4)).leftIssues!=RTActive)return 10;
    auto rx=right;rx.Add({0,0,22286,0,3001,0});
    if(EvaluateMapping(center,rx,left).rightIssues!=RXSpan)return 11;
    auto ry=left;ry.Add({0,0,-9460,0,0,3001});
    if(EvaluateMapping(center,right,ry).leftIssues!=RYSpan)return 12;
    if(!(EvaluateMapping(center,Constant(4999),left).directionIssues&RightWeak))return 13;
    if(!(EvaluateMapping(center,right,Constant(-4999)).directionIssues&LeftWeak))return 14;
    if(!(EvaluateMapping(center,right,right).directionIssues&NotOpposite))return 15;
    if(!EvaluateMapping(center,Constant(5000),Constant(-5000)).Pass())return 16;
    if(!(EvaluateMapping(center,Constant(5000,3),left).rightIssues&Samples))return 17;
    AxisStats spanBoundary;spanBoundary.Add({3,3,-2500,0,0,0});spanBoundary.Add({3,3,2500,0,3000,3000});
    spanBoundary.Add({0,0,0,0,0,0});spanBoundary.Add({0,0,0,0,0,0});
    if(StaticIssues(spanBoundary))return 18;
    if(StaticIssues(Constant(7000))||StaticIssues(Constant(-7000))||StaticIssues(Constant(7001))!=LXCenter)return 19;
    if(!(DrainIssues(center)&DrainMotion)||!(DrainIssues(Constant(0,2))&Samples))return 20;
    AxisStats motion;motion.Add({0,0,0,0,0,0});motion.Add({0,0,1000,0,0,0});motion.Add({0,0,2000,0,0,0});
    if(DrainIssues(motion))return 21;
    motion.Add({0,4,2000,0,0,0});if(DrainIssues(motion)!=RTActive)return 22;
    StabilityTracker interrupted;
    if(interrupted.Push(center).accepted||interrupted.Push(persistent).accepted||interrupted.Push(center).accepted||
       !interrupted.Push(center).accepted)return 23;
    StabilityTracker badOther;
    if(badOther.Push(Constant(0,28,4)).accepted||badOther.Push(center).accepted||!badOther.Push(center).accepted)return 24;
    if(IssueNames(LTActive|RYSpan)!=L"LTActive,RYSpanOver3000")return 25;
    // Two individually quiet windows cannot hide a cross-window jump at the exact boundary.
    StabilityTracker boundary;
    if(boundary.Push(Constant(-2500)).accepted||!boundary.Push(Constant(2500)).accepted)return 26;
    StabilityTracker tooFar;
    if(tooFar.Push(Constant(-2500)).accepted||tooFar.Push(Constant(2501)).accepted)return 27;
    SamplingTiming good{};good.begin=1000;for(uint64_t t=1000;t<=2300;t+=50)good.Add(t);good.end=2300;
    if(!good.Pass(1300))return 28;
    SamplingTiming gap{};gap.begin=1000;gap.Add(1000);gap.Add(1500);gap.Add(2000);gap.Add(2300);gap.end=2300;
    if(gap.Pass(1300))return 29;
    SamplingTiming adjacent{};adjacent.begin=2400;for(uint64_t t=2400;t<=3700;t+=50)adjacent.Add(t);adjacent.end=3700;
    if(!Adjacent(good,adjacent)||!adjacent.Pass(1300))return 30;
    // Explicit 300ms blind interval as if a slow PnP enumeration interrupted adjacent windows.
    SamplingTiming delayed{};delayed.begin=2600;for(uint64_t t=2600;t<=3900;t+=50)delayed.Add(t);delayed.end=3900;
    if(Adjacent(good,delayed)||!delayed.Pass(1300))return 31;
    StabilityTracker discontinuous;
    if(discontinuous.Push(center).accepted)return 32;
    auto discontinuity=discontinuous.Push(center,true,false);
    if(discontinuity.accepted||!(discontinuity.jointIssues&SampleGap)||!discontinuous.Push(center).accepted)return 33;
    StabilityTracker insufficient;
    if(insufficient.Push(center).accepted||insufficient.Push(center,false).accepted||insufficient.Push(center).accepted||!insufficient.Push(center).accepted)return 34;
    auto shortWindow=good;shortWindow.end=2299;if(shortWindow.Pass(1300))return 35;
    auto missing=SamplingTiming{};if(missing.Pass(1300)||Adjacent(good,missing))return 36;
    if(!IsReadOnlyMotionTimingIssue(DrainMotion)||!IsReadOnlyMotionTimingIssue(Samples|SampleGap|DrainMotion)||
       IsReadOnlyMotionTimingIssue(None)||IsReadOnlyMotionTimingIssue(DrainMotion|LTActive)||
       IsReadOnlyMotionTimingIssue(DrainMotion|RXSpan))return 37;
    if(!MayRecoverFirstDrain(true,0,false,false)||MayRecoverFirstDrain(false,0,false,false)||
       MayRecoverFirstDrain(true,1,false,false)||MayRecoverFirstDrain(true,0,true,false)||
       MayRecoverFirstDrain(true,0,false,true))return 38;
    return 0;
}
}
#endif
