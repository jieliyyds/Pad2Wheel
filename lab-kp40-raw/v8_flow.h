#ifndef KP40_V8_FLOW_H
#define KP40_V8_FLOW_H
// Pure anonymous host sample analysis. No device I/O, protocol or SI conversion.
#include "capture_flow.h"
namespace kp40_v8 {
using namespace kp40_v5;
constexpr unsigned AnchorMs=4500, PreviewMs=5000;
constexpr unsigned MaxNativeCount=79+5*((AnchorMs+100+24)/25+1)+(PreviewMs+100+24)/25+1;
static_assert(MaxNativeCount<MaxRequests);
inline double LxPercent(int v){return 100.*std::clamp(v,-32768,32767)/(v<0?32768.:32767.);}
inline bool Fresh(double now,double stamp,double age){return std::isfinite(now)&&std::isfinite(stamp)&&stamp>=0&&now>=stamp&&now-stamp<=age;}
inline bool RawRange(const Sample& s){
 for(int i=0;i<3;++i)if(s.raw[i]<=-30000||s.raw[i]>=30000||s.raw[3+i]<=-32768||s.raw[3+i]>=32767)return false;
 return true;
}
inline bool NativeFresh(const Sample& s,double last){
 return std::isfinite(s.ms)&&s.ms>=0&&std::isfinite(s.responseMs)&&s.responseMs>=0&&s.responseMs<=MaxGapMs&&
        (last<0||(s.ms>last&&s.ms-last<=MaxGapMs));
}
inline bool Target(int phase,int lx,int neutral,int polarity){
 if(lx< -32768||lx>32767||neutral< -32768||neutral>32767||(polarity!=1&&polarity!=-1))return false;
 const int delta=(lx-neutral)*polarity;return phase==1?delta>=5000:phase==3?delta<=-5000:std::abs(delta)<=3500;
}
enum class Step{Wait,Accepted,Quality,Fault};
struct Anchors{
 kp40_v7::QuietReference quiet{};
 Vec flat{};
 std::array<Block,5> anchor{},path{};
 std::array<double,5> cue{};
 double last{-1};unsigned phase{};int neutral{},polarity{};
 const char* why{"not_started"};
 Vec C()const{return anchor[0].Mean(false);}
 double Noise()const{return std::max(128.,quiet.accLimit);}
 bool Begin(unsigned i,double ack){
   if(i!=phase||i>=5||!std::isfinite(ack)||ack<0||(!quiet.ready)||(polarity!=1&&polarity!=-1))return false;
   cue[i]=ack;why="waiting_for_still_target";return true;
 }
 Step Push(const Sample& sample,bool presented){
   if(phase>=5||!NativeFresh(sample,last)){why="host_continuity";return Step::Fault;}
   last=sample.ms;
   if(!path[phase].Add(sample)){why="sample_order";return Step::Fault;}
   if(!RawRange(sample)){why="raw_saturation";return Step::Quality;}
   if(sample.lt>3||sample.rt>3){why="trigger_during_steering";return Step::Quality;}
   if(!presented)return Step::Wait;
   if(sample.ms<cue[phase])return Step::Wait;
   // Most recent whole time window: never choose an old favourable slice.
   auto still=kp40_v7::LatestStillWindow(path[phase],cue[phase],sample.ms);
   if(!still.windowCompleted||!quiet.Stable(still))return Step::Wait;
   for(const auto& s:still.s)if(!Target(phase,s.lx,neutral,polarity))return Step::Wait;
   if(phase==0&&norm(sub(still.Mean(false),flat))<=std::max(256.,2*Noise()))return Step::Wait;
   if(phase>0){
     auto d=sub(still.Mean(false),C());
     if(phase==1||phase==3){if(norm(d)<std::max(384.,3*Noise()))return Step::Wait;}
     else if(norm(d)>std::max(256.,Noise()))return Step::Wait;
     // At least one post-cue sample still in the preceding endpoint and
     // one materially changed sample; an already-completed early action is
     // not credited merely because the final hold is present.
     const auto prev=anchor[phase-1].Mean(false);
     bool before=false,after=false;
     for(const auto& s:path[phase].s){if(s.ms<cue[phase])continue;double move=norm(sub(acc(s.raw),prev));
       if(move<=Noise())before=true;else if(before&&move>2*Noise())after=true;}
     if(!after)return Step::Wait;
   }
   anchor[phase]=std::move(still);++phase;why="accepted";return Step::Accepted;
 }
};
inline Vec Integral(const Block& b,Vec bias,double cue,double end){
 Vec g{};for(size_t i=1;i<b.s.size();++i){auto& a=b.s[i-1];auto& z=b.s[i];
   if(a.ms<cue||z.ms<cue||z.ms>end)continue;
   g=add(g,mul(sub(mul(add(gyro(a.raw),gyro(z.raw)),.5),bias),(z.ms-a.ms)/1000.));}
 return g;
}
struct Relative {
 bool direction{},normalized{},live{};const char* why{"not_finished"};
 Vec center{},axis{},normal{},radial{},gyroAxis{},bias{};
 double right{},left{},noise{},gyroRoom{},planeRoom{},radialMin{},radialMax{},last{-1},value{};
 std::vector<Vec> learned;
 double min{},max{};unsigned updates{};bool returned{},rightProof{},leftProof{},returnMotionProof{},visualReady{};
 double motionP{},motionStart{},motionIntegral{},lastGy{},centerStart{-1};unsigned motionDynamic{},centerCount{};
 bool Fit(const Anchors& a){
   if(a.phase!=5){why="missing_anchors";return false;}
   center=a.C();noise=a.Noise();gyroRoom=2*a.quiet.gyroLimit;bias=a.anchor[0].Mean(true);
   auto r=sub(a.anchor[1].Mean(false),center),l=sub(a.anchor[3].Mean(false),center);
   double rn=norm(r),ln=norm(l);
   if(std::min(rn,ln)<std::max(384.,3*noise)||dot(r,l)>=0||std::max(rn,ln)>3*std::min(rn,ln)){why="opposite_raw_excitation_unproven";return false;}
   axis=unit(sub(r,l));right=dot(r,axis);left=-dot(l,axis);
   if(std::min(right,left)<3*noise){why="projection_separation";return false;}
   for(int i:{2,4})if(norm(sub(a.anchor[i].Mean(false),center))>std::min(right,left)*.18){why="independent_center_return";return false;}
   for(const auto& b:a.anchor){
      if(norm(b.Span(false))>std::min(right,left)*.18||norm(sub(b.Mean(true),bias))>a.quiet.gyroLimit*1.5){why="unstable_anchor";return false;}
   }
   std::array<Vec,4> g{};std::array<double,4> duration{};
   for(unsigned i=0;i<4;++i){
     const auto localBias=mul(add(a.anchor[i].Mean(true),a.anchor[i+1].Mean(true)),.5);
     const auto end=a.anchor[i+1].s.front().ms;
     duration[i]=(end-a.cue[i+1])/1000.;
     g[i]=Integral(a.path[i+1],localBias,a.cue[i+1],end);
     unsigned dynamic=0;
     for(const auto& s:a.path[i+1].s)if(s.ms>=a.cue[i+1]&&s.ms<=end&&norm(sub(gyro(s.raw),localBias))>a.quiet.gyroLimit)++dynamic;
     if(duration[i]<=0||dynamic<3){why="post_cue_dynamic_motion_unproven";return false;}
   }
   gyroAxis=unit(g[0]);
   for(unsigned i=0;i<4;++i){
      double n=norm(g[i]);double sign=(i==0||i==3)?1.:-1.;
      const double minMotion=std::max(24.,a.quiet.gyroLimit*duration[i]*.5);
      if(n<minMotion||dot(unit(g[i]),gyroAxis)*sign<.8){why="raw_gyro_direction_unproven";return false;}
   }
   direction=true;
   auto plane=cross(r,l);double sin=norm(plane)/(rn*ln);
   if(sin<.15){why="direction_only_plane_unproven";return true;}
   normal=unit(plane);radial=unit(cross(normal,axis));
   radialMin=std::min({0.,dot(r,radial),dot(l,radial)});radialMax=std::max({0.,dot(r,radial),dot(l,radial)});
   planeRoom=std::max(2*noise,std::min(right,left)*.18);
   // Inspect EVERY post-cue motion sample, not just the five fitted means:
   // bounded planar range, not a physical gravity angle.
   for(unsigned i=1;i<5;++i){
     for(auto& s:a.path[i].s){if(s.ms<a.cue[i])continue;auto d=sub(acc(s.raw),center);double p=dot(d,axis),q=dot(d,radial);
       if(std::abs(dot(d,normal))>planeRoom||q<radialMin-planeRoom||q>radialMax+planeRoom||p>right*1.22||p< -left*1.22){why="direction_only_dynamic_outside";return true;}
       auto gy=sub(gyro(s.raw),bias);double n=norm(gy);
       learned.push_back(d);
       if(n>a.quiet.gyroLimit*2&&std::abs(dot(unit(gy),gyroAxis))<.75){why="direction_only_cross_axis";return true;}
     }
   }
   normalized=true;live=true;last=a.last;motionStart=a.last;motionP=dot(sub(acc(a.anchor[4].s.back().raw),center),axis);
   lastGy=dot(sub(gyro(a.anchor[4].s.back().raw),bias),gyroAxis);why="relative_only";return true;
 }
 bool BeforeCue(const Sample& s){
   if(!live||!NativeFresh(s,last)||!RawRange(s)||s.lt>3||s.rt>3){live=false;why="preview_pre_cue_invalid";return false;}
   auto d=sub(acc(s.raw),center);auto gy=sub(gyro(s.raw),bias);
   if(norm(d)>noise||norm(gy)>gyroRoom){live=false;why="preview_motion_before_cue";return false;}
   last=s.ms;motionStart=s.ms;motionIntegral=0;motionDynamic=0;lastGy=dot(gy,gyroAxis);visualReady=false;return true;
 }
 bool Update(const Sample& s){
   if(!live)return false;
   if(!NativeFresh(s,last)||!RawRange(s)||s.lt>3||s.rt>3){live=false;why="preview_invalid";return false;}
   const double dt=(s.ms-last)/1000.;last=s.ms;auto d=sub(acc(s.raw),center);double p=dot(d,axis);
   auto gy=sub(gyro(s.raw),bias);double n=norm(gy);
   double q=dot(d,radial);
   if(std::abs(dot(d,normal))>planeRoom||q<radialMin-planeRoom||q>radialMax+planeRoom||p>right*1.05||p< -left*1.05||
      (n>gyroRoom&&std::abs(dot(unit(gy),gyroAxis))<.75)){
     live=false;why="preview_outside_learned_displacement";return false;
   }
   double nearest=1e30;for(auto q:learned)nearest=std::min(nearest,norm(sub(d,q)));
   if(nearest>planeRoom){live=false;why="preview_outside_learned_trace";return false;}
   const double projectedGy=dot(gy,gyroAxis);
   const double move=p-motionP;
   if(s.ms-motionStart>800){
      if(std::abs(move)>=noise*.15){live=false;why="preview_motion_window_expired";return false;}
      motionStart=s.ms;motionIntegral=0;motionDynamic=0;lastGy=projectedGy;
   }
   motionIntegral+=(lastGy+projectedGy)*.5*dt;lastGy=projectedGy;
   if(std::abs(projectedGy)>gyroRoom*.5)++motionDynamic;
   const double significant=std::max(noise,std::min(right,left)*.08);
   if(std::abs(move)>=significant){
     const double elapsed=(s.ms-motionStart)/1000.;
     if(motionDynamic<2||motionIntegral*move<=0||std::abs(motionIntegral)<std::max(8.,gyroRoom*.25*elapsed)){
       live=false;why="preview_gyro_motion_not_corroborated";return false;
     }
     const bool bothBefore=rightProof&&leftProof;
     if(p>=std::max(significant,right*.15))rightProof=true;
     if(p<=-std::max(significant,left*.15))leftProof=true;
     if(bothBefore) returnMotionProof=(motionP*p>=0&&std::abs(p)<std::abs(motionP)&&move*motionP<0);
     motionP=p;motionStart=s.ms;motionIntegral=0;motionDynamic=0;
   }
   visualReady=std::abs(p-motionP)<=std::min(noise,std::min(right,left)*.05);
   value=std::clamp(p/(p>=0?right:left)*100.,-100.,100.);
   min=std::min(min,value);max=std::max(max,value);++updates;
   bool nearCenter=rightProof&&leftProof&&returnMotionProof&&visualReady&&std::abs(value)<=10&&norm(d)<=std::min(right,left)*.12&&n<=gyroRoom;
   if(!nearCenter){centerStart=-1;centerCount=0;}
   else{if(centerStart<0){centerStart=s.ms;centerCount=0;}++centerCount;
      if(centerCount>=8&&s.ms-centerStart>=450)returned=true;}

   return true;
 }
};
enum class PedalStep{Neutral,Press,Release,Done};
struct EventPedal {
 unsigned phase{};PedalStep step{PedalStep::Neutral};double start{},last{-1},streak{-1};
 unsigned streakCount{},peakL{},peakR{},otherPeak{};unsigned middleL{},middleR{};
 std::array<bool,256> l{},r{};bool passedPress{},passedNeutral{},passedRelease{},timedOut{},valid{},pressArmed{},began{};
 const char* why{"not_started"};
 explicit EventPedal(unsigned p):phase(p){}
 bool Begin(PedalStep next,double now){
   if(!std::isfinite(now)||now<0||(!began&&next!=PedalStep::Neutral)||(began&&(unsigned)next!=(unsigned)step+1))return false;
   if(next==PedalStep::Press&&!passedNeutral)return false;
   began=true;step=next;start=now;streak=-1;streakCount=0;why="waiting";return true;
 }
 unsigned Limit()const{return step==PedalStep::Neutral?2000:step==PedalStep::Press?5000:2500;}
 Step Push(double now,int lt,int rt){
   if(!began||!std::isfinite(now)||now<start||lt<0||lt>255||rt<0||rt>255||(last>=0&&(now<=last||now-last>250)))return Step::Fault;
   if(now-start>=Limit()){timedOut=true;why="stage_timeout";return Step::Quality;}last=now;
   bool target=false;unsigned duration=0,count=0;
   if(step==PedalStep::Neutral||step==PedalStep::Release){target=lt<=3&&rt<=3;duration=step==PedalStep::Neutral?500:600;count=8;}
   else if(step==PedalStep::Press){
     if(!pressArmed){if(lt<=3&&rt<=3){pressArmed=true;why="armed_after_cue";}else why="release_first";return Step::Wait;}
     peakL=std::max(peakL,(unsigned)lt);peakR=std::max(peakR,(unsigned)rt);
     if(lt>=16&&lt<=239&&!l[lt]){l[lt]=true;++middleL;}
     if(rt>=16&&rt<=239&&!r[rt]){r[rt]=true;++middleR;}
     if(phase==0)otherPeak=std::max(otherPeak,(unsigned)rt);if(phase==1)otherPeak=std::max(otherPeak,(unsigned)lt);
     if(otherPeak>3){timedOut=true;why="opposite_trigger_entered";return Step::Quality;}
     target=(phase==0?lt>=220&&rt<=3&&middleL>=3:phase==1?rt>=220&&lt<=3&&middleR>=3:lt>=220&&rt>=220&&middleL>=3&&middleR>=3)&&otherPeak<=3;
     duration=75;count=4;
   }else return Step::Fault;
   if(!target){streak=-1;streakCount=0;return Step::Wait;}
   if(streak<0){streak=now;streakCount=0;}++streakCount;
   if(now-streak<duration||streakCount<count)return Step::Wait;
   why="accepted";if(step==PedalStep::Neutral)passedNeutral=true;
   if(step==PedalStep::Press)passedPress=true;
   if(step==PedalStep::Release){passedRelease=true;valid=passedNeutral&&passedPress&&passedRelease&&!timedOut;}
   return Step::Accepted;
 }
};
}
#endif
