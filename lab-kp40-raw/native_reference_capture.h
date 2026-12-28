#ifndef KP40_NATIVE_REFERENCE_CAPTURE_H
#define KP40_NATIVE_REFERENCE_CAPTURE_H
// Internal-only reference evidence. No device commands, transport, output,
// inferred scale, or fabricated device sequence/timestamps.
#include "capture_flow.h"
#include <sstream>
#include <iomanip>
namespace kp40_ref {
using namespace kp40_v5;
struct Spec{unsigned duration;bool hold;const wchar_t* cue;};
// Operator MUST use independent, synchronized mechanical angle/orientation
// reference; cues alone never count as actual angles. Six static faces plus
// roll multi-turn at two speeds and independent pitch/yaw excitation.
#ifdef KP40_REFERENCE_PLAYER_APPROX
// Approximate paper/turn-count evidence, not independent angle calibration.
constexpr std::array<Spec,13> Plan={{
 {2300,true,L"中心0°：正常竖握，面朝自己，停稳，松开所有按钮。"},
 {2500,false,L"慢慢向右转1/4圈（约90°），到右边。"},
 {2300,true,L"保持右边约90°，完全停稳。"},
 {6500,false,L"继续同方向向右转完整1圈，加前面的1/4圈共约450°，不要翻面或回转。"},
 {2300,true,L"保持当前位置，约+450°，停稳。"},
 {4000,false,L"向左反转1整圈再1/4圈，回到原来的0°中心。"},
 {2300,true,L"中心0°，停稳不要动。"},
 {2500,false,L"慢慢向左转1/4圈（约90°），到左边。"},
 {2300,true,L"保持左边约90°，停稳。"},
 {6500,false,L"继续同方向向左转完整1圈，加前面的1/4圈共约-450°，不要翻面或回转。"},
 {2300,true,L"保持当前位置，约-450°，停稳。"},
 {4000,false,L"向右反转1整圈再1/4圈，回到原来的0°中心。"},
 {10000,true,L"回到中心0°后保持10秒不动，马上完成。"}
}};
#else
constexpr std::array<Spec,25> Plan={{
 {1800,true,L"竖握中心0°：停稳。"},
 {2000,false,L"右滚转至+90°，缓慢连续转动。"},
 {1600,true,L"保持真实+90°，完全停稳。"},
 {1500,false,L"继续右滚转至+180°。"},
 {1600,true,L"保持真实+180°，完全停稳。"},
 {4500,false,L"继续右滚转至+450°（总转1.25圈，勿折回）。"},
 {1600,true,L"保持真实+450°，完全停稳。"},
 {3500,false,L"以较快速度连续回到真实0°。"},
 {1600,true,L"真实中心0°，完全停稳。"},
 {2000,false,L"左滚转至-90°，缓慢连续转动。"},
 {1600,true,L"保持真实-90°，完全停稳。"},
 {6000,false,L"继续左滚转至-450°（总转1.25圈，勿折回）。"},
 {1600,true,L"保持真实-450°，完全停稳。"},
 {3500,false,L"以较快速度连续回到真实0°。"},
 {1600,true,L"真实中心0°，完全停稳。"},
 {1500,false,L"绕夹具X轴俯仰至+90°（不滚转）。"},
 {1600,true,L"保持X轴+90°，完全停稳。"},
 {3000,false,L"绕夹具X轴俯仰至-90°（经过0°）。"},
 {1600,true,L"保持X轴-90°，完全停稳。"},
 {1500,false,L"绕夹具X轴俯仰回中心。"},
 {1600,true,L"真实中心0°，完全停稳。"},
 {1200,false,L"绕夹具Y轴转+90°（不滚转、不俯仰）。"},
 {1600,true,L"保持Y轴+90°，完全停稳。"},
 {1200,false,L"绕夹具Y轴转回中心。"},
 {1600,true,L"真实中心0°，完全停稳。"}
}};
#endif
constexpr unsigned CountFor(unsigned ms){return (ms+100+MinPeriodMs-1)/MinPeriodMs+1;}
constexpr unsigned PlanCount(){unsigned n=79;for(auto p:Plan)n+=CountFor(p.duration);return n;}
constexpr unsigned PlanTime(){unsigned n=0;for(auto p:Plan)n+=p.duration;return n;}
#ifdef KP40_REFERENCE_PLAYER_APPROX
static_assert(PlanCount()==2136&&PlanCount()<MaxRequests&&PlanTime()==49800);
#else
static_assert(PlanCount()==2300&&PlanCount()<MaxRequests&&PlanTime()==52400);
#endif
struct Row {unsigned ordinal;int phase,mode;double request,retired,reply;Raw raw;bool duplicate;};
struct Phase {int id;double ack{-1},end{-1},observed{-1};const char* status{"incomplete"};};
struct Record {
 int tag{-1};double origin{-1};std::vector<Row> rows;std::vector<Phase> phases;
 bool Add(unsigned ordinal,int mode,double request,double retired,double reply,const Raw& raw){
   if(rows.size()>=MaxRequests||ordinal==0||mode<1||mode>4||!std::isfinite(request)||!std::isfinite(retired)||!std::isfinite(reply)||
      request<0||retired<request||reply<retired||(!rows.empty()&&(ordinal!=rows.back().ordinal+1||request<rows.back().retired+MinPeriodMs)))return false;
   if(origin<0)origin=request;
   bool duplicate=!rows.empty()&&raw==rows.back().raw;
   rows.push_back({ordinal,tag,mode,request,retired,reply,raw,duplicate});return true;
 }
 void Begin(int id){tag=id;phases.push_back({id});}
 void Cue(double ack,double end){if(!phases.empty()){phases.back().ack=ack;phases.back().end=end;}}
 void End(double observed,const char* result){if(!phases.empty()){phases.back().observed=observed;phases.back().status=result;}}
 void Log(std::wostringstream& log,unsigned attempts,unsigned writes,unsigned replies,bool closed)const{
   log<<L"KP40REF_BEGIN,1,"<<attempts<<L","<<writes<<L","<<replies<<L","<<(closed?1:0)<<L"\r\n";
   log<<std::fixed<<std::setprecision(6);
   log<<L"KP40REF_CLOCK,host_relative_ms,host_origin_qpc_ms="<<origin<<L",device_sample_sequence=absent,device_sample_timestamp=absent\r\n";
#ifdef KP40_REFERENCE_PLAYER_APPROX
   log<<L"KP40REF_PLAN,approx_roll_v1,operator_cues_are_not_measured_angles\r\n";
#endif
   for(auto& p:phases){
     auto rel=[&](double x){return x<0||origin<0?-1.:x-origin;};
     log<<L"KP40REF_PHASE,"<<p.id<<L","<<rel(p.ack)<<L","<<rel(p.end)<<L","<<rel(p.observed)<<L",";
     for(auto c=p.status;*c;++c)log<<(wchar_t)(unsigned char)*c;
     log<<L"\r\n";
   }
   for(auto& r:rows){
     log<<L"KP40REF_ROW,"<<r.ordinal<<L","<<r.phase<<L","<<r.mode<<L","<<r.request-origin<<L","<<r.retired-origin<<L","<<r.reply-origin;
     for(auto q:r.raw)log<<L","<<q;
     log<<L","<<(r.duplicate?1:0)<<L",,\r\n"; // genuine device sequence/time absent; not host ordinals
   }
   log<<L"KP40REF_END,"<<rows.size()<<L","<<phases.size()<<L"\r\n"<<std::setprecision(3);
 }
};
inline bool RawValid(const Raw& raw){for(int i=0;i<3;++i)if(raw[i]<=-30000||raw[i]>=30000||raw[i+3]<=-32768||raw[i+3]>=32767)return false;return true;}
inline const char* StaticReason(const kp40_v7::QuietReference& q,const Block& received,double activeBegin,double observed){
    if(observed<activeBegin+StillMs)return "static_too_short";
    auto b=kp40_v7::LatestStillWindow(received,activeBegin,observed);
    auto reason=kp40_v7::CheckWindow(b,b.windowStart,b.windowEnd,observed,30,700);
    if(reason!=kp40_v7::WindowIssue::None)return kp40_v7::WindowReason(reason);
    if(!b.StaticProtocol())return "static_1250ms_count_or_tail";
    if(!q.ready)return "static_missing_ramp";
    for(auto a:b.Span(true))if(a>q.gyroLimit)return "static_gyro_span";
    for(auto a:b.Span(false))if(a>q.accLimit)return "static_acc_span";
    return "PASS";
}
}
#endif
