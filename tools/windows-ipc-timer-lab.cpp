// Standalone OS timing experiment. Local self-owned byte pipe only.
// No HID, device protocols, external process inspection, network, drivers,
// firmware, platform-specific game code or vendor data.
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <algorithm>
#include <array>
#include <cmath>
#include <cstdint>
#include <iostream>
#include <memory>
#include <string>
#include <vector>
#include <cstdlib>
#include <thread>
#include <iomanip>

#ifndef CREATE_WAITABLE_TIMER_HIGH_RESOLUTION
#define CREATE_WAITABLE_TIMER_HIGH_RESOLUTION 0x00000002
#endif

struct Handle {
    HANDLE h;
    explicit Handle(HANDLE val=nullptr): h(val) {}
    ~Handle(){if(good())CloseHandle(h);}
    Handle(const Handle&)=delete;
    Handle& operator=(const Handle&)=delete;
    bool good() const {return h&&h!=INVALID_HANDLE_VALUE;}
};
[[noreturn]] void fail(const char* x) {
    std::cerr<<"FAIL "<<x<<" winerror "<<GetLastError()<<std::endl;
    std::exit(1);
}
void require(bool v,const char* why) {if(!v)fail(why);}
double now(){
    LARGE_INTEGER t{},f{};
    if(!QueryPerformanceCounter(&t)||!QueryPerformanceFrequency(&f)||f.QuadPart<=0)fail("monotone clock");
    return double(t.QuadPart)*1000.0/double(f.QuadPart);
}
struct Pipe {
    Handle server,client;
    explicit Pipe(const std::wstring& name):
      server(CreateNamedPipeW(name.c_str(),PIPE_ACCESS_DUPLEX|FILE_FLAG_OVERLAPPED|FILE_FLAG_FIRST_PIPE_INSTANCE,
                             PIPE_TYPE_BYTE|PIPE_READMODE_BYTE|PIPE_WAIT|PIPE_REJECT_REMOTE_CLIENTS,1,64,64,0,nullptr)),
      client(server.good()?CreateFileW(name.c_str(),GENERIC_READ|GENERIC_WRITE,0,nullptr,OPEN_EXISTING,
                                       FILE_ATTRIBUTE_NORMAL,nullptr):INVALID_HANDLE_VALUE){
        require(server.good()&&client.good(),"open owned pipe");
    }
    Pipe():Pipe(L"\\\\.\\pipe\\owned-timer-lab-"+std::to_wstring(GetCurrentProcessId())+L"-"+std::to_wstring(++serial)){}
    static inline unsigned serial{};
    bool put(unsigned char b){DWORD n{};return WriteFile(client.h,&b,1,&n,nullptr)&&n==1;}
};

#include "../lab-kp40-raw/deadline_wait.h"
using p2w_timing::DeadlineWait;

enum class Result{DataOnTime,DataAfterDeadline,NoData,Stopped,Error};
struct Observation {
    Result result{Result::Error};DWORD bytes{};unsigned char byte{};
    double waitMs{},cancelRetireMs{},overshoot{};
    bool timeoutSignal{},cancelRetired{};
};
struct ReadOperation {
    Handle event{CreateEventW(nullptr,TRUE,FALSE,nullptr)};
    OVERLAPPED ov{};unsigned char byte{};
    ReadOperation(){ov.hEvent=event.h;}
};
// Hooks only on this self-owned test pipe; deterministic completion at the
// timer boundary is stronger than trying to guess a particular race schedule.
template<class PendingHook,class TimeoutHook>
Observation observe(Pipe& p,DeadlineWait& wait,HANDLE stop,double ms,
                    PendingHook pendingHook,TimeoutHook timeoutHook){
    Observation out{};
    auto op=std::make_unique<ReadOperation>();require(op->event.good(),"read completion event");
    double begin=now(),until=begin+ms;
    if(WaitForSingleObject(stop,0)==WAIT_OBJECT_0){out.result=Result::Stopped;return out;}
    DWORD n{};
    BOOL read=ReadFile(p.server.h,&op->byte,1,&n,&op->ov);
    if(read){
        out.result=now()>=until?Result::DataAfterDeadline:Result::DataOnTime;
        out.bytes=n;out.byte=op->byte;return out;
    }
    if(GetLastError()!=ERROR_IO_PENDING)return out;
    begin=now();until=begin+ms; // measure actual pending-read wait
    pendingHook(op->event.h);
    DWORD w=wait.WaitUntil(stop,op->event.h,begin,until);
    double woke=now();out.waitMs=woke-begin;out.overshoot=woke-until;
    if(w==WAIT_OBJECT_0+1){
        if(!GetOverlappedResult(p.server.h,&op->ov,&n,FALSE)){
            DWORD error=GetLastError();
            if(error==ERROR_IO_INCOMPLETE||error==ERROR_INVALID_HANDLE||error==ERROR_INVALID_PARAMETER){
                (void)op.release();fail("completed operation retirement indeterminate");
            }
            return out;
        }
        out.bytes=n;out.byte=op->byte;
        out.result=woke>=until?Result::DataAfterDeadline:Result::DataOnTime;
        return out;
    }
    out.timeoutSignal=w==WAIT_TIMEOUT;
    if(out.timeoutSignal)timeoutHook(op->event.h);
    const double cancelling=now();
    CancelIoEx(p.server.h,&op->ov); // exact operation; is only a request
    if(WaitForSingleObject(op->event.h,500)!=WAIT_OBJECT_0){
        // Preserve storage until termination. Never issue another operation.
        (void)op.release();fail("cancel completion not retired");
    }
    BOOL retired=GetOverlappedResult(p.server.h,&op->ov,&n,FALSE);
    DWORD error=retired?ERROR_SUCCESS:GetLastError();
    out.cancelRetireMs=now()-cancelling;
    if(error==ERROR_IO_INCOMPLETE||error==ERROR_INVALID_HANDLE||error==ERROR_INVALID_PARAMETER){
        (void)op.release();fail("cancel retirement indeterminate");
    }
    if(WaitForSingleObject(stop,0)==WAIT_OBJECT_0){out.result=Result::Stopped;return out;}
    if(w!=WAIT_TIMEOUT)return out;
    if(retired){out.bytes=n;out.byte=op->byte;out.result=Result::DataAfterDeadline;}
    else if(error==ERROR_OPERATION_ABORTED&&woke>=until){
        out.cancelRetired=true;out.result=Result::NoData;
    }
    return out;
}
Observation observe(Pipe& p,DeadlineWait& wait,HANDLE stop,double ms){
    return observe(p,wait,stop,ms,[](HANDLE){},[](HANDLE){});
}

void correctness(bool precise){
    DeadlineWait wait(precise);require(wait.Precise()==precise,"requested timer mode");
    Handle stop(CreateEventW(nullptr,TRUE,FALSE,nullptr));
    require(stop.good(),"stop event");
    {Pipe p;
      auto x=observe(p,wait,stop.h,1);
      require(x.result==Result::NoData&&x.timeoutSignal&&x.cancelRetired&&x.waitMs>=1,
              "real minimum duration; no-data requires cancel retirement");
      require(p.put(19),"write after previous timeout");
      auto y=observe(p,wait,stop.h,100);
      require(y.result==Result::DataOnTime&&y.bytes==1&&y.byte==19,"next read not swallowed");
    }
    {Pipe p;
      auto x=observe(p,wait,stop.h,5,[](HANDLE){},[&](HANDLE io){
        require(p.put(27),"inject timer-boundary completion");
        // Guarantee completion before cancellation; the deadline has expired.
        require(WaitForSingleObject(io,200)==WAIT_OBJECT_0,"completion race fixture");
      });
      require(x.timeoutSignal&&x.result==Result::DataAfterDeadline&&x.bytes==1&&x.byte==27&&!x.cancelRetired,
              "completed data not relabeled as empty");
    }
    {Pipe p;
      auto x=observe(p,wait,stop.h,50,[&](HANDLE){SetEvent(stop.h);},[](HANDLE){});
      require(x.result==Result::Stopped&&!x.timeoutSignal&&!x.cancelRetired,"stop priority over timer");
      ResetEvent(stop.h);
      auto y=observe(p,wait,stop.h,2);
      require(y.result==Result::NoData,"stop retirement allows next local operation");
    }
    {Pipe p;std::thread stopping([&]{Sleep(10);SetEvent(stop.h);});
      auto x=observe(p,wait,stop.h,100);
      stopping.join();
      require(x.result==Result::Stopped&&!x.cancelRetired,"async cancellation retires read");
      ResetEvent(stop.h);
    }
    {Pipe p;
      bool sent=false;std::thread send([&]{Sleep(5);sent=p.put(31);});
      auto x=observe(p,wait,stop.h,60);send.join();
      require(sent&&x.result==Result::DataOnTime&&x.bytes==1&&x.byte==31,"pending early completion");
      auto y=observe(p,wait,stop.h,1);
      require(y.result==Result::NoData&&y.waitMs>=1&&y.cancelRetired,"timer reuse after early completion");
    }
    {Handle event(CreateEventW(nullptr,TRUE,FALSE,nullptr));
      double t=now();
      require(wait.WaitUntil(stop.h,event.h,t,t)==WAIT_FAILED,"invalid deadline rejected");
      SetEvent(stop.h);SetEvent(event.h);
      require(wait.WaitUntil(stop.h,event.h,t,t+25)==WAIT_OBJECT_0,"stop outranks completion");
      ResetEvent(stop.h);
    }
    {Pipe p;DisconnectNamedPipe(p.server.h);
      auto x=observe(p,wait,stop.h,2);
      require(x.result==Result::Error&&!x.cancelRetired,"disconnected pipe not empty");
    }
    {Handle event(CreateEventW(nullptr,TRUE,FALSE,nullptr));double frozen=now();
      ULONGLONG before=GetTickCount64();
      DWORD w=wait.WaitWithClock(stop.h,event.h,frozen,frozen+2,[&]{return frozen;});
      auto elapsed=GetTickCount64()-before;
      require(w==WAIT_FAILED&&elapsed>=90&&elapsed<1000,"frozen clock watchdog must fail bounded");
      std::cout<<(precise?"highres":"legacy")<<" frozen-clock watchdog stopped in "<<elapsed<<"ms"<<std::endl;
    }
    std::cout<<(precise?"highres":"legacy")<<" correctness PASSED: timeout/retire, queued bytes, late data, stop, disconnect, rearm, invalid deadline"<<std::endl;
}

void stats(const std::vector<double>& in){
    auto v=in;std::sort(v.begin(),v.end());auto q=[&](double p){return v[(size_t)std::floor(p*(v.size()-1))];};
    std::cout<<q(.5)<<"/"<<q(.95)<<"/"<<v.back();
}
double trial(bool precise,int run){
    DeadlineWait wait(precise);require(wait.Precise()==precise,"requested timer mode");
    Handle stop(CreateEventW(nullptr,TRUE,FALSE,nullptr));require(stop.good(),"stop event");
    Pipe p;
    std::array<double,5> waits={1.,3.,7.5,10.25,25.};
    std::vector<double> over,cancel,gaps;
    double previous=now(),started=previous;
    for(unsigned sample=0;sample<80;++sample){
        double requested=waits[sample%waits.size()];
        auto x=observe(p,wait,stop.h,requested);
        require(x.result==Result::NoData&&x.cancelRetired&&x.waitMs>=requested&&x.overshoot>=0,
                "measurement lost strict timeout proof");
        over.push_back(x.overshoot);cancel.push_back(x.cancelRetireMs);
        double t=now();gaps.push_back(t-previous);require(t-previous>=requested,"early operation transition");previous=t;
    }
    double elapsed=now()-started;
    std::cout<<std::fixed<<std::setprecision(3)<<(precise?"highres":"legacy")<<" trial "<<run
             <<" n=80 elapsed(ms)="<<elapsed<<" overshoot-p50/p95/max(ms)=";stats(over);
    std::cout<<" cancel-retirement-p50/p95/max(ms)=";stats(cancel);
    std::cout<<" inter-operation-p50/p95/max(ms)=";stats(gaps);std::cout<<std::endl;
    return elapsed;
}
int main(){
    correctness(false);correctness(true);
    double baseline=0,candidate=0;
    // Alternate to reduce simple runner warmup/ordering bias. Do not fail or
    // cherry-pick merely because a busy, virtualized runner is noisy.
    for(int k=0;k<3;++k){
        if(k%2){candidate+=trial(true,k);baseline+=trial(false,k);}
        else {baseline+=trial(false,k);candidate+=trial(true,k);}
    }
    std::cout<<"total legacy "<<baseline<<"ms highres "<<candidate<<"ms; OS-local synthetic only"<<std::endl;
    return 0;
}
