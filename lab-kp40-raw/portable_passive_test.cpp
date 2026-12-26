#include "passive_pedals.h"
#include <iostream>
using namespace kp40_v6;
using namespace kp40_v5;
Block fixture(double interval){Block b;for(int i=0;i<50;++i)b.Add({100+i*interval,19});return b;}
InputWindow window(unsigned duration,int phase,bool action=false,bool release=false){
 InputWindow w;w.begin=1000;w.end=w.begin+duration;w.duration=duration;w.completed=true;
 for(unsigned t=0;t<duration;t+=25){
   int v=action?std::min(255,(int)t*255/1800):release?std::max(0,255-(int)t):0;
   w.Add({w.begin+t,phase==1?0:v,phase==0?0:v});
 }
 return w;
}
int main(){
 if(HostTarget(25,1)!=26||HostTarget(60,1)!=60||HostTarget(80,30)!=80||HostTarget(5,-1)!=5||
    HostWriteAllowed(25.99,1)||!HostWriteAllowed(26,1)||!HostWriteAllowed(0,-1)||
    !WallBudgetOpen(false,0,0)||!WallBudgetOpen(true,10,120009)||WallBudgetOpen(true,10,120010)||WallBudgetOpen(true,10,9))return 15;
 auto slow=fixture(40.47),fast=fixture(30);
 if(!FinalCoverageOnly(slow,Ramps.back())||FinalCoverageOnly(fast,Ramps.back())||FinalCoverageOnly(fixture(56),Ramps.back()))return 1;
 auto x=slow;x.s.pop_back();if(FinalCoverageOnly(x,Ramps.back()))return 2;
 x=slow;x.s[7].responseMs=55.01;if(FinalCoverageOnly(x,Ramps.back()))return 3;
 x=slow;x.s[7].lt=12;if(FinalCoverageOnly(x,Ramps.back()))return 4;
 ExitEvidence e{true,true,false,false,true,false,true,79,79,79,0,0};
 if(!PermitPassive(e))return 5;
 for(int k=0;k<12;++k){
    auto b=e;
    switch(k){case 0:b.coverageOnly=false;break;case 1:b.closed=false;break;case 2:b.cancelled=true;break;
      case 3:b.poisoned=true;break;case 4:b.approved=false;break;case 5:b.inflight=true;break;case 6:b.stopped=false;break;
      case 7:b.attempts--;break;case 8:b.writes--;break;case 9:b.replies--;break;case 10:b.unexpected++;break;case 11:b.rejected++;break;}
    if(PermitPassive(b))return 6;
 }
 for(int phase=0;phase<3;++phase){
   auto start=window(800,phase),move=window(3200,phase,true),finish=window(1200,phase,false,true);
   auto result=IndependentPedal(start,move,finish,phase);if(!result.valid)return 7;
   std::wostringstream log;LogIndependentPedal(log,phase,start,move,finish,result);
   if(log.str().find(L"未验证原生六轴与扳机同时工作")==std::wstring::npos)return 8;
   auto broken=finish;broken.completed=false;if(IndependentPedal(start,move,broken,phase).valid)return 9;
   auto stuck=finish;for(auto& sm:stuck.s)sm.lt=255;if(IndependentPedal(start,move,stuck,phase).valid)return 10;
   auto binary=move;for(auto& sm:binary.s){sm.lt=sm.lt>120?255:0;sm.rt=sm.rt>120?255:0;}
   if(IndependentPedal(start,binary,finish,phase).valid)return 11;
   auto gap=move;gap.s.erase(gap.s.begin()+8,gap.s.begin()+25);if(IndependentPedal(start,gap,finish,phase).valid)return 12;
   if(phase==0){auto crossed=move;for(auto& sm:crossed.s)sm.rt=sm.lt;if(IndependentPedal(start,crossed,finish,phase).valid)return 13;}
   if(phase==2){
     auto noBoth=move;for(auto& sm:noBoth.s)if(sm.lt>=220)sm.rt=0;if(IndependentPedal(start,noBoth,finish,phase).valid)return 14;
     InputWindow split;split.begin=1000;split.end=4200;split.duration=3200;split.completed=true;
     // A short 4-frame streak (30ms); a separate long 2-frame streak (100ms).
     // Neither may pass the same-streak predicate despite both maxima passing.
     for(unsigned t=0;t<3200;){
        bool full=(t>=1000&&t<=1030)||t==1500||t==1600;
        int v=full?255:20+(t%20)*5;
        if(!split.Add({split.begin+t,v,v}))return 16;
        if(t>=1000&&t<1030)t+=10;
        else if(t==1030)t=1050;
        else if(t==1500)t=1600;
        else t+=25;
     }
     auto separate=IndependentPedal(start,split,finish,phase);
     if(!separate.timing||separate.overlapLongest!=4||separate.overlapLongestMs<100||separate.overlapQualified||separate.valid)return 17;
   }
 }
 std::cout<<"PASS host retirement spacing and wall deadline; independent XInput fallback state: coverage-only, all twelve vetoes, three analog phases, partial/gap/binary/stuck/crossed/non-overlap/split-streak rejection and distinct report\n";
}
