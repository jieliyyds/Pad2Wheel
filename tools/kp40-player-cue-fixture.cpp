// Real own Win32 cue display only, never starts capture/approval/device access.
#define KP40_REFERENCE_CAPTURE_INTERNAL
#define KP40_REFERENCE_PLAYER_APPROX
#include "../lab-kp40-raw/probe.cpp"
#include <iostream>
int main(){
    Handle cancel(CreateEventW(nullptr,TRUE,FALSE,nullptr)),stage(CreateEventW(nullptr,TRUE,FALSE,nullptr));
    if(!cancel||!stage)return 1;cancelEvent=cancel.value;stageEvent=stage.value;HidD_GetHidGuid(&hidGuid);
    HINSTANCE module=GetModuleHandleW(nullptr);WNDCLASSW wc{};
    wc.hInstance=module;wc.lpfnWndProc=Wnd;wc.hbrBackground=(HBRUSH)(COLOR_WINDOW+1);wc.lpszClassName=L"KP40PlayerCueFixture";
    if(!RegisterClassW(&wc))return 2;
    HWND own=CreateWindowW(wc.lpszClassName,L"Self-owned approximate test",WS_OVERLAPPEDWINDOW,100,100,712,486,nullptr,nullptr,module,nullptr);
    if(!own)return 3;
    struct Cleanup{HWND h;~Cleanup(){active=false;DestroyWindow(h);}} cleanup{own};
    auto pump=[](){MSG m{};for(int i=0;i<64&&PeekMessageW(&m,nullptr,0,0,PM_REMOVE);++i){TranslateMessage(&m);DispatchMessageW(&m);}};
    wchar_t initial[512]{};GetWindowTextW(intro,initial,512);
    if(wcsstr(initial,L"独立角度夹具")||!wcsstr(initial,L"十字"))return 4;
    GetWindowTextW(progress,initial,512);if(!wcsstr(initial,L"1整圈+1/4圈"))return 5;
    active=true;ShowWindow(own,SW_SHOWNOACTIVATE);UpdateWindow(own);
    for(unsigned i=0;i<kp40_ref::Plan.size();++i){
        auto expected=std::to_wstring(i+1)+L"/"+std::to_wstring(kp40_ref::Plan.size())+L" "+kp40_ref::Plan[i].cue;
        std::atomic<bool> finished{false};bool ok=false;
        std::thread t([&]{ok=StageVisible(expected,2000);finished=true;});
        while(!finished.load()){pump();Sleep(5);}
        t.join();if(!ok)return 6;
        wchar_t actual[512]{};GetWindowTextW(progress,actual,512);
        if(expected!=actual||stagePresented.load()!=stageSerial.load())return 7;
    }
    if(kp40_ref::Plan.size()!=13||kp40_ref::PlanCount()!=2136||kp40_ref::PlanTime()!=49800||queryAttempted.load())return 8;
    std::cout<<"PASS: 13 actual Win32 cues painted/acknowledged; intro describes approximate paper reference, no device requests.\n";return 0;
}
