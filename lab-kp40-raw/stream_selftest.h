#ifndef KP40_STREAM_SELFTEST_H
#define KP40_STREAM_SELFTEST_H
#include "stream.h"
namespace kp40_v5 {
inline Raw SyntheticRaw(Vec a,Vec g,const std::array<int,3>& perm,const std::array<int,3>& sign,double gain=16.384){
 Raw r{};const Vec scale={4096,4050,4150},bias={-200,17,32},gbias={11,-7,20};
 for(int j=0;j<3;++j){int i=perm[j];r[i]=(int)std::lround(g[j]*gain*sign[j]+gbias[i]);r[i+3]=(int)std::lround(a[j]*scale[i]*sign[j]+bias[i]);}return r;
}
inline std::vector<Leg> SyntheticLegs(const std::array<int,3>& perm,const std::array<int,3>& sign,double angle=90){
 std::vector<Leg> legs;
 for(size_t k=0;k+1<PoseOrder.size();++k){
  Leg l{};l.from=PoseOrder[k];l.to=PoseOrder[k+1];
  Vec a=basis(l.from),axis=cross(basis(l.to),a);
  double th=(k==0?angle:90)*pi/180;
  Vec end=add(mul(a,std::cos(th)),mul(cross(axis,a),-std::sin(th)));
  double t=1000;l.before.windowStart=t;l.before.windowEnd=t+1300;
  for(int n=0;n<52;++n){l.before.Add({t,15,SyntheticRaw(a,{},perm,sign),0,0,(uint32_t)n});t+=25;}
  l.move.windowStart=t;l.move.windowEnd=t+2500;
  // Half-cosine position profile, angular velocity sine (starts/stops).
  for(int n=0;n<100;++n){double q=(n+.5)/100;double theta=th*(1-std::cos(pi*q))*.5;Vec v=add(mul(a,std::cos(theta)),mul(cross(axis,a),-std::sin(theta)));
    double omega=(k==0?angle:90)*pi/5*std::sin(pi*q);
    l.move.Add({t,15,SyntheticRaw(v,mul(axis,omega),perm,sign),0,0,(uint32_t)(n+52)});t+=25;}
  l.after.windowStart=t;l.after.windowEnd=t+1300;
  for(int n=0;n<52;++n){l.after.Add({t,15,SyntheticRaw(end,{},perm,sign),0,0,(uint32_t)(n+152)});t+=25;}
  legs.push_back(l);
 }
 return legs;
}
inline Block SyntheticPedal(int phase){
 Block b;
 for(int i=0;i<186;++i){int v=i<26||i>147?0:i<75?std::min(255,(i-26)*6):i<104?255:std::max(0,(147-i)*6);
   b.Add({1000+i*25.0,12,{i%20,0,100+i%30,10,20,4096},phase==1?0:v,phase==0?0:v,(uint32_t)i});}
 return b;
}
inline unsigned RunStreamSelftest(unsigned* total=nullptr){
 unsigned test=0;
 auto check=[&](bool ok){++test;return ok;};
 {QuietGate q;q.Observe(IdleObservation::Ordinary);if(!check(!q.Ready(100,100)))return test;q.Observe(IdleObservation::Unsafe);q.Observe(IdleObservation::Empty);if(!check(!q.Ready(101,100)))return test;}
 {QuietGate q;q.Observe(IdleObservation::Empty);if(!check(!q.Ready(90,100)&&q.Ready(100,100)))return test;q.Observe(IdleObservation::Ordinary);if(!check(!q.Ready(101,100)))return test;q.Observe(IdleObservation::Empty);if(!check(q.Ready(102,100)))return test;}
 Budget budget; if(!check(budget.Begin(100,true,true)&&budget.Wrote()&&budget.Reply(1,115)))return test;
 if(!check(!budget.Begin(124,true,true)&&budget.stopped))return test;
 {Budget b;if(!check(!b.Begin(100,false,true)&&b.stopped))return test;}
 {Budget b;if(!check(!b.Begin(100,true,false)&&b.stopped))return test;}
 {Budget b;if(!check(b.Begin(100,true,true)&&!b.Begin(130,true,true)&&b.stopped))return test;}
 {Budget b;if(!check(b.Begin(100,true,true)&&!b.Reply(1,115)&&b.stopped))return test;}
 {Budget b;if(!check(b.Begin(100,true,true)&&b.Wrote()&&!b.Wrote()&&b.stopped))return test;}
 {Budget b;if(!check(b.Begin(100,true,true)&&b.Wrote()&&!b.Reply(0,115)&&b.stopped))return test;}
 {Budget b;if(!check(b.Begin(100,true,true)&&b.Wrote()&&!b.Reply(1,251)&&b.stopped))return test;}
 {Budget b;if(!check(b.Begin(100,true,true)&&b.Wrote()&&!b.Reply(1,99)&&b.stopped))return test;}
 {Budget b;if(!check(b.Begin(100,true,true)&&b.Wrote()&&b.Reply(1,115)&&b.Begin(130,true,true)&&b.Wrote()&&!b.Reply(2,145)&&b.stopped))return test;}
 {Budget b;b.attempts=MaxRequests;if(!check(!b.Begin(100,true,true)))return test;}
 {Budget b;b.first=100;b.lastStart=100;if(!check(!b.Begin(100+MaxSessionMs,true,true)))return test;}
 {Budget b;b.Stop();if(!check(!b.Begin(100,true,true)))return test;}
 {Budget b;if(!check(!b.Begin(std::numeric_limits<double>::quiet_NaN(),true,true)))return test;}
 {Budget b;if(!check(!b.Begin(-1,true,true)))return test;}
 for(auto ramp:Ramps){Block b;for(unsigned j=0;j<ramp.count;++j)b.Add({100+j*(double)ramp.period,12,{1,2,3,4,5,6},0,0,0});
   if(!check(RampPassed(b,ramp)))return test;
   b.s.back().responseMs=ramp.responseMax+1;if(!check(!RampPassed(b,ramp)))return test;
   b.s.pop_back();if(!check(!RampPassed(b,ramp)))return test;
 }
 {Block b;auto r=Ramps.back();for(unsigned i=0;i<r.count;++i)b.Add({100+i*50.0,12,{1,2,3,4,5,6},0,0,0});if(!check(!RampPassed(b,r)))return test;}
 {Block b;if(!check(b.Add({25,12,{1,2,3,4,5,6},0,0,0})&&!b.Add({25,12,{1,2,3,4,5,6},0,0,0})))return test;}
 {Block b;if(!check(!b.Add({25,-1,{1,2,3,4,5,6},0,0,0})))return test;}
 {Block b;if(!check(!b.Add({25,12,{1,2,3,4,5,6},256,0,0})))return test;}
 {Block b;for(int i=0;i<52;++i)b.Add({100+i*25.0,12,{1,2,3,4,5,6},0,0,0});if(!check(b.Continuous(30,700)&&b.Changes()==0))return test;b.s[20].ms+=50;if(!check(!b.Continuous(30,700)))return test;}
 std::array<int,3> perm={0,1,2};unsigned maps=0;
 do{for(int mask=0;mask<8;++mask){std::array<int,3> sign{};for(int j=0;j<3;++j)sign[j]=(mask&(1<<j))?-1:1;
   Map m;m.rawAxis=perm;m.sign=sign;
   auto cal=Fit(SyntheticLegs(perm,sign));
   if(m.Det()==1){++maps;if(!check(cal.valid&&cal.map.rawAxis==perm&&cal.map.sign==sign&&std::abs(cal.countsPerDps-16.384)<.5&&cal.maxAngleDifference<2))return test;}
   else if(!check(!cal.valid))return test;
 }}while(std::next_permutation(perm.begin(),perm.end()));
 if(!check(maps==24))return test;
 const std::array<int,3> normal={0,1,2},positive={1,1,1};
 auto legs=SyntheticLegs(normal,positive);
 {auto c=Fit(legs);auto old=CheckOld(legs,c);if(!check(old.valid&&old.staticPassed==16&&old.zPassed==2))return test;}
 {auto c=Fit(legs);auto bad=legs;bad[1].move.s[20].raw[5]+=4096;if(!check(!CheckOld(bad,c).valid))return test;}
 {auto c=Fit(legs);auto bad=legs;for(auto& x:bad[0].before.s)x.raw[0]+=300;if(!check(!CheckOld(bad,c).valid))return test;}
 {auto cal=Fit(SyntheticLegs(normal,positive,80));if(!check(cal.valid&&std::abs(cal.angleDeg[0]-80)<3))return test;}
 {auto bad=legs;bad.pop_back();if(!check(!Fit(bad).valid))return test;}
 {auto bad=legs;bad[0].to=-2;if(!check(!Fit(bad).valid))return test;}
 {auto bad=legs;bad[0].move.s.resize(25);if(!check(!Fit(bad).valid))return test;}
 {auto bad=legs;bad[0].move.s[20].ms+=60;if(!check(!Fit(bad).valid))return test;}
 {auto bad=legs;for(auto& x:bad[0].move.s)for(int i=0;i<3;++i)x.raw[i]=-x.raw[i];if(!check(!Fit(bad).valid))return test;}
 {auto bad=legs;for(auto& x:bad[0].move.s)x.raw[2]+=900;if(!check(!Fit(bad).valid))return test;}
 {auto bad=legs;for(auto& x:bad[0].after.s)x.raw[3]+=4096;if(!check(!Fit(bad).valid))return test;}
 {auto bad=legs;for(auto& x:bad[0].move.s)x.raw[0]*=2;if(!check(!Fit(bad).valid))return test;}
 {auto bad=legs;for(auto& x:bad[0].move.s)x.raw=bad[0].before.s.front().raw;if(!check(!Fit(bad).valid))return test;}
 {auto bad=legs;bad[0].before.s[5].raw[3]+=1000;if(!check(!Fit(bad).valid))return test;}
 {auto bad=legs;for(auto& leg:bad){auto axis=cross(basis(leg.to),basis(leg.from));int a=axis[0]?0:axis[1]?1:2;for(auto& x:leg.move.s)x.raw[a]=axis[a]>0?30000:-30000;}if(!check(!Fit(bad).valid))return test;}
 {auto bad=legs;for(auto& x:bad[0].move.s){x.raw[0]=500;x.raw[1]=0;x.raw[2]=0;}if(!check(!Fit(bad).valid))return test;}
 {auto bad=legs;bad[0].move.s[10].raw[5]=32767;if(!check(!Fit(bad).valid))return test;}
 {auto bad=legs;for(auto& l:bad)for(size_t i=20;i<80;++i)l.move.s[i].raw[3]=15000;if(!check(!Fit(bad).valid))return test;}
 {auto bad=legs;for(auto& l:bad)for(auto b:{&l.before,&l.after})for(size_t i=0;i<b->s.size();++i)for(int j=0;j<3;++j)b->s[i].raw[j]+=(i%2?114:-114);if(!check(!Fit(bad).valid))return test;}
 {Block b;b.windowStart=1000;b.windowEnd=2300;for(int i=0;i<30;++i)b.Add({1000+i*44.0,12,{1,2,3,4,5,6},0,0,0});if(!check(b.Continuous(30,700)&&!b.StaticProtocol()))return test;}
 {Block b;b.windowStart=1000;b.windowEnd=2300;for(int i=0;i<40;++i)b.Add({1000+i*32.0,12,{1,2,3,4,5,6},0,0,0});if(!check(b.StaticProtocol()))return test;}
 for(int p=0;p<3;++p){auto b=SyntheticPedal(p);if(!check(Pedal(b,p).valid))return test;}
 {auto b=SyntheticPedal(0);b.s[50].rt=20;if(!check(!Pedal(b,0).valid))return test;}
 {auto b=SyntheticPedal(1);for(auto& s:b.s)s.rt=s.rt>100?255:0;if(!check(!Pedal(b,1).valid))return test;}
 {auto b=SyntheticPedal(2);for(auto& s:b.s)if(s.lt>220)s.rt=0;if(!check(!Pedal(b,2).valid))return test;}
 {auto b=SyntheticPedal(2);b.s.back().lt=255;if(!check(!Pedal(b,2).valid))return test;}
 {auto b=SyntheticPedal(2);b.s.front().rt=255;if(!check(!Pedal(b,2).valid))return test;}
 {auto b=SyntheticPedal(2);b.s[30].ms+=80;if(!check(!Pedal(b,2).valid))return test;}
 {auto b=SyntheticPedal(2);for(size_t i=0;i<b.s.size();++i)if(i%4!=0&&b.s[i].lt>=220)b.s[i].lt=190;if(!check(!Pedal(b,2).valid))return test;}
 if(total)*total=test;
 return 0;
}
}
#endif
