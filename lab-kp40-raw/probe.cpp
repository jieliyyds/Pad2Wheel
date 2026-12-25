// Standalone, opt-in diagnostic for the exact KP40 USB receiver collection.
// No service, game, driver, firmware, profile, rumble, or factory-mode action.
// Only the documented-by-firmware 0x35 read-status packet; three attempts max.
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <setupapi.h>
#include <cfgmgr32.h>
#include <bcrypt.h>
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
#include <utility>
#include "preflight.h"
#include "preflight_selftest.h"

static constexpr const wchar_t *Title=L"北通鲲鹏40 · 六轴一次性验证";
static constexpr UINT MSG_TEXT=WM_APP+1, MSG_DONE=WM_APP+2, MSG_APPROVE=WM_APP+3, MSG_HELP=WM_APP+4, MSG_HELP_HIDE=WM_APP+5, MSG_STAGE_READY=WM_APP+6;
static HWND mainWindow{},intro{},progress{},dataBox{},versionCheck{},startButton{},cancelButton{},copyButton{},saveButton{},helpText{},helpCheck{},helpWait{};
static HANDLE cancelEvent{},decisionEvent{},helperEvent{},stageEvent{};
static std::atomic<bool> active{false},approved{false},queryAttempted{false},resolvingOfficial{false};
static std::atomic<int> helperAction{0};
static std::atomic<unsigned long> stageSerial{0},stagePresented{0};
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

// UI receives ownership of StageOffer. No stack pointer is posted.
struct StageOffer{unsigned long serial;std::wstring text;};
static bool StageVisible(const std::wstring& text,DWORD timeout=3000){
    if(Cancelled()||!stageEvent)return false;
    ResetEvent(stageEvent);
    const auto serial=++stageSerial;
    auto p=new StageOffer{serial,text};
    if(!PostMessageW(mainWindow,MSG_STAGE_READY,0,(LPARAM)p)){delete p;return false;}
    HANDLE waits[]={cancelEvent,stageEvent};
    const auto start=GetTickCount64();
    while(GetTickCount64()-start<timeout){
        const auto elapsed=GetTickCount64()-start;
        if(elapsed>=timeout)break;
        DWORD wait=WaitForMultipleObjects(2,waits,FALSE,(DWORD)(timeout-elapsed));
        if(wait!=WAIT_OBJECT_0+1||Cancelled())return false;
        if(stagePresented.load()==serial)return true;
        ResetEvent(stageEvent);
        if(stagePresented.load()==serial)return !Cancelled();
    }
    return false;
}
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
// Worker-thread-only diagnostic. Export literal reason codes/numeric native
// error codes, never instance IDs, addresses, arbitrary app names or raw paths.
static std::wstring lastGate;
static bool Fail(const std::wstring& reason){lastGate=reason;return false;}
static std::wstring Code(const wchar_t* label,unsigned long rc){return std::wstring(label)+L" (code="+std::to_wstring(rc)+L")";}
static std::wstring Id(DEVINST d){
    ULONG len{};
    if(CM_Get_Device_ID_Size(&len,d,0)!=CR_SUCCESS||len==0||len>4096)return L"";
    std::vector<wchar_t> id((size_t)len+1);
    return CM_Get_Device_IDW(d,id.data(),(ULONG)id.size(),0)==CR_SUCCESS?Up(id.data()):L"";
}
static bool Prefix(const std::wstring&s,const wchar_t *p){return s.rfind(p,0)==0;}
static std::wstring HardwarePart(const std::wstring& id){
    auto a=id.find(L'\\');if(a==std::wstring::npos)return L"";
    auto b=id.find(L'\\',a+1);return id.substr(a+1,b==std::wstring::npos?b:b-a-1);
}
static bool ExactToken(const std::wstring& part,const wchar_t* token){
    auto k=part.find(token);if(k==std::wstring::npos)return false;
    auto end=k+wcslen(token);
    return (k==0||part[k-1]==L'&')&&(end==part.size()||part[end]==L'&');
}
static bool TargetModel(const std::wstring& id){return ExactToken(HardwarePart(id),L"VID_20BC&PID_5127");}
static bool InterfaceNumber(const std::wstring& id,const wchar_t* token){return ExactToken(HardwarePart(id),token);}
static bool OtherKnownController(const std::wstring& id){
    if(TargetModel(id))return false;
    auto model=HardwarePart(id);
    if(!(Prefix(id,L"USB\\")||Prefix(id,L"HID\\")||Prefix(id,L"BTHENUM\\")||Prefix(id,L"BTHLEDEVICE\\")||Prefix(id,L"XUSB\\")||Prefix(id,L"XBOXGIP\\")))return false;
    // Preserve the existing known-family exclusion. Unrelated keyboard/mouse,
    // ROOT\\vJoy and HID 1234:BEAD are not competing physical candidates.
    return Includes(model,L"VID_20BC&PID_")||Includes(model,L"VID_20DD&PID_")||Includes(model,L"VID_3537&PID_")||
      Includes(model,L"VID&000220BC_PID&")||Includes(model,L"VID&000220DD_PID&")||Includes(model,L"VID&00023537_PID&");
}
// Pure resolution policy, exercised against the exact anonymized Probe2/4
// topology. The low same-VID/PID no-MI USB alias (hidusb) is NOT the root.
static std::wstring RootFromChain(const std::vector<std::wstring>& chain){
    std::wstring highest;std::vector<std::wstring> seen;
    for(const auto& id:chain){
        if(id.empty()||std::find(seen.begin(),seen.end(),id)!=seen.end())return L"";
        seen.push_back(id);
        if(!TargetModel(id)){
            if(Prefix(id,L"USB\\")&&!Includes(HardwarePart(id),L"VID_20BC")&&!Includes(HardwarePart(id),L"VID_20DD")&&
                (Includes(HardwarePart(id),L"ROOT_HUB")||(Includes(HardwarePart(id),L"VID_")&&Includes(HardwarePart(id),L"PID_"))))return highest;
            return L"";
        }
        if(!Prefix(id,L"USB\\")&&!Prefix(id,L"HID\\")&&!Prefix(id,L"XUSB\\")&&!Prefix(id,L"XBOXGIP\\"))return L"";
        if(Prefix(id,L"USB\\")&&!Includes(HardwarePart(id),L"&MI_"))highest=id;
    }
    return L""; // missing real USB boundary
}
static std::wstring PhysicalRoot(DEVINST d){
    std::vector<std::wstring> chain;std::vector<DEVINST> seen;
    for(int i=0;i<32;++i){
        if(std::find(seen.begin(),seen.end(),d)!=seen.end())return L"";
        seen.push_back(d);auto id=Id(d);if(id.empty())return L"";
        chain.push_back(id);
        if(!TargetModel(id))return RootFromChain(chain);
        DEVINST parent{};
        if(CM_Get_Parent(&parent,d,0)!=CR_SUCCESS)return L"";
        d=parent;
    }
    return L"";
}
struct NodeEvidence{std::wstring id,root,service;};
static bool CheckTopology(const std::vector<NodeEvidence>& nodes,std::wstring& root){
    root.clear();bool mi0=false,mi1=false;
    for(const auto& n:nodes){
        if(!TargetModel(n.id)){
            if(OtherKnownController(n.id))return Fail(L"OtherKnownPhysicalController");
            continue;
        }
        if(n.root.empty())return Fail(L"TargetUsbAncestryUnproven");
        if(root.empty())root=n.root;else if(root!=n.root)return Fail(L"MultipleTargetUsbRoots");
        if(Prefix(n.id,L"USB\\")&&InterfaceNumber(n.id,L"MI_00")){
            if(n.service!=L"XUSB22"&&n.service!=L"XUSB21"&&n.service!=L"XUSB")return Fail(L"TargetMI00XInputServiceMismatch");
            mi0=true;
        }
        if(Prefix(n.id,L"USB\\")&&InterfaceNumber(n.id,L"MI_01"))mi1=true;
    }
    if(root.empty())return Fail(L"TargetNotPresent");
    if(!mi0)return Fail(L"TargetMI00Missing");
    if(!mi1)return Fail(L"TargetMI01Missing");
    return true;
}
static bool SingleSlot(DWORD& slot,XINPUT_GAMEPAD* state=nullptr,std::wstring* reason=nullptr){
    int found=-1;
    for(DWORD i=0;i<4;++i){
        XINPUT_STATE x{};DWORD rc=XInputGetState(i,&x);
        if(rc==ERROR_DEVICE_NOT_CONNECTED)continue;
        if(rc!=ERROR_SUCCESS){if(reason)*reason=Code(L"XInputStateError",rc);return false;}
        if(found>=0){if(reason)*reason=L"MultipleXInputSlots";return false;}
        found=(int)i;if(state)*state=x.Gamepad;
    }
    if(found<0){if(reason)*reason=L"NoXInputSlot";return false;}
    slot=(DWORD)found;return true;
}
// Official 1.1.8 dongle descriptor at file offset 0x25912 is exact:
// 05 FF 09 03 A1 01 85 02 ... 75 08 95 3F 81 02 ... 75 08 95 3F 91 02 C0.
// Both input and output fields inherit 00FF and report ID 02; no Feature.
static bool Descriptor(HANDLE h){
    HIDD_ATTRIBUTES a{};a.Size=sizeof(a);
    if(!HidD_GetAttributes(h,&a))return Fail(Code(L"TargetHidAttributesError",GetLastError()));
    if(a.VendorID!=0x20BC||a.ProductID!=0x5127||a.VersionNumber!=0x0100)
        return Fail(L"TargetHidVidPidRevisionMismatch");
    PHIDP_PREPARSED_DATA data{};
    if(!HidD_GetPreparsedData(h,&data))return Fail(Code(L"TargetHidPreparsedError",GetLastError()));
    struct ReleaseData{PHIDP_PREPARSED_DATA value;~ReleaseData(){HidD_FreePreparsedData(value);}} release{data};
    HIDP_CAPS caps{};auto rc=HidP_GetCaps(data,&caps);
    if(rc!=HIDP_STATUS_SUCCESS)return Fail(Code(L"TargetHidCapsError",(unsigned long)rc));
    if(caps.UsagePage!=0x00ff||caps.Usage!=3||caps.InputReportByteLength!=64||caps.OutputReportByteLength!=64||caps.FeatureReportByteLength!=0)
        return Fail(L"TargetHidCapsMismatch page="+std::to_wstring(caps.UsagePage)+L" usage="+std::to_wstring(caps.Usage)+
            L" input="+std::to_wstring(caps.InputReportByteLength)+L" output="+std::to_wstring(caps.OutputReportByteLength)+L" feature="+std::to_wstring(caps.FeatureReportByteLength));
    bool any=false;USHORT n=caps.NumberInputValueCaps;
    if(n>256)return Fail(L"TargetHidInputValueCountUnexpected");
    if(n){
        std::vector<HIDP_VALUE_CAPS> v(n);rc=HidP_GetValueCaps(HidP_Input,v.data(),&n,data);
        if(rc!=HIDP_STATUS_SUCCESS||n>v.size())return Fail(Code(L"TargetHidInputValueCapsError",(unsigned long)rc));
        for(USHORT i=0;i<n;++i){any=true;if(v[i].ReportID!=2||v[i].UsagePage!=0x00ff)return Fail(L"TargetHidInputValueFieldMismatch id="+std::to_wstring(v[i].ReportID)+L" page="+std::to_wstring(v[i].UsagePage));}
    }
    n=caps.NumberInputButtonCaps;
    if(n>256)return Fail(L"TargetHidInputButtonCountUnexpected");
    if(n){
        std::vector<HIDP_BUTTON_CAPS> v(n);rc=HidP_GetButtonCaps(HidP_Input,v.data(),&n,data);
        if(rc!=HIDP_STATUS_SUCCESS||n>v.size())return Fail(Code(L"TargetHidInputButtonCapsError",(unsigned long)rc));
        for(USHORT i=0;i<n;++i){any=true;if(v[i].ReportID!=2||v[i].UsagePage!=0x00ff)return Fail(L"TargetHidInputButtonFieldMismatch id="+std::to_wstring(v[i].ReportID)+L" page="+std::to_wstring(v[i].UsagePage));}
    }
    return any||Fail(L"TargetHidInputFieldsMissing");
}
// This version does not terminate ANY process. The vendor's own main window
// has a close handler that hides it; a normal quit is a vendor UI action, not
// a public external command. We may only restore a proven existing main window.
enum class ClientKind{Other,BetopGame,AiPan70,Firmware,Updater,Pad2Wheel};
static ClientKind Kind(const std::wstring& name){
    if(name==L"BETOPGAME.EXE")return ClientKind::BetopGame;
    if(name==L"AIPAN70.EXE")return ClientKind::AiPan70;
    if(name==L"BETOPFIRMWAREEXT.EXE")return ClientKind::Firmware;
    if(name==L"BOOTCOMMANDER.EXE"||(Prefix(name,L"BETOP")&&(Includes(name,L"UPDATE")||Includes(name,L"UPGRADE")||Includes(name,L"FIRMWARE")||Includes(name,L"FLASH"))))return ClientKind::Updater;
    if(name==L"PAD2WHEEL.EXE"||name==L"G7PRO.EXE"||name==L"G7PRO.MOTION.EXE")return ClientKind::Pad2Wheel;
    return ClientKind::Other;
}
struct BusyInfo{
    std::vector<DWORD> betop;unsigned aipan{},firmware{},updater{},p2w{};
    bool Official()const{return !betop.empty()||aipan||firmware||updater;}
    bool UnsafeUpdate()const{return firmware||updater;}
    bool Clear()const{return !Official()&&!p2w;}
    std::wstring Text()const{return L"BetopGame="+std::to_wstring(betop.size())+L"；AiPan70="+std::to_wstring(aipan)+
        L"；BetopFirmwareExt="+std::to_wstring(firmware)+L"；BootCommander/北通更新辅助="+std::to_wstring(updater)+L"；Pad2Wheel/G7Pro="+std::to_wstring(p2w);}
    void Add(ClientKind k,DWORD processId){switch(k){case ClientKind::BetopGame:betop.push_back(processId);break;case ClientKind::AiPan70:++aipan;break;case ClientKind::Firmware:++firmware;break;case ClientKind::Updater:++updater;break;case ClientKind::Pad2Wheel:++p2w;break;default:break;}}
};
static bool ScanBusy(BusyInfo& out,std::wstring& reason){
    out={};Handle snap(CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS,0));if(!snap){reason=Code(L"ProcessSnapshotError",GetLastError());return false;}
    PROCESSENTRY32W p{};p.dwSize=sizeof(p);if(!Process32FirstW(snap.value,&p)){reason=Code(L"ProcessListError",GetLastError());return false;}
    do{out.Add(Kind(Up(p.szExeFile)),p.th32ProcessID);}while(Process32NextW(snap.value,&p));
    auto rc=GetLastError();if(rc!=ERROR_NO_MORE_FILES){reason=Code(L"ProcessListError",rc);return false;}return true;
}
static bool BusyPrograms(std::wstring* reason=nullptr){
    BusyInfo s;std::wstring why;if(!ScanBusy(s,why)){if(reason)*reason=why;return true;}
    if(s.Official()){if(reason)*reason=L"OfficialSoftwareStillRunning："+s.Text();return true;}
    if(s.p2w){if(reason)*reason=L"Pad2WheelStillRunning："+s.Text();return true;}
    return false;
}
static constexpr std::array<unsigned char,32> OfficialMainSha={
    0x42,0xf6,0x9e,0xc4,0x34,0x55,0x74,0x62,0x0e,0x75,0xa2,0xb1,0xc1,0xca,0xc7,0x3b,
    0x2b,0x55,0x1c,0x50,0x4b,0xa2,0xe7,0x6c,0x24,0x9a,0x9e,0xe3,0x7b,0x81,0x6e,0xdf};
static bool OfficialPath(const std::wstring& path){const std::wstring suffix=LR"(\BIN\ELECTRON1.7.12\BETOPGAME.EXE)";auto p=Up(path);return p.size()>suffix.size()&&p.compare(p.size()-suffix.size(),suffix.size(),suffix)==0;}
// Exact public official archive 1.0.5 (2026-06-12); extracted by ZIP range and
// independently verified: 56,338,848 bytes, CRC32 14A1BB9D, SHA256 above.
// This authenticates the known file bytes; no signature/issuer guessing, network,
// process termination permission or arbitrary path is ever exported.
static bool OfficialImageHash(const std::wstring& path){
    Handle file(CreateFileW(path.c_str(),GENERIC_READ,FILE_SHARE_READ,nullptr,OPEN_EXISTING,FILE_FLAG_SEQUENTIAL_SCAN,nullptr));
    if(!file)return Fail(Code(L"OfficialImageReadError",GetLastError()));
    LARGE_INTEGER bytes{};if(!GetFileSizeEx(file.value,&bytes)||bytes.QuadPart!=56338848)return Fail(L"OfficialImageSizeUnknown");
    BCRYPT_ALG_HANDLE algorithm{};if(BCryptOpenAlgorithmProvider(&algorithm,BCRYPT_SHA256_ALGORITHM,nullptr,0)<0)return Fail(L"Sha256ProviderError");
    struct AlgCleanup{BCRYPT_ALG_HANDLE a;~AlgCleanup(){BCryptCloseAlgorithmProvider(a,0);}} algorithmCleanup{algorithm};
    ULONG objLen{},actual{},hashLen{};
    if(BCryptGetProperty(algorithm,BCRYPT_OBJECT_LENGTH,(PUCHAR)&objLen,sizeof(objLen),&actual,0)<0||!objLen||objLen>65536||
       BCryptGetProperty(algorithm,BCRYPT_HASH_LENGTH,(PUCHAR)&hashLen,sizeof(hashLen),&actual,0)<0||hashLen!=32)return Fail(L"Sha256PropertiesError");
    std::vector<unsigned char> object(objLen);BCRYPT_HASH_HANDLE hash{};
    if(BCryptCreateHash(algorithm,&hash,object.data(),objLen,nullptr,0,0)<0)return Fail(L"Sha256StartError");
    struct HashCleanup{BCRYPT_HASH_HANDLE h;~HashCleanup(){BCryptDestroyHash(h);}} hashCleanup{hash};
    std::vector<unsigned char> buffer(262144);uint64_t total=0;
    for(;;){if(Cancelled())return Fail(L"Cancelled");DWORD n{};if(!ReadFile(file.value,buffer.data(),(DWORD)buffer.size(),&n,nullptr))return Fail(Code(L"OfficialImageReadError",GetLastError()));if(!n)break;total+=n;if(total>56338848||BCryptHashData(hash,buffer.data(),n,0)<0)return Fail(L"Sha256ReadError");}
    std::array<unsigned char,32> sum{};if(total!=56338848||BCryptFinishHash(hash,sum.data(),(ULONG)sum.size(),0)<0)return Fail(L"Sha256FinishError");
    return sum==OfficialMainSha||Fail(L"OfficialImageHashUnverified");
}
static bool MainTitleClass(const std::wstring& title,const std::wstring& cls){return Up(title)==L"BETOPGAMEMAIN"&&(cls==L"Chrome_WidgetWin_1"||cls==L"Chrome_WidgetWin_0");}
static bool MainWindowMatches(HWND w,DWORD pid){
    DWORD owner{};if(!IsWindow(w)||GetAncestor(w,GA_ROOT)!=w||GetWindow(w,GW_OWNER)!=nullptr||!GetWindowThreadProcessId(w,&owner)||owner!=pid)return false;
    wchar_t title[80]{},cls[80]{};if(!GetWindowTextW(w,title,80)||!GetClassNameW(w,cls,80))return false;
    return MainTitleClass(title,cls);
}
struct WindowSearch{const std::vector<DWORD>* pids;std::vector<std::pair<HWND,DWORD>> found;};
static BOOL CALLBACK FindMainWindow(HWND w,LPARAM opaque){
    auto& search=*(WindowSearch*)opaque;DWORD pid{};if(GetWindowThreadProcessId(w,&pid)&&std::find(search.pids->begin(),search.pids->end(),pid)!=search.pids->end()&&MainWindowMatches(w,pid))search.found.emplace_back(w,pid);return TRUE;
}
struct ClientWindow{HWND hwnd{};DWORD pid{};FILETIME created{};std::wstring path;};
static bool ProcessIdentity(HANDLE h,DWORD pid,std::wstring& path,FILETIME& created){
    if(!h||h==INVALID_HANDLE_VALUE||WaitForSingleObject(h,0)!=WAIT_TIMEOUT||GetProcessId(h)!=pid)return Fail(L"ClientProcessChanged");
    DWORD a{},b{};if(!ProcessIdToSessionId(pid,&a)||!ProcessIdToSessionId(GetCurrentProcessId(),&b)||a!=b)return Fail(L"ClientDifferentSession");
    FILETIME end{},k{},u{};if(!GetProcessTimes(h,&created,&end,&k,&u))return Fail(Code(L"ClientCreateTimeReadError",GetLastError()));
    std::vector<wchar_t> p(32768);DWORD size=(DWORD)p.size();if(!QueryFullProcessImageNameW(h,0,p.data(),&size)||!size||size>=p.size())return Fail(Code(L"ClientImagePathReadError",GetLastError()));
    path.assign(p.data(),size);return true;
}
static bool LocateMain(const BusyInfo& s,ClientWindow& result){
    lastGate.clear();
    if(s.UnsafeUpdate())return Fail(L"UpdateOrBootHelperPresent");
    if(s.betop.empty())return Fail(L"NoBetopGameMainProcess");
    WindowSearch windows{&s.betop,{}};if(!EnumWindows(FindMainWindow,(LPARAM)&windows))return Fail(Code(L"MainWindowEnumerationError",GetLastError()));
    if(windows.found.size()!=1)return Fail(windows.found.empty()?L"MainWindowNotFound":L"MultipleMainWindows");
    auto w=windows.found[0];Handle h(OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION|SYNCHRONIZE,FALSE,w.second));
    std::wstring path;FILETIME created{};if(!ProcessIdentity(h.value,w.second,path,created))return false;
    if(!OfficialPath(path))return Fail(L"OfficialMainPathUnknown");
    if(!OfficialImageHash(path))return false;
    if(!MainWindowMatches(w.first,w.second)||WaitForSingleObject(h.value,0)!=WAIT_TIMEOUT)return Fail(L"ClientWindowChanged");
    result={w.first,w.second,created,path};return true;
}
static bool RestoreVerifiedMain(const ClientWindow& x){
    lastGate.clear();
    // Recheck exact PID, creation and image path while holding a read-only process
    // handle. No process-termination rights, no injected input or IPC close.
    BusyInfo s;std::wstring why;if(!ScanBusy(s,why))return Fail(why);if(s.UnsafeUpdate())return Fail(L"UpdateOrBootHelperPresent");
    if(std::find(s.betop.begin(),s.betop.end(),x.pid)==s.betop.end())return Fail(L"ClientProcessChanged");
    Handle h(OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION|SYNCHRONIZE,FALSE,x.pid));std::wstring path;FILETIME created{};
    if(!ProcessIdentity(h.value,x.pid,path,created))return false;
    if(CompareFileTime(&created,&x.created)||Up(path)!=Up(x.path)||!OfficialPath(path)||!OfficialImageHash(path)||!MainWindowMatches(x.hwnd,x.pid))return Fail(lastGate.empty()?L"ClientIdentityChanged":lastGate);
    BusyInfo final;std::wstring finalWhy;if(!ScanBusy(final,finalWhy))return Fail(finalWhy);if(final.UnsafeUpdate()||Cancelled()||WaitForSingleObject(h.value,0)!=WAIT_TIMEOUT||!MainWindowMatches(x.hwnd,x.pid))return Fail(L"ClientOrUpdateStateChanged");
    if(IsIconic(x.hwnd))ShowWindowAsync(x.hwnd,SW_RESTORE);else if(!IsWindowVisible(x.hwnd))ShowWindowAsync(x.hwnd,SW_SHOW);
    SetForegroundWindow(x.hwnd);
    return true; // only an attempt to show; never equate it to process exit
}
// Read a bounded, complete PRESENT multi-string snapshot. Retrying a read-only
// size race is safe; never retry a write. No detail query on unrelated devices.
static bool MultiString(const std::vector<wchar_t>& data,std::vector<std::wstring>& output){
    size_t pos=0;output.clear();
    while(pos<data.size()){
        auto it=std::find(data.begin()+pos,data.end(),L'\0');
        if(it==data.end())return false;
        size_t end=(size_t)(it-data.begin());
        if(end==pos)return true;
        output.emplace_back(data.data()+pos,end-pos);pos=end+1;
    }
    return false;
}
static bool PresentNodes(std::vector<std::wstring>& ids){
    for(int retry=0;retry<3;++retry){
        ULONG chars{};auto rc=CM_Get_Device_ID_List_SizeW(&chars,nullptr,CM_GETIDLIST_FILTER_PRESENT);
        if(rc!=CR_SUCCESS)return Fail(Code(L"PnpPresentListSizeError",rc));
        if(chars<1||chars>1048576)return Fail(L"PnpPresentListSizeUnexpected");
        std::vector<wchar_t> data(chars);
        rc=CM_Get_Device_ID_ListW(nullptr,data.data(),chars,CM_GETIDLIST_FILTER_PRESENT);
        if(rc==CR_BUFFER_SMALL)continue;
        if(rc!=CR_SUCCESS)return Fail(Code(L"PnpPresentListError",rc));
        if(!MultiString(data,ids))return Fail(L"PnpPresentListMalformed");
        return true;
    }
    return Fail(L"PnpPresentListChanging");
}
static bool TargetInterfaces(const std::wstring& id,std::vector<std::wstring>& paths){
    for(int retry=0;retry<3;++retry){
        ULONG chars{};auto rc=CM_Get_Device_Interface_List_SizeW(&chars,&hidGuid,const_cast<wchar_t*>(id.c_str()),CM_GET_DEVICE_INTERFACE_LIST_PRESENT);
        if(rc!=CR_SUCCESS)return Fail(Code(L"TargetHidListSizeError",rc));
        if(chars<1||chars>65536)return Fail(L"TargetHidListSizeUnexpected");
        std::vector<wchar_t> data(chars);
        rc=CM_Get_Device_Interface_ListW(&hidGuid,const_cast<wchar_t*>(id.c_str()),data.data(),chars,CM_GET_DEVICE_INTERFACE_LIST_PRESENT);
        if(rc==CR_BUFFER_SMALL)continue;
        if(rc!=CR_SUCCESS)return Fail(Code(L"TargetHidListError",rc));
        if(!MultiString(data,paths))return Fail(L"TargetHidListMalformed");
        return true;
    }
    return Fail(L"TargetHidListChanging");
}
// Exact physical topology and unique XInput logical slot. Never derive physical
// ownership from a slot index alone. The guided movement correlation is separate.
static bool AddTargetPath(const std::wstring& candidate,std::wstring& path){
    auto c=Up(candidate);
    const std::wstring prefix=LR"(\\?\HID#)";
    if(!Prefix(c,prefix.c_str()))return Fail(L"TargetHidPathShapeMismatch");
    auto end=c.find(L'#',prefix.size());
    if(end==std::wstring::npos)return Fail(L"TargetHidPathShapeMismatch");
    auto part=c.substr(prefix.size(),end-prefix.size());
    if(!ExactToken(part,L"VID_20BC&PID_5127")||!ExactToken(part,L"MI_01")||Includes(part,L"&IG_"))
        return Fail(L"TargetHidPathShapeMismatch");
    // The same symbolic link may be reported via a USB MI01 and its HID
    // child; deduplicate full paths only, never model names or containers.
    if(path.empty()){path=c;return true;}
    return path==c||Fail(L"MultipleTargetMI01HidInterfaces");
}
static bool Gate(Identity& result,HANDLE existing=INVALID_HANDLE_VALUE){
    lastGate.clear();
    if(Cancelled())return Fail(L"CancelledOrPnpChanged");
    if(BusyPrograms(&lastGate))return false;
    DWORD slot{};if(!SingleSlot(slot,nullptr,&lastGate))return false;
    std::vector<std::wstring> ids;if(!PresentNodes(ids))return false;
    std::vector<NodeEvidence> nodes;
    for(auto id:ids){
        if(Cancelled())return Fail(L"CancelledOrPnpChanged");
        id=Up(id);
        if(!TargetModel(id)){
            if(OtherKnownController(id))return Fail(L"OtherKnownPhysicalController");
            continue;
        }
        DEVINST dev{};auto rc=CM_Locate_DevNodeW(&dev,id.data(),CM_LOCATE_DEVNODE_NORMAL);
        if(rc!=CR_SUCCESS)return Fail(Code(L"TargetPnpLocateError",rc));
        NodeEvidence n{id,PhysicalRoot(dev),L""};
        if(n.root.empty())return Fail(L"TargetUsbAncestryUnproven");
        if(Prefix(id,L"USB\\")&&InterfaceNumber(id,L"MI_00")){
            wchar_t service[80]{};ULONG type{},bytes=sizeof(service);
            rc=CM_Get_DevNode_Registry_PropertyW(dev,CM_DRP_SERVICE,&type,service,&bytes,0);
            if(rc!=CR_SUCCESS)return Fail(Code(L"TargetMI00ServiceReadError",rc));
            if(type!=REG_SZ||bytes<sizeof(wchar_t)||bytes>sizeof(service)||bytes%sizeof(wchar_t)||service[bytes/sizeof(wchar_t)-1]!=0)return Fail(L"TargetMI00ServiceMalformed");
            n.service=Up(service);
        }
        nodes.push_back(n);
    }
    std::wstring root;if(!CheckTopology(nodes,root))return false;
    std::wstring path;
    // Enumerate only HID interfaces attached to verified target MI_01 nodes;
    // metadata failure on an unrelated/virtual HID cannot block this probe.
    for(const auto& n:nodes){
        if(!InterfaceNumber(n.id,L"MI_01"))continue;
        std::vector<std::wstring> paths;if(!TargetInterfaces(n.id,paths))return false;
        for(const auto& candidate:paths)if(!AddTargetPath(candidate,path))return false;
    }
    if(path.empty())return Fail(L"TargetMI01HidInterfaceMissing");
    if(existing!=INVALID_HANDLE_VALUE){
        // Do not reopen the exclusive handle; caller must also compare the
        // enumerated path/root/slot with the original identity before writing.
        if(!Descriptor(existing))return false;
    }else{
        Handle meta(CreateFileW(path.c_str(),0,FILE_SHARE_READ|FILE_SHARE_WRITE,nullptr,OPEN_EXISTING,FILE_FLAG_OVERLAPPED,nullptr));
        if(!meta)return Fail(Code(L"TargetHidMetadataOpenError",GetLastError()));
        if(!Descriptor(meta.value))return false;
    }
    result={path,root,slot};return true;
}
static bool Recheck(const Identity& exact,HANDLE h=INVALID_HANDLE_VALUE){
    Identity next;if(!Gate(next,h))return false;
    return Same(exact,next)||Fail(L"TargetPathRootOrSlotChanged");
}
using kp40_preflight::AxisStats;
// Read-only sampling stream. The caller establishes and revalidates the whole
// identity, while every sample checks slot identity and PnP/cancel. No HID requests here.
static bool ObserveSamples(const Identity& id,DWORD duration,AxisStats& s,kp40_preflight::SamplingTiming* timing){
    ULONGLONG begin=GetTickCount64();
    if(timing)timing->begin=begin;
    while(GetTickCount64()-begin<duration){
        DWORD slot{};XINPUT_GAMEPAD p{};
        if(Cancelled())return Fail(L"CancelledOrPnpChanged");
        if(!SingleSlot(slot,&p,&lastGate))return false;
        if(slot!=id.slot)return Fail(L"TargetSlotChanged");
        s.Add({p.bLeftTrigger,p.bRightTrigger,p.sThumbLX,p.sThumbLY,p.sThumbRX,p.sThumbRY});
        if(timing)timing->Add(GetTickCount64());
        if(!Pause(45))return Fail(L"CancelledOrPnpChanged");
    }
    if(timing)timing->end=GetTickCount64();
    // The preflight classifier handles short/tardy windows as a bounded read-only recovery.
    // Other uses retain the original failure behavior.
    if(!timing&&s.n<4)return Fail(L"XInputSamplesInsufficient");
    return true;
}
static bool Observe(const Identity& id,DWORD duration,AxisStats& s,kp40_preflight::SamplingTiming* timing=nullptr,const wchar_t* cue=nullptr){
    if(!Recheck(id))return false;
    if(cue&&!StageVisible(cue))return Fail(L"StagePromptNotPresentedOrCancelled");
    if(!ObserveSamples(id,duration,s,timing))return false;
    return Recheck(id);
}
static bool ActiveMapping(const AxisStats& base,const AxisStats& right,const AxisStats& left){
    return kp40_preflight::EvaluateMapping(base,right,left).Pass();
}
// Preparation never touches a device setting and never grants write permission.
static bool PrepareReadOnly(const Identity& id,const wchar_t* action,HANDLE h=INVALID_HANDLE_VALUE){
    if(!Recheck(id,h))return false;
    for(int seconds=2;seconds>=1;--seconds){
        if(!StageVisible(std::wstring(action)+L" 准备 "+std::to_wstring(seconds)+L" 秒…"))return Fail(L"StagePromptNotPresentedOrCancelled");
        if(!Pause(1000))return Fail(L"CancelledOrPnpChanged");
    }
    return Recheck(id,h);
}
enum class PreflightResult{Verified,NotVerified,Interrupted};
static PreflightResult ReadOnlyPreflight(const Identity& id,std::wostringstream& log){
    using namespace kp40_preflight;
    for(int cycle=1;cycle<=PreflightCycleMax;++cycle){
        log<<L"只读预检轮次="<<cycle<<L"（最多"<<PreflightCycleMax<<L"轮）\r\n";
        if(!PrepareReadOnly(id,L"把手柄放平，松开摇杆、扳机和按键，保持不动。"))return PreflightResult::Interrupted;
        StabilityTracker stability;SamplingTiming previousTiming{};
        // One continuous read-only stream. Full PnP enumeration is outside the
        // adjacent-window pair; per-sample slot and cancellation remain active.
        if(!Recheck(id))return PreflightResult::Interrupted;
        if(!StageVisible(L"静止检查：保持手柄不动，等待连续稳定。")){Fail(L"StagePromptNotPresentedOrCancelled");return PreflightResult::Interrupted;}
        for(int i=1;i<=StableWindowMax;++i){
            Status(L"静止检查：保持手柄不动（等待连续稳定） "+std::to_wstring(i)+L"/"+std::to_wstring(StableWindowMax));
            AxisStats window{};SamplingTiming timing{};
            // Lightweight process snapshot between windows catches clients
            // before permission. Any real gap (including snapshot time) is measured.
            if(Cancelled()){Fail(L"CancelledOrPnpChanged");return PreflightResult::Interrupted;}
            if(BusyPrograms(&lastGate)||!ObserveSamples(id,StableWindowMs,window,&timing))return PreflightResult::Interrupted;
            const bool hadPrevious=stability.hasPrevious;
            const auto joint=hadPrevious?Merge(stability.previous,window):AxisStats{};
            const bool adjacent=!hadPrevious||Adjacent(previousTiming,timing);
            auto step=stability.Push(window,timing.Pass(StableWindowMs),adjacent);
            log<<L"静止窗口"<<i<<L" "<<Aggregate(window,step.currentIssues)<<L" 窗内最大采样间隔ms="<<timing.maxGap<<L"\r\n";
            if(hadPrevious&&previousTiming.sampled&&timing.sampled&&timing.first>=previousTiming.last)
                log<<L"连续窗间实际采样间隔ms="<<timing.first-previousTiming.last<<L"\r\n";
            previousTiming=timing;
            if(step.jointChecked)log<<L"连续两窗联合 "<<Aggregate(joint,step.jointIssues)<<L"\r\n";
            if(step.accepted)break;
        }
        if(!Recheck(id))return PreflightResult::Interrupted;
        if(!stability.accepted){
            log<<L"本轮未取得两段连续且联合达标的静止样本；未查询。\r\n";
            if(cycle<PreflightCycleMax)continue;
            Fail(L"StableLXWindowNotVerified");return PreflightResult::NotVerified;
        }
        AxisStats right{},left{};SamplingTiming rightTiming{},leftTiming{};
        if(!PrepareReadOnly(id,L"下一步向右转。现在保持静止，到提示时再转。"))return PreflightResult::Interrupted;
        if(!Observe(id,DirectionRightMs,right,&rightTiming,L"现在向右转手柄并保持，不要摸摇杆（2.5秒）"))return PreflightResult::Interrupted;
        if(!PrepareReadOnly(id,L"下一步向左转。先回正，到提示时再转。"))return PreflightResult::Interrupted;
        if(!Observe(id,DirectionLeftMs,left,&leftTiming,L"现在向左转手柄并保持，不要摸摇杆（3秒）"))return PreflightResult::Interrupted;
        auto check=EvaluateMapping(stability.baseline,right,left);
        if(!rightTiming.Pass(DirectionRightMs))check.rightIssues|=SampleGap;
        if(!leftTiming.Pass(DirectionLeftMs))check.leftIssues|=SampleGap;
        log<<L"最终静止样本 "<<Aggregate(stability.baseline,check.baseIssues)<<L"\r\n"
           <<L"右转样本 "<<Aggregate(right,check.rightIssues)<<L" 窗内最大采样间隔ms="<<rightTiming.maxGap<<L"\r\n"
           <<L"左转样本 "<<Aggregate(left,check.leftIssues)<<L" 窗内最大采样间隔ms="<<leftTiming.maxGap<<L"\r\n"
           <<L"右/左相对静止均值差="<<check.rightDelta<<L"/"<<check.leftDelta
           <<L" 方向判定="<<IssueNames(check.directionIssues)<<L"；不代表六轴或角度。\r\n";
        if(check.Pass())return PreflightResult::Verified;
        if(cycle==PreflightCycleMax){
            Fail(L"OriginalMotionMappingNotVerified: "+IssueNames(check.baseIssues|check.rightIssues|check.leftIssues|check.directionIssues));
            return PreflightResult::NotVerified;
        }
        log<<L"动作观察没有完整满足原有阈值；将在同一次运行中重新引导一次。未查询。\r\n";
    }
    Fail(L"OriginalMotionMappingNotVerified");
    return PreflightResult::NotVerified;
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
enum class QueryResult{Valid,Guard,MotionTimingGuard,EchoOrZero,Timeout,ReadFault,WriteFault,PriorResponse,BadStatus};
static bool PriorAcceptable(Reply reply){return reply==Reply::Other;}
struct DrainObservation{bool present{};AxisStats stats{};uint64_t maxGap{};unsigned issues{};};
static void LogDrain(const DrainObservation& o,std::wostringstream& log){
    if(o.present)log<<L"查询前只读动作窗口 "<<kp40_preflight::Aggregate(o.stats,o.issues)<<L" 窗内最大采样间隔ms="<<o.maxGap<<L"\r\n";
}
static QueryResult DrainPrior(const Identity& id,HANDLE h,const wchar_t* action,bool moving,DrainObservation& observation){
    // Two independent bounded response windows, before EVERY send. A 0x35
    // packet here is unsolicited/stale/periodic and invalidates correlation.
    for(int window=0;window<2;++window){
        if(!Recheck(id,h))return QueryResult::Guard;
        if(window==1&&!StageVisible(action)){Fail(L"StagePromptNotPresentedOrCancelled");return QueryResult::Guard;} // Acknowledged UI cue before final drain; no delay after the final drain.
        ULONGLONG begin=GetTickCount64(),budget=window==0?900:1500;
        unsigned frames=0;AxisStats movement{};kp40_preflight::SamplingTiming movementTiming{};movementTiming.begin=begin;
        while(GetTickCount64()-begin<budget){
            DWORD slot{};XINPUT_GAMEPAD pad{};
            if(Cancelled()){Fail(L"CancelledOrPnpChanged");return QueryResult::Guard;}
            if(!SingleSlot(slot,&pad,&lastGate))return QueryResult::Guard;
            if(slot!=id.slot){Fail(L"TargetSlotChanged");return QueryResult::Guard;}
            if(window==1){movement.Add({pad.bLeftTrigger,pad.bRightTrigger,pad.sThumbLX,pad.sThumbLY,pad.sThumbRX,pad.sThumbRY});movementTiming.Add(GetTickCount64());}
            DWORD n{};Report p{};Six sample{};
            auto elapsed=GetTickCount64()-begin;
            auto io=Transfer(h,p,false,(DWORD)(elapsed<budget?std::min<ULONGLONG>(100,budget-elapsed):0),n);
            if(io==Io::Timeout)continue;
            if(io!=Io::Complete||++frames>256)return QueryResult::ReadFault;
            auto type=Decode(p,n,sample);
            if(type==Reply::EchoOrZero||type==Reply::Sensor||type==Reply::BadStatus)return QueryResult::PriorResponse;
            if(!PriorAcceptable(type))return QueryResult::ReadFault;
        }
        if(window==1&&moving){
            movementTiming.end=GetTickCount64();
            unsigned issues=kp40_preflight::DrainIssues(movement);
            if(!movementTiming.Pass(budget))issues|=kp40_preflight::SampleGap;
            observation={true,movement,movementTiming.maxGap,issues};
            if(issues){
                Fail(L"QueryMotionGuard: "+kp40_preflight::IssueNames(issues));
                return kp40_preflight::IsReadOnlyMotionTimingIssue(issues)?QueryResult::MotionTimingGuard:QueryResult::Guard;
            }
        }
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
    DWORD slot{};bool same=SingleSlot(slot,nullptr,&lastGate)&&slot==id.slot;
    if(!same&&lastGate.empty())Fail(L"TargetSlotChanged");
    auto busy=BusyPrograms(&lastGate);
    if(!SendPermitted(approved.load(),Cancelled(),attempts,same,busy)){
        if(lastGate.empty())Fail(L"ConsentCancelledOrAttemptLimit");return QueryResult::Guard;
    }
    if(Cancelled()){Fail(L"CancelledOrPnpChanged");return QueryResult::Guard;}
    DWORD n{};auto request=Request();++attempts;queryAttempted=true;
    ULONGLONG start=GetTickCount64();
    if(Transfer(h,request,true,300,n)!=Io::Complete||n!=64)return QueryResult::WriteFault;
    for(int i=0;i<100&&GetTickCount64()-start<900;++i){
        DWORD observed{};
        if(Cancelled()){Fail(L"CancelledOrPnpChanged");return QueryResult::Guard;}
        if(!SingleSlot(observed,nullptr,&lastGate))return QueryResult::Guard;
        if(observed!=id.slot){Fail(L"TargetSlotChanged");return QueryResult::Guard;}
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
        case QueryResult::MotionTimingGuard:return L"请求前的只读动作或采样间隔未满足条件，停止";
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
// This helper precedes all device access and all mapping tests. It cannot
// grant device-query consent, and only observes normal exit of the programs.
enum class ExitWait{Waiting,Clear,Updater,Timeout,Cancelled};
static ExitWait EvaluateExitWait(const BusyInfo& s,ULONGLONG elapsed,bool cancel){
    if(cancel)return ExitWait::Cancelled;if(s.UnsafeUpdate())return ExitWait::Updater;
    if(elapsed>=90000)return ExitWait::Timeout;if(s.Clear())return ExitWait::Clear;return ExitWait::Waiting;
}
struct HelpOffer{std::wstring text;bool canShow{};};
static bool PrepareOfficialExit(std::wostringstream& log){
    BusyInfo first;std::wstring why;if(!ScanBusy(first,why))return Fail(why);
    if(!first.Official()){if(first.p2w){log<<L"本次首次后台检测："<<first.Text()<<L"。\r\n";return Fail(L"Pad2WheelStillRunning："+first.Text());}return true;}
    log<<L"本次首次后台检测："<<first.Text()<<L"。\r\n";
    if(first.UnsafeUpdate())return Fail(L"OfficialUpdateOrBootHelperPresent："+first.Text());
    // Device changes while locating an app are harmless: NO device is opened
    // or queried yet; after this stage we rerun the complete original gate.
    resolvingOfficial=true;struct Reset{~Reset(){resolvingOfficial=false;PostMessageW(mainWindow,MSG_HELP_HIDE,0,0);}} reset;
    lastGate.clear();ClientWindow window{};bool canShow=LocateMain(first,window);
    auto location=canShow?L"已核对官方1.0.5主程序完整SHA及唯一BetopGameMain窗口（包括隐藏窗口）。":L"未找到可安全恢复的官方主窗口："+lastGate;
    log<<L"窗口定位："<<location<<L"\r\n";if(first.aipan)log<<L"AiPan70 是独立的待核实北通组件；本工具不结束它，也不把它误认成主窗口。\r\n";
    auto offer=new HelpOffer{first.Text()+L"\r\n"+location+L"\r\n"+(canShow?L"可显示原有窗口。北通窗口右上角 X 只隐藏，真正退出请选官方托盘菜单。":L"不结束未知后台。若没有官方退出入口，仅在确认无升级/写入、已保存后正常重启；不确定不要重启，反馈当前报告。开机不要打开北通，再运行本工具。"),canShow};
    if(!PostMessageW(mainWindow,MSG_HELP,0,(LPARAM)offer)){delete offer;return Fail(L"HelperUiUnavailable");}
    HANDLE choices[]={cancelEvent,helperEvent};if(WaitForMultipleObjects(2,choices,FALSE,INFINITE)!=WAIT_OBJECT_0+1||Cancelled()||helperAction.load()!=1)return Fail(L"NormalExitHelpNotAccepted");
    // The player acknowledges that only THEY may exit vendor software, after
    // saving their settings and checking that no firmware update is in progress.
    // The diagnostic will not send WM_CLOSE (vendor main window just hides).
    lastGate.clear();BusyInfo current;
    if(!ScanBusy(current,why))return Fail(why);
    if(current.UnsafeUpdate())return Fail(L"OfficialUpdateOrBootHelperPresent："+current.Text());
    if(canShow&&current.Official()){
        if(RestoreVerifiedMain(window)){log<<L"已尝试恢复已验主窗口（没有向该程序发送退出/关闭指令）。\r\n";}
        else{log<<L"主窗口恢复未完成："<<lastGate<<L"。仍只等待正常退出。\r\n";}
    }
    PostMessageW(mainWindow,MSG_HELP_HIDE,0,0);
    const auto begin=GetTickCount64();ULONGLONG lastUi=0;bool seenClear=false;
    for(;;){
        BusyInfo s;if(!ScanBusy(s,why))return Fail(why);
        auto elapsed=GetTickCount64()-begin;
        switch(EvaluateExitWait(s,elapsed,Cancelled())){
            case ExitWait::Cancelled:return Fail(L"NormalExitWaitCancelled："+s.Text());
            case ExitWait::Updater: return Fail(L"OfficialUpdateOrBootHelperAppeared："+s.Text());
            case ExitWait::Timeout:return Fail(L"NormalExitWaitTimedOut："+s.Text());
            case ExitWait::Clear:
                if(seenClear){log<<L"后台已连续两次核对无阻塞："<<s.Text()<<L"。开始重新运行原V2完整门禁。\r\n";lastGate.clear();return true;}
                seenClear=true;break;
            case ExitWait::Waiting:seenClear=false;break;
        }
        if(!lastUi||elapsed-lastUi>=1800){
            lastUi=elapsed;
            Status(L"请在北通原软件正常退出（不是叉掉窗口），并关闭其他方向盘程序；正在等待，剩余约"+
                std::to_wstring(elapsed>=90000?0:(90000-elapsed+999)/1000)+L"秒。\r\n不强制结束，不发送设备指令。");
        }
        if(!Pause(350))return Fail(L"NormalExitWaitCancelled");
    }
}

static void Run(){
    std::wostringstream log;lastGate.clear();
    log<<L"KP40 真实六轴 · 独立一次性诊断 · v3 后离线预检研究候选（未发布）\r\n"
       <<L"玩家自述已核对手柄固件1.2.2/接收器1.1.8（USB REV0100 不等于固件版本）。\r\n"
       <<L"只测已启用的原有官方体感映射；经单独确认才允许向唯一接口写入最多3个已核对的读取请求，无工厂/固件/配对/配置/驱动操作，不输出 vJoy。\r\n"
       <<L"所有数据仅为汇总（含窗口均值/峰值/跨度及明确失败原因），不含设备或进程路径、PID、序列号、逐帧样本或原始帧。后台帮助仅定位原有官方主窗并等待正常退出，不结束任何进程。\r\n";
    int attempts=0;
    auto done=[&](const wchar_t* reason){log<<reason<<L"\r\n";if(!lastGate.empty())log<<L"门禁详细原因="<<lastGate<<L"\r\n";log<<L"状态查询尝试次数="<<attempts<<L"（最多3；不保证每次写入成功）\r\n";ReportDone(log);};
    Status(L"正在核对北通后台；尚未读取或查询设备…");
    if(!PrepareOfficialExit(log)){
        if(Prefix(lastGate,L"OfficialUpdateOrBootHelper"))done(L"发现固件或更新辅助进程：请等待官方流程正常完成；不要强退、拔接收器或重启。未查询。");
        else if(Prefix(lastGate,L"Pad2WheelStillRunning"))done(L"请先正常退出 Pad2Wheel 或旧版配套程序；未向设备发送查询。");
        else done(L"未确认后台已正常退出，没有发送查询。若没有官方退出入口，仅在确认无升级/写入、已保存时正常重启；不确定不要重启，反馈报告。开机后不要打开北通，直接运行本工具。如仍阻塞，无需反复测试。");
        return;
    }
    Handle global(CreateMutexW(nullptr,FALSE,L"Global\\OpenBot.G7ProWheelM1.Control"));
    if(!global){done(L"无法确认其他方向盘实例未占用，未查询。");return;}
    auto got=WaitForSingleObject(global.value,0);
    if(got!=WAIT_OBJECT_0&&got!=WAIT_ABANDONED){done(L"另一方向盘程序正在使用设备，未查询。");return;}
    struct Release{HANDLE h;~Release(){ReleaseMutex(h);}} release{global.value};
    Identity id;
    Status(L"正在重新核对唯一接收器、XInput槽和关闭的官方软件…");
    if(!Gate(id)){
        if(Prefix(lastGate,L"OfficialSoftwareStillRunning"))done(L"官方软件进程仍在运行，即使窗口关闭也不能并行查询。未查询。");
        else if(Prefix(lastGate,L"Pad2WheelStillRunning"))done(L"Pad2Wheel 或配套体感程序仍在运行，未查询。");
        else if(lastGate==L"NoXInputSlot")done(L"没有可读 XInput 手柄槽，未查询；不要求切换模式或配置。");
        else if(lastGate==L"MultipleXInputSlots"||lastGate==L"MultipleTargetUsbRoots"||lastGate==L"OtherKnownPhysicalController")done(L"存在多手柄或设备歧义，未查询。");
        else done(L"目标接口未能通过精确安全门禁，未查询。请把详细原因随报告交给开发者，不用改驱动或反复测试。");
        return;
    }
    log<<L"门禁：唯一可确认 USB 根 / MI_01 00FF:0003 / 64:64:0 / ID02 / 单一 XInput 槽。\r\n";
    auto preflight=ReadOnlyPreflight(id,log);
    if(preflight==PreflightResult::Interrupted){done(L"设备状态改变、读取失败、提示未确认显示或取消，未查询。");return;}
    if(preflight!=PreflightResult::Verified){done(L"关闭官方程序后原有映射未能确认仍活跃；为安全不查询、不要求改变配置。无需再次运行，反馈本报告。");return;}
    if(!Recheck(id)){done(L"设备状态变更，未查询。");return;}
    log<<L"活跃条件通过：无需修改设备或配置。\r\n";
    PostMessageW(mainWindow,MSG_APPROVE,0,0);
    HANDLE approvals[]={cancelEvent,decisionEvent};
    if(WaitForMultipleObjects(2,approvals,FALSE,INFINITE)!=WAIT_OBJECT_0+1||!approved.load()||Cancelled()){
        done(L"用户未授权定向查询，未查询。");return;
    }
    // No shared writer: exclusive open. This cannot start or modify the app.
    Handle h(CreateFileW(id.path.c_str(),GENERIC_READ|GENERIC_WRITE,0,nullptr,OPEN_EXISTING,FILE_FLAG_OVERLAPPED,nullptr));
    if(!h){Fail(Code(L"TargetHidExclusiveOpenError",GetLastError()));done(L"厂商接口独占访问失败；不抢占其他软件，不查询。");return;}
    if(!Recheck(id,h.value)){done(L"独占句柄的设备身份或描述符变更，不查询。");return;}
    std::array<Six,3> values{};int count=0;
    const std::array<const wchar_t*,3> hints={
        L"六轴 1/3：现在缓慢持续向右旋转，不碰摇杆（勿停住）",
        L"六轴 2/3：现在缓慢持续向左旋转，不碰摇杆（勿停住）",
        L"六轴 3/3：改变手柄倾斜方向并保持姿态，勿碰摇杆"};
    QueryResult failure=QueryResult::Valid;
    bool firstDrainRecovered=false;
    for(size_t i=0;i<hints.size();++i){
        const wchar_t* prep=i==0?L"准备右转，等到继续旋转提示再动。":i==1?L"准备左转，等到继续旋转提示再动。":L"准备改变倾斜姿态，等到提示再动。";
        DrainObservation observation{};
        auto prepareAndDrain=[&](){
            observation={};
            if(!PrepareReadOnly(id,prep,h.value))return QueryResult::Guard;
            Status(L"正在排除旧35、自发响应（两个有界窗口约2.4秒），暂时不动作…");
            return DrainPrior(id,h.value,hints[i],i<2,observation);
        };
        auto prior=prepareAndDrain();
        // Exactly one additional full passive observation, and only before ANY write
        // for the exact motion/timing-only insufficiency. No stale/IO/background/identity/
        // other-input/cancel fault can enter this path. Recheck the entire identity.
        if(kp40_preflight::MayRecoverFirstDrain(prior==QueryResult::MotionTimingGuard,attempts,firstDrainRecovered,Cancelled())){
            const auto firstReason=lastGate;
            LogDrain(observation,log);
            if(!Recheck(id,h.value)){failure=QueryResult::Guard;break;}
            log<<L"首次查询前只读动作/时序未满足，零次查询："<<firstReason<<L"。本次运行只再准备并完整观察两窗一次。\r\n";
            firstDrainRecovered=true;lastGate.clear();
            prior=prepareAndDrain();
        }
        if(prior!=QueryResult::Valid){LogDrain(observation,log);failure=prior;break;}
        DWORD responseMs{};
        // No formatting or new wait is inserted between the clean drain and the original guarded send.
        auto r=OneQuery(id,h.value,values[i],attempts,responseMs);
        LogDrain(observation,log);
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
    const std::array<const wchar_t*,2> pedalPrep={
        L"摆正手柄，准备检查左扳机LT。先松开两只扳机。",
        L"准备检查右扳机RT。先松开两只扳机。"};
    const std::array<const wchar_t*,2> pedalCue={
        L"现在只缓慢按下并松开左扳机LT，右扳机RT保持不动（3秒）",
        L"现在只缓慢按下并松开右扳机RT，左扳机LT保持不动（3秒）"};
    for(size_t i=0;i<pedalCue.size();++i){
        if(!PrepareReadOnly(id,pedalPrep[i])){done(L"最后油刹对照未完成。");return;}
        AxisStats pedal{};kp40_preflight::SamplingTiming timing{};
        if(!Observe(id,3000,pedal,&timing,pedalCue[i])){done(L"最后油刹对照未完成。");return;}
        log<<L"油刹 XInput 同一槽、"<<(i==0?L"单独LT":L"单独RT")<<L"阶段：n="<<pedal.n<<L" LT跨度="<<pedal.Span(0)
           <<L" RT跨度="<<pedal.Span(1)<<L" LT峰值="<<pedal.hi[0]<<L" RT峰值="<<pedal.hi[1]
           <<L" 最大采样间隔ms="<<timing.maxGap<<L"；分段观察，不代表已验证独立线性踏板。\r\n";
        if(pedal.n<4||!timing.Pass(3000)){Fail(L"PedalObservationInsufficient");done(L"最后油刹证据采样不足，不追加查询。");return;}
    }
    done(changed?L"候选六轴出现变化，需开发者进一步核对。":L"候选数据未见动作变化，不能宣布已支持。");
}
static int SelfTest(){
    if(auto failure=kp40_preflight::RunPreflightSelftest())return 100+(int)failure;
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
    // Probe2 and correct Probe4 reported these exact relationships, with local
    // private instance IDs replaced by synthetic suffixes. The vJoy pair and
    // unknown HID metadata are deliberately not considered target nodes.
    const std::wstring hub=LR"(USB\VID_05E3&PID_0610\HUB)",root=LR"(USB\VID_20BC&PID_5127\ROOT)",
        mi0=LR"(USB\VID_20BC&PID_5127&MI_00\M0)",mi1=LR"(USB\VID_20BC&PID_5127&MI_01\M1)",
        alias=LR"(USB\VID_20BC&PID_5127\XUSBALIAS)",pad=LR"(HID\VID_20BC&PID_5127\GAMEPAD)",
        vendor=LR"(HID\VID_20BC&PID_5127&MI_01\VENDOR)";
    std::vector<NodeEvidence> observed={
        {root,RootFromChain({root,hub}),L"USBCCGP"},
        {mi0,RootFromChain({mi0,root,hub}),L"XUSB22"},
        {mi1,RootFromChain({mi1,root,hub}),L"HIDUSB"},
        {alias,RootFromChain({alias,mi0,root,hub}),L"HIDUSB"},
        {pad,RootFromChain({pad,alias,mi0,root,hub}),L""},
        {vendor,RootFromChain({vendor,mi1,root,hub}),L""},
        {LR"(HID\VID_1234&PID_BEAD\VJOY)",L"",L""},
        {LR"(ROOT\VJOY\SYNTHETIC)",L"",L"VJOY"},
        {LR"(HID\UNKNOWN\KEYBOARD)",L"",L""}};
    std::wstring actual;
    if(!CheckTopology(observed,actual)||actual!=root)return 15;
    auto ambiguous=observed;ambiguous.push_back({LR"(USB\VID_20BC&PID_5127\OTHER)",LR"(USB\VID_20BC&PID_5127\OTHER)",L"USBCCGP"});
    if(CheckTopology(ambiguous,actual)||lastGate!=L"MultipleTargetUsbRoots")return 16;
    auto incomplete=observed;incomplete[5].root=RootFromChain({vendor,mi1});
    if(CheckTopology(incomplete,actual)||lastGate!=L"TargetUsbAncestryUnproven")return 17;
    auto badService=observed;badService[1].service=L"HIDUSB";
    if(CheckTopology(badService,actual)||lastGate!=L"TargetMI00XInputServiceMismatch")return 18;
    auto otherKnown=observed;otherKnown.push_back({LR"(USB\VID_20DD&PID_5127\OTHER)",L"",L""});
    if(CheckTopology(otherKnown,actual)||lastGate!=L"OtherKnownPhysicalController")return 19;
    if(RootFromChain({vendor,LR"(BTHENUM\VID_20BC&PID_5127\BT)",hub})!=L"")return 20;
    auto bluetooth=observed;bluetooth.push_back({LR"(BTHENUM\VID&000220BC_PID&5127\BT)",L"",L""});
    if(CheckTopology(bluetooth,actual)||lastGate!=L"OtherKnownPhysicalController")return 21;
    if(TargetModel(LR"(HID\UNRELATED\VID_20BC&PID_5127)")||!InterfaceNumber(vendor,L"MI_01")||InterfaceNumber(vendor,L"MI_010"))return 22;
    std::vector<std::wstring> list;
    if(!MultiString({L'a',0,L'b',0,0},list)||list.size()!=2||list[1]!=L"b"||
        !MultiString({0},list)||!list.empty()||MultiString({L'a',0},list))return 23;
    std::wstring selected;
    if(!AddTargetPath(LR"(\\?\HID#VID_20BC&PID_5127&MI_01#ONE#{GUID})",selected)||
        !AddTargetPath(LR"(\\?\hid#vid_20bc&pid_5127&mi_01#one#{guid})",selected))return 24;
    if(AddTargetPath(LR"(\\?\HID#VID_20BC&PID_5127&MI_01#TWO#{GUID})",selected)||lastGate!=L"MultipleTargetMI01HidInterfaces")return 25;
    if(AddTargetPath(LR"(\\?\HID#VID_1234&PID_BEAD#VJOY#{GUID})",selected)||lastGate!=L"TargetHidPathShapeMismatch")return 26;
    BusyInfo bs;bs.Add(Kind(L"BETOPGAME.EXE"),7);bs.Add(Kind(L"AIPAN70.EXE"),8);
    if(!bs.Official()||bs.Clear()||bs.UnsafeUpdate()||bs.betop.size()!=1||bs.aipan!=1||!Includes(bs.Text(),L"AiPan70=1"))return 27;
    bs.Add(Kind(L"BETOPFIRMWAREEXT.EXE"),9);if(!bs.UnsafeUpdate()||EvaluateExitWait(bs,50,false)!=ExitWait::Updater)return 28;
    BusyInfo boot;boot.Add(Kind(L"BOOTCOMMANDER.EXE"),10);boot.Add(Kind(L"BETOPUPDATER.EXE"),11);if(boot.updater!=2||!boot.UnsafeUpdate())return 29;
    BusyInfo unrelated;unrelated.Add(Kind(L"NOTEPAD.EXE"),12);if(!unrelated.Clear()||EvaluateExitWait(unrelated,0,false)!=ExitWait::Clear||EvaluateExitWait(unrelated,0,true)!=ExitWait::Cancelled||EvaluateExitWait(unrelated,90000,false)!=ExitWait::Timeout)return 30;
    BusyInfo wait;wait.Add(Kind(L"AIPAN70.EXE"),13);if(EvaluateExitWait(wait,89999,false)!=ExitWait::Waiting||EvaluateExitWait(wait,90000,false)!=ExitWait::Timeout)return 31;
    wait.Add(Kind(L"G7PRO.MOTION.EXE"),14);if(wait.p2w!=1||wait.Clear())return 32;
    if(!OfficialPath(LR"(C:\Official\bin\electron1.7.12\betopgame.exe)")||OfficialPath(LR"(C:\Official\betopgame.exe)")||OfficialPath(LR"(C:\Official\bin\electron1.7.12\betopgame.exe.fake)")||OfficialPath(LR"(C:\Official\bin\\electron1.7.12\betopgame.exe)"))return 33;
    if(!MainTitleClass(L"BetopGameMain",L"Chrome_WidgetWin_1")||MainTitleClass(L"BetopJoystickAssistant",L"Chrome_WidgetWin_1")||MainTitleClass(L"BetopGameMain",L"OtherClass"))return 34;
    const unsigned char expectedSha[32]={0x42,0xf6,0x9e,0xc4,0x34,0x55,0x74,0x62,0x0e,0x75,0xa2,0xb1,0xc1,0xca,0xc7,0x3b,0x2b,0x55,0x1c,0x50,0x4b,0xa2,0xe7,0x6c,0x24,0x9a,0x9e,0xe3,0x7b,0x81,0x6e,0xdf};
    if(!std::equal(OfficialMainSha.begin(),OfficialMainSha.end(),expectedSha))return 35;
    lastGate.clear();return 0;
}
static LRESULT CALLBACK FixtureWndProc(HWND w,UINT m,WPARAM a,LPARAM b){
    if(m==WM_PAINT){PAINTSTRUCT p{};BeginPaint(w,&p);EndPaint(w,&p);return 0;}
    return DefWindowProcW(w,m,a,b);
}
static int VerifyOwnedWindow(){
    // Actual Windows window ownership / hidden-window recovery. The only
    // HWNDs created/shown/destroyed here belong to this self-test process.
    HINSTANCE module=GetModuleHandleW(nullptr);WNDCLASSW wc{};wc.hInstance=module;wc.lpfnWndProc=FixtureWndProc;wc.lpszClassName=L"Chrome_WidgetWin_1";
    if(!RegisterClassW(&wc))return 36;
    HWND own=CreateWindowW(wc.lpszClassName,L"BetopGameMain",WS_OVERLAPPEDWINDOW,100,100,180,100,nullptr,nullptr,module,nullptr);
    HWND otherWindow=CreateWindowW(wc.lpszClassName,L"Own unrelated fixture",WS_OVERLAPPEDWINDOW,100,100,180,100,nullptr,nullptr,module,nullptr);
    struct DestroyFixtures{HWND a,b;~DestroyFixtures(){if(a)DestroyWindow(a);if(b)DestroyWindow(b);}} cleanup{own,otherWindow};
    if(!own||!otherWindow||IsWindowVisible(own)||IsWindowVisible(otherWindow))return 37;
    std::vector<DWORD> selfPids{GetCurrentProcessId()};WindowSearch fixture{&selfPids,{}};
    if(!EnumWindows(FindMainWindow,(LPARAM)&fixture)||fixture.found.size()!=1||fixture.found[0].first!=own||MainWindowMatches(otherWindow,GetCurrentProcessId())||MainWindowMatches(own,GetCurrentProcessId()+1))return 38;
    Handle me(OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION|SYNCHRONIZE,FALSE,GetCurrentProcessId()));std::wstring ownPath;FILETIME ownBorn{};
    if(!ProcessIdentity(me.value,GetCurrentProcessId(),ownPath,ownBorn)||ProcessIdentity(me.value,GetCurrentProcessId()+1,ownPath,ownBorn))return 39;
    ShowWindowAsync(own,SW_SHOW);auto startTick=GetTickCount64();while(!IsWindowVisible(own)&&GetTickCount64()-startTick<2000){MSG m{};for(int i=0;i<32&&PeekMessageW(&m,nullptr,0,0,PM_REMOVE);++i){TranslateMessage(&m);DispatchMessageW(&m);}Sleep(20);}
    if(!IsWindowVisible(own)||IsWindowVisible(otherWindow))return 40;
    lastGate.clear();return 0;
}
static int VerifyNativeIdle(){
    Handle cancel(CreateEventW(nullptr,TRUE,FALSE,nullptr));if(!cancel)return 1;cancelEvent=cancel.value;HidD_GetHidGuid(&hidGuid);
    BusyInfo b;std::wstring why;if(!ScanBusy(b,why)||!b.Clear())return 2;
    std::vector<std::wstring> present;if(!PresentNodes(present))return 4;for(const auto& id:present)if(TargetModel(Up(id)))return 5;
    Identity x;return !Gate(x)&&(lastGate==L"NoXInputSlot"||lastGate==L"TargetNotPresent")?0:3;
}
static int VerifyMockBlocker(bool updater){
    Handle cancel(CreateEventW(nullptr,TRUE,FALSE,nullptr));if(!cancel)return 1;cancelEvent=cancel.value;
    BusyInfo b;std::wstring why;if(!ScanBusy(b,why))return 2;
    if(updater)return b.firmware>0&&EvaluateExitWait(b,0,false)==ExitWait::Updater?0:3;
    if(b.betop.size()!=1||b.UnsafeUpdate()||EvaluateExitWait(b,90000,false)!=ExitWait::Timeout)return 4;
    ClientWindow c;return !LocateMain(b,c)&&lastGate==L"MainWindowNotFound"?0:5;
}
static HFONT font{};
static HWND Ctrl(const wchar_t* cls,const wchar_t* text,DWORD style,int x,int y,int w,int h,int id=0,DWORD ex=0){
    HWND child=CreateWindowExW(ex,cls,text,WS_CHILD|WS_VISIBLE|style,x,y,w,h,mainWindow,(HMENU)(INT_PTR)id,GetModuleHandleW(nullptr),nullptr);
    if(child)SendMessageW(child,WM_SETFONT,(WPARAM)font,TRUE);return child;
}
static void HideHelp(){ShowWindow(helpText,SW_HIDE);ShowWindow(helpCheck,SW_HIDE);ShowWindow(helpWait,SW_HIDE);ShowWindow(dataBox,SW_SHOW);}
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
        intro=Ctrl(L"STATIC",L"只测原有体感→左摇杆映射。退出 iControl、游戏和 Pad2Wheel；若北通窗口不见，可定位隐藏主窗。只连接这只 2.4G 接收器，不改配置或固件。",0,20,18,650,64);
        versionCheck=Ctrl(L"BUTTON",L"已核对手柄固件1.2.2 / 接收器1.1.8（不确定，请勿开始或升级）",BS_AUTOCHECKBOX,20,79,650,32,5);
        progress=Ctrl(L"STATIC",L"勾选后点击开始；内置自动准备和有限重试。活跃条件通过才询问读取六轴。",0,20,116,650,53);
        dataBox=Ctrl(L"EDIT",L"报告将在本窗口显示。",ES_MULTILINE|ES_READONLY|WS_VSCROLL|ES_AUTOVSCROLL,20,175,650,185,0,WS_EX_CLIENTEDGE);
        startButton=Ctrl(L"BUTTON",L"开始只读预检",BS_DEFPUSHBUTTON,20,378,156,45,1);
        cancelButton=Ctrl(L"BUTTON",L"取消",BS_PUSHBUTTON,183,378,96,45,2);
        copyButton=Ctrl(L"BUTTON",L"复制报告",BS_PUSHBUTTON,386,378,120,45,3);
        saveButton=Ctrl(L"BUTTON",L"保存报告",BS_PUSHBUTTON,516,378,154,45,4);
        helpText=Ctrl(L"STATIC",L"",0,20,169,650,114);
        helpCheck=Ctrl(L"BUTTON",L"我知晓：只有确认没有升级/配置写入，且已保存设置后才正常退出。",BS_AUTOCHECKBOX,20,285,650,37,6);
        helpWait=Ctrl(L"BUTTON",L"显示北通窗口并等待退出",BS_PUSHBUTTON,20,326,300,40,7);
        HideHelp();SetWorking(false);
        DEV_BROADCAST_DEVICEINTERFACE_W f{};f.dbcc_size=sizeof(f);f.dbcc_devicetype=DBT_DEVTYP_DEVICEINTERFACE;f.dbcc_classguid=hidGuid;
        notification=RegisterDeviceNotificationW(hwnd,&f,DEVICE_NOTIFY_WINDOW_HANDLE);return 0;
    }
    case WM_COMMAND:
        if(LOWORD(w)==5&&!active.load()){SetWorking(false);return 0;}
        if(LOWORD(w)==1&&!active.load()&&!queryAttempted.load()&&SendMessageW(versionCheck,BM_GETCHECK,0,0)==BST_CHECKED){
            if(worker.joinable())worker.join();finalReport.clear();SetWindowTextW(dataBox,L"");
            if(!notification){SetWindowTextW(progress,L"无法订阅设备变更，已拒绝采样。");return 0;}
            ResetEvent(cancelEvent);ResetEvent(decisionEvent);ResetEvent(helperEvent);helperAction=0;approved=false;resolvingOfficial=false;active=true;SetWorking(true);
            worker=std::thread([](){
                try{Run();}catch(...){
                    auto t=new std::wstring(L"诊断异常结束。未继续请求；无法确认已经发送的请求次数。");
                    if(!PostMessageW(mainWindow,MSG_DONE,0,(LPARAM)t))delete t;
                }
            });return 0;
        }
        if(LOWORD(w)==6&&resolvingOfficial.load()&&active.load()){EnableWindow(helpWait,SendMessageW(helpCheck,BM_GETCHECK,0,0)==BST_CHECKED);return 0;}
        if(LOWORD(w)==7&&resolvingOfficial.load()&&active.load()&&SendMessageW(helpCheck,BM_GETCHECK,0,0)==BST_CHECKED){
            EnableWindow(helpWait,FALSE);EnableWindow(helpCheck,FALSE);helperAction=1;SetEvent(helperEvent);return 0;
        }
        if(LOWORD(w)==2&&active){SetEvent(cancelEvent);SetWindowTextW(progress,L"正在结束，请稍候…");return 0;}
        if(LOWORD(w)==3&&!active)Copy();
        if(LOWORD(w)==4&&!active)Save();
        return 0;
    case MSG_STAGE_READY:{
        auto p=(StageOffer*)l;
        if(!Cancelled()&&active.load()&&p->serial==stageSerial.load()&&IsWindowVisible(hwnd)&&!IsIconic(hwnd)&&
           IsWindowVisible(progress)&&SetWindowTextW(progress,p->text.c_str())){
            // Force the target control to paint before acknowledging the cue. This proves UI dispatch,
            // not human perception; the visible countdown still allows the user to prepare.
            if(RedrawWindow(progress,nullptr,nullptr,RDW_INVALIDATE|RDW_ERASE|RDW_UPDATENOW)){
                stagePresented=p->serial;SetEvent(stageEvent);
            }
        }
        delete p;return 0;
    }
    case MSG_TEXT:{auto text=(std::wstring*)l;if(!Cancelled())SetWindowTextW(progress,text->c_str());delete text;return 0;}
    case MSG_HELP:{auto p=(HelpOffer*)l;if(!Cancelled()){
        SetWindowTextW(progress,L"发现北通后台，只定位并等待退出，不结束进程。\r\n如不能确认没有升级，先取消。");
        ShowWindow(dataBox,SW_HIDE);SetWindowTextW(helpText,p->text.c_str());ShowWindow(helpText,SW_SHOW);
        SendMessageW(helpCheck,BM_SETCHECK,BST_UNCHECKED,0);EnableWindow(helpCheck,TRUE);ShowWindow(helpCheck,SW_SHOW);
        SetWindowTextW(helpWait,p->canShow?L"显示北通窗口并等待退出":L"等待应用正常退出");EnableWindow(helpWait,FALSE);ShowWindow(helpWait,SW_SHOW);
    }delete p;return 0;}
    case MSG_HELP_HIDE:HideHelp();return 0;
    case MSG_APPROVE:
        if(!Cancelled()){
            int answer=MessageBoxW(hwnd,L"已观察到原有左摇杆映射随手柄旋转变化。是否允许一次性向唯一厂商接口发出最多 3 次已核实的 0x35 状态读取？\n不切换模式、不改配置、不进入工厂。若首个响应全零、回显或异常，立即停止。",
                Title,MB_YESNO|MB_ICONQUESTION|MB_DEFBUTTON2);
            approved=answer==IDYES&&!Cancelled();
        }
        if(!approved)SetEvent(cancelEvent);SetEvent(decisionEvent);return 0;
    case MSG_DONE:{
        auto t=(std::wstring*)l;finalReport=*t;delete t;active=false;resolvingOfficial=false;HideHelp();
        SetWindowTextW(dataBox,finalReport.c_str());SetWindowTextW(progress,L"已结束。请预览并复制或保存报告；不自动发送。");
        SetWorking(false);return 0;
    }
    case WM_DEVICECHANGE:
        if(active&&!resolvingOfficial.load()&&(w==DBT_DEVICEARRIVAL||w==DBT_DEVICEREMOVECOMPLETE||w==DBT_DEVNODES_CHANGED))SetEvent(cancelEvent);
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
static int VerifyStagePrompts(){
    // A real self-owned window runs the exact normal Wnd/StageVisible code.
    // No device reads, writes, queries, or third-party windows are used.
    Handle cancel(CreateEventW(nullptr,TRUE,FALSE,nullptr)),stage(CreateEventW(nullptr,TRUE,FALSE,nullptr));
    if(!cancel||!stage)return 41;
    cancelEvent=cancel.value;stageEvent=stage.value;HidD_GetHidGuid(&hidGuid);
    HINSTANCE module=GetModuleHandleW(nullptr);WNDCLASSW wc{};
    wc.hInstance=module;wc.lpfnWndProc=Wnd;wc.hbrBackground=(HBRUSH)(COLOR_WINDOW+1);wc.lpszClassName=L"KP40StageFixture";
    if(!RegisterClassW(&wc))return 42;
    HWND own=CreateWindowW(wc.lpszClassName,L"Self-owned stage test",WS_OVERLAPPEDWINDOW,100,100,712,486,nullptr,nullptr,module,nullptr);
    if(!own)return 43;
    struct FixtureCleanup {HWND hwnd;~FixtureCleanup(){active=false;DestroyWindow(hwnd);}} cleanup{own};
    auto pump=[](){MSG m{};for(int i=0;i<64&&PeekMessageW(&m,nullptr,0,0,PM_REMOVE);++i){TranslateMessage(&m);DispatchMessageW(&m);}};
    auto run=[&](const wchar_t* cue,DWORD timeout,bool dispatch){
        std::atomic<bool> finished{false};bool ok=false;
        std::thread t([&]{ok=StageVisible(cue,timeout);finished=true;});
        while(!finished.load()){if(dispatch)pump();Sleep(5);}
        t.join();return ok;
    };
    active=true;ShowWindow(own,SW_SHOWNOACTIVATE);UpdateWindow(own);
    if(!run(L"self-test displayed cue",2000,true))return 44;
    wchar_t text[128]{};GetWindowTextW(progress,text,128);
    if(wcscmp(text,L"self-test displayed cue")||stagePresented.load()!=stageSerial.load())return 45;
    ShowWindow(own,SW_HIDE);
    if(run(L"hidden cue must not acknowledge",250,true))return 46;
    ShowWindow(own,SW_SHOWNOACTIVATE);UpdateWindow(own);
    if(run(L"undispatched cue",250,false))return 47;
    if(!run(L"fresh cue after timeout",2000,true))return 48;
    GetWindowTextW(progress,text,128);if(wcscmp(text,L"fresh cue after timeout"))return 49;
    SetEvent(cancelEvent);if(run(L"cancelled cue",250,true))return 50;
    ResetEvent(cancelEvent);pump();
    return 0;
}
int WINAPI wWinMain(HINSTANCE instance,HINSTANCE,LPWSTR args,int show){
    if(args&&wcscmp(args,L"--selftest")==0)return SelfTest();
    if(args&&wcscmp(args,L"--verify-owned-window")==0)return VerifyOwnedWindow();
    if(args&&wcscmp(args,L"--verify-stage-prompts")==0)return VerifyStagePrompts();
    if(args&&wcscmp(args,L"--verify-native-idle")==0)return VerifyNativeIdle();
    if(args&&wcscmp(args,L"--verify-mock-updater")==0)return VerifyMockBlocker(true);
    if(args&&wcscmp(args,L"--verify-mock-client")==0)return VerifyMockBlocker(false);
    Handle single(CreateMutexW(nullptr,TRUE,L"Local\\KP40.SixAxisDiagnostic.Single"));
    if(!single||GetLastError()==ERROR_ALREADY_EXISTS)return 1;
    Handle cancel(CreateEventW(nullptr,TRUE,FALSE,nullptr)),decision(CreateEventW(nullptr,TRUE,FALSE,nullptr)),helper(CreateEventW(nullptr,TRUE,FALSE,nullptr)),stage(CreateEventW(nullptr,TRUE,FALSE,nullptr));
    if(!cancel||!decision||!helper||!stage)return 1;cancelEvent=cancel.value;decisionEvent=decision.value;helperEvent=helper.value;stageEvent=stage.value;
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
