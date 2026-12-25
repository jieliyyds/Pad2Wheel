// Standalone, opt-in diagnostic for the exact KP40 USB receiver collection.
// No service, game, driver, firmware, profile, rumble, or factory-mode action.
// Only the documented-by-firmware 0x35 read-status packet; three attempts max.
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <setupapi.h>
#include <cfgmgr32.h>
extern "C" {
#include <hidsdi.h>
#include <hidpi.h>
}
#include <Xinput.h>
#include <tlhelp32.h>
#include <dbt.h>
#include <commdlg.h>
#include <algorithm>
#include <array>
#include <atomic>
#include <cstdint>
#include <cwctype>
#include <cstdlib>
#include <cstring>
#include <cwchar>
#include <string>
#include <vector>
#include <thread>
#include <sstream>

static constexpr const wchar_t *Title=L"北通鲲鹏40 · 六轴一次性验证";
static constexpr UINT MSG_TEXT=WM_APP+1, MSG_DONE=WM_APP+2, MSG_APPROVE=WM_APP+3;
static HWND mainWindow{},intro{},progress{},dataBox{},versionCheck{},startButton{},cancelButton{},copyButton{},saveButton{};
static HANDLE cancelEvent{},decisionEvent{};
static std::atomic<bool> active{false},approved{false},queryAttempted{false};
static std::thread worker;
static HDEVNOTIFY notification{};
static GUID hidGuid{};
static std::wstring finalReport;
struct Handle{
    HANDLE value{INVALID_HANDLE_VALUE};
    explicit Handle(HANDLE h=INVALID_HANDLE_VALUE):value(h){}
    Handle(const Handle&)=delete;Handle& operator=(const Handle&)=delete;
    ~Handle(){if(value&&value!=INVALID_HANDLE_VALUE)CloseHandle(value);}
    explicit operator bool()const{return value&&value!=INVALID_HANDLE_VALUE;}
};
struct InfoSet{
    HDEVINFO value;
    explicit InfoSet(HDEVINFO v):value(v){}
    ~InfoSet(){if(value!=INVALID_HANDLE_VALUE)SetupDiDestroyDeviceInfoList(value);}
    explicit operator bool()const{return value!=INVALID_HANDLE_VALUE;}
};
static std::wstring Up(std::wstring x){for(auto& c:x)c=(wchar_t)towupper(c);return x;}
static bool Includes(const std::wstring&s,const wchar_t *t){return s.find(t)!=std::wstring::npos;}
static bool Cancelled(){return WaitForSingleObject(cancelEvent,0)==WAIT_OBJECT_0;}
static bool Pause(DWORD ms){return WaitForSingleObject(cancelEvent,ms)==WAIT_TIMEOUT;}
static void Status(const std::wstring&s){auto p=new std::wstring(s);if(!PostMessageW(mainWindow,MSG_TEXT,0,(LPARAM)p))delete p;}

static constexpr std::array<unsigned char,16> nib={0,10,6,15,1,12,2,9,14,3,7,13,4,11,5,8};
static unsigned char Enc(unsigned char v){return (unsigned char)((nib[v>>4]<<4)|((v&15)^8));}
static unsigned char Dec(unsigned char v){auto hi=std::find(nib.begin(),nib.end(),v>>4)-nib.begin();return (unsigned char)((hi<<4)|((v&15)^8));}
using Report=std::array<unsigned char,64>;
using Six=std::array<int,6>;
static Report Request(){Report p{};p.fill(Enc(0));p[0]=2;p[1]=Enc(0x35);return p;}
enum class Reply{Other,Malformed,EchoOrZero,BadStatus,Unexpected,Sensor};
static Reply Decode(const Report& p,DWORD size,Six& axes){
    if(size!=64||p[0]!=2)return Reply::Malformed;
    if(p[1]!=Enc(0x35)){
        switch(Dec(p[1])){
            case 0x11:case 0x21:case 0x15:case 0x25:case 0x55:return Reply::Other;
            default:return Reply::Unexpected;
        }
    }
    if(p==Request())return Reply::EchoOrZero;
    for(size_t i=0;i<6;++i){
        auto w=(unsigned)(Dec(p[2+i*2])|(Dec(p[3+i*2])<<8));
        axes[i]=w>32767?(int)w-65536:(int)w;
    }
    if(!std::any_of(axes.begin(),axes.end(),[](int v){return v!=0;}))return Reply::EchoOrZero;
    // Gamepad 1.2.2 firmware fills byte14 with a mode-switch state (1..4).
    // This is an additional STRUCTURAL guard, not proof of firmware identity.
    auto status=Dec(p[14]);
    if(status<1||status>4)return Reply::BadStatus;
    return Reply::Sensor;
}
struct Identity{
    std::wstring path,root;
    DWORD slot{};
};
static bool Same(const Identity&a,const Identity&b){return !a.path.empty()&&a.path==b.path&&a.root==b.root&&a.slot==b.slot;}
static std::wstring Id(DEVINST d){
    wchar_t id[MAX_DEVICE_ID_LEN]{};
    return CM_Get_Device_IDW(d,id,MAX_DEVICE_ID_LEN,0)==CR_SUCCESS?Up(id):L"";
}
static bool TargetModel(const std::wstring& id){
    auto k=id.find(L"VID_20BC&PID_5127");
    if(k==std::wstring::npos)return false;
    k+=wcslen(L"VID_20BC&PID_5127");
    return k==id.size()||id[k]==L'&'||id[k]==L'\\'||id[k]==L'#';
}
static bool Prefix(const std::wstring&s,const wchar_t *p){return s.rfind(p,0)==0;}
static std::wstring PhysicalRoot(DEVINST d){
    std::wstring highest;std::vector<DEVINST> seen;
    for(int i=0;i<32;++i){
        if(std::find(seen.begin(),seen.end(),d)!=seen.end())return L"";
        seen.push_back(d);auto id=Id(d);if(id.empty())return L"";
        if(!TargetModel(id)){
            // Only an independently verified USB hub/root marks the end.
            if(Prefix(id,L"USB\\")&&!Includes(id,L"VID_20BC")&&!Includes(id,L"VID_20DD")&&
                (Includes(id,L"ROOT_HUB")||(Includes(id,L"VID_")&&Includes(id,L"PID_"))))return highest;
            return L"";
        }
        if(!Prefix(id,L"USB\\")&&!Prefix(id,L"HID\\")&&!Prefix(id,L"XUSB\\")&&!Prefix(id,L"XBOXGIP\\"))return L"";
        if(Prefix(id,L"USB\\")&&!Includes(id,L"&MI_"))highest=id;
        DEVINST parent{};
        if(CM_Get_Parent(&parent,d,0)!=CR_SUCCESS)return L"";
        d=parent;
    }
    return L"";
}
static bool SingleSlot(DWORD& slot,XINPUT_GAMEPAD* state=nullptr){
    int found=-1;
    for(DWORD i=0;i<4;++i){
        XINPUT_STATE x{};DWORD rc=XInputGetState(i,&x);
        if(rc==ERROR_DEVICE_NOT_CONNECTED)continue;
        if(rc!=ERROR_SUCCESS||found>=0)return false;
        found=(int)i;if(state)*state=x.Gamepad;
    }
    if(found<0)return false;slot=(DWORD)found;return true;
}
static bool Descriptor(HANDLE h){
    HIDD_ATTRIBUTES a{};a.Size=sizeof(a);
    if(!HidD_GetAttributes(h,&a)||a.VendorID!=0x20BC||a.ProductID!=0x5127||a.VersionNumber!=0x0100)return false;
    PHIDP_PREPARSED_DATA data{};
    if(!HidD_GetPreparsedData(h,&data))return false;
    HIDP_CAPS caps{};bool ok=HidP_GetCaps(data,&caps)==HIDP_STATUS_SUCCESS &&
        caps.UsagePage==0x00ff&&caps.Usage==3&&caps.InputReportByteLength==64&&caps.OutputReportByteLength==64&&caps.FeatureReportByteLength==0;
    bool any=false;
    if(ok){
        USHORT n=caps.NumberInputValueCaps;
        if(n>256)ok=false;
        else if(n){
            std::vector<HIDP_VALUE_CAPS> v(n);
            if(HidP_GetValueCaps(HidP_Input,v.data(),&n,data)!=HIDP_STATUS_SUCCESS||n>v.size())ok=false;
            else for(USHORT i=0;i<n;++i){any=true;ok=ok&&v[i].ReportID==2&&v[i].UsagePage==0x00ff;}
        }
        n=caps.NumberInputButtonCaps;
        if(n>256)ok=false;
        else if(n){
            std::vector<HIDP_BUTTON_CAPS> v(n);
            if(HidP_GetButtonCaps(HidP_Input,v.data(),&n,data)!=HIDP_STATUS_SUCCESS||n>v.size())ok=false;
            else for(USHORT i=0;i<n;++i){any=true;ok=ok&&v[i].ReportID==2&&v[i].UsagePage==0x00ff;}
        }
    }
    HidD_FreePreparsedData(data);return ok&&any;
}
static bool BusyPrograms(){
    Handle snap(CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS,0));if(!snap)return true;
    PROCESSENTRY32W p{};p.dwSize=sizeof(p);
    if(!Process32FirstW(snap.value,&p))return true;
    do{
        auto s=Up(p.szExeFile);
        if(s==L"BETOPGAME.EXE"||s==L"AIPAN70.EXE"||s==L"PAD2WHEEL.EXE"||s==L"G7PRO.EXE"||
            s==L"G7PRO.MOTION.EXE"||s==L"BETOPFIRMWAREEXT.EXE")return true;
    }while(Process32NextW(snap.value,&p));
    return GetLastError()!=ERROR_NO_MORE_FILES;
}
// Exact physical topology and unique XInput logical slot. Never derive physical
// ownership from a slot index alone. The guided movement correlation is separate.
static bool Gate(Identity& result,HANDLE existing=INVALID_HANDLE_VALUE){
    if(Cancelled()||BusyPrograms())return false;
    DWORD slot{};if(!SingleSlot(slot))return false;
    InfoSet nodes(SetupDiGetClassDevsW(nullptr,nullptr,nullptr,DIGCF_ALLCLASSES|DIGCF_PRESENT));if(!nodes)return false;
    std::wstring root;bool mi0=false,mi1=false;
    for(DWORD i=0;;++i){
        SP_DEVINFO_DATA n{};n.cbSize=sizeof(n);
        if(!SetupDiEnumDeviceInfo(nodes.value,i,&n)){if(GetLastError()!=ERROR_NO_MORE_ITEMS)return false;break;}
        auto id=Id(n.DevInst);if(id.empty())return false;
        if(!TargetModel(id)){
            // Refuse any other known BETOP or G7 physical endpoint. Ignore
            // unrelated keyboard/mouse and the player's virtual vJoy.
            if((Includes(id,L"VID_20BC&PID_")||Includes(id,L"VID_20DD&PID_")||Includes(id,L"VID_3537&PID_"))&&
                (Prefix(id,L"USB\\")||Prefix(id,L"HID\\")||Prefix(id,L"BTHENUM\\")))return false;
            continue;
        }
        auto thisRoot=PhysicalRoot(n.DevInst);if(thisRoot.empty())return false;
        if(root.empty())root=thisRoot;else if(root!=thisRoot)return false;
        if(Prefix(id,L"USB\\")&&Includes(id,L"&MI_00")){
            wchar_t service[80]{};DWORD type{},needed{};
            if(!SetupDiGetDeviceRegistryPropertyW(nodes.value,&n,SPDRP_SERVICE,&type,(PBYTE)service,sizeof(service),&needed))return false;
            auto serviceName=Up(service);if(serviceName!=L"XUSB22"&&serviceName!=L"XUSB21"&&serviceName!=L"XUSB")return false;
            mi0=true;
        }
        if(Prefix(id,L"USB\\")&&Includes(id,L"&MI_01"))mi1=true;
    }
    if(root.empty()||!mi0||!mi1)return false;
    InfoSet hids(SetupDiGetClassDevsW(&hidGuid,nullptr,nullptr,DIGCF_PRESENT|DIGCF_DEVICEINTERFACE));if(!hids)return false;
    std::wstring path;
    for(DWORD i=0;;++i){
        SP_DEVICE_INTERFACE_DATA iface{};iface.cbSize=sizeof(iface);
        if(!SetupDiEnumDeviceInterfaces(hids.value,nullptr,&hidGuid,i,&iface)){
            if(GetLastError()!=ERROR_NO_MORE_ITEMS)return false;break;
        }
        DWORD bytes{};
        SetupDiGetDeviceInterfaceDetailW(hids.value,&iface,nullptr,0,&bytes,nullptr);
        if(bytes<sizeof(SP_DEVICE_INTERFACE_DETAIL_DATA_W)||bytes>65536)return false;
        std::vector<unsigned char> storage(bytes);
        auto detail=reinterpret_cast<SP_DEVICE_INTERFACE_DETAIL_DATA_W*>(storage.data());
        detail->cbSize=sizeof(SP_DEVICE_INTERFACE_DETAIL_DATA_W);
        SP_DEVINFO_DATA n{};n.cbSize=sizeof(n);
        if(!SetupDiGetDeviceInterfaceDetailW(hids.value,&iface,detail,bytes,nullptr,&n))return false;
        auto id=Id(n.DevInst);
        if(!TargetModel(id)||!Includes(id,L"&MI_01"))continue;
        if(PhysicalRoot(n.DevInst)!=root||!path.empty())return false;
        std::wstring candidate=detail->DevicePath;
        if(existing!=INVALID_HANDLE_VALUE){
            // An existing *exclusive* handle cannot be reopened even for
            // metadata on all drivers. Compare topology/path, validate caps on it.
            if(!Descriptor(existing))return false;
        }else{
            Handle meta(CreateFileW(candidate.c_str(),0,FILE_SHARE_READ|FILE_SHARE_WRITE,nullptr,OPEN_EXISTING,0,nullptr));
            if(!meta||!Descriptor(meta.value))return false;
        }
        path=candidate;
    }
    if(path.empty())return false;
    result={Up(path),root,slot};return true;
}
static bool Recheck(const Identity& exact,HANDLE h=INVALID_HANDLE_VALUE){
    Identity next;return Gate(next,h)&&Same(exact,next);
}
struct AxisStats{
    int n{};std::array<int,6> lo{},hi{};std::array<long long,6> sum{};
    void Add(const std::array<int,6>& p){
        for(size_t i=0;i<p.size();++i){lo[i]=n?std::min(lo[i],p[i]):p[i];hi[i]=n?std::max(hi[i],p[i]):p[i];sum[i]+=p[i];}++n;
    }
    int Span(size_t i)const{return n?hi[i]-lo[i]:0;}
    int Mean(size_t i)const{return n?(int)(sum[i]/n):0;}
};
static bool Observe(const Identity& id,DWORD duration,AxisStats& s){
    if(!Recheck(id))return false;
    ULONGLONG begin=GetTickCount64();
    while(GetTickCount64()-begin<duration){
        DWORD slot{};XINPUT_GAMEPAD p{};
        if(Cancelled()||!SingleSlot(slot,&p)||slot!=id.slot)return false;
        s.Add({p.bLeftTrigger,p.bRightTrigger,p.sThumbLX,p.sThumbLY,p.sThumbRX,p.sThumbRY});
        if(!Pause(45))return false;
    }
    return s.n>=4&&Recheck(id);
}
static bool ActiveMapping(const AxisStats& base,const AxisStats& right,const AxisStats& left){
    if(base.n<4||right.n<4||left.n<4||base.Span(2)>5000||std::abs(base.Mean(2))>7000)return false;
    for(auto p:{&base,&right,&left})
        if(p->hi[0]>3||p->hi[1]>3||p->Span(4)>3000||p->Span(5)>3000)return false;
    int r=right.Mean(2)-base.Mean(2),l=left.Mean(2)-base.Mean(2);
    return std::abs(r)>=5000&&std::abs(l)>=5000&&((r>0&&l<0)||(r<0&&l>0));
}
enum class Io{Complete,Timeout,Interrupted,Error};
static Io Transfer(HANDLE h,Report& bytes,bool write,DWORD timeout,DWORD& n){
    n=0;if(Cancelled())return Io::Interrupted;
    Handle event(CreateEventW(nullptr,TRUE,FALSE,nullptr));if(!event)return Io::Error;
    OVERLAPPED ov{};ov.hEvent=event.value;
    BOOL ok=write?WriteFile(h,bytes.data(),(DWORD)bytes.size(),&n,&ov):ReadFile(h,bytes.data(),(DWORD)bytes.size(),&n,&ov);
    if(ok)return Io::Complete;
    if(GetLastError()!=ERROR_IO_PENDING)return Io::Error;
    HANDLE choices[]={cancelEvent,event.value};
    DWORD w=WaitForMultipleObjects(2,choices,FALSE,timeout);
    if(w==WAIT_OBJECT_0+1)return GetOverlappedResult(h,&ov,&n,FALSE)?Io::Complete:Io::Error;
    // The pending operation must be retired before its stack buffer/event
    // goes away. No retry and no next write after timeout/cancellation.
    CancelIoEx(h,&ov);
    if(WaitForSingleObject(event.value,1000)==WAIT_TIMEOUT)
        Status(L"已停止后续请求；正在等待 Windows 完成这次只读/状态请求取消。");
    BOOL retired=GetOverlappedResult(h,&ov,&n,TRUE);
    DWORD retireError=retired?ERROR_SUCCESS:GetLastError();
    if(Cancelled())return Io::Interrupted;
    // A completion can win the cancellation race. Never silently discard
    // that frame (it might be an old 0x35) just because the wait timed out.
    if(retired)return Io::Complete;
    if(w==WAIT_TIMEOUT&&retireError==ERROR_OPERATION_ABORTED)return Io::Timeout;
    return Io::Error;
}
enum class QueryResult{Valid,Guard,EchoOrZero,Timeout,ReadFault,WriteFault,PriorResponse,BadStatus};
static bool PriorAcceptable(Reply reply){return reply==Reply::Other;}
static QueryResult DrainPrior(const Identity& id,HANDLE h,const wchar_t* action,bool moving){
    // Two independent bounded response windows, before EVERY send. A 0x35
    // packet here is unsolicited/stale/periodic and invalidates correlation.
    for(int window=0;window<2;++window){
        if(!Recheck(id,h))return QueryResult::Guard;
        if(window==1)Status(action); // motion starts DURING the final drain; no unobserved delay before the write.
        ULONGLONG begin=GetTickCount64(),budget=window==0?900:1500;
        unsigned frames=0;AxisStats movement{};
        while(GetTickCount64()-begin<budget){
            DWORD slot{};XINPUT_GAMEPAD pad{};
            if(Cancelled()||!SingleSlot(slot,&pad)||slot!=id.slot)return QueryResult::Guard;
            if(window==1)movement.Add({pad.bLeftTrigger,pad.bRightTrigger,pad.sThumbLX,pad.sThumbLY,pad.sThumbRX,pad.sThumbRY});
            DWORD n{};Report p{};Six sample{};
            auto elapsed=GetTickCount64()-begin;
            auto io=Transfer(h,p,false,(DWORD)(elapsed<budget?std::min<ULONGLONG>(100,budget-elapsed):0),n);
            if(io==Io::Timeout)continue;
            if(io!=Io::Complete||++frames>256)return QueryResult::ReadFault;
            auto type=Decode(p,n,sample);
            if(type==Reply::EchoOrZero||type==Reply::Sensor||type==Reply::BadStatus)return QueryResult::PriorResponse;
            if(!PriorAcceptable(type))return QueryResult::ReadFault;
        }
        if(window==1&&moving&&(movement.n<3||movement.Span(2)<2000||movement.hi[0]>3||
            movement.hi[1]>3||movement.Span(4)>3000||movement.Span(5)>3000))return QueryResult::Guard;
    }
    return QueryResult::Valid;
}
static bool SendPermitted(bool consent,bool cancelled,int attempts,bool sameSlot,bool otherProgram){
    return consent&&!cancelled&&attempts>=0&&attempts<3&&sameSlot&&!otherProgram;
}
static QueryResult OneQuery(const Identity& id,HANDLE h,Six& output,int& attempts,DWORD& responseMs){
    // Full physical revalidation was made just before the second drain.
    // Use immediate guards here to avoid leaving an unobserved stale-frame
    // window while enumerating PnP nodes again.
    DWORD slot{};bool same=SingleSlot(slot)&&slot==id.slot;
    if(!SendPermitted(approved.load(),Cancelled(),attempts,same,BusyPrograms()))return QueryResult::Guard;
    if(Cancelled())return QueryResult::Guard;
    DWORD n{};auto request=Request();++attempts;queryAttempted=true;
    ULONGLONG start=GetTickCount64();
    if(Transfer(h,request,true,300,n)!=Io::Complete||n!=64)return QueryResult::WriteFault;
    for(int i=0;i<100&&GetTickCount64()-start<900;++i){
        DWORD observed{};if(Cancelled()||!SingleSlot(observed)||observed!=id.slot)return QueryResult::Guard;
        Report bytes{};
        auto elapsed=GetTickCount64()-start;
        DWORD remaining=elapsed<900?(DWORD)std::min<ULONGLONG>(100,900-elapsed):0;
        auto io=Transfer(h,bytes,false,remaining,n);
        if(io==Io::Timeout)continue;
        if(io!=Io::Complete)return QueryResult::ReadFault;
        auto r=Decode(bytes,n,output);
        if(r==Reply::Malformed||r==Reply::Unexpected)return QueryResult::ReadFault;
        if(r==Reply::EchoOrZero)return QueryResult::EchoOrZero;
        if(r==Reply::BadStatus)return QueryResult::BadStatus;
        if(r==Reply::Sensor){
            responseMs=(DWORD)(GetTickCount64()-start);
            if(responseMs>900)return QueryResult::Timeout;
            return Recheck(id,h)?QueryResult::Valid:QueryResult::Guard;
        }
    }
    return QueryResult::Timeout;
}
static const wchar_t* QueryText(QueryResult r){
    switch(r){
        case QueryResult::Valid:return L"取得非零候选六轴响应";
        case QueryResult::Guard:return L"请求已停止：安全门禁/设备/取消状态变化";
        case QueryResult::EchoOrZero:return L"首个精确响应为回显或六轴全零，停止";
        case QueryResult::Timeout:return L"未等到精确状态响应，停止";
        case QueryResult::WriteFault:return L"写入状态不确定或失败，停止且不重试";
        case QueryResult::PriorResponse:return L"查询前已有0x35旧帧/自发报告，无法归因，停止";
        case QueryResult::BadStatus:return L"响应模式状态与已知固件结构不一致，停止";
        default:return L"读取不完整或中断，停止";
    }
}
static void ReportDone(std::wostringstream& log){
    auto value=new std::wstring(log.str());
    if(!PostMessageW(mainWindow,MSG_DONE,0,(LPARAM)value))delete value;
}
static void Run(){
    std::wostringstream log;
    log<<L"KP40 真实六轴 · 独立一次性诊断\r\n"
       <<L"玩家自述已核对手柄固件1.2.2/接收器1.1.8（USB REV0100 不等于固件版本）。\r\n"
       <<L"只测已启用的原有官方体感映射；经单独确认才允许向唯一接口写入最多3个已核对的读取请求，无工厂/固件/配对/配置/驱动操作，不输出 vJoy。\r\n"
       <<L"所有数据仅为汇总，不含设备路径/序列号、绝对样本或原始帧。\r\n";
    int attempts=0;
    auto done=[&](const wchar_t* reason){log<<reason<<L"\r\n状态查询尝试次数="<<attempts<<L"（最多3；不保证每次写入成功）\r\n";ReportDone(log);};
    Handle global(CreateMutexW(nullptr,FALSE,L"Global\\OpenBot.G7ProWheelM1.Control"));
    if(!global){done(L"无法确认其他方向盘实例未占用，未查询。");return;}
    auto got=WaitForSingleObject(global.value,0);
    if(got!=WAIT_OBJECT_0&&got!=WAIT_ABANDONED){done(L"另一方向盘程序正在使用设备，未查询。");return;}
    struct Release{HANDLE h;~Release(){ReleaseMutex(h);}} release{global.value};
    Identity id;
    Status(L"正在核对唯一接收器、XInput槽和关闭的官方软件…");
    if(!Gate(id)){done(L"安全门禁未通过：请核对仅一只 20BC:5127 REV0100、已关闭官方软件/旧版 Pad2Wheel、无其他手柄。未查询。");return;}
    log<<L"门禁：唯一可确认 USB 根 / MI_01 00FF:0003 / 64:64:0 / ID02 / 单一 XInput 槽。\r\n";
    AxisStats baseline,right,left;
    Status(L"1/3 只读预检：摆正静止，松开摇杆、扳机和按键（1.3秒）");
    if(!Observe(id,1300,baseline)){done(L"静止观察失败或取消，未查询。");return;}
    Status(L"2/3 只读预检：不要摸摇杆，向右转手柄并保持（2.5秒）");
    if(!Observe(id,2500,right)){done(L"右转观察失败或取消，未查询。");return;}
    Status(L"3/3 只读预检：不要摸摇杆，向左转手柄并保持（3秒）");
    if(!Observe(id,3000,left)){done(L"左转观察失败或取消，未查询。");return;}
    log<<L"只读预检 LX：静止跨度="<<baseline.Span(2)<<L" 右/左相对静止均值差="<<right.Mean(2)-baseline.Mean(2)
       <<L"/"<<left.Mean(2)-baseline.Mean(2)<<L"；只证明映射可能仍活跃，不是六轴或角度。\r\n";
    if(!ActiveMapping(baseline,right,left)){done(L"原映射活跃条件未通过；为安全不查询、不要求改变配置。");return;}
    if(!Recheck(id)){done(L"设备状态变更，未查询。");return;}
    log<<L"活跃条件通过：无需修改设备或配置。\r\n";
    PostMessageW(mainWindow,MSG_APPROVE,0,0);
    HANDLE approvals[]={cancelEvent,decisionEvent};
    if(WaitForMultipleObjects(2,approvals,FALSE,INFINITE)!=WAIT_OBJECT_0+1||!approved.load()||Cancelled()){
        done(L"用户未授权定向查询，未查询。");return;
    }
    // No shared writer: exclusive open. This cannot start or modify the app.
    Handle h(CreateFileW(id.path.c_str(),GENERIC_READ|GENERIC_WRITE,0,nullptr,OPEN_EXISTING,FILE_FLAG_OVERLAPPED,nullptr));
    if(!h||!Recheck(id,h.value)){done(L"厂商接口独占访问失败/描述符变更；不抢占其他软件，不查询。");return;}
    std::array<Six,3> values{};int count=0;
    const std::array<const wchar_t*,3> hints={
        L"六轴 1/3：现在缓慢持续向右旋转，不碰摇杆（勿停住）",
        L"六轴 2/3：现在缓慢持续向左旋转，不碰摇杆（勿停住）",
        L"六轴 3/3：改变手柄倾斜方向并保持姿态，勿碰摇杆"};
    QueryResult failure=QueryResult::Valid;
    for(size_t i=0;i<hints.size();++i){
        Status(L"正在排除旧35、自发响应（两个有界窗口约2.4秒），暂时不动作…");
        auto prior=DrainPrior(id,h.value,hints[i],i<2);
        if(prior!=QueryResult::Valid){failure=prior;break;}
        DWORD responseMs{};
        auto r=OneQuery(id,h.value,values[i],attempts,responseMs);
        if(r!=QueryResult::Valid){failure=r;break;}
        log<<L"查询"<<i+1<<L"：完整非零、状态字段1..4，写入开始至响应≤"<<responseMs<<L" ms（不代表传感器采样延迟），查询前两个有界窗口无0x35。\r\n";
        ++count;
    }
    // Release exclusive handle before the final passive pedal check.
    CloseHandle(h.value);h.value=INVALID_HANDLE_VALUE;
    log<<L"精确非零候选响应数="<<count<<L"\r\n";
    if(count<3){
        if(count==2)for(size_t j=0;j<6;++j)
            log<<(j<3?L"GYR":L"ACC")<<(j%3+1)<<L" 反向相对首次右转差="<<values[1][j]-values[0][j]<<L"（候选固件数值）。\r\n";
        log<<L"定向查询已经停止，保留已取得的差分证据；未继续请求或改变配置。\r\n";
        done(QueryText(failure));return;
    }
    int changed=0;
    for(size_t j=0;j<6;++j){
        int span=std::max({values[0][j],values[1][j],values[2][j]})-std::min({values[0][j],values[1][j],values[2][j]});
        if(span)++changed;
        log<<(j<3?L"GYR":L"ACC")<<(j%3+1)<<L" 跨度="<<span<<L"；反向/保持变姿相对首次右转差="
           <<values[1][j]-values[0][j]<<L"/"<<values[2][j]-values[0][j]<<L"（固件数值，不是角度/比例）。\r\n";
    }
    log<<L"变化候选轴数="<<changed<<L"；有限帧只证实数据响应，不能保证真实物理轴、单位、频率或游戏可用。\r\n";
    Status(L"最后只读检查：手柄摆正，分别按下/松开 LT、RT（3秒）");
    AxisStats pedals{};
    if(!Observe(id,3000,pedals)){done(L"最后油刹对照未完成。");return;}
    log<<L"油刹 XInput 相同槽：LT跨度="<<pedals.Span(0)<<L"；RT跨度="<<pedals.Span(1)<<L"。\r\n";
    done(changed?L"候选六轴出现变化，需开发者进一步核对。":L"候选数据未见动作变化，不能宣布已支持。");
}
static int SelfTest(){
    for(unsigned i=0;i<256;++i)if(Dec(Enc((unsigned char)i))!=i)return 1;
    auto p=Request();if(p[0]!=2||p[1]!=0xfd||p[2]!=0x08||Enc(0x45)!=0x1d)return 2;
    Six axes{};if(Decode(p,64,axes)!=Reply::EchoOrZero||Decode(p,63,axes)!=Reply::Malformed)return 3;
    p[1]=Enc(0x25);if(Decode(p,64,axes)!=Reply::Other)return 4;
    p[1]=Enc(0x35);p[2]=Enc(0x34);p[3]=Enc(0x12);p[4]=Enc(0x00);p[5]=Enc(0x80);
    if(Decode(p,64,axes)!=Reply::BadStatus)return 10;
    p[14]=Enc(1);
    if(Decode(p,64,axes)!=Reply::Sensor||axes[0]!=0x1234||axes[1]!=-32768)return 5;
    if(PriorAcceptable(Decode(p,64,axes)))return 11;
    p=Request();p[14]=Enc(2);if(Decode(p,64,axes)!=Reply::EchoOrZero)return 12;
    p[1]=Enc(0x45);if(Decode(p,64,axes)!=Reply::Unexpected)return 13;
    AxisStats b{},r{},l{};
    for(int i=0;i<20;++i){
        b.Add({0,0,3,-4,0,0});r.Add({0,0,16000,0,0,0});l.Add({0,0,-15000,0,0,0});
    }
    if(!ActiveMapping(b,r,l)||ActiveMapping(b,r,r))return 6;
    l.Add({255,0,-15000,0,0,0});if(ActiveMapping(b,r,l))return 7;
    if(!TargetModel(L"HID\\VID_20BC&PID_5127&MI_01\\fixture")||TargetModel(L"USB\\VID_20BC&PID_51270\\fixture"))return 8;
    Identity a{L"A",L"ROOT",0},same{L"A",L"ROOT",0},other{L"A",L"ROOT",1};
    if(!Same(a,same)||Same(a,other))return 9;
    if(!SendPermitted(true,false,2,true,false)||SendPermitted(false,false,0,true,false)||
       SendPermitted(true,true,0,true,false)||SendPermitted(true,false,3,true,false)||
       SendPermitted(true,false,0,false,false)||SendPermitted(true,false,0,true,true))return 14;
    return 0;
}
static HFONT font{};
static HWND Ctrl(const wchar_t* cls,const wchar_t* text,DWORD style,int x,int y,int w,int h,int id=0,DWORD ex=0){
    HWND child=CreateWindowExW(ex,cls,text,WS_CHILD|WS_VISIBLE|style,x,y,w,h,mainWindow,(HMENU)(INT_PTR)id,GetModuleHandleW(nullptr),nullptr);
    if(child)SendMessageW(child,WM_SETFONT,(WPARAM)font,TRUE);return child;
}
static void SetWorking(bool isWorking){EnableWindow(startButton,!isWorking&&!queryAttempted&&SendMessageW(versionCheck,BM_GETCHECK,0,0)==BST_CHECKED);EnableWindow(versionCheck,!isWorking&&!queryAttempted);EnableWindow(cancelButton,isWorking);EnableWindow(copyButton,!isWorking&&!finalReport.empty());EnableWindow(saveButton,!isWorking&&!finalReport.empty());}
static void Save(){
    wchar_t name[MAX_PATH]=L"KP40-六轴诊断.txt";OPENFILENAMEW o{};o.lStructSize=sizeof(o);o.hwndOwner=mainWindow;
    o.lpstrFile=name;o.nMaxFile=MAX_PATH;o.lpstrFilter=L"文本文件\0*.txt\0\0";o.lpstrDefExt=L"txt";o.Flags=OFN_OVERWRITEPROMPT|OFN_PATHMUSTEXIST;
    if(!GetSaveFileNameW(&o))return;
    Handle f(CreateFileW(name,GENERIC_WRITE,0,nullptr,CREATE_ALWAYS,FILE_ATTRIBUTE_NORMAL,nullptr));
    if(!f){MessageBoxW(mainWindow,L"未能保存，请尝试复制报告。",Title,MB_OK|MB_ICONWARNING);return;}
    DWORD n{};const unsigned short bom=0xFEFF;
    bool ok=WriteFile(f.value,&bom,2,&n,nullptr)&&n==2;
    DWORD bytes=(DWORD)(finalReport.size()*sizeof(wchar_t));
    ok=ok&&WriteFile(f.value,finalReport.data(),bytes,&n,nullptr)&&n==bytes;
    MessageBoxW(mainWindow,ok?L"报告已保存，可手动发送给开发者。":L"保存失败，可复制报告。",Title,MB_OK|MB_ICONINFORMATION);
}
static void Copy(){
    if(!OpenClipboard(mainWindow))return;
    HGLOBAL h=GlobalAlloc(GMEM_MOVEABLE,(finalReport.size()+1)*sizeof(wchar_t));
    if(h){void* p=GlobalLock(h);if(p){memcpy(p,finalReport.c_str(),(finalReport.size()+1)*sizeof(wchar_t));GlobalUnlock(h);
        EmptyClipboard();if(!SetClipboardData(CF_UNICODETEXT,h))GlobalFree(h);
    }else GlobalFree(h);}
    CloseClipboard();
}
static LRESULT CALLBACK Wnd(HWND hwnd,UINT msg,WPARAM w,LPARAM l){
    switch(msg){
    case WM_CREATE:{
        mainWindow=hwnd;
        font=CreateFontW(-17,0,0,0,FW_NORMAL,FALSE,FALSE,FALSE,DEFAULT_CHARSET,OUT_DEFAULT_PRECIS,CLIP_DEFAULT_PRECIS,CLEARTYPE_QUALITY,DEFAULT_PITCH,L"Microsoft YaHei UI");
        intro=Ctrl(L"STATIC",L"只测已开启的原有体感→左摇杆映射。关闭 iControl、游戏和 Pad2Wheel；只留这只 2.4G 接收器。不要改变配对、模式、固件或配置。",0,20,18,650,64);
        versionCheck=Ctrl(L"BUTTON",L"已核对手柄固件1.2.2 / 接收器1.1.8（不确定，请勿开始或升级）",BS_AUTOCHECKBOX,20,79,650,32,5);
        progress=Ctrl(L"STATIC",L"勾选后点击开始。活跃条件通过才会询问是否读取六轴。",0,20,116,650,53);
        dataBox=Ctrl(L"EDIT",L"报告将在本窗口显示。",ES_MULTILINE|ES_READONLY|WS_VSCROLL|ES_AUTOVSCROLL,20,175,650,185,0,WS_EX_CLIENTEDGE);
        startButton=Ctrl(L"BUTTON",L"开始只读预检",BS_DEFPUSHBUTTON,20,378,156,45,1);
        cancelButton=Ctrl(L"BUTTON",L"取消",BS_PUSHBUTTON,183,378,96,45,2);
        copyButton=Ctrl(L"BUTTON",L"复制报告",BS_PUSHBUTTON,386,378,120,45,3);
        saveButton=Ctrl(L"BUTTON",L"保存报告",BS_PUSHBUTTON,516,378,154,45,4);
        SetWorking(false);
        DEV_BROADCAST_DEVICEINTERFACE_W f{};f.dbcc_size=sizeof(f);f.dbcc_devicetype=DBT_DEVTYP_DEVICEINTERFACE;f.dbcc_classguid=hidGuid;
        notification=RegisterDeviceNotificationW(hwnd,&f,DEVICE_NOTIFY_WINDOW_HANDLE);return 0;
    }
    case WM_COMMAND:
        if(LOWORD(w)==5&&!active.load()){SetWorking(false);return 0;}
        if(LOWORD(w)==1&&!active.load()&&!queryAttempted.load()&&SendMessageW(versionCheck,BM_GETCHECK,0,0)==BST_CHECKED){
            if(worker.joinable())worker.join();finalReport.clear();SetWindowTextW(dataBox,L"");
            if(!notification){SetWindowTextW(progress,L"无法订阅设备变更，已拒绝采样。");return 0;}
            ResetEvent(cancelEvent);ResetEvent(decisionEvent);approved=false;active=true;SetWorking(true);
            worker=std::thread([](){
                try{Run();}catch(...){
                    auto t=new std::wstring(L"诊断异常结束。未继续请求；无法确认已经发送的请求次数。");
                    if(!PostMessageW(mainWindow,MSG_DONE,0,(LPARAM)t))delete t;
                }
            });return 0;
        }
        if(LOWORD(w)==2&&active){SetEvent(cancelEvent);SetWindowTextW(progress,L"正在结束，请稍候…");return 0;}
        if(LOWORD(w)==3&&!active)Copy();
        if(LOWORD(w)==4&&!active)Save();
        return 0;
    case MSG_TEXT:{auto text=(std::wstring*)l;if(!Cancelled())SetWindowTextW(progress,text->c_str());delete text;return 0;}
    case MSG_APPROVE:
        if(!Cancelled()){
            int answer=MessageBoxW(hwnd,L"已观察到原有左摇杆映射随手柄旋转变化。是否允许一次性向唯一厂商接口发出最多 3 次已核实的 0x35 状态读取？\n不切换模式、不改配置、不进入工厂。若首个响应全零、回显或异常，立即停止。",
                Title,MB_YESNO|MB_ICONQUESTION|MB_DEFBUTTON2);
            approved=answer==IDYES&&!Cancelled();
        }
        if(!approved)SetEvent(cancelEvent);SetEvent(decisionEvent);return 0;
    case MSG_DONE:{
        auto t=(std::wstring*)l;finalReport=*t;delete t;active=false;
        SetWindowTextW(dataBox,finalReport.c_str());SetWindowTextW(progress,L"已结束。请预览并复制或保存报告；不自动发送。");
        SetWorking(false);return 0;
    }
    case WM_DEVICECHANGE:
        if(active&&(w==DBT_DEVICEARRIVAL||w==DBT_DEVICEREMOVECOMPLETE||w==DBT_DEVNODES_CHANGED))SetEvent(cancelEvent);
        return TRUE;
    case WM_CLOSE:
        if(active){SetEvent(cancelEvent);SetWindowTextW(progress,L"正在结束，完成后再关闭。");return 0;}
        DestroyWindow(hwnd);return 0;
    case WM_DESTROY:
        if(notification)UnregisterDeviceNotification(notification);
        if(font)DeleteObject(font);
        PostQuitMessage(0);return 0;
    }
    return DefWindowProcW(hwnd,msg,w,l);
}
int WINAPI wWinMain(HINSTANCE instance,HINSTANCE,LPWSTR args,int show){
    if(args&&wcscmp(args,L"--selftest")==0)return SelfTest();
    Handle single(CreateMutexW(nullptr,TRUE,L"Local\\KP40.SixAxisDiagnostic.Single"));
    if(!single||GetLastError()==ERROR_ALREADY_EXISTS)return 1;
    Handle cancel(CreateEventW(nullptr,TRUE,FALSE,nullptr)),decision(CreateEventW(nullptr,TRUE,FALSE,nullptr));
    if(!cancel||!decision)return 1;cancelEvent=cancel.value;decisionEvent=decision.value;
    HidD_GetHidGuid(&hidGuid);WNDCLASSW c{};c.hInstance=instance;c.lpfnWndProc=Wnd;c.hbrBackground=(HBRUSH)(COLOR_WINDOW+1);
    c.lpszClassName=L"KP40SixAxisDiagnostic";c.hCursor=LoadCursorW(nullptr,IDC_ARROW);c.hIcon=LoadIconW(nullptr,IDI_APPLICATION);
    if(!RegisterClassW(&c))return 1;
    HWND h=CreateWindowW(c.lpszClassName,Title,WS_OVERLAPPED|WS_CAPTION|WS_SYSMENU|WS_MINIMIZEBOX,
        CW_USEDEFAULT,CW_USEDEFAULT,712,486,nullptr,nullptr,instance,nullptr);
    if(!h)return 1;ShowWindow(h,show);UpdateWindow(h);
    MSG m{};while(GetMessageW(&m,nullptr,0,0)>0){TranslateMessage(&m);DispatchMessageW(&m);}
    if(worker.joinable()){SetEvent(cancelEvent);worker.join();}
    return (int)m.wParam;
}
