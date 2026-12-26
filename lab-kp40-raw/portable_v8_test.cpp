// Completely synthetic host sample/state tests, never device data/protocol.
#include "v8_flow.h"
#include <iostream>
#include <cstdlib>
using namespace kp40_v8;
static unsigned checks=0;
static void Check(bool pass,const char* what){++checks;if(!pass){std::cerr<<"FAIL "<<what<<"\n";std::exit(1);}}
static Sample Make(double ms,Vec a,Vec g,int lx=0,int lt=0,int rt=0,double response=18){
 Sample s{};s.ms=ms;s.responseMs=response;s.lx=lx;s.lt=lt;s.rt=rt;
 for(int j=0;j<3;++j){s.raw[j]=(int)std::lround(g[j]);s.raw[3+j]=(int)std::lround(a[j]);}return s;
}
static const Vec C={0,4000,0}, R={2200,3350,0}, L={-2200,3350,0}, G={0,0,900}, ZERO={};
static Anchors Setup(int polarity=1){Anchors a;a.quiet={16,64,true};a.flat={0,0,4000};a.polarity=polarity;a.neutral=700;return a;}
static bool Phase(Anchors& a,unsigned phase,Vec from,Vec to,int lxFrom,int lxTo,Vec gy,bool early=false,bool noMove=false){
 double t=a.last<0?100:a.last+33; if(!a.Begin(phase,t))return false;
 auto emit=[&](Vec v,Vec g,int lx){auto r=a.Push(Make(t,v,g,lx*a.polarity+a.neutral),true);t+=33;return r;};
 if(!early&&emit(from,ZERO,lxFrom)!=Step::Wait)return false;
 if(!early&&!noMove)for(int j=1;j<=18;++j){double x=j/18.;
   if(emit(add(from,mul(sub(to,from),x)),gy,(int)(lxFrom+(lxTo-lxFrom)*x))!=Step::Wait)return false;}
 for(int j=0;j<65;++j){auto r=emit(to,ZERO,lxTo);if(r==Step::Accepted)return true;if(r!=Step::Wait)return false;}
 return false;
}
static Anchors Full(int polarity=1,bool flat=false,bool noGy=false,bool collinear=false){
 Anchors a=Setup(polarity);if(flat)a.flat=C;
 Vec right=collinear?Vec{2200,4000,0}:R,left=collinear?Vec{-2200,4000,0}:L;
 if(!Phase(a,0,C,C,0,0,ZERO)||!Phase(a,1,C,right,0,20000,noGy?ZERO:G)||
    !Phase(a,2,right,C,20000,0,noGy?ZERO:mul(G,-1))||
    !Phase(a,3,C,left,0,-20000,noGy?ZERO:mul(G,-1))||
    !Phase(a,4,left,C,-20000,0,noGy?ZERO:G))return a;
 return a;
}
static bool Move(Relative& m,Vec from,Vec to,Vec gy,unsigned n=22){
 for(unsigned j=1;j<=n;++j){double x=(double)j/n;
   if(!m.Update(Make(m.last+33,add(from,mul(sub(to,from),x)),gy)))return false;}return true;
}
static double t=0;
static Step Push(EventPedal& p,int l,int r,double dt=33){t+=dt;return p.Push(t,l,r);}
static void Neutral(EventPedal& p){
 Check(p.Begin(PedalStep::Neutral,t),"neutral_begin");
 Step r=Step::Wait;for(int i=0;i<18;++i)r=Push(p,0,0);
 Check(r==Step::Accepted&&p.passedNeutral,"actual_neutral");
}
static void Press(EventPedal& p,int phase){
 Check(p.Begin(PedalStep::Press,t),"actual_press_begin");
 Check(Push(p,0,0)==Step::Wait,"released_after_cue");
 for(int v:{32,96,160})Check(Push(p,phase==1?0:v,phase==0?0:v)==Step::Wait,"midpoints");
 Step r=Step::Wait;for(int i=0;i<4;++i)r=Push(p,phase==1?0:255,phase==0?0:255);
 Check(r==Step::Accepted&&p.passedPress,"same_hold");
}
int main(){
 Check(MaxNativeCount==1209&&MaxNativeCount<MaxRequests,"bounded real worst-case native count");
 Check(LxPercent(-32768)==-100&&LxPercent(32767)==100&&LxPercent(0)==0,"real lx percent");
 Check(Fresh(255,5,250)&&!Fresh(256,5,250)&&!Fresh(4,5,250)&&!Fresh(61,5,55),"freshness");
 Check(Target(1,-6000,700,-1)&&Target(3,6700,700,-1)&&!Target(0,6000,700,1),"polarity hysteresis");
 auto a=Full();Check(a.phase==5,"five true stable anchors");
 Relative good;Check(good.Fit(a)&&good.direction&&good.normalized,"valid relative candidate");
 Check(Move(good,C,R,G),"live right");Check(Move(good,R,C,mul(G,-1)),"live return");
 Check(Move(good,C,L,mul(G,-1)),"live left");Check(Move(good,L,C,G),"live return after both");
 Check(!good.returned,"one center sample not a stable return");
 for(int j=0;j<17;++j)Check(good.Update(Make(good.last+33,C,ZERO)),"true continuous center");
 Check(good.returned&&good.min<-90&&good.max>90,"true both sides and stable return");
 auto loud=a;loud.quiet.accLimit=600;Relative small;Check(small.Fit(loud)&&small.normalized,"high noise fit fixture");
 Check(Move(small,C,{350,3897,0},ZERO,5),"small motion under noise not hard fault");
 Check(!small.visualReady&&!small.rightProof,"unsupported under threshold right not visually credited");
 Check(Move(small,{350,3897,0},C,ZERO,5),"small return");
 Check(Move(small,C,{-350,3897,0},ZERO,5),"small left");
 Check(!small.visualReady&&!small.leftProof,"unsupported small left");
 Check(Move(small,{-350,3897,0},C,ZERO,5),"small return");
 for(int j=0;j<17;++j)Check(small.Update(Make(small.last+33,C,ZERO)),"small stationary center");
 Check(!small.returned&&!small.rightProof&&!small.leftProof,"high-noise sub-threshold translation cannot prove both sides or return");
 Relative precue;Check(precue.Fit(a),"precue fit");Check(precue.BeforeCue(Make(precue.last+33,C,ZERO))&&precue.updates==0,"pre-cue samples not proof");
 Check(!precue.BeforeCue(Make(precue.last+33,{400,3882,0},G))&&!precue.rightProof,"pre-cue motion not shown");
 Relative expire;Check(expire.Fit(a),"expired correlation fit");Check(expire.Update(Make(expire.last+33,{50,3985,0},G)),"old activity");
 bool kept=true;for(int i=0;i<30&&kept;++i)kept=expire.Update(Make(expire.last+33,{60,3982,0},ZERO));
 Check(!kept&&!expire.rightProof,"bounded correlation window cannot reuse prior unrelated gyro");
 auto rev=Full(-1);Relative rm;Check(rev.phase==5&&rm.Fit(rev)&&rm.normalized,"reversed mapping accepted");
 auto no=Full(1,false,true);Relative ng;Check(no.phase==5&&!ng.Fit(no),"zero-gyro translation cannot fit");
 auto co=Full(1,false,false,true);Relative col;Check(co.phase==5&&col.Fit(co)&&col.direction&&!col.normalized,"collinear direction only");
 Check(Full(1,true).phase==0,"unchanged flat pose not accepted");
 auto early=Setup();Check(Phase(early,0,C,C,0,0,ZERO),"early baseline");Check(!Phase(early,1,C,R,0,20000,G,true),"already moved before cue not accepted");
 auto wrong=Setup();Check(Phase(wrong,0,C,C,0,0,ZERO),"wrong baseline");Check(!Phase(wrong,1,C,R,0,-20000,G),"wrong sign not accepted");
 auto idle=Setup();Check(Phase(idle,0,C,C,0,0,ZERO),"idle baseline");Check(!Phase(idle,1,C,C,0,0,ZERO,false,true),"no actual movement not accepted");
 auto offcenter=a;for(auto& s:offcenter.anchor[4].s)s.raw[3]+=1000;Relative drift;Check(!drift.Fit(offcenter),"bad independent center rejected");
 auto abnormal=a;abnormal.path[1].s[4].raw[4]=10000;Relative shape;Check(shape.Fit(abnormal)&&!shape.normalized,"training radial outlier direction-only");
 Relative plane;Check(plane.Fit(a),"plane fit");Check(!plane.Update(Make(plane.last+33,{600,12000,0},G)),"in-plane radial outlier hidden");
 Relative cross;Check(cross.Fit(a),"cross fit");Check(!cross.Update(Make(cross.last+33,C,{100,0,0})),"gyro noise independent");
 Relative unsupported;Check(unsupported.Fit(a),"translation fit");Check(!Move(unsupported,C,R,ZERO),"live translation without gyro hidden");
 Relative gap;Check(gap.Fit(a),"gap fit");Check(!gap.Update(Make(gap.last+56,C,ZERO)),"native gap hard invalid");
 auto fault=Setup();Check(fault.Begin(0,100),"fault begin");
 Check(fault.Push(Make(100,C,ZERO),true)==Step::Wait,"first sample");
 Check(fault.Push(Make(156,C,ZERO),true)==Step::Fault,"native cross-window gap");
 auto trigger=Setup();Check(trigger.Begin(0,100)&&trigger.Push(Make(100,C,ZERO,0,4,0),true)==Step::Quality,"unexpected trigger candidate not approved");
 auto late=Setup();Check(late.Begin(0,100)&&late.Push(Make(100,C,ZERO,0,0,0,56),true)==Step::Fault,"late reply");
 for(int phase=0;phase<3;++phase){t=0;EventPedal p(phase);Neutral(p);Press(p,phase);Check(p.Begin(PedalStep::Release,t),"release begin");
   Step x=Step::Wait;for(int i=0;i<20;++i)x=Push(p,0,0);Check(x==Step::Accepted&&p.valid,"released continuously");}
 t=0;EventPedal crossped(0);Neutral(crossped);Check(crossped.Begin(PedalStep::Press,t),"cross press");Push(crossped,0,0);Check(Push(crossped,90,4)==Step::Quality&&!crossped.passedPress,"counterpart enters");
 Check(crossped.Begin(PedalStep::Release,t),"cross release");for(int j=0;j<20;++j)Push(crossped,0,0);Check(!crossped.valid,"cannot clear failed press by release");
 t=0;EventPedal earlyPress(2);Neutral(earlyPress);Check(earlyPress.Begin(PedalStep::Press,t),"early press");
 for(int j=0;j<40;++j)Check(Push(earlyPress,255,255)==Step::Wait,"held before cue not proof");
 Check(!earlyPress.pressArmed&&!earlyPress.passedPress,"early must release first");
 t=0;EventPedal same(2);Neutral(same);Check(same.Begin(PedalStep::Press,t),"dual begin");Push(same,0,0);for(int v:{32,96,160})Push(same,v,v);
 for(int j=0;j<4;++j)Check(Push(same,255,255,10)==Step::Wait,"four frames short streak");
 Push(same,0,0,10);Check(Push(same,255,255,40)==Step::Wait&&Push(same,255,255,40)==Step::Wait&&Push(same,255,255,40)==Step::Wait,"three frames long streak cannot combine");
 Push(same,0,0,10);Check(!same.passedPress,"dual false combo");
 t=0;EventPedal stale(1);Neutral(stale);Check(stale.Begin(PedalStep::Press,t),"stale next");Check(Push(stale,0,0,251)==Step::Fault,"cross-cue gap not reset");
 t=0;EventPedal dead(1);Check(!dead.Begin(PedalStep::Press,0),"out of order");
 t=0;EventPedal slow(0);Check(slow.Begin(PedalStep::Neutral,t),"timeout begin");Step r=Step::Wait;for(int j=0;j<65&&r==Step::Wait;++j)r=Push(slow,5,5);Check(r==Step::Quality&&!slow.passedNeutral,"neutral timeout");
 std::cout<<"PASS "<<checks<<" V8 synthetic state/math assertions (no device commands, no angles or SI)\n";
}
