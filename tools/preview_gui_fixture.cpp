// Internal CI only. Synthetic angles, own window, real Win32 GDI and report
// restore. Not linked in the diagnostic executable. No device IO, no Run(),
// no queries, no device packets, no spoofed provider or virtual output.
#define KP40_INTERNAL_PREVIEW_UI_FIXTURE
#include "../lab-kp40-raw/probe.cpp"
#include <iostream>

static bool Shown(){return IsWindowVisible(wheelPreview)!=FALSE&&IsWindowVisible(dataBox)==FALSE;}
static bool Hidden(){return IsWindowVisible(wheelPreview)==FALSE&&IsWindowVisible(dataBox)!=FALSE;}
static void Tick(HWND own){SendMessageW(own,WM_TIMER,PreviewTimer,0);}
static bool Fresh(HWND own,double a){
    PreviewPublish(a,QpcMs());Tick(own);
    return Shown();
}
// Compare actual rendered wheel pixels, not only counters. Distinct blue
// orientation spoke makes right/left visibly different as well as text.
static bool Pixels(HWND own,double angle,uint64_t& hash){
    constexpr int w=650,h=185;
    HDC dc=CreateCompatibleDC(nullptr);if(!dc)return false;
    BITMAPINFO info{};info.bmiHeader.biSize=sizeof(BITMAPINFOHEADER);info.bmiHeader.biWidth=w;info.bmiHeader.biHeight=-h;
    info.bmiHeader.biPlanes=1;info.bmiHeader.biBitCount=32;info.bmiHeader.biCompression=BI_RGB;
    void* bits=nullptr;HBITMAP image=CreateDIBSection(dc,&info,DIB_RGB_COLORS,&bits,nullptr,0);
    if(!image||!bits){if(image)DeleteObject(image);DeleteDC(dc);return false;}
    auto old=SelectObject(dc,image);
    bool ok=old&&old!=HGDI_ERROR;auto before=previewPaints.load();
    if(ok){
        DRAWITEMSTRUCT draw{};draw.CtlType=ODT_STATIC;draw.CtlID=8;draw.hwndItem=wheelPreview;draw.hDC=dc;draw.rcItem={0,0,w,h};
        PreviewPublish(angle,QpcMs());
        SendMessageW(own,WM_DRAWITEM,8,(LPARAM)&draw);
        GdiFlush();
        auto px=(const unsigned char*)bits;unsigned blue=0,gray=0;
        hash=1469598103934665603ULL;
        for(int y=15;y<h-15;++y)for(int x=30;x<180;++x){
            auto p=px+((size_t)y*w+x)*4;
            if(p[0]==255&&p[1]==208&&p[2]==102)++blue;
            if(p[0]==212&&p[1]==179&&p[2]==146)++gray;
            for(int k=0;k<3;++k){hash^=p[k];hash*=1099511628211ULL;}
        }
        ok=previewPaints.load()>before&&blue>12&&gray>12;
        SelectObject(dc,old);
    }
    DeleteObject(image);DeleteDC(dc);return ok;
}
int main(){
    Handle cancel(CreateEventW(nullptr,TRUE,FALSE,nullptr));if(!cancel)return 1;
    cancelEvent=cancel.value;HidD_GetHidGuid(&hidGuid);
    HINSTANCE module=GetModuleHandleW(nullptr);WNDCLASSW wc{};
    wc.hInstance=module;wc.lpfnWndProc=Wnd;wc.hbrBackground=(HBRUSH)(COLOR_WINDOW+1);wc.lpszClassName=L"KP40InternalSyntheticPreview";
    if(!RegisterClassW(&wc))return 2;
    HWND own=CreateWindowW(wc.lpszClassName,L"Internal synthetic GUI fixture",WS_OVERLAPPEDWINDOW,100,100,712,486,nullptr,nullptr,module,nullptr);
    if(!own)return 3;
    struct Cleanup{
      HWND own;std::wstring directory;
      ~Cleanup(){
        PreviewOff();active=false;approved=false;DestroyWindow(own);reportDirectoryFixture.clear();
        if(!directory.empty()){
          WIN32_FIND_DATAW f{};HANDLE find=FindFirstFileW((directory+L"\\*.txt").c_str(),&f);
          if(find!=INVALID_HANDLE_VALUE){do{if(!(f.dwFileAttributes&FILE_ATTRIBUTE_DIRECTORY))DeleteFileW((directory+L"\\"+f.cFileName).c_str());}while(FindNextFileW(find,&f));FindClose(find);}
          RemoveDirectoryW(directory.c_str());
        }
      }
    } cleanup{own,L""};
    ShowWindow(own,SW_SHOWNOACTIVATE);UpdateWindow(own);
    if(!wheelPreview||!previewUiReady||!Hidden())return 4;
    active=true;approved=true;previewFixtureForeground=true;previewPaints=0;ResetEvent(cancelEvent);
    // Allow OS-scheduling jitter by publishing fresh synthetic values before
    // drawing; never use an aged value to force a success.
    bool painted=false;
    for(unsigned attempt=0;attempt<3&&!painted;++attempt){
        if(!Fresh(own,0))continue;
        PreviewPublish(0,QpcMs());
        RedrawWindow(wheelPreview,nullptr,nullptr,RDW_INVALIDATE|RDW_ERASE|RDW_UPDATENOW);
        painted=previewPaints.load()>0&&Shown();
    }
    if(!painted)return 5;
    uint64_t center{},right{},left{};
    if(!Pixels(own,0,center)||!Pixels(own,60,right)||!Pixels(own,-60,left)||
       center==right||center==left||right==left)return 6;

    PreviewPublish(60,QpcMs()-60);Tick(own);if(!Hidden()||PreviewCurrent())return 7;
    if(!Fresh(own,60))return 8;
    PreviewOff();Tick(own);if(!Hidden())return 9;
    if(!Fresh(own,-60))return 10;
    SetEvent(cancelEvent);Tick(own);if(!Hidden())return 11;ResetEvent(cancelEvent);
    if(!Fresh(own,30))return 12;
    previewFixtureForeground=false;Tick(own);if(!Hidden())return 13;previewFixtureForeground=true;
    if(!Fresh(own,30))return 14;
    approved=false;Tick(own);if(!Hidden())return 15;approved=true;
    previewUiReady=false;PreviewPublish(30,QpcMs());Tick(own);if(!Hidden())return 16;previewUiReady=true;
    PreviewPublish(111,QpcMs());Tick(own);if(!Hidden()||PreviewCurrent())return 17;
    if(!Fresh(own,-20))return 18;

    wchar_t temp[MAX_PATH]{};if(!GetTempPathW(MAX_PATH,temp))return 19;
    cleanup.directory=std::wstring(temp)+L"KP40V7-preview-fixture-"+std::to_wstring(GetCurrentProcessId())+L"-"+std::to_wstring(GetTickCount64());
    if(!CreateDirectoryW(cleanup.directory.c_str(),nullptr))return 20;
    reportDirectoryFixture=cleanup.directory;
    const std::wstring report=L"V7 internal synthetic preview GUI report: no device IO";
    auto payload=new std::wstring(report);
    SendMessageW(own,MSG_DONE,0,(LPARAM)payload);
    wchar_t result[160]{};GetWindowTextW(dataBox,result,160);
    if(active||previewValid||!Hidden()||finalReport!=report||result!=report)return 21;
    WIN32_FIND_DATAW data{};HANDLE find=FindFirstFileW((cleanup.directory+L"\\*.txt").c_str(),&data);
    if(find==INVALID_HANDLE_VALUE)return 22;FindClose(find);
    if(!ReadSavedExact(cleanup.directory+L"\\"+data.cFileName,report))return 23;
    std::cout<<"PASS actual Win32 owner draw and distinct center/right/left GDI pixels; actual paints="<<previewPaints.load()
             <<"; synthetic focus/state, >55ms aged/off/cancel/focus/approval/timer/range hide; exact report display and UTF16 autosave; no device IO\n";
    return 0;
}
