#include <iostream>
#include "capture_flow.h"
using namespace kp40_v5;
using namespace kp40_v7;
static Block still(double start=1000,int g=0,int axis=1){
 Block b;b.windowStart=start;b.windowEnd=start+1300;b.windowCompleted=true;
 Raw raw{};raw[0]=g;raw[axis+3]=4096;
 for(int j=0;j<=52;++j)b.Add({start+j*25.,19,raw});
 return b;
}
static Calibration candidate(){
 Calibration c;c.valid=true;c.map.valid=true;c.map.rawAxis={0,1,2};c.map.sign={1,1,1};c.map.scale={4096,4096,4096};c.countsPerDps=10;return c;
}
static OldCheck oldPass(){OldCheck o;o.valid=true;o.staticBlocks=o.staticPassed=16;o.zLegs=o.zPassed=2;return o;}
static Sample turn(double ms,double physical,double velocity){
 double theta=-physical*pi/180.;
 return {ms,19,{0,0,(int)std::lround(velocity*10),(int)std::lround(-4096*std::sin(theta)),(int)std::lround(4096*std::cos(theta)),0}};
}
int main(){
 // Aggregate-matched illustrative V6 counterexample; NOT reconstructed user frames.
 if(!Settlement(196,200)||Settlement(200,200)||Settlement(222.957,200))return 1;
 Block legacy;double t=258;legacy.Add({t,19});
 double a=(1268.001-16*35.043-2*38.058-41.005)/17;
 for(int i=0;i<36;++i){double d=i<17?a:i<33?35.043:i<35?38.058:41.005;t+=d;legacy.Add({t,19});}
 if(legacy.s.size()!=37||std::abs(legacy.Coverage()-1268.001)>.001||
    std::abs(legacy.Percentile(.5)-35.043)>.001||std::abs(legacy.Percentile(.95)-38.058)>.001||
    std::abs(legacy.MaxGap()-41.005)>.001||CheckWindow(legacy,200,1500,t+1,30,700)!=WindowIssue::Front)return 2;
 Block corrected;corrected.Add({222.957,19});for(auto s:legacy.s)corrected.Add(s);
 if(CheckWindow(corrected,200,1500,t+1,30,700)!=WindowIssue::None||
    CheckWindow(corrected,200,1500,t+56,30,700)!=WindowIssue::Tail||
    CheckWindow(corrected,200,1600,t+1,30,700)!=WindowIssue::NotEnded)return 3;
 Block gap=corrected;gap.s.erase(gap.s.begin()+3);if(CheckWindow(gap,200,1500,t+1,30,700)!=WindowIssue::Gap)return 4;

 Block ramp;for(int j=0;j<50;++j)ramp.Add({(double)j*33,19,{j%4,j%4,j%3,j%31,0,j%26}});
 QuietReference reference;reference.Establish(ramp);
 Block incoming;
 for(int j=0;j<=100;++j){
   int n=j<40?j*200:0;
   incoming.Add({(double)j*25,19,{n,n,0,0,4096+n,0}});
 }
 auto early=LatestStillWindow(Block{},200,1000);if(early.windowCompleted)return 5;
 Block partial;for(auto s:incoming.s)if(s.ms<=1500)partial.Add(s);
 auto unsettled=LatestStillWindow(partial,200,1500);
 if(!unsettled.windowCompleted||reference.Stable(unsettled))return 6;
 auto settled=LatestStillWindow(incoming,200,2500);
 if(!settled.windowCompleted||!reference.Stable(settled)||settled.windowStart!=1200||
    settled.s.front().ms!=1200||settled.s.back().ms!=2500)return 7;
 unsigned warmup=0;for(auto s:incoming.s)if(s.ms<settled.windowStart)++warmup;
 if(warmup+settled.s.size()!=incoming.s.size())return 8;

 Plan plan;if(plan.remainingRequests!=2271||!plan.Prepare())return 9;
 auto first=plan.Take(1300,1300,79,14000);
 if(!first.valid||first.baseCount!=53||first.extraMs>250||first.maxCount+plan.remainingRequests+79>MaxRequests)return 10;
 auto second=plan.Take(2300,0,117,15300);if(!second.valid||second.maxCount!=93)return 11;
 auto after=plan.Take(1500,1300,190,17900);
 if(!after.valid||after.extraMs<=250||after.maxCount+plan.remainingRequests+190>MaxRequests)return 12;
 Plan late;late.Prepare();if(late.Take(1300,1300,79,119000).extraMs!=0)return 13;
 Plan impossible;if(impossible.Take(1300,1300,100,10000).valid)return 14;
 Plan original;unsigned attempted=79;
 for(int j=0;j<8;++j){
   if(!original.Prepare())return 15;
   for(unsigned span:{1300u,2300u,1500u}){auto x=original.Take(span,0,attempted,0);if(!x.valid)return 16;attempted+=x.maxCount;}
 }
 for(int j=0;j<3;++j){
   if(!original.Prepare())return 17;
   for(unsigned span:{650u,j==2?4000u:2800u,1200u}){auto x=original.Take(span,0,attempted,0);if(!x.valid)return 18;attempted+=x.maxCount;}
 }
 if(attempted!=2350||original.remainingRequests||original.remainingMs||original.prepRemaining)return 19;

 auto cal=candidate();auto old=oldPass();auto center=still();
 CandidateWheel visual;if(!visual.Arm(cal,old,center,true)||visual.shown)return 20;
 double clock=center.s.back().ms,physical=0;
 for(int n=0;n<40;++n){clock+=25;physical-=1.5;if(!visual.Update(turn(clock,physical,-60),cal))return 21;}
 if(std::abs(visual.angle-60)>1)return 22;
 for(int n=0;n<80;++n){clock+=25;physical+=1.5;if(!visual.Update(turn(clock,physical,60),cal))return 23;}
 if(std::abs(visual.angle+60)>1)return 24;
 for(int n=0;n<40;++n){clock+=25;physical-=1.5;if(!visual.Update(turn(clock,physical,-60),cal))return 25;}
 if(std::abs(visual.angle)>1||!visual.returnedAfterBoth||visual.maximumAngle<59||visual.minimumAngle>-59)return 26;
 if(visual.Update(turn(clock+56,0,0),cal)||visual.valid)return 27;
 CandidateWheel denied;auto badOld=old;badOld.valid=false;
 if(denied.Arm(cal,badOld,center,true)||denied.Arm(cal,old,center,false)||denied.Arm(cal,old,still(1000,0,2),true)||denied.Arm(cal,old,still(1000,0,0),true))return 28;
 auto badCal=cal;badCal.valid=false;if(denied.Arm(badCal,old,center,true))return 29;
 auto reflected=cal;reflected.map.sign[0]=-1;if(denied.Arm(reflected,old,center,true))return 30;
 auto pressed=center;pressed.s[10].lt=100;if(denied.Arm(cal,old,pressed,true))return 31;
 CandidateWheel wrong;if(!wrong.Arm(cal,old,center,true))return 32;clock=center.s.back().ms;
 for(int n=1;n<=40&&wrong.valid;++n){clock+=25;wrong.Update(turn(clock,-n*1.5,60),cal);}
 if(wrong.valid)return 33;
 CandidateWheel plane;if(!plane.Arm(cal,old,center,true))return 34;
 auto invalid=turn(center.s.back().ms+25,0,0);invalid.raw[5]=4096;
 if(plane.Update(invalid,cal)||plane.valid)return 35;
 CandidateWheel repeated;if(!repeated.Arm(cal,old,center,true)||repeated.Update(turn(center.s.back().ms,0,0),cal))return 36;

 // Native pedal: separately sufficient max frame count and max duration are
 // NOT sufficient if they come from different held-both streaks.
 Block pedal;
 for(unsigned ms=0;ms<3800;){
   bool full=(ms>=1000&&ms<=1030)||ms==1500||ms==1540||ms==1580;
   int v=ms<=200||ms>=3450?0:full?255:20+(ms%20)*5;
   pedal.Add({(double)ms,19,{(int)ms,0,0,0,0,4096},v,v});
   if(ms>=1000&&ms<1030)ms+=10;else if(ms==1030)ms=1050;else if(ms==1500)ms=1540;else if(ms==1540)ms=1580;else if(ms==1580)ms=1600;else ms+=25;
 }
 auto p=Pedal(pedal,2);
 if(!pedal.Continuous(90,2800)||p.ltMax<220||p.rtMax<220||p.ltMiddle<3||p.rtMiddle<3||p.initialRelease>3||p.maxRelease>3||p.changes<12)return 37;
 if(p.valid||p.overlapQualified||p.overlapLongest!=4||p.overlapLongestMs!=80)return 38;
 std::cout<<"PASS V7 pure windows (aggregate-matched boundary example, true front/tail/inner failures), latest-still retention, request and wall reserve, candidate wheel +/-60 and recenter, denial and stale/plane/disagreement, same-streak rejection\n";
}
