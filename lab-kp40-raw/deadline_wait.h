#ifndef P2W_WINDOWS_DEADLINE_WAIT_H
#define P2W_WINDOWS_DEADLINE_WAIT_H
// Generic, single-owner Win32 deadline waiter. No interface/device/packet data.
#include <windows.h>
#include <algorithm>
#include <cmath>

namespace p2w_timing {
inline double ClockMs(){
    LARGE_INTEGER t{},f{};
    if(!QueryPerformanceCounter(&t)||!QueryPerformanceFrequency(&f)||f.QuadPart<=0)return -1;
    return double(t.QuadPart)*1000.0/double(f.QuadPart);
}
class DeadlineWait {
    HANDLE timer{};
    bool validTimer()const{return timer&&timer!=INVALID_HANDLE_VALUE;}
public:
    explicit DeadlineWait(bool precise=true):
        timer(precise?CreateWaitableTimerExW(nullptr,nullptr,0x00000002,TIMER_MODIFY_STATE|SYNCHRONIZE):nullptr){}
    DeadlineWait(const DeadlineWait&)=delete;
    DeadlineWait& operator=(const DeadlineWait&)=delete;
    ~DeadlineWait(){if(validTimer()){CancelWaitableTimer(timer);CloseHandle(timer);}}
    bool Precise()const{return validTimer();}
    // Caller supplies a monotonic start taken after ReadFile returned pending.
    // WAIT_TIMEOUT means clock reached deadline AND no stop/data yet signalled;
    // the caller MUST still cancel and retire the exact OVERLAPPED to prove an
    // empty read. Wait failure / watchdog must never be interpreted as empty.
    DWORD WaitUntil(HANDLE stop,HANDLE completion,double begin,double deadline){
        if(!std::isfinite(begin)||!std::isfinite(deadline)||begin<0||deadline<=begin)return WAIT_FAILED;
        HANDLE handles[]={stop,completion,timer};
        double prior=begin;
        for(;;){
            double now=ClockMs();
            if(!std::isfinite(now)||now<prior){if(Precise())CancelWaitableTimer(timer);return WAIT_FAILED;}
            prior=now;
            double remaining=deadline-now;
            if(remaining<=0){
                if(Precise())CancelWaitableTimer(timer);
                return WaitForMultipleObjects(2,handles,FALSE,0);
            }
            if(!Precise()){
                DWORD w=WaitForMultipleObjects(2,handles,FALSE,(DWORD)std::ceil(remaining));
                if(w!=WAIT_TIMEOUT)return w;
                continue; // coarse clocks may expire early; recheck monotonic time
            }
            LARGE_INTEGER due{};due.QuadPart=-(LONGLONG)std::max(1.0,std::ceil(remaining*10000.0));
            if(!SetWaitableTimer(timer,&due,0,nullptr,nullptr,FALSE)){CancelWaitableTimer(timer);return WAIT_FAILED;}
            DWORD w=WaitForMultipleObjects(3,handles,FALSE,100);
            if(w!=WAIT_OBJECT_0+2){
                CancelWaitableTimer(timer);
                return w==WAIT_TIMEOUT?WAIT_FAILED:w;
            }
            // Check QPC and re-poll stop/completion before reporting expiry.
        }
    }
};
}
#endif
