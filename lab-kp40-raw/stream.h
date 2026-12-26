#ifndef KP40_STREAM_H
#define KP40_STREAM_H
#include <algorithm>
#include <array>
#include <cmath>
#include <cstdint>
#include <limits>
#include <vector>
namespace kp40_v5 {
using Vec=std::array<double,3>;
using Raw=std::array<int,6>;
constexpr unsigned MaxRequests=2360, MaxSessionMs=120000, MinPeriodMs=25;
constexpr double MaxGapMs=55.0, StopGapMs=250.0;
constexpr unsigned StillMs=1300, MoveMs=2300;
constexpr double pi=3.14159265358979323846;
inline Vec add(Vec a,Vec b){for(int i=0;i<3;++i)a[i]+=b[i];return a;}
inline Vec sub(Vec a,Vec b){for(int i=0;i<3;++i)a[i]-=b[i];return a;}
inline Vec mul(Vec a,double k){for(auto& x:a)x*=k;return a;}
inline double dot(Vec a,Vec b){double s=0;for(int i=0;i<3;++i)s+=a[i]*b[i];return s;}
inline Vec cross(Vec a,Vec b){return {a[1]*b[2]-a[2]*b[1],a[2]*b[0]-a[0]*b[2],a[0]*b[1]-a[1]*b[0]};}
inline double norm(Vec a){return std::sqrt(dot(a,a));}
inline Vec unit(Vec a){double n=norm(a);return n>1e-12?mul(a,1/n):Vec{};}
inline Vec basis(int signedAxis){Vec v{};if(signedAxis&&std::abs(signedAxis)<=3)v[std::abs(signedAxis)-1]=signedAxis>0?1.0:-1.0;return v;}
inline Vec acc(const Raw& a){return {(double)a[3],(double)a[4],(double)a[5]};}
inline Vec gyro(const Raw& a){return {(double)a[0],(double)a[1],(double)a[2]};}
struct QueryCost{double overshoot{},scan{},slots{},retire{},writeInterval{-1},writeCompletion{},sinceLastWriteComplete{-1};};
struct Sample {double ms{},responseMs{};Raw raw{};int lt{},rt{};uint32_t packet{};QueryCost timing{};int lx{};};
struct Block{
 std::vector<Sample> s;
 double windowStart{-1},windowEnd{-1},cueDelayMs{};bool windowCompleted{};
 double frontDelay{-1},tailAge{-1};unsigned crossingSamples{},warmupSamples{};
 Vec warmupG{},warmupA{};bool guideChecked{},guideStable{};unsigned extraAllowedMs{};
 bool Add(Sample sample){if(!std::isfinite(sample.ms)||!std::isfinite(sample.responseMs)||sample.responseMs<0||sample.lt<0||sample.lt>255||sample.rt<0||sample.rt>255||(!s.empty()&&sample.ms<=s.back().ms))return false;s.push_back(sample);return true;}
 double Coverage()const{return s.size()>=2?s.back().ms-s.front().ms:0;}
 std::vector<double> Gaps()const{std::vector<double> g;for(size_t i=1;i<s.size();++i)g.push_back(s[i].ms-s[i-1].ms);return g;}
 double MaxGap()const{auto g=Gaps();return g.empty()?0:*std::max_element(g.begin(),g.end());}
 bool Continuous(size_t count,double cover)const{return s.size()>=count&&Coverage()>=cover&&MaxGap()<=MaxGapMs;}
 double Percentile(double q,bool latency=false)const{std::vector<double> a;if(latency){for(const auto& x:s)a.push_back(x.responseMs);}else a=Gaps();if(a.empty())return 0;std::sort(a.begin(),a.end());return a[(size_t)std::floor(q*(a.size()-1))];}
 Vec Mean(bool gy)const{Vec v{};for(auto& x:s)v=add(v,gy?gyro(x.raw):acc(x.raw));return s.empty()?v:mul(v,1.0/s.size());}
 Vec Span(bool gy)const{if(s.empty())return {};Vec lo=gy?gyro(s.front().raw):acc(s.front().raw),hi=lo;for(auto& x:s){auto a=gy?gyro(x.raw):acc(x.raw);for(int j=0;j<3;++j){lo[j]=std::min(lo[j],a[j]);hi[j]=std::max(hi[j],a[j]);}}return sub(hi,lo);}
 unsigned Changes()const{unsigned k=0;for(size_t i=1;i<s.size();++i)if(s[i].raw!=s[i-1].raw)++k;return k;}
 unsigned GyroChanges()const{unsigned k=0;for(size_t i=1;i<s.size();++i)if(gyro(s[i].raw)!=gyro(s[i-1].raw))++k;return k;}
 unsigned CountWindow(double start,double end)const{unsigned k=0;for(auto& x:s)if(x.ms>=start&&x.ms<end)++k;return k;}
 unsigned MinWindowCount(double length)const{
   if(windowStart<0||windowEnd-windowStart<length||!std::isfinite(windowStart)||!std::isfinite(windowEnd))return 0;
   const double last=windowEnd-length;unsigned m=std::min(CountWindow(windowStart,windowStart+length),CountWindow(last,last+length));
   for(auto& x:s){double start=x.ms+0.00001;if(start>=windowStart&&start<=last)m=std::min(m,CountWindow(start,start+length));}
   return m;
 }
 unsigned TailIntervals(double length)const{if(windowStart<0||windowEnd-windowStart<length)return 0;auto n=CountWindow(windowEnd-length,windowEnd);return n?n-1:0;}
 bool StaticProtocol()const{return Continuous(30,700)&&MinWindowCount(1250)>=30&&TailIntervals(450)>=8;}

 unsigned PacketChanges()const{unsigned k=0;for(size_t i=1;i<s.size();++i)if(s[i].packet!=s[i-1].packet)++k;return k;}
};
enum class IdleObservation{None,Empty,Ordinary,Unsafe};
struct QuietGate{
 IdleObservation last{IdleObservation::None};bool stopped{};
 void Observe(IdleObservation event){last=event;if(event==IdleObservation::Unsafe)stopped=true;}
 bool Ready(double current,double earliest)const{return !stopped&&last==IdleObservation::Empty&&current>=earliest;}
};
struct Budget{
 unsigned attempts{},writes{},replies{};double first{-1},lastStart{-1};bool inflight{},stopped{};int mode{};
 bool Permit(double now,bool authorized,bool gate)const{
  return authorized&&gate&&!stopped&&!inflight&&attempts<MaxRequests&&std::isfinite(now)&&now>=0&&
   (first<0||(now>=first&&now-first<MaxSessionMs))&&(lastStart<0||now-lastStart>=MinPeriodMs);
 }
 bool Begin(double now,bool authorized,bool gate){if(!Permit(now,authorized,gate)){stopped=true;return false;}if(first<0)first=now;lastStart=now;++attempts;inflight=true;return true;}
 bool Wrote(){if(stopped||!inflight||writes+1!=attempts){stopped=true;return false;}++writes;return true;}
 bool Reply(int m,double now){if(stopped||!inflight||m<1||m>4||(mode&&m!=mode)||writes!=attempts||replies+1!=writes||!std::isfinite(now)||now<lastStart||now-lastStart>=150||now-first>=MaxSessionMs){stopped=true;return false;}mode=m;++replies;inflight=false;return true;}
 void Stop(){stopped=true;}
};
struct RampSpec{unsigned period, count, responseMax;};
constexpr std::array<RampSpec,5> Ramps={{{2500,3,150},{250,6,150},{100,8,90},{50,12,50},{25,50,55}}};
inline bool RampPassed(const Block& b,RampSpec r){
 if(b.s.size()!=r.count||b.s.empty())return false;
 for(auto& x:b.s)if(x.responseMs>r.responseMax)return false;
 if(r.period==25)return b.Continuous(30,700)&&b.Coverage()<=1950;
 return b.Coverage()>=(r.count-1)*r.period-150&&b.MaxGap()<=r.period+150;
}
struct Leg{int from{},to{};Block before,move,after;};
constexpr std::array<int,9> PoseOrder={3,2,1,3,-2,1,-3,-1,3};
struct Map {
 std::array<int,3> rawAxis{};std::array<int,3> sign{};Vec bias{},scale{};bool valid{};
 Vec Transform(Vec raw,bool gravity)const{Vec a{};for(int j=0;j<3;++j){int i=rawAxis[j];a[j]=sign[j]*(gravity?(raw[i]-bias[i])/scale[i]:raw[i]);}return a;}
 int Det()const{int inv=0;for(int i=0;i<3;++i)for(int j=i+1;j<3;++j)if(rawAxis[i]>rawAxis[j])++inv;return (inv%2?-1:1)*sign[0]*sign[1]*sign[2];}
};
struct Calibration {
 Map map{};double countsPerDps{},maxScaleError{},maxGravityResidual{},maxAngleDifference{},maxLeaveOneAngleDifference{};Vec gyroBias{};
 std::array<double,8> angleDeg{},gain{},axisConsistency{},gyroLeak{},physicalDeg{};
 bool valid{};const char* why{"insufficient"};
};
inline bool LegTiming(const Leg& l){
 if(!l.before.StaticProtocol()||!l.move.Continuous(30,700)||!l.after.StaticProtocol())return false;
 return l.move.s.front().ms-l.before.s.back().ms>0&&l.move.s.front().ms-l.before.s.back().ms<=MaxGapMs&&
  l.after.s.front().ms-l.move.s.back().ms>0&&l.after.s.front().ms-l.move.s.back().ms<=MaxGapMs;
}
inline Calibration Fit(const std::vector<Leg>& legs){
 Calibration out;if(legs.size()!=8)return out;
 std::array<Vec,6> sum{};std::array<unsigned,6> n{};
 auto accumulate=[&](int pose,const Block& b){int j=(std::abs(pose)-1)*2+(pose<0);sum[j]=add(sum[j],b.Mean(false));++n[j];};
 for(size_t k=0;k<legs.size();++k){auto& l=legs[k];if(l.from!=PoseOrder[k]||l.to!=PoseOrder[k+1]||!LegTiming(l)){out.why="pose_or_timing";return out;}
  for(auto block:{&l.before,&l.move,&l.after})for(auto& sample:block->s)for(int j=0;j<6;++j){int x=sample.raw[j];if((j<3&&std::abs(x)>=30000)||(j>=3&&(x<=-32768||x>=32767))){out.why="signed16_or_firmware_gyro_saturation";return out;}}
  accumulate(l.from,l.before);accumulate(l.to,l.after);}
 for(int i=0;i<6;++i){if(!n[i])return out;sum[i]=mul(sum[i],1.0/n[i]);}
 std::array<Vec,3> d{};Vec center{};
 for(int i=0;i<3;++i){d[i]=mul(sub(sum[i*2],sum[i*2+1]),.5);center=add(center,mul(add(sum[i*2],sum[i*2+1]),1.0/6));}
 out.map.bias=center;
 std::array<bool,3> used{};double minScale=1e9,maxScale=0;
 for(int j=0;j<3;++j){
  int axis=0;for(int i=1;i<3;++i)if(std::abs(d[j][i])>std::abs(d[j][axis]))axis=i;
  double s=std::abs(d[j][axis]);
  if(used[axis]||s<500||s>30000){out.why="gravity_dominant_axis";return out;}
  for(int i=0;i<3;++i)if(i!=axis&&std::abs(d[j][i])>s*.35){out.why="gravity_cross_axis";return out;}
  used[axis]=true;out.map.rawAxis[j]=axis;out.map.sign[j]=d[j][axis]>0?1:-1;out.map.scale[axis]=s;
  minScale=std::min(minScale,s);maxScale=std::max(maxScale,s);
 }
 if(maxScale/minScale>1.35||out.map.Det()!=1){out.why="gravity_scale_or_reflection";return out;}
 out.map.valid=true;
 for(int j=0;j<6;++j){Vec observed=out.map.Transform(sum[j],true),target=basis((j%2?-1:1)*(j/2+1));double residual=norm(sub(observed,target));out.maxGravityResidual=std::max(out.maxGravityResidual,residual);}
 for(size_t k=0;k<legs.size();++k){const auto& l=legs[k];for(auto b:{&l.before,&l.after}){
  Vec span= b->Span(false);for(int i=0;i<3;++i)if(span[i]>out.map.scale[i]*.12){out.why="gravity_not_still";return out;}
  double r=norm(sub(out.map.Transform(b->Mean(false),true),basis(b==&l.before?l.from:l.to)));
  out.maxGravityResidual=std::max(out.maxGravityResidual,r);
 }}
 if(out.maxGravityResidual>.38){out.why="gravity_pose_residual";return out;}
 std::vector<double> gains;
 for(size_t k=0;k<legs.size();++k){
  const auto& l=legs[k];auto axis=cross(basis(l.to),basis(l.from));
  Vec a=out.map.Transform(l.before.Mean(false),true),b=out.map.Transform(l.after.Mean(false),true);
  if(norm(a)<.70||norm(a)>1.30||norm(b)<.70||norm(b)>1.30||std::abs(dot(unit(a),axis))>.25||std::abs(dot(unit(b),axis))>.25){out.why="gravity_projection_plane";return out;}
  a=unit(sub(a,mul(axis,dot(a,axis))));b=unit(sub(b,mul(axis,dot(b,axis))));
  double angle=-std::atan2(dot(axis,cross(a,b)),dot(a,b))*180/pi;
  double referenceGravity=norm(out.map.Transform(l.before.Mean(false),true));
  double initialComponent=dot(axis,unit(out.map.Transform(l.before.Mean(false),true)));
  for(const auto& sample:l.move.s){
   auto observed=out.map.Transform(acc(sample.raw),true);double n=norm(observed);
   if(n<.78*referenceGravity||n>1.22*referenceGravity||std::abs(dot(axis,unit(observed))-initialComponent)>.17){out.why="dynamic_gravity_or_plane";return out;}
  }
  if(angle<55||angle>125){out.why="gravity_angle";return out;}
  auto ga=l.before.Mean(true),gb=l.after.Mean(true),bias=mul(add(ga,gb),.5);out.gyroBias=add(out.gyroBias,mul(bias,1.0/legs.size()));
  Vec integral{},absolute{};const Sample* prev=nullptr;
  // Include both boundary still blocks; gaps are real host-monotonic intervals,
  // not interpolation to fake independent sensor frames.
  for(auto block:{&l.before,&l.move,&l.after})for(const auto& sample:block->s){
   if(prev){double dt=(sample.ms-prev->ms)/1000;if(dt<=0||dt>.05500001){out.why="gyro_gap";return out;}
    auto aa=out.map.Transform(sub(gyro(prev->raw),bias),false),bb=out.map.Transform(sub(gyro(sample.raw),bias),false);
    integral=add(integral,mul(add(aa,bb),dt*.5));for(int j=0;j<3;++j)absolute[j]+=(std::abs(aa[j])+std::abs(bb[j]))*dt*.5;
   }prev=&sample;
  }
  double projected=dot(axis,integral),mag=norm(integral);int axisIndex=axis[0]?0:axis[1]?1:2;
  double leak=0;for(int j=0;j<3;++j)if(j!=axisIndex)leak+=absolute[j];
  if(projected<=10||mag<=0||projected/mag<.90||absolute[axisIndex]<1||leak/absolute[axisIndex]>.40||projected/absolute[axisIndex]<.65||l.move.Changes()<12||l.move.GyroChanges()<6){out.why="gyro_axis_or_direction";return out;}
  double gain=projected/angle;
  if(!std::isfinite(gain)||gain<.1||gain>3000){out.why="gyro_gain_range";return out;}
  // Stationary noise / drift compared to measured candidate scale.
  for(auto block:{&l.before,&l.after})for(double x:block->Span(true))if(x/gain>16){out.why="gyro_not_still";return out;}
  if(norm(sub(ga,gb))/gain>8){out.why="gyro_bias_shift";return out;}
  out.angleDeg[k]=angle;out.gain[k]=gain;out.axisConsistency[k]=projected/mag;out.gyroLeak[k]=leak/absolute[axisIndex];gains.push_back(gain);
 }
 std::sort(gains.begin(),gains.end());out.countsPerDps=(gains[3]+gains[4])*.5;
 for(size_t k=0;k<legs.size();++k){
  out.maxScaleError=std::max(out.maxScaleError,std::abs(out.gain[k]/out.countsPerDps-1));
  out.physicalDeg[k]=out.angleDeg[k]*out.gain[k]/out.countsPerDps;
  out.maxAngleDifference=std::max(out.maxAngleDifference,std::abs(out.physicalDeg[k]-out.angleDeg[k]));
 }
 for(size_t k=0;k<legs.size();++k){
   std::vector<double> other;for(size_t h=0;h<legs.size();++h)if(h!=k)other.push_back(out.gain[h]);
   std::sort(other.begin(),other.end());double estimate=other[other.size()/2];
   out.maxLeaveOneAngleDifference=std::max(out.maxLeaveOneAngleDifference,std::abs(out.angleDeg[k]*out.gain[k]/estimate-out.angleDeg[k]));
 }
 if(out.maxScaleError>.20||out.maxAngleDifference>18||out.maxLeaveOneAngleDifference>20){out.why="gyro_scale_inconsistent";return out;}
 for(auto& leg:legs)for(auto block:{&leg.before,&leg.after}){
   auto gm=mul(out.map.Transform(block->Mean(true),false),1/out.countsPerDps);
   auto am=out.map.Transform(block->Mean(false),true);
   if(norm(gm)>100.0/14){out.why="still_gyro_mean_old_threshold";return out;}
   for(auto& sample:block->s){
     auto g=mul(out.map.Transform(gyro(sample.raw),false),1/out.countsPerDps),a=out.map.Transform(acc(sample.raw),true);
     if(norm(sub(g,gm))>120.0/14||norm(sub(a,am))>.10*norm(am)){out.why="still_vector_old_threshold";return out;}
   }
 }
 out.valid=true;out.why="OK_candidate_only";return out;
}
// Independent comparison with P2W legacy calibration thresholds (WheelMath.cs).
// Candidate gravity normalized in g; angular velocities in deg/s. This is an
// extra equivalent-unit diagnostic comparison, not execution of the C# engine
// or a proof of physical sensor precision / vJoy / actual game.
struct OldCheck {unsigned staticBlocks{},staticPassed{},zLegs{},zPassed{};bool valid{};};
inline Vec CandidateAccel(const Sample& s,const Calibration& c){return c.map.Transform(acc(s.raw),true);}
inline Vec CandidateGyro(const Sample& s,const Calibration& c){return mul(c.map.Transform(gyro(s.raw),false),1/c.countsPerDps);}
inline Vec Project(Vec v,Vec axis){return sub(v,mul(axis,dot(v,axis)));}
inline double PhaseDeg(Vec first,Vec now,Vec axis){return std::atan2(dot(axis,cross(first,now)),dot(first,now))*180/pi;}
inline double WrapDeg(double d){return d-360*std::floor((d+180)/360);}
inline bool OldStill(const Block& b,const Calibration& c){
 if(!c.valid||!b.StaticProtocol())return false;
 Vec ga{},aa{};for(auto& s:b.s){ga=add(ga,CandidateGyro(s,c));aa=add(aa,CandidateAccel(s,c));}
 ga=mul(ga,1.0/b.s.size());aa=mul(aa,1.0/b.s.size());double one=norm(aa);
 if(one<100.0/7600||norm(ga)>100.0/14)return false;
 for(auto& s:b.s)if(norm(sub(CandidateGyro(s,c),ga))>120.0/14||norm(sub(CandidateAccel(s,c),aa))>.10*one)return false;
 return true;
}
inline bool OldShort(const Leg& l,const Calibration& c){
 if(!OldStill(l.before,c))return false;
 Vec bias{},start{};for(auto& s:l.before.s){bias=add(bias,CandidateGyro(s,c));start=add(start,CandidateAccel(s,c));}
 bias=mul(bias,1.0/l.before.s.size());start=mul(start,1.0/l.before.s.size());
 const double one=norm(start);if(one<=0)return false;
 std::vector<Sample> t=l.move.s;t.insert(t.end(),l.after.s.begin(),l.after.s.end());
 if(t.size()<30)return false;
 size_t last=t.size()-1,finishAt=last;
 while(finishAt>0&&t[last].ms-t[finishAt].ms<450)--finishAt;
 if(last-finishAt<8||finishAt==0)return false;
 Vec finish{};for(size_t i=finishAt;i<=last;++i){
   if(norm(sub(CandidateGyro(t[i],c),bias))>85.0/14||norm(sub(CandidateAccel(t[i],c),CandidateAccel(t[last],c)))>.05*one)return false;
   finish=add(finish,CandidateAccel(t[i],c));
 }
 finish=mul(finish,1.0/(last-finishAt+1));Vec begin=unit(start),end=unit(finish);
 if(dot(begin,end)>std::cos(32*pi/180))return false;
 Vec normal=cross(end,begin),integrated{},prior=begin;double magnitude=0,gaps=0;
 for(size_t i=0;i<=finishAt;++i){
   auto acc=CandidateAccel(t[i],c);double len=norm(acc);if(len<.78*one||len>1.22*one)return false;
   auto next=unit(acc);normal=add(normal,cross(prior,next));prior=next;
   if(!i)continue;
   double dt=(t[i].ms-t[i-1].ms)/1000;if(dt<=0||dt>=.25)return false;if(dt>.055)gaps+=dt;
   auto step=mul(sub(add(CandidateGyro(t[i-1],c),CandidateGyro(t[i],c)),mul(bias,2)),dt*.5);
   integrated=add(integrated,step);magnitude+=norm(step);
 }
 normal=add(normal,cross(prior,end));
 if(gaps>.25||norm(normal)<.015||norm(integrated)<75.0/14||norm(integrated)<magnitude*.80)return false;
 auto axis=unit(normal),first=Project(start,axis),final=Project(finish,axis);double angle=PhaseDeg(first,final,axis);
 if(norm(first)<.70*one||norm(final)<.70*one||angle<32||angle>110)return false;
 double initial=dot(axis,begin),previous=0,reversed=0;
 for(size_t i=0;i<=finishAt;++i){auto sample=CandidateAccel(t[i],c);if(std::abs(dot(axis,unit(sample))-initial)>.17)return false;
   double phase=PhaseDeg(first,Project(sample,axis),axis);reversed+=std::max(0.0,-WrapDeg(phase-previous));previous=phase;}
 return reversed<=std::max(11.0,angle*.25);
}
inline OldCheck CheckOld(const std::vector<Leg>& legs,const Calibration& c){
 OldCheck o;if(!c.valid)return o;
 for(auto& l:legs){for(auto block:{&l.before,&l.after}){++o.staticBlocks;if(OldStill(*block,c))++o.staticPassed;}
  if(std::abs(cross(basis(l.to),basis(l.from))[2])>.5){++o.zLegs;if(OldShort(l,c))++o.zPassed;}}
 o.valid=o.staticBlocks==16&&o.staticPassed==16&&o.zLegs==2&&o.zPassed==2;return o;
}
struct PedalResult{bool valid{},overlapQualified{};int ltMin{255},rtMin{255},ltMax{},rtMax{},ltMiddle{},rtMiddle{},overlap{},overlapLongest{},maxRelease{},initialRelease{},changes{};double overlapLongestMs{};};
inline PedalResult Pedal(const Block& block,int phase){
 PedalResult p;if(block.s.empty()||phase<0||phase>2)return p;
 std::array<bool,256> l{},r{};unsigned streak=0;double first=-1;for(const auto& s:block.s){
  p.ltMin=std::min(p.ltMin,s.lt);p.rtMin=std::min(p.rtMin,s.rt);p.ltMax=std::max(p.ltMax,s.lt);p.rtMax=std::max(p.rtMax,s.rt);
  if(s.lt>=16&&s.lt<=239)l[s.lt]=true;
  if(s.rt>=16&&s.rt<=239)r[s.rt]=true;
  if(s.lt>=220&&s.rt>=220){++p.overlap;if(!streak)first=s.ms;++streak;p.overlapLongest=std::max(p.overlapLongest,(int)streak);p.overlapLongestMs=std::max(p.overlapLongestMs,s.ms-first);if(streak>=4&&s.ms-first>=75)p.overlapQualified=true;}else{streak=0;first=-1;}
  if(s.ms-block.s.front().ms<=200)p.initialRelease=std::max({p.initialRelease,s.lt,s.rt});
  if(block.s.back().ms-s.ms<=300)p.maxRelease=std::max({p.maxRelease,s.lt,s.rt});
 }
 for(bool x:l)p.ltMiddle+=x;
 for(bool x:r)p.rtMiddle+=x;
 p.changes=(int)block.Changes();
 if(!block.Continuous(90,2800)||p.maxRelease>3||p.initialRelease>3)return p;
 if(phase==0)p.valid=p.ltMax>=220&&p.ltMiddle>=3&&p.rtMax<=3;
 if(phase==1)p.valid=p.rtMax>=220&&p.rtMiddle>=3&&p.ltMax<=3;
 if(phase==2)p.valid=p.ltMax>=220&&p.rtMax>=220&&p.overlapQualified&&p.ltMiddle>=3&&p.rtMiddle>=3&&p.changes>=12;
 return p;
}
}
#endif
