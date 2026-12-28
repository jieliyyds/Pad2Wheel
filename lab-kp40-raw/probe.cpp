// Standalone, opt-in diagnostic for the exact KP40 USB receiver collection.
// No service, game, driver, firmware, profile, rumble, or factory-mode action.
// Only the exact V4-proven 0x35 read-status packet, bounded V7 staged sampling; independent XInput fallback after verified close only.
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <wtsapi32.h>
#include <memory>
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
#include "stream.h"
#include "stream_selftest.h"
#include "deadline_wait.h"
#include "passive_pedals.h"
#include "capture_flow.h"
#include "v8_flow.h"
#ifdef KP40_REFERENCE_CAPTURE_INTERNAL
#include "native_reference_capture.h"
#endif
#include <iomanip>
#if __has_include("build_identity.h")
#include "build_identity.h"
#else
#define KP40_BUILD L"local-unversioned"
#endif

#ifdef KP40_REFERENCE_CAPTURE_INTERNAL
#ifdef KP40_REFERENCE_PLAYER_APPROX
static constexpr const wchar_t *Title=L"北通鲲鹏40 · 原生数据采集（非驾驶版）";
#else
static constexpr const wchar_t *Title=L"北通鲲鹏40 · 开发方独立物理参考采集（未发布）";
#endif
#else
static constexpr const wchar_t *Title=L"北通鲲鹏40 · V8 转向输入验证";
#endif
static constexpr UINT MSG_TEXT=WM_APP+1, MSG_DONE=WM_APP+2, MSG_APPROVE=WM_APP+3, MSG_HELP=WM_APP+4, MSG_HELP_HIDE=WM_APP+5, MSG_STAGE_READY=WM_APP+6;
static HWND mainWindow{},intro{},progress{},dataBox{},wheelPreview{},versionCheck{},startButton{},cancelButton{},skipButton{},copyButton{},saveButton{},helpText{},helpCheck{},helpWait{};
static HANDLE cancelEvent{},decisionEvent{},helperEvent{},stageEvent{};
static std::atomic<bool> active{false},approved{false},queryAttempted{false},resolvingOfficial{false},ioPoisoned{false};
static std::atomic<int> helperAction{0};
static std::atomic<unsigned long> stageSerial{0},stagePresented{0};
static std::atomic<double> stagePaintMs{-1};
static std::thread worker;
static HDEVNOTIFY notification{};
static bool sessionNotification=false;
static GUID hidGuid{};
static std::wstring finalReport;
static std::wstring reportDirectoryFixture;
// One latest-value UI snapshot; no posted queue of measurements, no device or
// output calls. An invalid/faulted stream immediately invalidates this state.
static std::atomic<bool> previewValid{false},previewUiReady{false};
#ifdef KP40_INTERNAL_PREVIEW_UI_FIXTURE
// Only defined by the standalone no-device GUI fixture translation unit.
// The distributed diagnostic has no simulated focus/angle UI test入口.
static bool previewFixtureForeground=false;
#endif
static std::atomic<unsigned> previewPaints{0};
static std::atomic<double> visualAngle{0},visualStamp{-1},rawPercent{0},rawStamp{-1};
static std::atomic<int> visualLt{0},visualRt{0};
static int mappingNeutral=0,mappingPolarity=0;
static std::atomic<bool> rawValid{false},previewConsent{false},mappingVerified{false};
static std::atomic<unsigned> rawPaints{0};
static std::atomic<bool> skipAllowed{false};
static std::atomic<unsigned long> skipRequested{0},skipEpoch{0};
static void PreviewRawOff(){rawValid=false;rawStamp=-1;}

static void PreviewOff(){previewValid=false;visualStamp=-1;PreviewRawOff();}
// The old full-physics route is preserved but never executed by V8.
// It cannot accidentally label a raw percent as a physical angle.
static void PreviewPublish(double,double){PreviewRawOff();}
static void PreviewOrdinary(const XINPUT_GAMEPAD& p,double stamp){
    if(!std::isfinite(stamp)||stamp<0){PreviewOff();return;}
    visualAngle=kp40_v8::LxPercent(p.sThumbLX);
    visualLt=p.bLeftTrigger;visualRt=p.bRightTrigger;visualStamp=stamp;previewValid=true;
}
static void PreviewRaw(double value,double stamp){
    if(!std::isfinite(value)||std::abs(value)>100||!std::isfinite(stamp)||stamp<0){PreviewRawOff();return;}
    rawPercent=value;rawStamp=stamp;rawValid=true;
}
static constexpr UINT_PTR PreviewTimer=801;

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
static double QpcMs(){
    LARGE_INTEGER now{},freq{};
    if(!QueryPerformanceCounter(&now)||!QueryPerformanceFrequency(&freq)||freq.QuadPart<=0)return -1;
    return (double)now.QuadPart*1000.0/(double)freq.QuadPart;
}
static bool Cancelled(){return WaitForSingleObject(cancelEvent,0)==WAIT_OBJECT_0;}
static bool Pause(DWORD ms){return WaitForSingleObject(cancelEvent,ms)==WAIT_TIMEOUT;}
static void Status(const std::wstring&s){auto p=new std::wstring(s);if(!PostMessageW(mainWindow,MSG_TEXT,0,(LPARAM)p))delete p;}

// UI receives ownership of StageOffer. No stack pointer is posted.
struct StageOffer{unsigned long serial;std::wstring text;};
static unsigned long OfferStage(const std::wstring& text){
    if(Cancelled()||!stageEvent)return 0;
    ResetEvent(stageEvent);
    const auto serial=++stageSerial;
    auto p=new StageOffer{serial,text};
    if(!PostMessageW(mainWindow,MSG_STAGE_READY,0,(LPARAM)p)){delete p;return 0;}
    return serial;
}
static bool StageVisible(const std::wstring& text,DWORD timeout=3000){
    const auto serial=OfferStage(text);if(!serial)return false;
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
static bool Fail(const std::wstring& reason){PreviewOff();lastGate=reason;return false;}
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
static bool SingleSlot(DWORD& slot,XINPUT_GAMEPAD* state=nullptr,std::wstring* reason=nullptr,DWORD* packet=nullptr){
    int found=-1;
    for(DWORD i=0;i<4;++i){
        XINPUT_STATE x{};DWORD rc=XInputGetState(i,&x);
        if(rc==ERROR_DEVICE_NOT_CONNECTED)continue;
        if(rc!=ERROR_SUCCESS){if(reason)*reason=Code(L"XInputStateError",rc);return false;}
        if(found>=0){if(reason)*reason=L"MultipleXInputSlots";return false;}
        found=(int)i;if(state)*state=x.Gamepad;if(packet)*packet=x.dwPacketNumber;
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
        if(Cancelled()||!IsWindowVisible(mainWindow)||IsIconic(mainWindow)||GetForegroundWindow()!=mainWindow)return Fail(L"ReadOnlyInputWindowHidden");
        if(BusyPrograms(&lastGate)||!SingleSlot(slot,&p,&lastGate))return false;
        if(slot!=id.slot)return Fail(L"TargetSlotChanged");
        s.Add({p.bLeftTrigger,p.bRightTrigger,p.sThumbLX,p.sThumbLY,p.sThumbRX,p.sThumbRY});
        PreviewOrdinary(p,QpcMs());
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
        if(check.Pass()){mappingNeutral=stability.baseline.Mean(2);mappingPolarity=check.rightDelta>0?1:-1;mappingVerified=true;return PreflightResult::Verified;}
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
struct TransferStorage{
    Handle event{CreateEventW(nullptr,TRUE,FALSE,nullptr)};
    OVERLAPPED ov{};Report buffer{};
    TransferStorage(){ov.hEvent=event.value;}
};
static Io PoisonTransfer(std::unique_ptr<TransferStorage>& pending){
    // The driver has not retired this OVERLAPPED. Neither the stack nor the
    // allocator may reuse its event, storage or buffer. Intentionally retain
    // this single operation until process termination; the owner closes HID,
    // never writes again, and the UI can still display/save/close the report.
    // The OS owns pending-I/O teardown at process exit; a faulty driver is
    // not claimed repaired. The process never retries this one diagnostic run.
    (void)pending.release();ioPoisoned=true;queryAttempted=true;
    SetEvent(cancelEvent);return Io::Error;
}
// Generic one-shot waiter owns no device state. Each idle probe starts
// its deadline only after the read is pending; ordinary fallback must also
// prove the monotone minimum duration. No timer alone proves an empty queue.
class QuietTimer {
    p2w_timing::DeadlineWait timer;
public:
    explicit QuietTimer(bool enabled=true):timer(enabled){}
    bool Precise()const{return timer.Precise();}
    DWORD Wait(HANDLE completion,double duration){
        double begin=p2w_timing::ClockMs();
        if(!std::isfinite(duration)||duration<1||duration>25)return WAIT_FAILED;
        return timer.WaitUntil(cancelEvent,completion,begin,begin+duration);
    }
};
struct QuietReadEvidence{double requestedCancel{-1},retirementMs{};};
static Io Transfer(HANDLE h,Report& bytes,bool write,DWORD timeout,DWORD& n,QuietTimer* quiet=nullptr,
                   double duration=0,QuietReadEvidence* proof=nullptr){
    n=0;if(Cancelled()||ioPoisoned)return Io::Interrupted;
    auto pending=std::make_unique<TransferStorage>();if(!pending->event)return Io::Error;
    if(write)pending->buffer=bytes;
    auto& ov=pending->ov;auto& storage=pending->buffer;
    BOOL ok=write?WriteFile(h,storage.data(),(DWORD)storage.size(),&n,&ov):ReadFile(h,storage.data(),(DWORD)storage.size(),&n,&ov);
    if(ok){if(!write)bytes=storage;return Io::Complete;}
    if(GetLastError()!=ERROR_IO_PENDING)return Io::Error;
    HANDLE choices[]={cancelEvent,pending->event.value};
    DWORD w=quiet&&!write?quiet->Wait(pending->event.value,duration):WaitForMultipleObjects(2,choices,FALSE,timeout);
    if(w==WAIT_OBJECT_0+1){
      const BOOL retired=GetOverlappedResult(h,&ov,&n,FALSE);
      if(!retired){DWORD error=GetLastError();if(error==ERROR_IO_INCOMPLETE||error==ERROR_INVALID_HANDLE||error==ERROR_INVALID_PARAMETER){CancelIoEx(h,&ov);return PoisonTransfer(pending);}}
      if(retired){if(!write)bytes=storage;return Io::Complete;}
      return Io::Error;
    }
    // CancelIoEx requests cancellation, it does not wait. Never use TRUE or
    // wait indefinitely. A late completion after cancellation is classified.
    const double cancelAt=proof?QpcMs():-1;
    CancelIoEx(h,&ov);
    if(WaitForSingleObject(pending->event.value,500)!=WAIT_OBJECT_0)return PoisonTransfer(pending);
    const BOOL retired=GetOverlappedResult(h,&ov,&n,FALSE);
    const DWORD retireError=retired?ERROR_SUCCESS:GetLastError();
    if(retireError==ERROR_IO_INCOMPLETE||retireError==ERROR_INVALID_HANDLE||retireError==ERROR_INVALID_PARAMETER)return PoisonTransfer(pending);
    if(Cancelled())return Io::Interrupted;
    if(w!=WAIT_TIMEOUT)return Io::Error;
    if(retired){if(!write)bytes=storage;return Io::Complete;} // data won the cancellation race
    if(retireError==ERROR_OPERATION_ABORTED){
      if(proof){double done=QpcMs();if(cancelAt<0||done<cancelAt||!std::isfinite(done))return Io::Error;
                proof->requestedCancel=cancelAt;proof->retirementMs=done-cancelAt;}
      return Io::Timeout;
    }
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
#include "stream_win.inc"
#ifdef KP40_REFERENCE_CAPTURE_INTERNAL
#include "native_reference_capture_win.inc"
#endif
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

// Native coverage failure is deliberately separate from hard errors. This
// fallback has no native stream handle and cannot issue a device command.
// Metadata-only identity verification is reused before and after each window.
static bool PassiveInputGuard(const Identity& id,XINPUT_GAMEPAD* state){
    if(Cancelled()||!approved.load()||!IsWindowVisible(mainWindow)||IsIconic(mainWindow)||GetForegroundWindow()!=mainWindow)
        return Fail(L"IndependentInputCancelledOrWindowHidden");
    DWORD slot{};
    if(!SingleSlot(slot,state,&lastGate))return false;
    if(slot!=id.slot)return Fail(L"TargetSlotChanged");
    if(BusyPrograms(&lastGate))return false;
    return !Cancelled()||Fail(L"IndependentInputCancelledOrPnpChanged");
}
static bool ReadIndependentWindow(const Identity& id,const std::wstring& cue,unsigned duration,kp40_v6::InputWindow& out){
    if(!PassiveInputGuard(id,nullptr)||!Recheck(id))return false;
    if(!StageVisible(cue))return Fail(L"IndependentInputCueNotPresented");
    out.duration=duration;out.begin=GetTickCount64();
    while(GetTickCount64()-out.begin<duration){
        XINPUT_GAMEPAD input{};
        if(!PassiveInputGuard(id,&input))return false;
        auto t=GetTickCount64();
        if(t-out.begin>=duration)break;
        if(!out.Add({t,input.bLeftTrigger,input.bRightTrigger}))return Fail(L"IndependentInputTimingGap");
        if(!Pause(25))return Fail(L"IndependentInputCancelled");
    }
    out.end=GetTickCount64();out.completed=true;
    if(!out.Good()){out.completed=false;return Fail(L"IndependentInputTimingGap");}
    if(!PassiveInputGuard(id,nullptr)||!Recheck(id)){out.completed=false;return false;}
    // Identity metadata checks can take time. Re-check stop/visibility before
    // considering this window complete, without reading or writing again.
    if(Cancelled()||!approved.load()||!IsWindowVisible(mainWindow)||IsIconic(mainWindow)||GetForegroundWindow()!=mainWindow){
        out.completed=false;return Fail(L"IndependentInputCancelledOrWindowHidden");}
    return true;
}
static bool CollectIndependentPedals(const Identity& id,bool& allOk,std::wostringstream& log){
    using namespace kp40_v6;
    allOk=true;
    log<<L"独立只读XInput油刹：原生六轴检查未达标，主动会话已关闭；此后不会发送设备查询。此证据只描述独立输入动作，250ms窗口间隔不代表实时输出或每帧新鲜；不代表原生六轴与扳机同时工作。\r\n";
    const wchar_t* action[]={L"仅慢慢压满左扳机并保持，右扳机不动。",L"仅慢慢压满右扳机并保持，左扳机不动。",L"同时慢慢压满两只扳机并保持，手柄不必转动。"};
    for(int phase=0;phase<3;++phase){
        auto prefix=L"独立油刹 "+std::to_wstring(phase+1)+L"/3：";
        InputWindow start,motion,release;
        bool ok=ReadIndependentWindow(id,prefix+L"手柄平放，松开两扳机；等下一提示。",800,start)&&
                ReadIndependentWindow(id,prefix+action[phase],3200,motion)&&
                ReadIndependentWindow(id,prefix+L"松开两扳机，保持松开。",1200,release);
        auto evidence=IndependentPedal(start,motion,release,phase);
        LogIndependentPedal(log,phase,start,motion,release,evidence);
        if(!ok){allOk=false;return false;}
        allOk&=evidence.valid;
    }
    if(Cancelled()||!approved.load()){allOk=false;return Fail(L"IndependentInputCancelled");}
    return true;
}
// V8 short candidate uses the unchanged, already guarded native Query.
// No additional command, output, configuration or alternate interface.
enum class RawResult {Complete, Quality, Fault};
static RawResult CollectRelative(NativeStream& stream,bool& direction,bool& normalized,std::wostringstream& log){
    using namespace kp40_v8;
    Anchors a;a.quiet=stream.QuietReference();a.flat=stream.QuietFlat();a.neutral=mappingNeutral;a.polarity=mappingPolarity;
    direction=normalized=false;
    auto partial=[&](){
        if(a.phase<5&&!a.path[a.phase].s.empty()){
            LogBlock(L"未完成阶段匿名聚合",a.path[a.phase],log);
            if(a.phase>0){auto d=sub(a.path[a.phase].Mean(false),a.anchor[a.phase-1].Mean(false));
                 log<<L"未完成段相对上一静锚ACC均值差raw="<<d[0]<<L","<<d[1]<<L","<<d[2]<<L"。非物理量纲。\r\n";}
        }
    };
    auto invalid=[&](){PreviewRawOff();skipAllowed=false;skipRequested=0;partial();return RawResult::Fault;};
    auto quality=[&](const char* why){
        PreviewRawOff();skipAllowed=false;skipRequested=0;
        log<<L"原生单轴候选未验证："<<WidenAscii(why)<<L"；静稳锚="<<a.phase<<L"/5。\r\n";
        partial();return RawResult::Quality;
    };
    if(!stream.FullGuard()||!StageVisible(L"请正常竖握（手柄顶边朝上、面朝自己），不按扳机，放在中间位置。"))return invalid();
    if(!stream.IdleUntil(QpcMs()+1500)||!stream.FullGuard())return invalid();
    const wchar_t* cues[]={L"1/5 中间：保持竖握，松开摇杆及扳机，静止。",L"2/5 向右转：现在像方向盘一样缓慢右转约30–45度（不翻面），转到后停稳。",L"3/5 回正：慢慢回到中间，停稳。",L"4/5 向左转：现在像方向盘一样缓慢左转约30–45度（不翻面），转到后停稳。",L"5/5 回正：慢慢回到中间，停稳。"};
    // Cue transitions keep continuous native receive timing and classify by
    // actual UI acknowledgement. Query hard deadline never resets.
    for(unsigned i=0;i<5;++i){
        if(i&&!stream.FullGuard())return invalid();
        if(stream.budget.attempts+kp40_v7::MaxCount(AnchorMs+100)>kp40_v5::MaxRequests)return quality("local_budget_short");
        double begin=QpcMs(),ack=-1;auto serial=OfferStage(cues[i]);
        if(!serial||!std::isfinite(begin)||begin<0){stream.Halt(L"V8CueUnavailable");return invalid();}
        bool begun=false,accepted=false,directionNotice=false;skipAllowed=false;
        for(unsigned n=0;n<kp40_v7::MaxCount(AnchorMs+100);++n){
            if(!stream.AckCapture(true,serial,begin,ack))return invalid();
            if(ack>=0&&!begun){if(!a.Begin(i,ack)){stream.Halt(L"V8AnchorState");return invalid();}begun=true;skipEpoch=serial;skipAllowed=true;}
            if(ack>=0&&QpcMs()-ack>=AnchorMs)break;
            if(skipRequested.exchange(0)==serial)return quality("player_skipped");
            Sample s{};const double latest=a.last<0?-1:a.last+kp40_v5::MaxGapMs;
            if(!stream.Query(25,55,s,latest))return invalid();
            if(!stream.AckCapture(true,serial,begin,ack))return invalid();
            if(ack>=0&&!begun){if(!a.Begin(i,ack)){stream.Halt(L"V8AnchorState");return invalid();}begun=true;skipEpoch=serial;skipAllowed=true;}
            if(ack>=0&&s.ms>ack+AnchorMs)break;
            if(begun&&!directionNotice&&i!=0&&Target(i,s.lx,a.neutral,a.polarity)){directionNotice=true;Status(L"已识别目标输入方向：保持当前姿势不动，检测稳定后自动进入下一步。请勿碰摇杆和扳机。");}
            auto step=a.Push(s,begun);
            if(step==Step::Fault){stream.Halt(L"V8AnchorHostContinuity");return invalid();}
            if(step==Step::Quality)return quality(a.why);
            if(step==Step::Accepted){accepted=true;break;}
        }
        skipAllowed=false;skipRequested=0;
        if(!accepted)return quality(i==0?"upright_center_not_still_or_wrong_pose":"actual_direction_return_or_still_not_verified");
        log<<L"短向导锚"<<i+1<<L"：完整稳定窗/映射方向辅助验证=是；(非物理量纲) ";
        LogBlock(L"短向导稳定证据",a.anchor[i],log);
        auto d=sub(a.anchor[i].Mean(false),a.C());auto gy=sub(a.anchor[i].Mean(true),a.anchor[0].Mean(true));
        double lxMean=0;for(const auto& s:a.anchor[i].s)lxMean+=s.lx;
        lxMean/=a.anchor[i].s.size();
        log<<L"  静锚相对中心ACC raw均值差="<<d[0]<<L","<<d[1]<<L","<<d[2]
           <<L"；GYR raw静置均值差="<<gy[0]<<L","<<gy[1]<<L","<<gy[2]
           <<L"；LX相对已核映射中心均值差="<<lxMean-a.neutral<<L"（官方实际方向极性="<<a.polarity<<L"）。\r\n";
        if(i){
            auto localBias=mul(add(a.anchor[i-1].Mean(true),a.anchor[i].Mean(true)),.5);
            auto integrated=Integral(a.path[i],localBias,a.cue[i],a.anchor[i].s.front().ms);
            log<<L"  本段实际提示后至静锚开始的去局部静置偏置GYR积分raw·秒="<<integrated[0]<<L","<<integrated[1]<<L","<<integrated[2]
               <<L"；主机时长ms="<<a.anchor[i].s.front().ms-a.cue[i]<<L"；非物理角度或SI。\r\n";
        }
    }
    Relative m;m.Fit(a);direction=m.direction;normalized=m.normalized;
    log<<L"原始GYR与ACC方向关联证据="<<(direction?L"达标":L"未证实")<<L"；ACC相对位移候选="<<(normalized?L"本轮左右锚点归一化":L"未显示")
       <<L"；判定="<<WidenAscii(m.why)<<L"；官方LX仅辅助确认动作方向，原生候选值不取LX。非角度、非完整SI，不能区分所有平移/姿态。\r\n";
    log<<L"候选投影相对范围/噪声限raw="<<m.right<<L"/"<<m.left<<L"/"<<m.noise<<L"；径向包络raw="<<m.radialMin<<L"/"<<m.radialMax<<L"。\r\n";
    if(!normalized)return RawResult::Quality;
    if(!stream.FullGuard())return invalid();
    if(stream.budget.attempts+kp40_v7::MaxCount(PreviewMs+100)>kp40_v5::MaxRequests)return quality("preview_budget_short");
    double begin=QpcMs(),ack=-1;auto serial=OfferStage(L"在刚才范围内左转约一半、右转约一半、回中停稳；绿色%为原生相对位移，不是角度。");
    if(!serial){stream.Halt(L"V8CueUnavailable");return invalid();}
    const char* ending="bounded_window_end";
    auto finishPreview=[&](){
        skipAllowed=false;skipRequested=0;PreviewRawOff();
        log<<L"原生相对转向候选预览：实际提示后有效更新="<<m.updates<<L"，观察到归一化左右范围="<<m.min<<L"/"<<m.max
           <<L"%，显著左右GYR关联证据="<<m.rightProof<<L"/"<<m.leftProof<<L"，回归中心动作GYR关联="<<m.returnMotionProof
           <<L"，双向变化后稳定回中="<<(m.returned?L"是":L"未证实")<<L"，候选状态="<<WidenAscii(m.why)
           <<L"，阶段结束原因="<<WidenAscii(ending)<<L"；完整短预览证据="<<(m.returned&&m.live&&rawPaints.load()&&std::string(ending)=="bounded_window_end"?L"达标（非角度）":L"未证实")
           <<L"。仅本轮标定范围，非物理角度。\r\n";
    };
    auto badPreview=[&](){ending="hard_stop";finishPreview();return invalid();};
    skipAllowed=false;
    for(unsigned n=0;n<kp40_v7::MaxCount(PreviewMs+100);++n){
        if(!stream.AckCapture(true,serial,begin,ack))return badPreview();
        if(ack>=0){skipEpoch=serial;skipAllowed=true;if(QpcMs()-ack>=PreviewMs)break;}
        if(skipRequested.exchange(0)==serial){ending="player_skipped";break;}
        Sample s{};
        if(!stream.Query(25,55,s,m.last+kp40_v5::MaxGapMs))return badPreview();
        if(!stream.AckCapture(true,serial,begin,ack))return badPreview();
        if(ack>=0&&s.ms>ack+PreviewMs)break;
        if(ack<0||s.ms<ack){
            if(!m.BeforeCue(s)){ending="pre_cue_quality";break;}
            continue;
        }
        if(!m.Update(s)){ending="candidate_quality";PreviewRawOff();break;}
        if(m.visualReady)PreviewRaw(m.value,s.ms);else PreviewRawOff();
    }
    finishPreview();
    return m.returned&&m.live&&rawPaints.load()&&std::string(ending)=="bounded_window_end"?RawResult::Complete:RawResult::Quality;

}
// Independent read-only XInput. Enter ONLY after the native handle is
// closed or before any queries. No physical-parallel inference.
static bool CollectEventPedals(const Identity& id,bool& allOk,std::wostringstream& log){
    using namespace kp40_v8;
    allOk=true;
    log<<L"独立只读XInput扳机：主动句柄已经关闭；不代表原生六轴与扳机同时工作。\r\n";
    if(!PassiveInputGuard(id,nullptr)||!Recheck(id))return false;
    ULONGLONG overall=GetTickCount64();double previous=-1;
    auto safeEnd=[&](){return PassiveInputGuard(id,nullptr)&&Recheck(id)&&!Cancelled()&&approved.load()&&GetForegroundWindow()==mainWindow;};
    for(unsigned i=0;i<3;++i){
        if(!safeEnd())return false;
        EventPedal p(i);const wchar_t* action[]={L"只慢慢压满左扳机，右扳机不动。",L"只慢慢压满右扳机，左扳机不动。",L"慢慢同时压满两只扳机。"};
        auto prefix=L"独立油刹 "+std::to_wstring(i+1)+L"/3：";
        for(auto step:{PedalStep::Neutral,PedalStep::Press,PedalStep::Release}){
            if(!StageVisible(prefix+(step==PedalStep::Neutral?L"松开两只扳机，保持松开。":step==PedalStep::Press?action[i]:L"现在松开两只扳机，保持松开。"),100))return Fail(L"V8PedalCueUnavailable");
            double start=QpcMs();if(!std::isfinite(start)||start<0)return Fail(L"PerformanceClockUnavailable");
            if(!p.Begin(step,start))return Fail(L"V8PedalState");
            const auto token=stageSerial.load();skipEpoch=token;skipAllowed=step==PedalStep::Press;
            bool ok=false;
            for(;;){
                if(GetTickCount64()-overall>=30000){skipAllowed=false;allOk=false;log<<L"独立油刹总时限，未完成动作证据。\r\n";break;}
                XINPUT_GAMEPAD pad{};if(!PassiveInputGuard(id,&pad))return false;
                double now=QpcMs();
                if(!std::isfinite(now)||now<0||(p.last<0&&now-start>250)||(previous>=0&&(now<=previous||now-previous>250)))return Fail(L"V8IndependentInputTimingGap");
                previous=now;PreviewOrdinary(pad,now);
                if(skipAllowed&&skipRequested.exchange(0)==token){p.timedOut=true;p.why="player_skipped";break;}
                auto state=p.Push(now,pad.bLeftTrigger,pad.bRightTrigger);
                if(state==Step::Fault)return Fail(L"V8IndependentInputTimingGap");
                if(state==Step::Quality)break;
                if(state==Step::Accepted){ok=true;break;}
                if(!Pause(25))return Fail(L"V8IndependentInputCancelled");
            }
            skipAllowed=false;skipRequested=0;
            log<<L"独立油刹"<<i+1<<L"动作段"<<(unsigned)step+1<<L"："<<WidenAscii(p.why)<<L"，LT/RT峰值="<<p.peakL<<L"/"<<p.peakR
               <<L"，中间值="<<p.middleL<<L"/"<<p.middleR<<L"，对侧峰值="<<p.otherPeak<<L"，本段完成="<<ok<<L"。\r\n";
            if(!ok)allOk=false;
            if(!ok&&step!=PedalStep::Press){
                log<<L"独立油刹"<<i+1<<L"未证明持续中性/释放，停止后续动作，避免串入下一项。\r\n";return safeEnd();
            }
        }
        if(!safeEnd())return false;
        allOk&=p.valid;
        log<<L"独立油刹"<<i+1<<L"：LT/RT峰值="<<p.peakL<<L"/"<<p.peakR<<L"，中间值数="<<p.middleL<<L"/"<<p.middleR
           <<L"，对侧峰值="<<p.otherPeak<<L"，中性/按压/释放="<<p.passedNeutral<<L"/"<<p.passedPress<<L"/"<<p.passedRelease
           <<L"，真实持续动作证据="<<(p.valid?L"达标（非线性精度）":L"未证实")<<L"。\r\n";
    }
    if(!PassiveInputGuard(id,nullptr)||!Recheck(id)||Cancelled()||!approved.load()||GetForegroundWindow()!=mainWindow)return false;
    return true;
}
static void Run(){
    std::wostringstream log;lastGate.clear();
    log<<L"KP40 转向输入 · 独立一次性诊断 V8（未发布）\r\n"
       <<L"源码提交="<<KP40_BUILD<<L"\r\n"
       <<L"玩家自述已核对手柄固件1.2.2/接收器1.1.8（USB REV0100 不等于固件版本）。\r\n"
       <<L"只测已启用的原有官方体感映射；经单独确认才允许对唯一接口发送有限0x35读取，最多2360次/120秒，起始间隔不小于25ms，且上次完整写退役至本次逻辑起点至少25ms。无工厂/固件/配对/配置/驱动操作，不输出vJoy。\r\n"
#ifdef KP40_REFERENCE_CAPTURE_INTERNAL
#ifdef KP40_REFERENCE_PLAYER_APPROX
       <<L"玩家近似方向和整圈动作参考采集：提示角度并非实际测量值；没有独立夹具与同步计量。仅本地报告包括匿名六字段及相对主机请求/退役/回应时刻，设备采样序号/时间戳缺失；不含设备/进程路径、PID、序列号。不是原生驾驶认证。\r\n";
#else
       <<L"内部参考采集：仅本地报告包括匿名六字段及相对主机请求/退役/回应时刻，设备采样序号/时间戳缺失；不含设备/进程路径、PID、序列号。该报告不是原生角度，更不是驾驶支持。\r\n";
#endif
#else
       <<L"所有数据仅为汇总（含窗口均值/峰值/跨度及明确失败原因），不含设备或进程路径、PID、序列号、逐帧样本或原始帧。后台帮助仅定位原有官方主窗并等待正常退出，不结束任何进程。\r\n";
#endif
    unsigned attempts=0;
    log<<std::fixed<<std::setprecision(3);
    auto done=[&](const wchar_t* reason){PreviewOff();previewConsent=false;log<<L"普通LX/扳机实际绘制次数="<<previewPaints.load()<<L"；原生相对候选绘制次数="<<rawPaints.load()<<L"。\r\n";log<<reason<<L"\r\n";if(!lastGate.empty())log<<L"门禁详细原因="<<lastGate<<L"\r\n";log<<L"状态查询尝试次数="<<attempts<<L"（最多2360；不保证每次写入成功）\r\n";ReportDone(log);};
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
    previewConsent=true;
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
    NativeStream stream(id,h.value);
#ifdef KP40_REFERENCE_CAPTURE_INTERNAL
    // Existing official mapping gate is historical transport protection only.
    // No mapped preview or mapped/physical driving in this internal run.
    PreviewOff();previewConsent=false;
#endif
    auto finish=[&](const wchar_t* explanation,bool considerPassive=false,bool shortClean=false){
      PreviewRawOff();skipAllowed=false;skipRequested=0;
      attempts=stream.budget.attempts;stream.Totals(log);
      const std::wstring nativeStop=lastGate;
      bool closed=false;
      if(ioPoisoned){
        // One quarantined handle accompanies the one unretired OVERLAPPED.
        // Do not call a possibly blocking driver CloseHandle before reporting.
        // Nothing can access either again; OS owns cleanup at process exit.
        h.value=INVALID_HANDLE_VALUE;
        log<<L"Windows未在500ms内确认I/O取消：已经禁止所有后续请求，并将一个未退役的请求及其独占句柄隔离至程序退出。请发送报告后关闭本程序，由Windows清理；不确定驱动是否已恢复，不要再次运行。\r\n";
      }else{
        closed=CloseHandle(h.value)!=FALSE;h.value=INVALID_HANDLE_VALUE;
        log<<(closed?L"安全结束：已关闭独占句柄。\r\n":L"Windows未确认独占句柄关闭，请发送报告后关闭程序，不要重复运行。\r\n");
      }
      log<<L"没有任何额外设备命令，不调整或保存玩家配置。当前证据仅为主机响应及物理候选，固件0x35返回缓存，缺少设备帧序号/传感器时间戳，不能证明每次传输均为新传感器样本。\r\n";
#ifdef KP40_REFERENCE_CAPTURE_INTERNAL
      stream.reference.Log(log,stream.budget.attempts,stream.budget.writes,stream.budget.replies,closed);
#endif
      const kp40_v6::ExitEvidence exit{considerPassive&&stream.coverageOnlyStop&&nativeStop==L"RampQualityInsufficient_NoNextLevel",
          closed,Cancelled(),ioPoisoned.load(),approved.load(),stream.budget.inflight,stream.budget.stopped,
          stream.budget.attempts,stream.budget.writes,stream.budget.replies,stream.priorUnexpected,stream.rejected};
      const bool cleanShort=shortClean&&closed&&!Cancelled()&&!ioPoisoned.load()&&approved.load()&&!stream.budget.inflight&&stream.budget.stopped&&
         stream.budget.attempts==stream.budget.writes&&stream.budget.writes==stream.budget.replies&&!stream.priorUnexpected&&!stream.rejected;
      if(kp40_v6::PermitPassive(exit)||cleanShort){
        // Original native budget is permanently stopped and handle CLOSED.
        // No access to stream.Query, nor any additional active-session attempt.
        log<<(cleanShort?L"原生观察安全结束；完整六轴SI和原生油刹并行未验证。\r\n":L"原生连续通信：未达标（仅最后一级总覆盖过长）；原生物理标定和原生六轴+油刹并行未进入。\r\n");
        log<<L"原生停止原因="<<nativeStop<<L"。\r\n";
        bool pedalsOk=false;
        if(!CollectEventPedals(id,pedalsOk,log)){
          done(L"六轴未达标；独立油刹检查遇到取消、身份/时序或其他异常，已完全停止。请发送本次报告，不用再次运行。");return;
        }
        lastGate=nativeStop;
        done(pedalsOk?L"独立只读XInput油刹动作证据达标；完整六轴物理量纲及原生并行未验证。请发送本次报告，不用重复运行。":
                       L"独立油刹动作证据部分未证实；完整六轴物理量纲及原生并行未验证。请发送本次报告，不用重复运行。");return;
      }
      done(explanation);
    };
#ifdef KP40_REFERENCE_CAPTURE_INTERNAL
    if(!stream.Ramp(log)){finish(L"连续通信阶梯未全部通过；保留原始候选证据，不继续。");return;}
    if(!CollectInternalReference(stream,log)){finish(L"独立参考采集未完成；保留已接受匿名六字段和明确失败原因，不重试。");return;}
    if(!stream.FullGuard()||!stream.IdleUntil(QpcMs()+300)){finish(L"最后被动静默检查未通过，不继续。");return;}
    stream.budget.Stop();
    finish(L"内部匿名参考采集完成；仍缺独立设备采样时序，未验证原生驾驶，需离线分析。");return;
#else
    if(!stream.Ramp(log)){finish(L"连续通信阶梯未全部通过；已禁止进一步查询；无需重复运行。",true);return;}
    log<<L"有限连续通信阶梯达标；分阶段以候选频率观察，不代表实机长期速率安全或真实采样率。\r\n";
    bool direction=false,normalized=false;
    auto result=CollectRelative(stream,direction,normalized,log);
    if(result==RawResult::Fault){finish(L"原生转向观察过程通信或安全门禁未通过，已经禁止继续。");return;}
    if(!stream.FullGuard()||!stream.IdleUntil(QpcMs()+300)){finish(L"最后被动静默检查未通过，已经禁止继续。");return;}
    // The original query budget is permanently stopped before closing the
    // exclusive handle. A pure movement quality miss may only allow XInput.
    stream.budget.Stop();
    finish(L"原生观察完成；独立油刹门禁未通过，未继续。",false,true);
#endif

}
static int SelfTest(){
    if(auto failure=kp40_preflight::RunPreflightSelftest())return 100+(int)failure;
    if(auto failure=kp40_v5::RunStreamSelftest())return 200+(int)failure;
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
static bool PreviewFocused(){
    bool focus=GetForegroundWindow()==mainWindow;
#ifdef KP40_INTERNAL_PREVIEW_UI_FIXTURE
    focus=previewFixtureForeground;
#endif
    return focus&&IsWindowVisible(mainWindow)&&!IsIconic(mainWindow);
}
static bool PreviewCurrent(){
    if(!previewUiReady.load()||!previewValid.load()||!active.load()||!previewConsent.load()||Cancelled()||
       !PreviewFocused())return false;
    return kp40_v8::Fresh(QpcMs(),visualStamp.load(),250);
}
static bool PreviewRawCurrent(){return PreviewCurrent()&&approved.load()&&rawValid.load()&&kp40_v8::Fresh(QpcMs(),rawStamp.load(),55);}

static void DrawPreview(DRAWITEMSTRUCT& draw){
    RECT rc=draw.rcItem;HDC dc=draw.hDC;HBRUSH background=CreateSolidBrush(RGB(21,26,34));
    if(!background){previewUiReady=false;PreviewOff();return;}
    const bool filled=FillRect(dc,&rc,background)!=0;DeleteObject(background);
    if(!filled){previewUiReady=false;PreviewOff();return;}
    SetBkMode(dc,TRANSPARENT);SetTextColor(dc,RGB(213,224,237));
    const bool live=PreviewCurrent();
    RECT label=rc;label.left+=15;label.top+=10;
    if(!live){
        DrawTextW(dc,L"输入未验证或已失效",-1,&label,DT_LEFT|DT_SINGLELINE);return;
    }
    double a=visualAngle.load();
    if(!std::isfinite(a)||std::abs(a)>100||!PreviewCurrent())return;
    const int cx=rc.left+111,cy=(rc.top+rc.bottom)/2,r=62;
    HPEN outline=CreatePen(PS_SOLID,8,RGB(146,179,212)),spoke=CreatePen(PS_SOLID,4,RGB(106,143,174)),
         pointer=CreatePen(PS_SOLID,6,RGB(102,208,255));
    if(!outline||!spoke||!pointer){
        if(outline)DeleteObject(outline);if(spoke)DeleteObject(spoke);if(pointer)DeleteObject(pointer);
        previewUiReady=false;PreviewOff();return;
    }
    auto oldPen=SelectObject(dc,outline);auto oldBrush=SelectObject(dc,GetStockObject(HOLLOW_BRUSH));
    bool painted=oldPen&&oldPen!=HGDI_ERROR&&oldBrush&&oldBrush!=HGDI_ERROR;
    painted=Ellipse(dc,cx-r,cy-r,cx+r,cy+r)&&painted;
    for(double offset:{-90.,30.,150.}){
        // Distinct top spoke shows direction even for symmetric three-spoke
        // geometry (e.g. +60 and -60 degrees).
        auto selected=SelectObject(dc,offset==-90.?pointer:spoke);
        painted=(selected&&selected!=HGDI_ERROR)&&painted;
        double rad=(offset+a*.85)*kp40_v5::pi/180.;
        painted=MoveToEx(dc,cx,cy,nullptr)&&painted;
        painted=LineTo(dc,cx+(int)std::lround((r-10)*std::cos(rad)),cy+(int)std::lround((r-10)*std::sin(rad)))&&painted;
    }
    painted=Ellipse(dc,cx-10,cy-10,cx+10,cy+10)&&painted;
    if(oldBrush&&oldBrush!=HGDI_ERROR)SelectObject(dc,oldBrush);
    if(oldPen&&oldPen!=HGDI_ERROR)SelectObject(dc,oldPen);
    DeleteObject(pointer);DeleteObject(spoke);DeleteObject(outline);
    wchar_t number[96]{};swprintf_s(number,L"%+.1f%%",a);
    RECT right=rc;right.left+=197;right.top+=8;
    painted=DrawTextW(dc,mappingVerified.load()?L"官方体感映射摇杆%（非角度 / 非原生SI）":L"普通XInput LX（官方映射待确认）",-1,&right,DT_LEFT|DT_SINGLELINE)!=0&&painted;
    right.top+=29;SetTextColor(dc,RGB(102,208,255));
    painted=DrawTextW(dc,number,-1,&right,DT_LEFT|DT_SINGLELINE)!=0&&painted;
    auto bar=[&](int y,int amount,const wchar_t* label,COLORREF color){
      RECT text=right;text.top=rc.top+y;text.left=rc.left+197;text.right=rc.right-5;
      wchar_t title[64]{};swprintf_s(title,L"%s %d%%",label,(int)std::lround(amount*100./255.));
      SetTextColor(dc,RGB(213,224,237));bool ok=DrawTextW(dc,title,-1,&text,DT_LEFT|DT_SINGLELINE)!=0;
      RECT track{rc.left+290,rc.top+y+5,rc.right-15,rc.top+y+15};
      HBRUSH bg=CreateSolidBrush(RGB(48,57,68)), fg=CreateSolidBrush(color);
      if(!bg||!fg)ok=false;
      if(bg)ok=(FillRect(dc,&track,bg)!=0)&&ok;
      track.right=track.left+(track.right-track.left)*std::clamp(amount,0,255)/255;
      if(fg&&track.right>track.left)ok=(FillRect(dc,&track,fg)!=0)&&ok;
      if(bg)DeleteObject(bg);if(fg)DeleteObject(fg);return ok;
    };
    painted=bar(67,visualLt.load(),L"左扳机",RGB(102,208,255))&&painted;
    painted=bar(94,visualRt.load(),L"右扳机",RGB(240,166,95))&&painted;
    right.top=rc.top+121;SetTextColor(dc,RGB(213,224,237));
    const bool raw=PreviewRawCurrent();
    if(raw){
        swprintf_s(number,L"原生ACC相对转向候选 %+.1f%%（本轮范围）",rawPercent.load());
        SetTextColor(dc,RGB(113,222,160));
        bool rawPaint=DrawTextW(dc,number,-1,&right,DT_LEFT|DT_SINGLELINE)!=0;
        if(rawPaint)++rawPaints;painted=painted&&rawPaint;
    }else painted=DrawTextW(dc,L"原生ACC相对候选：未验证 / 已失效",-1,&right,DT_LEFT|DT_SINGLELINE)!=0&&painted;
    right.top+=27;SetTextColor(dc,RGB(213,224,237));
    painted=DrawTextW(dc,L"仅诊断输入 · 不输出 vJoy 或游戏控制",-1,&right,DT_LEFT|DT_SINGLELINE)!=0&&painted;
    if(painted)++previewPaints;else{previewUiReady=false;PreviewOff();}

}
static bool WriteReport(const std::wstring& name,DWORD disposition){
#ifdef KP40_REFERENCE_CAPTURE_INTERNAL
    // 2360 fixed anonymous rows plus phase metadata fit beneath 512k UTF-16 chars.
    if(finalReport.empty()||finalReport.size()>512*1024)return false;
#else
    if(finalReport.empty()||finalReport.size()>200*1024)return false;
#endif
    Handle f(CreateFileW(name.c_str(),GENERIC_WRITE,0,nullptr,disposition,FILE_ATTRIBUTE_NORMAL,nullptr));
    if(!f)return false;
    DWORD n{};const unsigned short bom=0xFEFF;
    bool ok=WriteFile(f.value,&bom,2,&n,nullptr)&&n==2;
    const DWORD bytes=(DWORD)(finalReport.size()*sizeof(wchar_t));
    ok=ok&&WriteFile(f.value,finalReport.data(),bytes,&n,nullptr)&&n==bytes&&FlushFileBuffers(f.value);
    if(!ok&&disposition==CREATE_NEW){CloseHandle(f.value);f.value=INVALID_HANDLE_VALUE;DeleteFileW(name.c_str());}
    return ok;
}
static std::wstring AutoSave(){
    std::wstring dir=reportDirectoryFixture;
    if(dir.empty()){
      std::vector<wchar_t> module(32768);DWORD n=GetModuleFileNameW(nullptr,module.data(),(DWORD)module.size());
      if(!n||n>=module.size())return L"";
      dir.assign(module.data(),n);auto slash=dir.find_last_of(L"\\/");
      if(slash==std::wstring::npos)return L"";
      dir.resize(slash+1);
    }
    if(dir.back()!=L'\\')dir+=L'\\';
    SYSTEMTIME t{};GetLocalTime(&t);wchar_t stamp[80]{};
    if(swprintf_s(stamp,L"%04u%02u%02u-%02u%02u%02u",(unsigned)t.wYear,(unsigned)t.wMonth,(unsigned)t.wDay,(unsigned)t.wHour,(unsigned)t.wMinute,(unsigned)t.wSecond)<0)return L"";
#ifdef KP40_REFERENCE_CAPTURE_INTERNAL
    const std::wstring base=std::wstring(L"KP40-内部原生参考-")+stamp;
#else
    const std::wstring base=std::wstring(L"KP40-转向诊断-V8-")+stamp;
#endif
    for(int k=0;k<10;++k){
      const std::wstring file=dir+base+(k?L"-"+std::to_wstring(k):L"")+L".txt";
      if(WriteReport(file,CREATE_NEW))return file;
      if(GetLastError()!=ERROR_FILE_EXISTS&&GetLastError()!=ERROR_ALREADY_EXISTS)return L"";
    }
    return L"";
}
static void Save(){
#ifdef KP40_REFERENCE_CAPTURE_INTERNAL
    wchar_t name[MAX_PATH]=L"KP40-内部原生参考.txt";
#else
    wchar_t name[MAX_PATH]=L"KP40-转向诊断-V8.txt";
#endif
    OPENFILENAMEW o{};o.lStructSize=sizeof(o);o.hwndOwner=mainWindow;
    o.lpstrFile=name;o.nMaxFile=MAX_PATH;o.lpstrFilter=L"文本文件\0*.txt\0\0";o.lpstrDefExt=L"txt";o.Flags=OFN_OVERWRITEPROMPT|OFN_PATHMUSTEXIST;
    if(!GetSaveFileNameW(&o))return;
    bool ok=WriteReport(name,CREATE_ALWAYS);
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
static void ReportDoneNativeNoDevice(){
    std::wostringstream report;report<<L"KP40 V8：无法订阅Windows设备/会话变更，拒绝启动。\r\n状态查询尝试次数=0\r\n";
    ReportDone(report);
}
static LRESULT CALLBACK Wnd(HWND hwnd,UINT msg,WPARAM w,LPARAM l){
    switch(msg){
    case WM_CREATE:{
        mainWindow=hwnd;
        font=CreateFontW(-17,0,0,0,FW_NORMAL,FALSE,FALSE,FALSE,DEFAULT_CHARSET,OUT_DEFAULT_PRECIS,CLIP_DEFAULT_PRECIS,CLEARTYPE_QUALITY,DEFAULT_PITCH,L"Microsoft YaHei UI");
#ifdef KP40_REFERENCE_CAPTURE_INTERNAL
#ifdef KP40_REFERENCE_PLAYER_APPROX
        intro=Ctrl(L"STATIC",L"仅一次原生数据采集，不驾驶、不改设置。只连接原装接收器，退出北通软件、游戏和Pad2Wheel，保持本窗口前台。画个十字作方向参考，手柄面朝自己。",0,20,18,650,64);
#else
        intro=Ctrl(L"STATIC",L"仅开发方已准备独立角度夹具与时间参考时运行。保留原有安全预检，不更改设置、不输出游戏；只连接这只接收器，关闭其他程序并保持窗口前台。",0,20,18,650,64);
#endif
#else
        intro=Ctrl(L"STATIC",L"只运行解压出的这一个EXE。保持原有体感→左摇杆映射。退出 iControl、游戏、Pad2Wheel，只连接这只接收器。测试中保持本窗口在前台。",0,20,18,650,64);
#endif
        versionCheck=Ctrl(L"BUTTON",L"与上次版本一致：手柄1.2.2 / 接收器1.1.8（未升级）",BS_AUTOCHECKBOX,20,79,650,32,5);
#ifdef KP40_REFERENCE_CAPTURE_INTERNAL
#ifdef KP40_REFERENCE_PLAYER_APPROX
        progress=Ctrl(L"STATIC",L"勾选版本后开始。按提示完成右转、回正、左转、回正（450°=1整圈+1/4圈），每步到位停稳；无法完成就取消，不需重跑。",0,20,116,650,53);
#else
        progress=Ctrl(L"STATIC",L"确认独立真实角度和时间记录已准备。按夹具参考与提示动作；任一窗口不合格即停止，匿名逐帧证据仅保存在本地。",0,20,116,650,53);
#endif
#else
        progress=Ctrl(L"STATIC",L"勾选并开始。平放等待自动通信检查；正常竖握，看到提示再向指定方转，转到停稳。全部结束后自动生成报告，不用重跑。",0,20,116,650,53);
#endif
        dataBox=Ctrl(L"EDIT",L"报告将在本窗口显示。",ES_MULTILINE|ES_READONLY|WS_VSCROLL|ES_AUTOVSCROLL,20,175,650,185,0,WS_EX_CLIENTEDGE);
        wheelPreview=Ctrl(L"STATIC",L"",SS_OWNERDRAW,20,175,650,185,8,0);
        if(wheelPreview)ShowWindow(wheelPreview,SW_HIDE);
        previewUiReady=wheelPreview&&SetTimer(hwnd,PreviewTimer,33,nullptr)!=0;
        startButton=Ctrl(L"BUTTON",L"开始一次性诊断",BS_DEFPUSHBUTTON,20,378,156,45,1);
        cancelButton=Ctrl(L"BUTTON",L"取消",BS_PUSHBUTTON,183,378,96,45,2);
        skipButton=Ctrl(L"BUTTON",L"跳过本段",BS_PUSHBUTTON,283,378,100,45,9);EnableWindow(skipButton,FALSE);
        copyButton=Ctrl(L"BUTTON",L"复制报告",BS_PUSHBUTTON,386,378,120,45,3);
        saveButton=Ctrl(L"BUTTON",L"保存报告",BS_PUSHBUTTON,516,378,154,45,4);
        helpText=Ctrl(L"STATIC",L"",0,20,169,650,114);
        helpCheck=Ctrl(L"BUTTON",L"我知晓：只有确认没有升级/配置写入，且已保存设置后才正常退出。",BS_AUTOCHECKBOX,20,285,650,37,6);
        helpWait=Ctrl(L"BUTTON",L"显示北通窗口并等待退出",BS_PUSHBUTTON,20,326,300,40,7);
        HideHelp();SetWorking(false);
        DEV_BROADCAST_DEVICEINTERFACE_W f{};f.dbcc_size=sizeof(f);f.dbcc_devicetype=DBT_DEVTYP_DEVICEINTERFACE;f.dbcc_classguid=hidGuid;
        notification=RegisterDeviceNotificationW(hwnd,&f,DEVICE_NOTIFY_WINDOW_HANDLE);
        sessionNotification=WTSRegisterSessionNotification(hwnd,NOTIFY_FOR_THIS_SESSION)!=FALSE;return 0;
    }
    case WM_COMMAND:
        if(LOWORD(w)==9&&active&&skipAllowed&&!Cancelled()&&PreviewFocused()&&skipEpoch.load()==stagePresented.load()){skipRequested=stagePresented.load();return 0;}
        if(LOWORD(w)==5&&!active.load()){SetWorking(false);return 0;}
        if(LOWORD(w)==1&&!active.load()&&!queryAttempted.load()&&SendMessageW(versionCheck,BM_GETCHECK,0,0)==BST_CHECKED){
            if(worker.joinable())worker.join();finalReport.clear();SetWindowTextW(dataBox,L"");
            if(!notification||!sessionNotification){ReportDoneNativeNoDevice();return 0;}
            PreviewOff();previewConsent=false;skipAllowed=false;skipRequested=0;mappingVerified=false;previewPaints=0;rawPaints=0;ResetEvent(cancelEvent);ResetEvent(decisionEvent);ResetEvent(helperEvent);helperAction=0;approved=false;resolvingOfficial=false;active=true;SetWorking(true);
            worker=std::thread([](){
                try{Run();}catch(...){
                    auto t=new std::wstring(L"KP40 V8 诊断异常结束。未继续请求；无法确认已经发送的请求次数。请发送这份报告，不要再测。");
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
    case WM_TIMER:
        if(w==PreviewTimer){
            if(skipButton)EnableWindow(skipButton,active.load()&&skipAllowed.load()&&skipEpoch.load()==stagePresented.load());
            if(!wheelPreview)return 0;
            const bool live=PreviewCurrent();
            const bool shown=IsWindowVisible(wheelPreview)!=FALSE;
            if(live){
                if(!shown){ShowWindow(dataBox,SW_HIDE);ShowWindow(wheelPreview,SW_SHOWNA);}
                InvalidateRect(wheelPreview,nullptr,FALSE);
            }else if(shown){ShowWindow(wheelPreview,SW_HIDE);ShowWindow(dataBox,SW_SHOWNA);}
            return 0;
        }
        break;
    case WM_DRAWITEM:{
        auto* draw=(DRAWITEMSTRUCT*)l;
        if(draw&&draw->hwndItem==wheelPreview){DrawPreview(*draw);return TRUE;}
        break;
    }
    case MSG_STAGE_READY:{
        if(skipButton)EnableWindow(skipButton,FALSE);
        auto p=(StageOffer*)l;
        if(!Cancelled()&&active.load()&&p->serial==stageSerial.load()&&IsWindowVisible(hwnd)&&!IsIconic(hwnd)&&
           IsWindowVisible(progress)&&SetWindowTextW(progress,p->text.c_str())){
            // Force the target control to paint before acknowledging the cue. This proves UI dispatch,
            // not human perception; the visible countdown still allows the user to prepare.
            if(RedrawWindow(progress,nullptr,nullptr,RDW_INVALIDATE|RDW_ERASE|RDW_UPDATENOW)){
                stagePaintMs=QpcMs();stagePresented=p->serial;SetEvent(stageEvent);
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
#ifdef KP40_REFERENCE_CAPTURE_INTERNAL
#ifdef KP40_REFERENCE_PLAYER_APPROX
            int answer=MessageBoxW(hwnd,L"只运行一次。用纸画竖直十字作方向参考，手柄面朝自己、顶部朝上，像转方向盘一样转（不翻面、不按按钮）。约450°=一整圈+1/4圈。按提示先向右、回正，再向左、回正；最后静置10秒。角度只作近似参考，不是计量认证。\n本次有限读取0x35（最多2360次/120秒）将匿名六字段与主机时间保存在本地，不改配置、不输出游戏、不自动发送。是否同意？无法完成请直接取消，不要反复重测。",Title,MB_YESNO|MB_ICONQUESTION|MB_DEFBUTTON2);
#else
            int answer=MessageBoxW(hwnd,L"仅开发方有独立机械角度夹具及时间参考时运行。原有安全预检通过。是否授权本次有限0x35读取（最多2360次/120秒），并在本地匿名报告保留六字段及相对主机请求/退役/回应时刻？设备采样时间/序号仍缺失，不改配置、不输出游戏、不发送报告。按独立夹具和提示操作，任一失败即停止，不重试。\n请在确认夹具、参考记录和时钟同步已经准备好后选择是；否则取消。",Title,MB_YESNO|MB_ICONQUESTION|MB_DEFBUTTON2);
#endif
#else
            int answer=MessageBoxW(hwnd,L"原有左摇杆体感映射已确认。是否允许本次向唯一接口阶梯式读取0x35（最多2360次、120秒、每秒最多40次请求；真实连续性仍待验证）？\n不改配置、不进工厂、不输出方向盘；遇首次读取异常立即停止。请保持本窗口前台；按提示操作，随时可取消。\n通信达标后正常竖握：中间→右→回正→左→回正，约1秒转到指定位置后停稳，每段最多4.5秒。只在原始关联和静稳证据达标时显示本轮ACC相对位移百分比，不是物理角度。未达质量条件且安全关闭独占句柄后，仅独立只读XInput油刹；不代表原生并行。只跑一次。",
                Title,MB_YESNO|MB_ICONQUESTION|MB_DEFBUTTON2);
#endif
            approved=answer==IDYES&&!Cancelled();
        }
        if(!approved)SetEvent(cancelEvent);SetEvent(decisionEvent);return 0;
    case MSG_DONE:{
        auto t=(std::wstring*)l;finalReport=*t;delete t;PreviewOff();skipAllowed=false;skipRequested=0;previewConsent=false;if(wheelPreview)ShowWindow(wheelPreview,SW_HIDE);active=false;resolvingOfficial=false;HideHelp();
        SetWindowTextW(dataBox,finalReport.c_str());
        auto path=AutoSave();
        if(path.empty())SetWindowTextW(progress,L"已结束。自动保存失败，请点击「保存报告」或「复制报告」；不要重跑。");
        else{auto leaf=path.substr(path.find_last_of(L"\\/")+1);SetWindowTextW(progress,(L"已结束。报告在本程序同目录：\r\n"+leaf+L"；请把它发给开发者。").c_str());}
        SetWorking(false);return 0;
    }
    case WM_POWERBROADCAST:
        if(active.load()&&(w==PBT_APMSUSPEND||w==PBT_APMRESUMEAUTOMATIC||w==PBT_APMRESUMESUSPEND))SetEvent(cancelEvent);
        return TRUE;
    case WM_WTSSESSION_CHANGE:
        if(active.load()&&(w==WTS_SESSION_LOCK||w==WTS_SESSION_LOGOFF||w==WTS_CONSOLE_DISCONNECT||w==WTS_REMOTE_DISCONNECT))SetEvent(cancelEvent);
        return 0;
    case WM_ACTIVATEAPP:
        if(!w&&active.load()&&(approved.load()||previewConsent.load())&&!resolvingOfficial.load()){PreviewOff();SetEvent(cancelEvent);}
        return 0;
    case WM_DEVICECHANGE:
        if(active&&!resolvingOfficial.load()&&(w==DBT_DEVICEARRIVAL||w==DBT_DEVICEREMOVECOMPLETE||w==DBT_DEVNODES_CHANGED))SetEvent(cancelEvent);
        return TRUE;
    case WM_CLOSE:
        if(active){SetEvent(cancelEvent);SetWindowTextW(progress,L"正在结束，完成后再关闭。");return 0;}
        DestroyWindow(hwnd);return 0;
    case WM_DESTROY:
        PreviewOff();previewUiReady=false;KillTimer(hwnd,PreviewTimer);
        if(notification)UnregisterDeviceNotification(notification);
        if(sessionNotification)WTSUnRegisterSessionNotification(hwnd);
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
    double posted=QpcMs();auto delayed=OfferStage(L"delayed asynchronous cue");
    if(!delayed)return 51;
    Sleep(150);pump();
    if(stagePresented.load()!=delayed||stagePaintMs.load()-posted<100)return 52;
    ResetEvent(cancelEvent);SendMessageW(own,WM_POWERBROADCAST,PBT_APMSUSPEND,0);if(!Cancelled())return 53;
    ResetEvent(cancelEvent);SendMessageW(own,WM_WTSSESSION_CHANGE,WTS_SESSION_LOCK,0);if(!Cancelled())return 54;
    ResetEvent(cancelEvent);SendMessageW(own,WM_DEVICECHANGE,DBT_DEVNODES_CHANGED,0);if(!Cancelled())return 55;
    ResetEvent(cancelEvent);approved=true;SendMessageW(own,WM_ACTIVATEAPP,FALSE,0);approved=false;if(!Cancelled())return 56;
    ResetEvent(cancelEvent);
    return 0;
}
static int VerifyTransfer(){
    Handle cancel(CreateEventW(nullptr,TRUE,FALSE,nullptr));if(!cancel)return 90;cancelEvent=cancel.value;
    std::wstring name=L"\\\\.\\pipe\\KP40V8-selftest-"+std::to_wstring(GetCurrentProcessId())+L"-"+std::to_wstring(GetTickCount64());
    Handle server(CreateNamedPipeW(name.c_str(),PIPE_ACCESS_DUPLEX|FILE_FLAG_OVERLAPPED,PIPE_TYPE_BYTE|PIPE_READMODE_BYTE|PIPE_WAIT,1,256,256,0,nullptr));
    if(!server)return 91;
    Handle ready(CreateEventW(nullptr,TRUE,FALSE,nullptr));if(!ready)return 92;
    OVERLAPPED ov{};ov.hEvent=ready.value;
    BOOL connected=ConnectNamedPipe(server.value,&ov);DWORD err=connected?ERROR_SUCCESS:GetLastError();
    if(!connected&&err!=ERROR_IO_PENDING&&err!=ERROR_PIPE_CONNECTED)return 93;
    Handle client(CreateFileW(name.c_str(),GENERIC_READ|GENERIC_WRITE,0,nullptr,OPEN_EXISTING,FILE_ATTRIBUTE_NORMAL,nullptr));
    if(!client)return 94;
    DWORD n{};
    if(err==ERROR_IO_PENDING&&(WaitForSingleObject(ready.value,1000)!=WAIT_OBJECT_0||!GetOverlappedResult(server.value,&ov,&n,FALSE)))return 95;
    Report data{},expected{};expected.fill(0xAA);
    if(Transfer(server.value,data,false,25,n)!=Io::Timeout||ioPoisoned.load())return 96;
    if(!WriteFile(client.value,expected.data(),(DWORD)expected.size(),&n,nullptr)||n!=64)return 97;
    if(Transfer(server.value,data,false,250,n)!=Io::Complete||n!=64||data!=expected)return 98;
    std::thread requestCancel([]{Sleep(10);SetEvent(cancelEvent);});
    auto result=Transfer(server.value,data,false,500,n);requestCancel.join();
    if(result!=Io::Interrupted||ioPoisoned.load())return 99;
    ResetEvent(cancelEvent);
    if(Transfer(server.value,data,false,25,n)!=Io::Timeout)return 100;
    return 0;
}
static int VerifyPoisonIsolation(){
    Handle cancel(CreateEventW(nullptr,TRUE,FALSE,nullptr));if(!cancel)return 101;cancelEvent=cancel.value;
    auto pending=std::make_unique<TransferStorage>();if(!pending->event)return 102;
    auto ptr=pending.get();ptr->buffer.fill(0x5A);
    if(PoisonTransfer(pending)!=Io::Error||pending||!ioPoisoned||!queryAttempted||!Cancelled())return 103;
    ResetEvent(cancelEvent);Report p{};DWORD n{};
    if(Transfer(INVALID_HANDLE_VALUE,p,true,1,n)!=Io::Interrupted||ptr->buffer[0]!=0x5A||WaitForSingleObject(ptr->event.value,0)!=WAIT_TIMEOUT)return 104;
    return 0;
}
static bool ReadSavedExact(const std::wstring& path,const std::wstring& expected){
    if(path.empty())return false;
    Handle f(CreateFileW(path.c_str(),GENERIC_READ,FILE_SHARE_READ,nullptr,OPEN_EXISTING,FILE_ATTRIBUTE_NORMAL,nullptr));
    if(!f)return false;LARGE_INTEGER size{};
    if(!GetFileSizeEx(f.value,&size)||size.QuadPart!=(LONGLONG)(2+expected.size()*sizeof(wchar_t)))return false;
    unsigned short bom{};DWORD n{};
    if(!ReadFile(f.value,&bom,2,&n,nullptr)||n!=2||bom!=0xFEFF)return false;
    std::wstring actual(expected.size(),L'\0');
    DWORD bytes=(DWORD)(actual.size()*sizeof(wchar_t));
    return ReadFile(f.value,actual.data(),bytes,&n,nullptr)&&n==bytes&&actual==expected;
}
static int VerifyEntryNoDevice(){
    Handle cancel(CreateEventW(nullptr,TRUE,FALSE,nullptr)),decision(CreateEventW(nullptr,TRUE,FALSE,nullptr)),
        helper(CreateEventW(nullptr,TRUE,FALSE,nullptr)),stage(CreateEventW(nullptr,TRUE,FALSE,nullptr));
    if(!cancel||!decision||!helper||!stage)return 60;
    cancelEvent=cancel.value;decisionEvent=decision.value;helperEvent=helper.value;stageEvent=stage.value;HidD_GetHidGuid(&hidGuid);
    BusyInfo busy;std::wstring why;if(!ScanBusy(busy,why)||!busy.Clear())return 61;
    std::vector<std::wstring> present;if(!PresentNodes(present))return 62;
    for(auto& id:present)if(TargetModel(Up(id)))return 63; // No actual device fixture.
    wchar_t temp[MAX_PATH]{};if(!GetTempPathW(MAX_PATH,temp))return 64;
    std::wstring directory=std::wstring(temp)+L"KP40V8-selftest-"+std::to_wstring(GetCurrentProcessId())+L"-"+std::to_wstring(GetTickCount64());
    if(!CreateDirectoryW(directory.c_str(),nullptr))return 65;
    reportDirectoryFixture=directory;
    struct Cleanup{
      std::wstring directory;
      ~Cleanup(){reportDirectoryFixture.clear();WIN32_FIND_DATAW f{};HANDLE find=FindFirstFileW((directory+L"\\*.txt").c_str(),&f);
        if(find!=INVALID_HANDLE_VALUE){do{if(!(f.dwFileAttributes&FILE_ATTRIBUTE_DIRECTORY))DeleteFileW((directory+L"\\"+f.cFileName).c_str());}while(FindNextFileW(find,&f));FindClose(find);}RemoveDirectoryW(directory.c_str());}
    } cleanup{directory};
    HINSTANCE module=GetModuleHandleW(nullptr);WNDCLASSW wc{};wc.hInstance=module;wc.lpfnWndProc=Wnd;wc.hbrBackground=(HBRUSH)(COLOR_WINDOW+1);wc.lpszClassName=L"KP40EntryFixture";
    if(!RegisterClassW(&wc))return 66;
    HWND own=CreateWindowW(wc.lpszClassName,L"Self-owned no-device actual entry",WS_OVERLAPPEDWINDOW,100,100,712,486,nullptr,nullptr,module,nullptr);
    if(!own)return 67;
    struct Close{HWND window;~Close(){SetEvent(cancelEvent);if(worker.joinable())worker.join();active=false;DestroyWindow(window);}} close{own};
    ShowWindow(own,SW_SHOWNOACTIVATE);UpdateWindow(own);
    if(!notification||!sessionNotification)return 75;
    SendMessageW(own,WM_COMMAND,1,0);
    if(active||IsWindowEnabled(startButton))return 68;
    SendMessageW(versionCheck,BM_SETCHECK,BST_CHECKED,0);SendMessageW(own,WM_COMMAND,5,0);
    if(!IsWindowEnabled(startButton))return 69;
    SendMessageW(own,WM_COMMAND,1,0);
    const auto begin=GetTickCount64();
    while((active.load()||finalReport.empty())&&GetTickCount64()-begin<10000){MSG m{};while(PeekMessageW(&m,nullptr,0,0,PM_REMOVE)){TranslateMessage(&m);DispatchMessageW(&m);}Sleep(5);}
    if(active||finalReport.empty()||queryAttempted||!worker.joinable()||!Includes(finalReport,L"独立一次性诊断 V8")||!Includes(finalReport,L"状态查询尝试次数=0")||(!Includes(finalReport,L"NoXInputSlot")&&!Includes(finalReport,L"TargetNotPresent")))return 70;
    if(worker.joinable())worker.join();
    WIN32_FIND_DATAW findData{};HANDLE find=FindFirstFileW((directory+L"\\*.txt").c_str(),&findData);
    if(find==INVALID_HANDLE_VALUE)return 71;FindClose(find);
    std::wstring first=directory+L"\\"+findData.cFileName;
    if(!ReadSavedExact(first,finalReport))return 72;
    auto second=AutoSave();
    if(second.empty()||second==first||!ReadSavedExact(second,finalReport)||!ReadSavedExact(first,finalReport))return 73;
    reportDirectoryFixture=directory+L"\\does-not-exist";
    if(!AutoSave().empty())return 74;
    reportDirectoryFixture=directory;
    return 0;
}
static int VerifySingleInstance(){
    Handle own(CreateMutexW(nullptr,TRUE,L"Local\\KP40.SixAxisDiagnostic.Single"));
    if(!own||GetLastError()==ERROR_ALREADY_EXISTS)return 80;
    wchar_t module[32768]{};auto n=GetModuleFileNameW(nullptr,module,(DWORD)_countof(module));
    if(!n||n>=_countof(module))return 81;
    STARTUPINFOW si{};si.cb=sizeof(si);PROCESS_INFORMATION pi{};
    std::wstring cmd=L"\""+std::wstring(module,n)+L"\"";
    if(!CreateProcessW(module,cmd.data(),nullptr,nullptr,FALSE,0,nullptr,nullptr,&si,&pi))return 82;
    Handle child(pi.hProcess),thread(pi.hThread);DWORD code{};
    if(WaitForSingleObject(child.value,5000)!=WAIT_OBJECT_0||!GetExitCodeProcess(child.value,&code)||code!=1)return 83;
    return 0;
}
int WINAPI wWinMain(HINSTANCE instance,HINSTANCE,LPWSTR args,int show){
#ifdef KP40_REFERENCE_CAPTURE_INTERNAL
    // No accidental double-click, no vendor selftest, no player launch.
#ifdef KP40_REFERENCE_PLAYER_APPROX
    if(!args||wcscmp(args,L"--kp40-reference-player")!=0)return 93;
#else
    if(!args||wcscmp(args,L"--internal-kp40-reference-capture")!=0)return 93;
#endif
#endif
    if(args&&wcscmp(args,L"--selftest")==0)return SelfTest();
    if(args&&wcscmp(args,L"--verify-owned-window")==0)return VerifyOwnedWindow();
    if(args&&wcscmp(args,L"--verify-stage-prompts")==0)return VerifyStagePrompts();
    if(args&&wcscmp(args,L"--verify-native-idle")==0)return VerifyNativeIdle();
    if(args&&wcscmp(args,L"--verify-entry-no-device")==0)return VerifyEntryNoDevice();
    if(args&&wcscmp(args,L"--verify-single-instance")==0)return VerifySingleInstance();
    if(args&&wcscmp(args,L"--verify-transfer")==0)return VerifyTransfer();
    if(args&&wcscmp(args,L"--verify-poison-isolation")==0)return VerifyPoisonIsolation();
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
