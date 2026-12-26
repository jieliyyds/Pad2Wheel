#ifndef KP40_CAPTURE_FLOW_H
#define KP40_CAPTURE_FLOW_H
// Pure host-time and candidate-physics helpers. No HID interface or device I/O.
#include "stream.h"
namespace kp40_v7 {
using namespace kp40_v5;
enum class WindowIssue {None, Clock, Empty, Front, Tail, NotEnded, Count, Coverage, Gap};
inline const char* WindowReason(WindowIssue w){
 switch(w){case WindowIssue::None:return "OK";case WindowIssue::Clock:return "clock";
 case WindowIssue::Empty:return "empty";case WindowIssue::Front:return "front_edge";
 case WindowIssue::Tail:return "last_age";case WindowIssue::NotEnded:return "not_ended";
 case WindowIssue::Count:return "count";case WindowIssue::Coverage:return "coverage";
 case WindowIssue::Gap:return "inner_gap";}return "unknown";
}
inline bool Settlement(double reply,double activeBegin){return reply<activeBegin;}
inline WindowIssue CheckWindow(const Block& b,double begin,double end,double observed,unsigned count,double coverage){
 if(!std::isfinite(begin)||!std::isfinite(end)||!std::isfinite(observed)||begin<0||end<=begin)return WindowIssue::Clock;
 if(b.s.empty())return WindowIssue::Empty;
 if(!std::isfinite(b.s.front().ms)||!std::isfinite(b.s.back().ms)||b.s.front().ms<begin||b.s.back().ms>observed)return WindowIssue::Clock;
 if(b.s.front().ms-begin>MaxGapMs)return WindowIssue::Front;
 if(observed-b.s.back().ms>MaxGapMs)return WindowIssue::Tail;
 if(observed<end)return WindowIssue::NotEnded;
 if(b.s.size()<count)return WindowIssue::Count;
 if(b.Coverage()<coverage)return WindowIssue::Coverage;
 if(b.MaxGap()>MaxGapMs)return WindowIssue::Gap;
 for(size_t i=1;i<b.s.size();++i)if(!std::isfinite(b.s[i].ms)||b.s[i].ms<=b.s[i-1].ms)return WindowIssue::Clock;
 return WindowIssue::None;
}
struct QuietReference{
 double gyroLimit{},accLimit{};
 bool ready{};
 void Establish(const Block& ramp){
   auto g=ramp.Span(true),a=ramp.Span(false);
   // Relative rough raw-count guide only. A fresh session's flat quiet ramp
   // sets noise scale. Floors are quantization tolerance, not physical units.
   gyroLimit=std::max(16.,8*std::max({g[0],g[1],g[2]}));
   accLimit=std::max(64.,8*std::max({a[0],a[1],a[2]}));
   ready=ramp.s.size()==50&&std::isfinite(gyroLimit)&&std::isfinite(accLimit);
 }
 bool Stable(const Block& b)const{
   if(!ready||!b.StaticProtocol())return false;
   for(double x:b.Span(true))if(x>gyroLimit)return false;
   for(double x:b.Span(false))if(x>accLimit)return false;
   return true;
 }
};
// Choose newest full *time* window, never lowest-noise historical slice.
// All values keep their actual host response timestamps. Caller retains
// earlier settlement samples in the preceding motion or logs warmup aggregate.
inline Block LatestStillWindow(const Block& received,double activeBegin,double now){
 Block b;b.windowStart=activeBegin;b.windowEnd=activeBegin+StillMs;
 if(!std::isfinite(now)||now<b.windowEnd)return b;
 for(const auto& s:received.s){
   if(s.ms>=activeBegin&&s.ms<=now-StillMs){b.windowStart=s.ms;b.windowEnd=s.ms+StillMs;}
 }
 for(const auto& s:received.s)if(s.ms>=b.windowStart){if(!b.Add(s)){b.s.clear();return b;}}
 b.windowCompleted=CheckWindow(b,b.windowStart,b.windowEnd,now,30,700)==WindowIssue::None&&b.StaticProtocol();
 return b;
}
inline unsigned MaxCount(unsigned duration){return (duration+MinPeriodMs-1)/MinPeriodMs+1;}
struct Allowance{unsigned baseCount{},maxCount{},extraMs{};bool valid{};};
struct Plan{
 // Max standard capture counts and nominal times, after the unchanged 79
 // ramp attempts. Original theoretical total requests were 2350, not 1745.
 unsigned remainingRequests{8*(53+93+61)+2*(27+113+49)+(27+161+49)};
 unsigned remainingMs{8*(1300+2300+1500)+2*(650+2800+1200)+(650+4000+1200)};
 unsigned prepRemaining{11};
 bool Prepare(){if(!prepRemaining)return false;--prepRemaining;return true;}
 Allowance Take(unsigned duration,unsigned extraWanted,unsigned attempted,uint64_t wallElapsed){
   unsigned base=MaxCount(duration);
   if(remainingRequests<base||remainingMs<duration||attempted>MaxRequests||remainingRequests>MaxRequests-attempted||wallElapsed>=MaxSessionMs)return {};
   // Reserve all not-yet-executed standard windows at their actual theoretical
   // maxima. Wall reserve includes standard durations, future 1.5s prep,
   // 0.5s per remaining phase guard margin, fixed end quiet windows and 1s margin.
   unsigned surplus=attempted+remainingRequests<MaxRequests?MaxRequests-attempted-remainingRequests:0;
   uint64_t wallReserve=(uint64_t)remainingMs+2000u*prepRemaining+3500;
   uint64_t wallRoom=wallElapsed+wallReserve<MaxSessionMs?MaxSessionMs-wallElapsed-wallReserve:0;
   unsigned extra=(unsigned)std::min<uint64_t>(std::min<unsigned>(extraWanted,surplus*MinPeriodMs),wallRoom);
   // Extra duration cannot spend more requests than unused reserve.
   unsigned extraCount=std::min(surplus,(extra+MinPeriodMs-1)/MinPeriodMs);
   remainingRequests-=base;remainingMs-=duration;
   return {base,base+extraCount,extra,true};
 }
};
struct CandidateWheel{
 bool valid{},shown{};const char* why{"not_armed"};double angle{},physical{},integrated{},lastMs{},lastZ{},maxAgreement{};
 Vec gravity{},previous{},bias{};double referenceG{},initialZ{},minimumAngle{},maximumAngle{};bool returnedAfterBoth{};
 unsigned updates{};
 bool Invalidate(const char* reason){valid=false;why=reason;return false;}
 bool Arm(const Calibration& c,const OldCheck& old,const Block& center,bool priorPedals){
   if(!c.valid||!c.map.valid||!old.valid||old.staticPassed!=16||old.zPassed!=2||!priorPedals||
      !std::isfinite(c.countsPerDps)||c.countsPerDps<=0)return Invalidate("physical_or_prior_pedals_unverified");
   std::array<bool,3> seen{};
   for(int j=0;j<3;++j){
     int x=c.map.rawAxis[j];if(x<0||x>=3||seen[x]||(c.map.sign[j]!=1&&c.map.sign[j]!=-1)||
         !std::isfinite(c.map.scale[j])||c.map.scale[j]<=0||!std::isfinite(c.map.bias[j])||!std::isfinite(c.gyroBias[j]))
         return Invalidate("invalid_scale");
     seen[x]=true;
   }
   if(c.map.Det()!=1)return Invalidate("invalid_reflection");
   if(!center.StaticProtocol()||!center.windowCompleted||!OldStill(center,c))return Invalidate("center_not_still");
   for(const auto& s:center.s)if(s.lt>3||s.rt>3)return Invalidate("center_trigger_pressed");
   bias=center.Mean(true);
   if(norm(sub(bias,c.gyroBias))/c.countsPerDps>8)return Invalidate("center_bias");
   gravity=c.map.Transform(center.Mean(false),true);
   referenceG=norm(gravity);initialZ=referenceG>0?gravity[2]/referenceG:10;
   Vec projection=Project(gravity,basis(3));
   if(referenceG<.78||referenceG>1.22||norm(projection)<.75*referenceG||std::abs(initialZ)>.25||norm(sub(gravity,basis(2)))>.38)
       return Invalidate("center_not_upright");
   previous=unit(Project(CandidateAccel(center.s.back(),c),basis(3)));
   lastMs=center.s.back().ms;lastZ=c.map.Transform(sub(gyro(center.s.back().raw),bias),false)[2]/c.countsPerDps;
   if(!std::isfinite(lastMs)||!std::isfinite(lastZ)||norm(previous)<.99)return Invalidate("center_invalid");
   physical=integrated=angle=minimumAngle=maximumAngle=0;returnedAfterBoth=false;valid=true;why="candidate_only";return true;
 }
 bool Update(const Sample& sample,const Calibration& c){
   if(!valid)return false;
   for(int j=0;j<3;++j)if((sample.raw[j]<=-30000||sample.raw[j]>=30000)||sample.raw[j+3]<=-32768||sample.raw[j+3]>=32767)
       return Invalidate("signed16_or_gyro_saturation");
   if(!std::isfinite(sample.responseMs)||sample.responseMs<0||sample.responseMs>55)return Invalidate("stream_reply");
   double deltaMs=sample.ms-lastMs;
   if(!std::isfinite(deltaMs)||deltaMs<=0||deltaMs>MaxGapMs)return Invalidate("stream_gap");
   Vec a=CandidateAccel(sample,c),g=mul(c.map.Transform(sub(gyro(sample.raw),bias),false),1/c.countsPerDps);
   double len=norm(a),rate=norm(g);
   for(double x:a)if(!std::isfinite(x)||std::abs(x*9.80665)>200)return Invalidate("acc_range");
   for(double x:g)if(!std::isfinite(x)||std::abs(x)>4000)return Invalidate("gyro_range");
   Vec projection=Project(a,basis(3));
   if(!std::isfinite(len)||!std::isfinite(rate)||rate>4000||len*9.80665>200||len<.78*referenceG||len>1.22*referenceG||
      norm(projection)<.70*referenceG||std::abs(a[2]/len-initialZ)>.17)return Invalidate("outside_steering_plane");
   Vec next=unit(projection);
   double increment=-PhaseDeg(previous,next,basis(3));
   // Gravity rotates opposite the physical orientation; the independent
   // gyro integral must agree. Right turn as seen by the player is -Z.
   integrated+=(lastZ+g[2])*.5*deltaMs/1000.;
   physical+=increment;
   const double mismatch=std::abs(physical-integrated);
   maxAgreement=std::max(maxAgreement,mismatch);
   if(!std::isfinite(physical)||!std::isfinite(integrated)||std::abs(physical)>110||
      mismatch>std::max(11.,std::abs(physical)*.20))return Invalidate("gravity_gyro_disagreement_or_range");
   angle=-physical;lastMs=sample.ms;lastZ=g[2];previous=next;
   minimumAngle=std::min(minimumAngle,angle);maximumAngle=std::max(maximumAngle,angle);
   if(minimumAngle<=-15&&maximumAngle>=15&&std::abs(angle)<=10)returnedAfterBoth=true;
   ++updates;shown=true;return true;
 }
};
}
#endif
