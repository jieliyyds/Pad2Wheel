// Independent Vader5 Pro native reference candidate. No persistent device configuration operations.
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <winsvc.h>
#include <cfgmgr32.h>
extern "C" {
#include <hidsdi.h>
#include <hidpi.h>
}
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
#include <cstdio>
#include <cwchar>
#include <string>
#include <vector>
#include <thread>
#include <sstream>
#include <iomanip>
#include <limits>
#include <initializer_list>
#include <cmath>

static constexpr const wchar_t* Title=L"Pad2Wheel · 飞智黑武士5 Pro 原生六轴验证";
static constexpr UINT MSG_TEXT=WM_APP+1, MSG_DONE=WM_APP+2, MSG_APPROVE=WM_APP+3, MSG_SESSION_APPROVE=WM_APP+4, MSG_PREFLIGHT_APPROVE=WM_APP+5;
static HWND mainWindow{},intro{},progress{},dataBox{},startButton{},cancelButton{},copyButton{},saveButton{};
static HANDLE cancelEvent{},decisionEvent{};
static std::atomic<bool> active{false},approved{false},queryAttempted{false},sessionApproved{false},targetChanged{false},preflightApproved{false};
static std::thread worker;
static bool uiNoDeviceTest=false;
static HDEVNOTIFY notification{};
static GUID hidGuid{};
static std::wstring finalReport,lastError;
struct Handle{
    HANDLE value{INVALID_HANDLE_VALUE};
    explicit Handle(HANDLE h=INVALID_HANDLE_VALUE):value(h){}
    Handle(const Handle&)=delete;Handle& operator=(const Handle&)=delete;
    ~Handle(){if(value&&value!=INVALID_HANDLE_VALUE)CloseHandle(value);}
    explicit operator bool()const{return value&&value!=INVALID_HANDLE_VALUE;}
};
static std::wstring Up(std::wstring s){for(auto& c:s)c=(wchar_t)towupper(c);return s;}
static bool Prefix(const std::wstring&s,const wchar_t* p){return s.rfind(p,0)==0;}
static bool Includes(const std::wstring&s,const wchar_t* p){return s.find(p)!=std::wstring::npos;}
static bool Cancelled(){return WaitForSingleObject(cancelEvent,0)==WAIT_OBJECT_0;}
static void Status(const std::wstring&s){auto p=new std::wstring(s);if(!PostMessageW(mainWindow,MSG_TEXT,0,(LPARAM)p))delete p;}
static bool Fail(const std::wstring& s){lastError=s;return false;}
static std::wstring Code(const wchar_t* name,unsigned long n){return std::wstring(name)+L" (code="+std::to_wstring(n)+L")";}
static std::wstring Hex(unsigned n,int width){std::wostringstream o;o<<std::uppercase<<std::hex<<std::setw(width)<<std::setfill(L'0')<<n;return o.str();}

static constexpr unsigned TargetVid=0x37D7,TargetPid=0x2401,TargetPage=0xFFA0;
using Report=std::array<unsigned char,64>;
using Six=std::array<int,6>;
struct Layout{USHORT input{},output{},revision{};};
struct Identity{std::wstring path,root;Layout layout;};
static bool Same(const Identity&a,const Identity&b){return !a.path.empty()&&a.path==b.path&&a.root==b.root&&a.layout.input==b.layout.input&&a.layout.output==b.layout.output&&a.layout.revision==b.layout.revision;}
static std::wstring HardwarePart(const std::wstring& id){auto a=id.find(L'\\');if(a==std::wstring::npos)return L"";auto b=id.find(L'\\',a+1);return id.substr(a+1,b==std::wstring::npos?b:b-a-1);}
static bool Token(const std::wstring& part,const wchar_t* token){auto k=part.find(token);if(k==std::wstring::npos)return false;auto e=k+wcslen(token);return (k==0||part[k-1]==L'&')&&(e==part.size()||part[e]==L'&');}
static bool TargetModel(const std::wstring& id){return Token(HardwarePart(id),L"VID_37D7&PID_2401");}
static bool Mi(const std::wstring& id,const wchar_t* token){return Token(HardwarePart(id),token);}
static bool BluetoothAlias(const std::wstring& id){return (Prefix(id,L"BTHENUM\\")||Prefix(id,L"BTHLEDEVICE\\"))&&Includes(HardwarePart(id),L"VID&000237D7_PID&2401");}
static std::wstring Id(DEVINST d){ULONG n{};if(CM_Get_Device_ID_Size(&n,d,0)!=CR_SUCCESS||!n||n>4096)return L"";std::vector<wchar_t> id((size_t)n+1);return CM_Get_Device_IDW(d,id.data(),(ULONG)id.size(),0)==CR_SUCCESS?Up(id.data()):L"";}
static std::wstring RootFromChain(const std::vector<std::wstring>& chain){
    std::wstring highest;std::vector<std::wstring> seen;
    for(const auto& id:chain){
        if(id.empty()||std::find(seen.begin(),seen.end(),id)!=seen.end())return L"";seen.push_back(id);
        if(!TargetModel(id)){
            auto part=HardwarePart(id);
            if(Prefix(id,L"USB\\")&&(Includes(part,L"ROOT_HUB")||(Includes(part,L"VID_")&&Includes(part,L"PID_"))))return highest;
            return L"";
        }
        if(!Prefix(id,L"USB\\")&&!Prefix(id,L"HID\\"))return L"";
        if(Prefix(id,L"USB\\")&&!Includes(HardwarePart(id),L"&MI_"))highest=id;
    }
    return L"";
}
static std::wstring PhysicalRoot(DEVINST d){std::vector<std::wstring> chain;std::vector<DEVINST> seen;for(int i=0;i<32;++i){if(std::find(seen.begin(),seen.end(),d)!=seen.end())return L"";seen.push_back(d);auto id=Id(d);if(id.empty())return L"";chain.push_back(id);if(!TargetModel(id))return RootFromChain(chain);DEVINST parent{};if(CM_Get_Parent(&parent,d,0)!=CR_SUCCESS)return L"";d=parent;}return L"";}
struct NodeEvidence{std::wstring id,root;};
static bool CheckTopology(const std::vector<NodeEvidence>& nodes,std::wstring& root){
    root.clear();bool mi0=false,mi3=false;
    for(const auto& n:nodes){
        if(BluetoothAlias(n.id))return Fail(L"CompetingBluetoothAlias");
        if(!TargetModel(n.id))continue;
        if(n.root.empty())return Fail(L"PhysicalUsbAncestryUnproven");
        if(root.empty())root=n.root;else if(root!=n.root)return Fail(L"MultiplePhysicalFlydigiRoots");
        if(Prefix(n.id,L"USB\\")&&Mi(n.id,L"MI_00"))mi0=true;
        if(Prefix(n.id,L"USB\\")&&Mi(n.id,L"MI_03"))mi3=true;
    }
    if(root.empty())return Fail(L"NoVaderReceiver37D7_2401");
    if(!mi0||!mi3)return Fail(L"ReceiverCompositeInterfacesMissing");
    return true;
}
static bool MultiString(const std::vector<wchar_t>& data,std::vector<std::wstring>& out){size_t pos=0;out.clear();while(pos<data.size()){auto it=std::find(data.begin()+pos,data.end(),L'\0');if(it==data.end())return false;size_t end=(size_t)(it-data.begin());if(end==pos)return true;out.emplace_back(data.data()+pos,end-pos);pos=end+1;}return false;}
static bool PresentNodes(std::vector<std::wstring>& ids){for(int i=0;i<3;++i){ULONG chars{};auto rc=CM_Get_Device_ID_List_SizeW(&chars,nullptr,CM_GETIDLIST_FILTER_PRESENT);if(rc!=CR_SUCCESS)return Fail(Code(L"PnpListSize",rc));if(!chars||chars>1048576)return Fail(L"PnpListSizeUnexpected");std::vector<wchar_t> data(chars);rc=CM_Get_Device_ID_ListW(nullptr,data.data(),chars,CM_GETIDLIST_FILTER_PRESENT);if(rc==CR_BUFFER_SMALL)continue;if(rc!=CR_SUCCESS)return Fail(Code(L"PnpList",rc));return MultiString(data,ids)||Fail(L"PnpListMalformed");}return Fail(L"PnpListChanging");}
static bool TargetInterfaces(std::wstring id,std::vector<std::wstring>& paths){for(int i=0;i<3;++i){ULONG chars{};auto rc=CM_Get_Device_Interface_List_SizeW(&chars,&hidGuid,id.data(),CM_GET_DEVICE_INTERFACE_LIST_PRESENT);if(rc!=CR_SUCCESS)return Fail(Code(L"TargetHidListSize",rc));if(!chars||chars>65536)return Fail(L"TargetHidListSizeUnexpected");std::vector<wchar_t> data(chars);rc=CM_Get_Device_Interface_ListW(&hidGuid,id.data(),data.data(),chars,CM_GET_DEVICE_INTERFACE_LIST_PRESENT);if(rc==CR_BUFFER_SMALL)continue;if(rc!=CR_SUCCESS)return Fail(Code(L"TargetHidList",rc));return MultiString(data,paths)||Fail(L"TargetHidListMalformed");}return Fail(L"TargetHidListChanging");}
// Read-only host preflight. Never stop, start, reconfigure or kill a service.
enum class ServiceGate { Absent, Stopped, Active, Unknown };
static ServiceGate ClassifyService(bool success,DWORD state,DWORD error){
 if(!success)return error==ERROR_SERVICE_DOES_NOT_EXIST?ServiceGate::Absent:ServiceGate::Unknown;
 switch(state){
  case SERVICE_STOPPED:return ServiceGate::Stopped;
  case SERVICE_START_PENDING:case SERVICE_STOP_PENDING:case SERVICE_RUNNING:
  case SERVICE_CONTINUE_PENDING:case SERVICE_PAUSE_PENDING:case SERVICE_PAUSED:return ServiceGate::Active;
  default:return ServiceGate::Unknown;
 }
}
static ServiceGate SpaceStationServiceState(DWORD& error){
 error=ERROR_SUCCESS;
 SC_HANDLE manager=OpenSCManagerW(nullptr,nullptr,SC_MANAGER_CONNECT);
 if(!manager){error=GetLastError();return ServiceGate::Unknown;}
 struct ScHandle{SC_HANDLE h;~ScHandle(){if(h)CloseServiceHandle(h);}} mgr{manager};
 const wchar_t* serviceName=L"Flydigi Space Station Service";
 SC_HANDLE service=OpenServiceW(manager,serviceName,SERVICE_QUERY_STATUS);
 if(!service){
  error=GetLastError();
  if(error==ERROR_SERVICE_DOES_NOT_EXIST){
   // SCM's display name can differ from its registry/service key name.
   wchar_t key[256]{};DWORD chars=(DWORD)std::size(key);
   if(GetServiceKeyNameW(manager,serviceName,key,&chars)){
    service=OpenServiceW(manager,key,SERVICE_QUERY_STATUS);
    if(!service){error=GetLastError();return ServiceGate::Unknown;}
   }else{error=GetLastError();return ClassifyService(false,0,error);}
  }else return ServiceGate::Unknown;
 }
 ScHandle svc{service};SERVICE_STATUS_PROCESS status{};DWORD bytes{};
 const BOOL ok=QueryServiceStatusEx(service,SC_STATUS_PROCESS_INFO,reinterpret_cast<LPBYTE>(&status),sizeof(status),&bytes);
 error=ok?ERROR_SUCCESS:GetLastError();
 return ClassifyService(ok!=FALSE,status.dwCurrentState,error);
}
static bool KnownOfficialProcess(const std::wstring&s){
 return s==L"FLYDIGI SPACE STATION.EXE"||s==L"FLYDIGISPACESTATION.EXE"||s==L"FLYDIGIPCSPACE.EXE"||s==L"SPACESTATIONSERVICE.EXE";
}
static bool BusyPrograms(){
 DWORD serviceError{};const auto service=SpaceStationServiceState(serviceError);
 if(service==ServiceGate::Active){Fail(L"OfficialSpaceStationServiceActive");return true;}
 // Unknown SCM access is not turned into permission to share or write: the
 // exact existing exclusive-open and identity gates still have to succeed.
 Handle snap(CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS,0));
 if(!snap){Fail(Code(L"ProcessSnapshotError",GetLastError()));return true;}
 PROCESSENTRY32W p{};p.dwSize=sizeof(p);
 if(!Process32FirstW(snap.value,&p)){Fail(Code(L"ProcessListError",GetLastError()));return true;}
 do{
  auto s=Up(p.szExeFile);
  if(KnownOfficialProcess(s)){Fail(L"OfficialSpaceStationStillRunning");return true;}
  if(s==L"PAD2WHEEL.EXE"||s==L"G7PRO.EXE"||s==L"G7PRO.MOTION.EXE"){Fail(L"Pad2WheelStillRunning");return true;}
  if(s==L"STEAM.EXE"||s==L"REWASD.EXE"||s==L"HALOBATTERY.EXE"||s==L"XHAPTICS.EXE"||s==L"X-HAPTIC-ENGINE-FUSION.EXE"){Fail(L"OtherKnownHapticToolRunning");return true;}
 }while(Process32NextW(snap.value,&p));
 if(GetLastError()!=ERROR_NO_MORE_FILES){Fail(Code(L"ProcessListError",GetLastError()));return true;}
 return false;
}
static std::wstring OpenFailure(const wchar_t* phase,DWORD error){
 std::wstring reason=Code(phase,error);
 if(error==ERROR_SHARING_VIOLATION)reason+=L"；设备接口仍被其他程序占用。";
 else if(error==ERROR_ACCESS_DENIED)reason+=L"；Windows拒绝访问，不能判定是权限还是占用。";
 else if(error==ERROR_FILE_NOT_FOUND||error==ERROR_DEVICE_NOT_CONNECTED||error==ERROR_PATH_NOT_FOUND)reason+=L"；接口暂不可用或已断开。";
 return reason;
}
static bool SharedControlPreflight(){
 DWORD error{};const auto state=SpaceStationServiceState(error);
 if(state!=ServiceGate::Absent&&state!=ServiceGate::Stopped)
  return Fail(Code(L"SharedControlNeedsKnownStoppedOfficialService",error));
 return !BusyPrograms();
}
static bool CanTrySharedOpen(DWORD error){return error==ERROR_SHARING_VIOLATION||error==ERROR_ACCESS_DENIED;}
static bool SharedLegacyIdentity(unsigned type,unsigned fw,unsigned connection,unsigned receiver){
 return type==130&&fw==0x7154&&connection==2&&receiver==0x0467;
}
static bool LayoutAllowed(const Layout&,USHORT,USHORT,USHORT);
static bool Descriptor(HANDLE h,Layout& out){
    HIDD_ATTRIBUTES a{};a.Size=sizeof(a);if(!HidD_GetAttributes(h,&a))return Fail(Code(L"HidAttributesError",GetLastError()));
    if(a.VendorID!=TargetVid||a.ProductID!=TargetPid)return Fail(L"HidVidPidMismatch");
    PHIDP_PREPARSED_DATA d{};if(!HidD_GetPreparsedData(h,&d))return Fail(Code(L"HidPreparsedError",GetLastError()));
    struct Release{PHIDP_PREPARSED_DATA p;~Release(){HidD_FreePreparsedData(p);}} release{d};
    HIDP_CAPS c{};auto rc=HidP_GetCaps(d,&c);if(rc!=HIDP_STATUS_SUCCESS)return Fail(Code(L"HidCapsError",(unsigned long)rc));
    out={c.InputReportByteLength,c.OutputReportByteLength,a.VersionNumber};
    if(!LayoutAllowed(out,c.UsagePage,c.Usage,c.FeatureReportByteLength))return Fail(L"UnverifiedHidLayout page="+Hex(c.UsagePage,4)+L" usage="+Hex(c.Usage,4)+L" input="+std::to_wstring(out.input)+L" output="+std::to_wstring(out.output)+L" feature="+std::to_wstring(c.FeatureReportByteLength));
    auto fields=[&](HIDP_REPORT_TYPE type,USHORT v,USHORT b,unsigned reportId){
        if(v>256||b>256||!v)return false;
        std::vector<HIDP_VALUE_CAPS> values(v);auto code=HidP_GetValueCaps(type,values.data(),&v,d);
        if(code!=HIDP_STATUS_SUCCESS||!v||v>values.size())return false;
        for(USHORT i=0;i<v;++i)if(values[i].ReportID!=reportId||values[i].UsagePage!=TargetPage)return false;
        if(b){std::vector<HIDP_BUTTON_CAPS> buttons(b);code=HidP_GetButtonCaps(type,buttons.data(),&b,d);if(code!=HIDP_STATUS_SUCCESS||b>buttons.size())return false;for(USHORT i=0;i<b;++i)if(buttons[i].ReportID!=reportId||buttons[i].UsagePage!=TargetPage)return false;}
        return true;
    };
    if(!fields(HidP_Input,c.NumberInputValueCaps,c.NumberInputButtonCaps,0))return Fail(L"InputFieldsNotVerified00_FFA0");
    if(!fields(HidP_Output,c.NumberOutputValueCaps,c.NumberOutputButtonCaps,0))return Fail(L"OutputFieldsNotVerified00_FFA0");
    return true;
}

static bool LayoutAllowed(const Layout& l,USHORT page,USHORT usage,USHORT feature){return page==TargetPage&&usage==1&&l.input==33&&l.output==33&&feature==0;}
static bool Meta(HANDLE h,USHORT& page,USHORT& usage){
 HIDD_ATTRIBUTES a{};a.Size=sizeof(a);if(!HidD_GetAttributes(h,&a)||a.VendorID!=TargetVid||a.ProductID!=TargetPid)return Fail(L"MetadataVidPid");
 PHIDP_PREPARSED_DATA p{};if(!HidD_GetPreparsedData(h,&p))return Fail(L"MetadataPreparsed");
 HIDP_CAPS c{};auto rc=HidP_GetCaps(p,&c);HidD_FreePreparsedData(p);if(rc!=HIDP_STATUS_SUCCESS)return Fail(L"MetadataCaps");
 page=c.UsagePage;usage=c.Usage;return true;
}
static bool PathMatches(const std::wstring& path,const wchar_t* mi){
 auto p=Up(path); const std::wstring pre=LR"(\\?\HID#)";if(!Prefix(p,pre.c_str()))return false;
 auto end=p.find(L'#',pre.size());if(end==std::wstring::npos)return false;
 auto part=p.substr(pre.size(),end-pre.size());return Token(part,L"VID_37D7&PID_2401")&&Token(part,mi)&&!Includes(part,L"&IG_");
}
static bool Gate(Identity& out,const Identity* current=nullptr,HANDLE existing=INVALID_HANDLE_VALUE){
 lastError.clear();if(Cancelled())return Fail(L"CancelledOrTargetChanged");if(BusyPrograms())return false;
 std::vector<std::wstring> ids; if(!PresentNodes(ids))return false;std::vector<NodeEvidence> nodes;
 for(auto id:ids){id=Up(id);if(Cancelled())return Fail(L"CancelledOrTargetChanged");if(BluetoothAlias(id))return Fail(L"CompetingBluetoothAlias");if(!TargetModel(id))continue;DEVINST d{};if(CM_Locate_DevNodeW(&d,id.data(),CM_LOCATE_DEVNODE_NORMAL)!=CR_SUCCESS)return Fail(L"TargetLocateError");nodes.push_back({id,PhysicalRoot(d)});}
 std::wstring root;if(!CheckTopology(nodes,root))return false;
 bool receiver=false,cable=false;std::vector<std::wstring> seen;std::wstring path;Layout layout{};
 for(const auto& n:nodes) for(auto mi:{L"MI_01",L"MI_02",L"MI_03"}) if(Mi(n.id,mi)){
  std::vector<std::wstring> paths;if(!TargetInterfaces(n.id,paths))return false;
  for(auto p:paths){p=Up(p);if(!PathMatches(p,mi))return Fail(L"UnexpectedTargetPath");if(std::find(seen.begin(),seen.end(),p)!=seen.end())continue;seen.push_back(p);
   auto visit=[&](HANDLE h){USHORT page{},usage{};if(!Meta(h,page,usage))return false;
     if(wcscmp(mi,L"MI_03")==0){if(page==0xFFEE&&usage==0)receiver=true;if(page==0xFFEF&&usage==0)cable=true;return true;}
     if(page!=TargetPage)return true;
     if(usage!=1||!path.empty())return Fail(L"AmbiguousVendorCollection");
     if(!Descriptor(h,layout))return false;path=p;return true;};
   if(current&&p==current->path){if(!visit(existing))return false;}else{
    Handle h(CreateFileW(p.c_str(),0,FILE_SHARE_READ|FILE_SHARE_WRITE,nullptr,OPEN_EXISTING,0,nullptr));if(!h)return Fail(Code(L"MetadataOpenError",GetLastError()));if(!visit(h.value))return false;}
  }
 }
 if(!receiver||cable)return Fail(L"ReceiverMarkerMissingOrWiredFFEF");if(path.empty())return Fail(L"VendorFFA0Missing");
 out={path,root,layout};return true;
}
static bool Recheck(const Identity& x,HANDLE h){Identity y;return Gate(y,&x,h)&&(Same(x,y)||Fail(L"TargetIdentityChanged"));}

enum class Packet { Malformed, State, Reply, Other };
static Packet Classify(const Report&r,DWORD n){if(n!=33||r[0]!=0||r[1]!=0x5A||r[2]!=0xA5)return Packet::Malformed; if(r[3]==0xEF)return Packet::State;if(r[3]==1||r[3]==7||r[3]==0x10||r[3]==0x1C)return Packet::Reply;return Packet::Other;}
enum class ReadCmd:unsigned char { Architecture=7,Identity=1,Status=0x10 };
static Report Request(ReadCmd c){Report r{};r[1]=0x5A;r[2]=0xA5;r[3]=(unsigned char)c;r[4]=2;return r;}
static bool Allowed(ReadCmd c){return c==ReadCmd::Architecture||c==ReadCmd::Identity||c==ReadCmd::Status;}
static bool Ack(const Report& r,ReadCmd c){return r[3]==(unsigned char)c&&r[4]==1&&r[5]==0;}
// GPA6 command success payload sizes from openflydigi: 01=25, 07=6, 10=25.
// Accept the documented compact checksum directly after payload or padded offset31.
// Win32 report has an extra zero ID; no request layout fallback or retry.
static bool ModernAckChecksum(const Report& r,ReadCmd c){
 if(!Allowed(c)||Classify(r,33)!=Packet::Reply||!Ack(r,c))return false;
 size_t end=c==ReadCmd::Architecture?12:31;
 for(size_t check:{end,size_t(32)}){
  if(std::any_of(r.begin()+end,r.begin()+check,[](unsigned n){return n!=0;})||
     std::any_of(r.begin()+check+1,r.begin()+33,[](unsigned n){return n!=0;}))continue;
  unsigned sum=0;for(size_t i=3;i<check;++i)sum+=r[i];if((sum&255)==r[check])return true;
 }
 return false;
}
static unsigned U16(unsigned low,unsigned high){return low|(high<<8);}
static int S16(unsigned low,unsigned high){unsigned w=U16(low,high);return w>=32768?(int)w-65536:(int)w;}
static bool Bcd(unsigned x){return (x&15)<=9&&((x>>4)&15)<=9&&((x>>8)&15)<=9&&((x>>12)&15)<=9;}
enum class Architecture { Unknown,Legacy,Modern };
struct IdentityInfo {unsigned type{},fw{},connection{},receiverFw{};};
static IdentityInfo DecodeIdentity(const Report&r){return {r[6],(unsigned)(r[16]<<8|r[17]),r[7],(unsigned)(r[18]<<8|r[19])};}
static Architecture DecodeArchitecture(const Report&r,const IdentityInfo& m){
 if(Classify(r,33)!=Packet::Reply||r[3]!=(unsigned char)ReadCmd::Architecture||m.type!=130||!Bcd(m.fw)||m.fw<0x7141)return Architecture::Unknown;
 // A successful 07 plus real GPA6 version tuple is required for modern.
 if(Ack(r,ReadCmd::Architecture)&&U16(r[6],r[7])==22&&U16(r[8],r[9])==110&&U16(r[10],r[11])==10&&m.fw==0x7228&&m.connection==1)return Architecture::Modern;
 // An affirmative 01/00 is the SDL modern marker, never legacy even if
 // the tuple is corrupt. A valid framed non-affirmative 07 merely permits
 // the *read-only* status query on the exact independently observed legacy
 // receiver/firmware/link; status must still validate before any consent.
 // Query() rejects timeouts, wrong commands/lengths and malformed frames.
 if(!Ack(r,ReadCmd::Architecture)&&SharedLegacyIdentity(m.type,m.fw,m.connection,m.receiverFw))return Architecture::Legacy;
 return Architecture::Unknown;
}
struct ReportStatus {bool valid{},controller{},raw{},permission{},occupied{};};
static ReportStatus DecodeStatus(const Report&r,bool modern=false){
 if(Classify(r,33)!=Packet::Reply||!Ack(r,ReadCmd::Status))return {};for(size_t i=6;i<=10;++i)if(r[i]>1)return {};
 // Stock GPA6 7.2.2.8 uses claimed,0,0,0,third_party and 0 padding.
 // It does not report raw enabled or a claim owner's name.
 // Never interpret the reserved raw bit as disabled in modern firmware.
 if(modern){
  if(r[7]||r[8]||r[9]||std::any_of(r.begin()+11,r.begin()+31,[](unsigned x){return x!=0;}))return {};
  return {true,false,false,r[10]!=0,r[6]!=0};
 }
 // Legacy 7.1.5.4 reports XInput/raw/keyboard/mouse/permission and owner text.
 return {true,r[6]!=0,r[7]!=0,r[10]!=0,std::any_of(r.begin()+11,r.begin()+31,[](unsigned x){return x!=0;})};
}
static bool Checksum(const Report&r){unsigned x=0;for(size_t i=3;i<=31;++i)x+=r[i];return (x&255)==r[32];}
static bool TailZero(const Report&r){return std::all_of(r.begin()+8,r.begin()+33,[](unsigned x){return x==0;});}
struct Sample{Six motion{};unsigned lt{},rt{},buttons{},paddles{};};
static Sample DecodeState(const Report&r){
 return {{{S16(r[18],r[19]),S16(r[20],r[21]),S16(r[22],r[23]),S16(r[24],r[25]),S16(r[26],r[27]),S16(r[28],r[29])}},r[16],r[17],(unsigned)(r[12]|r[13]<<8|r[14]<<16|((unsigned)r[15]<<24)),0};
}
enum Quality : unsigned { BadChecksum=1, ZeroTail=2, ZeroMotion=4 };
static unsigned FrameQuality(const Report&r,bool strict){
 return (strict&&!Checksum(r)?BadChecksum:0u)|(TailZero(r)?ZeroTail:0u)|
        (std::all_of(r.begin()+18,r.begin()+30,[](unsigned n){return n==0;})?ZeroMotion:0u);
}
static bool ValidFrame(const Report&r,bool strict){return FrameQuality(r,strict)==0;}
static bool ZeroSix(const Six& v){return std::all_of(v.begin(),v.end(),[](int x){return x==0;});}
static bool NonzeroGyro(const Six& v){return v[0]||v[1]||v[2];}
struct FreezeWatch{
    Six prior{};std::array<int,3> priorGyro{};ULONGLONG since{},gyroSince{};bool have{},haveGyro{};bool frozen{},gyroUnchanged{};
    bool Add(const Six& v,ULONGLONG now){
        std::array<int,3> g{v[0],v[1],v[2]};
        if(!haveGyro||g!=priorGyro){haveGyro=true;priorGyro=g;gyroSince=now;}
        gyroUnchanged=NonzeroGyro(v)&&now-gyroSince>=150;
        if(!have||v!=prior){have=true;prior=v;since=now;return false;}
        if(NonzeroGyro(v)&&now-since>=150){frozen=true;return true;}return false;
    }
};
struct TriggerStats{
    unsigned low=255,high=0,last=0,mid=0;std::array<bool,256> levels{};bool pressed{},releaseAfterPress{};
    void Add(unsigned n){low=std::min(low,n);high=std::max(high,n);last=n;if(n>=180)pressed=true;if(pressed&&n<=5)releaseAfterPress=true;if(n>=15&&n<=240&&!levels[n])++mid;levels[n]=true;}
    bool Analog()const{return low<=8&&high>=200&&mid>=3&&releaseAfterPress;}
};
struct PhaseStats{
    unsigned n{},zeros{},frozen{},gyroUnchanged{},gravityNear{},both{},bothMid{},buttonChanges{};
    Six lo{},hi{};std::array<long long,6> sum{};std::array<unsigned,3> positive{},negative{};
    unsigned seenButtons{},seenPaddles{},previousButtons{};TriggerStats lt,rt;
    ULONGLONG elapsed{};
    void Add(const Sample& s,bool stale,bool gyroStatic=false){
        for(size_t i=0;i<6;++i){lo[i]=n?std::min(lo[i],s.motion[i]):s.motion[i];hi[i]=n?std::max(hi[i],s.motion[i]):s.motion[i];sum[i]+=s.motion[i];}
        if(ZeroSix(s.motion))++zeros;if(stale)++frozen;if(gyroStatic)++gyroUnchanged;
        const double a=std::hypot((double)s.motion[3],(double)s.motion[4],(double)s.motion[5]);if(a>=2600&&a<=5600)++gravityNear;
        if(!stale)for(size_t j=0;j<3;++j){if(s.motion[j]>20)++positive[j];if(s.motion[j]<-20)++negative[j];}
        lt.Add(s.lt);rt.Add(s.rt);if(s.lt>8&&s.rt>8)++both;if(s.lt>=15&&s.lt<=240&&s.rt>=15&&s.rt<=240)++bothMid;
        seenButtons|=s.buttons;seenPaddles|=s.paddles;if(n&&s.buttons!=previousButtons)++buttonChanges;previousButtons=s.buttons;++n;
    }
    int Span(size_t i)const{return n?hi[i]-lo[i]:0;}
};
static int Dominant(unsigned positive,unsigned negative){if(positive>=3&&positive>=2*negative)return 1;if(negative>=3&&negative>=2*positive)return -1;return 0;}
static bool DirectionEvidence(const PhaseStats& right,const PhaseStats& left){for(size_t i=0;i<3;++i){int r=Dominant(right.positive[i],right.negative[i]),l=Dominant(left.positive[i],left.negative[i]);if(r&&r==-l)return true;}return false;}
static bool PoseEvidence(const PhaseStats& p){unsigned movingAxes=0;for(size_t j=3;j<6;++j)if(p.Span(j) >=500)++movingAxes;return p.n>=8&&movingAxes>=2&&p.gravityNear>=p.n/2;}
static std::array<unsigned,2> ChangingFields(std::initializer_list<const PhaseStats*> motions){
    std::array<unsigned,2> count{};for(size_t j=0;j<6;++j){int low=32767,high=-32768;for(auto p:motions)if(p&&p->n){low=std::min(low,p->lo[j]);high=std::max(high,p->hi[j]);}if(high>=low&&high-low>=(j<3?20:500))++count[j/3];}return count;
}
enum class Io{Complete,Timeout,Interrupted,Error};
static Io Transfer(HANDLE h,Report& r,bool write,DWORD length,DWORD timeout,DWORD& n,bool cleanup=false){
    n=0;if((Cancelled()&&!cleanup)||targetChanged.load())return Io::Interrupted;Handle event(CreateEventW(nullptr,TRUE,FALSE,nullptr));if(!event)return Io::Error;
    OVERLAPPED ov{};ov.hEvent=event.value;BOOL ok=write?WriteFile(h,r.data(),length,&n,&ov):ReadFile(h,r.data(),length,&n,&ov);
    if(ok)return Io::Complete;if(GetLastError()!=ERROR_IO_PENDING)return Io::Error;
    HANDLE choices[]={cancelEvent,event.value};DWORD wait=cleanup?WaitForSingleObject(event.value,timeout):WaitForMultipleObjects(2,choices,FALSE,timeout);
    if(wait==(cleanup?WAIT_OBJECT_0:WAIT_OBJECT_0+1))return GetOverlappedResult(h,&ov,&n,FALSE)?Io::Complete:Io::Error;
    // Retire the outstanding IO before stack report/event are destroyed. No
    // resend after uncertain write. If completion wins cancel, classify it.
    CancelIoEx(h,&ov);if(WaitForSingleObject(event.value,1000)==WAIT_TIMEOUT)Status(L"正在等待 Windows 完成取消；不会继续发送查询。");
    BOOL retired=GetOverlappedResult(h,&ov,&n,TRUE);auto rc=retired?ERROR_SUCCESS:GetLastError();
    if((Cancelled()&&!cleanup)||targetChanged.load())return Io::Interrupted;if(retired)return Io::Complete;
    return wait==WAIT_TIMEOUT&&rc==ERROR_OPERATION_ABORTED?Io::Timeout:Io::Error;
}

static bool Observe(HANDLE h,const Identity&id,unsigned ms,unsigned& frames){
 auto start=GetTickCount64();while(GetTickCount64()-start<ms){Report r{};DWORD n{};auto io=Transfer(h,r,false,id.layout.input,25,n);if(io==Io::Timeout)continue;if(io!=Io::Complete)return Fail(L"PassiveReadError");auto p=Classify(r,n);if(p==Packet::Reply)return Fail(L"UnexpectedExistingReply_OtherClient");if(p==Packet::Malformed)return Fail(L"PassiveMalformedFrame");if(p==Packet::State)++frames;}return true;
}
static unsigned CommandBit(ReadCmd c){return c==ReadCmd::Identity?1u:c==ReadCmd::Architecture?2u:c==ReadCmd::Status?4u:0u;}
static bool Query(HANDLE h,const Identity&id,ReadCmd cmd,unsigned& attempts,unsigned& sent,Report& reply,bool shared=false){
 if(shared&&!SharedControlPreflight())return false;
 if(!Allowed(cmd)||(sent&CommandBit(cmd))||!approved.load()||attempts>=3||Cancelled()||!Recheck(id,h))return Fail(lastError.empty()?L"ReadRequestGate":lastError);
 unsigned pre=0;if(!Observe(h,id,100,pre))return false;
 auto req=Request(cmd);DWORD n{};++attempts;sent|=CommandBit(cmd);queryAttempted=true;
 if(Transfer(h,req,true,id.layout.output,350,n)!=Io::Complete||n!=33)return Fail(L"ReadRequestWriteFailedOrUncertain_NoRetry");
 auto start=GetTickCount64();while(GetTickCount64()-start<1500){Report r{};auto io=Transfer(h,r,false,id.layout.input,30,n);
  if(io==Io::Timeout)continue;if(io!=Io::Complete)return Fail(L"QueryReadError");
  auto kind=Classify(r,n);if(kind==Packet::Malformed)return Fail(L"QueryMalformed");
  if(shared&&kind==Packet::Other&&r[3]==0x11)return Fail(L"ExternalStatusChangedDuringSharedQuery");
  if(kind==Packet::Reply){if(r[3]!=(unsigned char)cmd)return Fail(L"UnexpectedOtherReply");reply=r;return true;}
 }
 return Fail(L"QueryTimeout_NoRetry");
}
// Standard SDL 0x1C lease packet, not legacy 0x11 SetStatusFlags or modern
// DInput toggling. No persistent config operation. Owner is unique per run.
using OwnerName=std::array<unsigned char,20>;
static OwnerName NewOwner(){
 OwnerName owner{};LARGE_INTEGER now{};QueryPerformanceCounter(&now);
 char text[21]{};sprintf_s(text,"P2W%08lX%08lX",(unsigned long)GetCurrentProcessId(),(unsigned long)now.LowPart);
 for(size_t i=0;i<19;++i)owner[i]=(unsigned char)text[i];return owner;
}
static Report LeasePacket(const OwnerName& owner,bool claim){
 Report r{};r[1]=0x5A;r[2]=0xA5;r[3]=0x1C;r[4]=23;r[5]=claim?1:0;
 std::copy(owner.begin(),owner.end(),r.begin()+6);return r;
}
static bool LeaseAckModern(const Report&r){
 return Classify(r,33)==Packet::Reply&&r[3]==0x1C&&r[4]==1&&r[5]==0&&r[6]==1&&r[7]==0&&
        std::all_of(r.begin()+8,r.begin()+32,[](unsigned x){return x==0;})&&Checksum(r);
}
static bool LeaseAckLegacy(const Report&r){
 // Legacy 0x1C payload is not asserted; status must echo our unique owner.
 return Classify(r,33)==Packet::Reply&&r[3]==0x1C&&r[4]==1&&r[5]==0;
}
static bool LegacyOwnerEqual(const Report&r,const OwnerName& owner){
 return std::equal(owner.begin(),owner.end(),r.begin()+11);
}
struct LeasePolicy {
 bool modern{},attempted{},owned{},releaseAttempted{},released{},lost{};
 unsigned renewals{};
 bool CanStart(const Report&status,bool consent)const{
  auto s=DecodeStatus(status,modern);return consent&&!attempted&&s.valid&&s.permission&&!s.occupied;
 }
 bool Proof(const Report&status,const OwnerName&owner)const{
  auto s=DecodeStatus(status,modern);return s.valid&&s.permission&&s.occupied&&(modern||LegacyOwnerEqual(status,owner));
 }
 bool Begin(const Report&status,bool consent){if(!CanStart(status,consent))return false;attempted=true;return true;}
 bool Confirm(const Report& status,const OwnerName& owner,bool ack){
  if(!attempted||owned||lost)return false;
  owned=Proof(status,owner)&&(ack||!modern);
  // On legacy exact owner proves it is ours; if ACK absent use that only
  // for safe cleanup, never to proceed to capture.
  return owned&&ack;
 }
 bool CanRenew(const Report&status,const OwnerName&owner)const{
  return owned&&!lost&&!releaseAttempted&&renewals<5&&Proof(status,owner);
 }
 bool CanRelease(const Report&status,const OwnerName&owner)const{
  auto s=DecodeStatus(status,modern);
  return owned&&!releaseAttempted&&s.valid&&s.occupied&&(modern||LegacyOwnerEqual(status,owner));
 }
};
struct SessionLease {
 HANDLE h;const Identity& id;std::wostringstream& log;
 LeasePolicy policy{};OwnerName owner{NewOwner()};
 unsigned commands{},statusQueries{};ULONGLONG renewedAt{};bool shared{};
 bool closed{},claimAck{},restoreAck{},clearStatus{},controlStateRestored{},renewalAckAmbiguous{};
 std::array<unsigned char,5> initialStatus{};
 using TestExchange=bool(*)(void*,const Report&,unsigned,Report&,bool);
 TestExchange fake{};void* fakeContext{};
 SessionLease(HANDLE handle,const Identity& identity,std::wostringstream& report,bool modern,TestExchange test=nullptr,void* context=nullptr):h(handle),id(identity),log(report),fake(test),fakeContext(context){policy.modern=modern;}
 bool GateForSession(){return fake||((!shared||(!policy.modern&&SharedControlPreflight()))&&Recheck(id,h));}
 bool Exchange(Report request,unsigned expected,Report& reply,bool cleanup=false){
  if(fake)return fake(fakeContext,request,expected,reply,cleanup);
  if(targetChanged.load()||(!cleanup&&Cancelled()))return false;
  if(shared&&!cleanup&&!SharedControlPreflight())return false;
  // Cleanup uses only the original authenticated handle; never reopen.
  // On shared legacy, pre-release status must echo the exact unique owner.
  Layout current{};if(!Descriptor(h,current)||current.input!=id.layout.input||current.output!=id.layout.output||current.revision!=id.layout.revision)return false;
  DWORD bytes=0;
  if(Transfer(h,request,true,id.layout.output,350,bytes,cleanup)!=Io::Complete||bytes!=33)return false;
  auto start=GetTickCount64();
  while(GetTickCount64()-start<1500){
   Report frame{};auto io=Transfer(h,frame,false,id.layout.input,25,bytes,cleanup);
   if(io==Io::Timeout)continue;if(io!=Io::Complete)return false;
   auto k=Classify(frame,bytes);
   if(k==Packet::Malformed)return false;
   if(k==Packet::Reply){if(frame[3]!=expected)return false;reply=frame;return true;}
   // 0x11 state-change notice and ordinary EF stream are not ACK proof.
  }
  return false;
 }
 bool StatusNow(Report&status,bool cleanup=false){
  if(statusQueries>=18)return false;++statusQueries;
  if(!Exchange(Request(ReadCmd::Status),0x10,status,cleanup))return false;
  return DecodeStatus(status,policy.modern).valid&&(!policy.modern||ModernAckChecksum(status,ReadCmd::Status));
 }
 bool AckFor(const Report&reply)const{return policy.modern?LeaseAckModern(reply):LeaseAckLegacy(reply);}
 bool RestoredStatus(const Report&status)const{
  auto s=DecodeStatus(status,policy.modern);if(!s.valid||s.occupied)return false;
  // Legacy exposes all five flags: confirm ordinary/raw/keyboard/mouse and
  // third-party permission equal the fresh pre-claim state. Modern exposes
  // only claimed and permission: do not pretend to verify XInput flags.
  if(policy.modern)return status[10]==initialStatus[4];
  return std::equal(initialStatus.begin(),initialStatus.end(),status.begin()+6);
 }
 bool Claim(){
  if(!sessionApproved.load()||!GateForSession())return Fail(L"SessionConsentOrIdentity");
  Report before{},ack{},after{};
  if(!StatusNow(before)||!policy.Begin(before,true))return Fail(L"SessionPermissionMissingOrOccupied");
  std::copy(before.begin()+6,before.begin()+11,initialStatus.begin());
  ++commands;claimAck=Exchange(LeasePacket(owner,true),0x1C,ack)&&AckFor(ack);
  // One fresh status read, no repeated claim even if ACK was lost.
  bool known=StatusNow(after,Cancelled()&&!targetChanged.load());
  bool confirmed=known&&policy.Confirm(after,owner,claimAck);
  if(known&&!DecodeStatus(after,policy.modern).occupied){clearStatus=true;controlStateRestored=RestoredStatus(after);policy.released=controlStateRestored;}
  log<<L"临时原生会话：请求一次；ACK="<<claimAck<<L"；状态确认="<<confirmed<<L"\r\n";
  if(!confirmed)return Fail(L"SessionClaimUnconfirmed_NoRetry");
  renewedAt=GetTickCount64();return true;
 }
 bool NeedRenew(DWORD phaseMs)const{return policy.owned&&(GetTickCount64()-renewedAt+phaseMs>=28000);}
 bool Renew(){
  Report status{},ack{},after{};
  if(!GateForSession()||!StatusNow(status)||!policy.CanRenew(status,owner)){policy.lost=true;return Fail(L"SessionRenewOwnershipUnconfirmed");}
  ++policy.renewals;++commands;
  if(!Exchange(LeasePacket(owner,true),0x1C,ack)||!AckFor(ack)){
   renewalAckAmbiguous=true;policy.lost=true;return Fail(L"SessionRenewAckUnconfirmed_NoRetry");
  }
  if(!StatusNow(after)||!policy.Proof(after,owner)){
   policy.lost=true;renewalAckAmbiguous=true;return Fail(L"SessionRenewStatusUnconfirmed_NoRetry");
  }
  renewedAt=GetTickCount64();return true;
 }
 void Close() noexcept {
  if(closed)return;closed=true;
  try {
   if(!policy.attempted)return;
   if(policy.owned&&!targetChanged.load()){
    Report before{},ack{},after{};
    if(StatusNow(before,true)){
     auto status=DecodeStatus(before,policy.modern);
     if(status.valid&&!status.occupied){clearStatus=true;controlStateRestored=RestoredStatus(before);policy.released=controlStateRestored;}
     else if(policy.CanRelease(before,owner)&&(!policy.modern||!renewalAckAmbiguous)){
      policy.releaseAttempted=true;++commands;
      restoreAck=Exchange(LeasePacket(owner,false),0x1C,ack,true)&&AckFor(ack);
      bool known=StatusNow(after,true);
      clearStatus=known&&!DecodeStatus(after,policy.modern).occupied;
      controlStateRestored=known&&RestoredStatus(after);
      policy.released=clearStatus&&restoreAck&&controlStateRestored;
     }
    }
   }
   log<<L"临时会话控制请求="<<commands<<L"；状态查询="<<statusQueries<<L"；续期="<<policy.renewals<<L"；释放ACK="<<restoreAck<<L"；末次确认无人占用="<<clearStatus<<L"；公开状态字段恢复="<<controlStateRestored<<L"（现代仅接管/许可，旧含控制/raw/键鼠；不是实际游戏恢复验证）\r\n";
   if(!policy.released)log<<L"临时会话的退出状态未完全确认；未重复写入、未强制释放他人。原生输入可能暂时受影响。请关闭本工具并等待恢复；现代固件预计由约60秒租约自然到期，旧固件具体时间未实测。若未恢复也请随报告告知开发者，不需反复测试。\r\n";
  }catch(...){}
 }
 ~SessionLease(){Close();}
};
struct Phase{const wchar_t* name;const wchar_t* hint;DWORD ms;};
// Independent 90-degree references followed by held-out 450-degree trials.
// Physical marks help users count a full revolution; these remain human estimates.
static constexpr std::array<Phase,16> phases={{
 {L"静止",L"手柄竖直朝向自己，像握方向盘。放稳不动，松开按键。",8000},
 {L"右90",L"向右转四分之一圈（90°），停在右侧，不回正。",5000},
 {L"右90回中",L"沿原路慢慢向左转四分之一圈，回到起点并停住。",5000},
 {L"左90",L"向左转四分之一圈（90°），停在左侧，不回正。",5000},
 {L"左90回中",L"沿原路向右转四分之一圈，回到起点并停住。",5000},
 {L"右450",L"向右转完整一圈，再转四分之一圈（450°），停住。",8000},
 {L"右450回中",L"沿原路向左转一整圈加四分之一圈，回到起点并停住。",8000},
 {L"左450",L"向左转完整一圈，再转四分之一圈（450°），停住。",8000},
 {L"左450回中",L"沿原路向右转一整圈加四分之一圈，回到起点并停住。",8000},
 {L"姿态",L"回正后，前倾、后仰，再将手柄面朝上左右转，最后回正。",8000},
 {L"LT",L"手柄静止，只压左扳机：半程、到底、完全松开。",6000},
 {L"RT",L"手柄静止，只压右扳机：半程、到底、完全松开。",6000},
 {L"双扳机",L"左右扳机一起压到半程，保持2秒，一起松开。",6000},
 {L"按键",L"先按下并松开A、X；看到长按提示才开始长按A。",12000},
 {L"静置",L"松开所有键，保持起点静止，不动摇杆和扳机。",10000},
 {L"后段复测",L"左右再转一下，各压放一次两个扳机，结束时回正。",8000}
}};
struct StreamStats{
 unsigned malformed{},checksumBad{},tailZero{},zeroSix{},crcZeroMatched{},suspectDrops{},holdSeen{},holdRecovered{},phantomRt{},valid{};
 ULONGLONG last{},maxGap{},holdGap{},holdStart{},holdLongest{};bool wasHold{},dropPending{},holdStarted{},holdStartedByDeadline{};
 bool Gap(ULONGLONG now){if(!last)return false;maxGap=std::max(maxGap,now-last);return now-last>250;}
 void Hold(bool held,ULONGLONG now){if(held){++holdSeen;if(!wasHold)holdStart=now;holdLongest=std::max(holdLongest,now-holdStart);if(dropPending&&now-holdGap<=100)++holdRecovered;dropPending=false;}else if(wasHold&&!dropPending){++suspectDrops;dropPending=true;holdGap=now;}wasHold=held;}
 // First 4 seconds are the instructed A/X exercise; planned releases
 // are not hold interruptions. From 4s on, require hold by 5.5s so
 // a 6.5s continuous hold fits in the unchanged 12s phase.
 void CaptureButtonHold(bool held,ULONGLONG now,ULONGLONG phaseElapsed){
  if(phaseElapsed<4000)return;
  if(held&&!holdStarted){holdStarted=true;holdStartedByDeadline=phaseElapsed<=5500;}
  Hold(held,now);
 }
};
// Per-host-receipt evidence, never a claim of device sample time. Only decoded
// state data is written. No full HID descriptors, serials, IDs or control replies.
struct FrameJournal {
 Handle file;
 std::wstring name;
 std::string buffer;
 LARGE_INTEGER origin{},frequency{};
 unsigned rows{};
 unsigned long long totalBytes{};
 bool writeFailed{};
 long long lastTicks{-1};
 static constexpr unsigned MaxRows=240000;
 static constexpr unsigned long long MaxBytes=32ull*1024*1024;
 bool Flush(){
  if(writeFailed)return false;if(buffer.empty())return true;DWORD written=0;
  if(!file||!WriteFile(file.value,buffer.data(),(DWORD)buffer.size(),&written,nullptr)||written!=buffer.size()){
   writeFailed=true;return false;
  }
  totalBytes+=written;buffer.clear();return true;
 }
 bool Append(const std::string& line){
  if(writeFailed||totalBytes+buffer.size()+line.size()>MaxBytes){writeFailed=true;return false;}
  buffer+=line;return buffer.size()<16384||Flush();
 }
 bool Open(unsigned fw,unsigned receiver,unsigned connection,bool strict){
  if(!QueryPerformanceFrequency(&frequency)||frequency.QuadPart<=0||!QueryPerformanceCounter(&origin))return false;
  wchar_t path[32768]{};DWORD n=GetModuleFileNameW(nullptr,path,(DWORD)std::size(path));
  if(n==0||n>=std::size(path))return false;std::wstring base(path,n);auto p=base.find_last_of(L'\\');if(p==std::wstring::npos)return false;base.resize(p+1);
  SYSTEMTIME t{};GetLocalTime(&t);wchar_t stem[96]{};
  swprintf_s(stem,L"Vader5-Report-%04u%02u%02u-%02u%02u%02u-%03u-frames.txt",t.wYear,t.wMonth,t.wDay,t.wHour,t.wMinute,t.wSecond,t.wMilliseconds);
  name=stem;file.value=CreateFileW((base+name).c_str(),GENERIC_WRITE,0,nullptr,CREATE_NEW,FILE_ATTRIBUTE_NORMAL,nullptr);
  if(!file){name.clear();return false;}
  std::ostringstream x;
  x<<"# P2W Vader5 Native Reference v1; positive phase angles are right; target endpoints are instructed not observed\r\n";
  x<<"# fw_bcd="<<std::hex<<fw<<";receiver_fw_bcd="<<receiver<<std::dec<<";connection="<<connection<<";strict_checksum="<<(strict?1:0)<<";qpc_hz="<<frequency.QuadPart<<"\r\n";
  x<<"# qpc_ticks is elapsed host arrival time; no device sample clock; quality bitmask 1=bad checksum(modern only),2=zero tail,4=zero sixaxis; frame,begin,end,malformed,other\r\n";
  x<<"event,phase,qpc_ticks,host_us,len,quality,g17,g19,g21,a23,a25,a27,lt,rt,counter29,flags30,crc31,checksum_match,frozen_nonzero,gyro_unchanged,buttons\r\n";
  return Append(x.str())&&Flush();
 }
 bool Stamp(long long& ticks,long long& us){
  LARGE_INTEGER current{};if(!QueryPerformanceCounter(&current))return false;
  ticks=current.QuadPart-origin.QuadPart;if(ticks<0||ticks<lastTicks)return false;
  lastTicks=ticks;us=(long long)((long double)ticks*1000000.0L/frequency.QuadPart);return true;
 }
 bool Marker(const char* event,size_t phase,DWORD length=0){
  long long ticks=0,us=0;if(rows++>=MaxRows||!Stamp(ticks,us))return false;
  std::ostringstream x;x<<event<<','<<phase<<','<<ticks<<','<<us<<','<<length<<",,,,,,,,,,,,,,,,\r\n";
  return Append(x.str())&&Flush();
 }
 bool State(size_t phase,DWORD n,const Report&r,const Sample&s,unsigned quality,bool stale,bool gyroSame){
  long long ticks=0,us=0;if(rows++>=MaxRows||!Stamp(ticks,us))return false;
  std::ostringstream x;x<<"frame,"<<phase<<','<<ticks<<','<<us<<','<<n<<','<<quality;
  for(auto a:s.motion)x<<','<<a;
  x<<','<<s.lt<<','<<s.rt<<','<<(unsigned)r[30]<<','<<(unsigned)r[31]<<','<<(unsigned)r[32]<<','<<(Checksum(r)?1:0)<<','<<(stale?1:0)<<','<<(gyroSame?1:0)<<','<<s.buttons<<"\r\n";
  return Append(x.str());
 }
 bool Finish(const std::wstring& summary){
  if(!file||writeFailed)return false;
  int chars=WideCharToMultiByte(CP_UTF8,WC_ERR_INVALID_CHARS,summary.data(),(int)summary.size(),nullptr,0,nullptr,nullptr);
  if(chars<=0)return false;std::string utf8((size_t)chars,'\0');
  if(WideCharToMultiByte(CP_UTF8,WC_ERR_INVALID_CHARS,summary.data(),(int)summary.size(),utf8.data(),chars,nullptr,nullptr)!=chars)return false;
  return Append("# SUMMARY_BEGIN\r\n")&&Append(utf8)&&Append("\r\n# SUMMARY_END\r\n")&&Flush()&&FlushFileBuffers(file.value);
 }
 ~FrameJournal(){if(file)Flush();}
};
static bool Capture(HANDLE h,const Identity&id,size_t index,PhaseStats& stat,FreezeWatch& watch,StreamStats& all,bool strict,FrameJournal& journal,bool shared=false){
 // Continuous read: no potentially slow PnP re-enumeration between phases. The open exclusive handle cannot retarget; device change notifications cancel.
 if(Cancelled())return Fail(L"CancelledOrTargetChanged");const auto&p=phases[index];auto begin=GetTickCount64(),lastUi=begin-1000;
 if(!journal.Marker("begin",index))return Fail(L"FrameJournalStartFailed");
 while(GetTickCount64()-begin<p.ms){
  auto now=GetTickCount64();if(now-lastUi>=800||(index==13&&now-begin>=4000&&lastUi-begin<4000)){lastUi=now;auto left=p.ms-(std::min<ULONGLONG>)(p.ms,now-begin);Status(L"步骤 "+std::to_wstring(index+1)+L"/"+std::to_wstring(phases.size())+L" · "+std::to_wstring((left+999)/1000)+L"秒\r\n"+(index==13&&now-begin>=4000?L"现在按住A不松手，直到下一步。":p.hint));}
  if(Cancelled())return Fail(L"CancelledOrTargetChanged");
  Report r{};DWORD n{};auto io=Transfer(h,r,false,id.layout.input,20,n);now=GetTickCount64();stat.elapsed=now-begin;
  const bool gap=all.Gap(now);
  if(io==Io::Timeout){if(gap||(!all.last&&now-begin>=250))return Fail(L"ValidFrameGapOver250ms_NoReacquire");continue;}
  if(io!=Io::Complete)return Fail(L"StateReadError");
  auto kind=Classify(r,n);if(kind==Packet::Malformed){++all.malformed;if(!journal.Marker("malformed",index,n))return Fail(L"FrameJournalWriteFailed");if(gap)return Fail(L"ValidFrameGapOver250ms_NoReacquire");continue;}
  if(kind==Packet::Reply)return Fail(L"UnexpectedControlReplyDuringTest");
  if(shared&&kind==Packet::Other&&r[3]==0x11)return Fail(L"UnexpectedExternalStatusNoticeDuringSharedCapture");
  if(kind!=Packet::State){if(!journal.Marker("other",index,n))return Fail(L"FrameJournalWriteFailed");if(gap)return Fail(L"ValidFrameGapOver250ms_NoReacquire");continue;}
  if(!Checksum(r))++all.checksumBad;else if(r[32]==0&&!TailZero(r))++all.crcZeroMatched;if(TailZero(r))++all.tailZero;
  auto s=DecodeState(r);if(ZeroSix(s.motion))++all.zeroSix;
  auto quality=FrameQuality(r,strict);
  bool stale=false,gyroSame=false;
  if(!quality&&!gap){stale=watch.Add(s.motion,now);gyroSame=watch.gyroUnchanged;}
  // Preserve rejected frames, duplicate values and raw counter/status bytes;
  // invalid frames do not refresh valid-frame timing or motion statistics.
  if(!journal.State(index,n,r,s,quality,stale,gyroSame))return Fail(L"FrameJournalWriteFailed");
  if(gap)return Fail(L"ValidFrameGapOver250ms_NoReacquire");
  if(quality)continue;
  all.last=now;++all.valid;stat.Add(s,stale,gyroSame);
  if(index!=13){all.dropPending=false;all.wasHold=false;}
  if(index==0||index==14){if(s.rt>8)++all.phantomRt;}
  if(index==13){
   bool held=(s.buttons&0x10)!=0; // body[11] bit4 A
   all.CaptureButtonHold(held,now,now-begin);
  }
  if(stat.n>p.ms*20)return Fail(L"StateFlood");
 }
 stat.elapsed=GetTickCount64()-begin;
 if(all.Gap(GetTickCount64()))return Fail(L"ValidFrameGapOver250ms_NoReacquire");
 if(!journal.Marker("end",index))return Fail(L"FrameJournalEndFailed");
 return stat.n>=8||Fail(L"InsufficientValidFrames");
}
static void PhaseLine(std::wostringstream& log,const Phase& p,const PhaseStats& s){
    log<<p.name<<L"：帧="<<s.n<<L"；全零六轴="<<s.zeros<<L"；冻结非零="<<s.frozen<<L"；陀螺仪子向量长时不变="<<s.gyroUnchanged<<L"；重力候选范围="<<s.gravityNear;
    if(s.elapsed)log<<L"；主机收到帧/秒≈"<<(s.n*1000/s.elapsed);
    log<<L"\r\n  gyro原生字段跨度(17/19/21)="<<s.Span(0)<<L"/"<<s.Span(1)<<L"/"<<s.Span(2)<<L"；accel原生字段跨度(23/25/27)="<<s.Span(3)<<L"/"<<s.Span(4)<<L"/"<<s.Span(5)<<L"\r\n";
    if(s.n){log<<L"  六个原生字段 min/max/均值=";for(size_t i=0;i<6;++i){if(i)log<<L" | ";log<<s.lo[i]<<L"/"<<s.hi[i]<<L"/"<<s.sum[i]/s.n;}log<<L"\r\n";}
    log<<L"  gyro正向计数="<<s.positive[0]<<L"/"<<s.positive[1]<<L"/"<<s.positive[2]<<L"；负向="<<s.negative[0]<<L"/"<<s.negative[1]<<L"/"<<s.negative[2]<<L"\r\n";
    if(s.n)log<<L"  LT="<<s.lt.low<<L".."<<s.lt.high<<L"（不同中间值="<<s.lt.mid<<L"；按后松开="<<(s.lt.releaseAfterPress?L"是":L"否")<<L"）；RT="<<s.rt.low<<L".."<<s.rt.high<<L"（不同中间值="<<s.rt.mid<<L"；按后松开="<<(s.rt.releaseAfterPress?L"是":L"否")<<L"）；同时压="<<s.both<<L"；同时中间值="<<s.bothMid<<L"；按钮掩码="<<Hex(s.seenButtons,5)<<L"；按钮变化="<<s.buttonChanges<<L"\r\n";
}
struct CompletedReport {std::wstring summary; bool journalSaved{};};
static void ReportDone(std::wostringstream& log,bool saved=false){auto p=new CompletedReport{log.str(),saved};if(!PostMessageW(mainWindow,MSG_DONE,0,(LPARAM)p))delete p;}

static void Run(){
 lastError.clear();unsigned attempts=0,sent=0;StreamStats all{};std::wostringstream log;FrameJournal journal;SessionLease* lease=nullptr;
 log<<L"Pad2Wheel • 黑武士5 Pro 原生输入独立诊断 V5（内部候选）\r\n不修改持久配置、驱动、配对、固件或输出。先做三个不同只读查询，各一次；既有原生流不足时，可在许可已开启且无占用、第二次明确同意后单次申请临时原生会话，结束验证释放；不使用0x11或官方摇杆映射。\r\n报告包含型号、固件及候选六轴参考；若已获得原生流，逐帧CSV及摘要保存在同一个文本报告（仅六轴/扳机/按键/计数/状态/校验与主机接收时间，不含设备路径、MAC、序列号及控制回复原文）。\r\n";
 auto done=[&](const wchar_t* why){
  log<<L"\r\n有效帧="<<all.valid<<L"；异常头="<<all.malformed<<L"；校验不匹配="<<all.checksumBad<<L"；累加校验末字节0且匹配（真实线长无法确定）="<<all.crcZeroMatched<<L"；尾清零="<<all.tailZero<<L"；全零六轴="<<all.zeroSix<<L"；观察到的最长有效帧间隔ms="<<all.maxGap<<L"\r\n静置RT>8帧="<<all.phantomRt<<L"；长按A有效按住帧="<<all.holdSeen<<L"；按提示及时开始长按="<<all.holdStartedByDeadline<<L"；最长连续按住ms="<<all.holdLongest<<L"；观察到松开变化="<<all.suspectDrops<<L"；100ms内重新按下="<<all.holdRecovered<<L"（玩家实际动作未知，仅作为疑似误释放）\r\n";
  if(lease){auto originalError=lastError;lease->Close();lastError=originalError;}
  if(!journal.name.empty())log<<L"完整报告文件="<<journal.name<<L"；逐帧记录行="<<journal.rows<<L"\r\n";
  else log<<L"未生成逐帧区（未进入捕获阶段或无法创建文件）。\r\n";
  log<<why<<L"\r\n";if(!lastError.empty())log<<L"原因="<<lastError<<L"\r\n";
  log<<L"查询尝试="<<attempts<<L"/3；本结果不是游戏适配或正式支持证明。\r\n";
  bool complete=!journal.name.empty()&&journal.Finish(log.str());
  if(!journal.name.empty()&&!complete)log<<L"完整报告写入可能不完整；程序将另存摘要。不需重测。请把两个报告都发给开发者。\r\n";
  ReportDone(log,complete);
 };
 Handle lock(CreateMutexW(nullptr,FALSE,L"Global\\OpenBot.G7ProWheelM1.Control"));
 if(!lock){done(L"无法核实其他方向盘程序状态，未查询。");return;}
 auto got=WaitForSingleObject(lock.value,0);if(got!=WAIT_OBJECT_0&&got!=WAIT_ABANDONED){done(L"其他方向盘程序占用，未查询。");return;}
 struct Release{HANDLE h;~Release(){ReleaseMutex(h);}}release{lock.value};
 Identity id;Status(L"核实单一原装接收器及原生接口…");
 if(!Gate(id)){
  if(lastError==L"OfficialSpaceStationServiceActive"||lastError==L"OfficialSpaceStationStillRunning"){
   // One guided preflight correction only, before opening any input handle
   // or issuing commands. No automatic service/process changes.
   log<<L"初次检查：空间站或后台服务仍活动。尚未查询设备。\r\n";
   ResetEvent(decisionEvent);preflightApproved=false;
   PostMessageW(mainWindow,MSG_PREFLIGHT_APPROVE,0,0);
   HANDLE options[]={cancelEvent,decisionEvent};
   if(WaitForMultipleObjects(2,options,FALSE,INFINITE)!=WAIT_OBJECT_0+1||!preflightApproved.load()||Cancelled()){
    done(L"未继续后台预检；未读取或查询设备。");return;
   }
   if(!Gate(id)){done(L"再次预检仍未通过，未读取或查询设备；不再重试。");return;}
   log<<L"一次性后台预检已通过。\r\n";
  }else{done(L"设备门禁未通过，未查询。");return;}
 }
 DWORD serviceError{};auto service=SpaceStationServiceState(serviceError);
 log<<L"空间站后台服务状态="<<(service==ServiceGate::Absent?L"未安装":service==ServiceGate::Stopped?L"已停止":service==ServiceGate::Active?L"仍活动":L"无法确认")<<L"；状态查询错误码="<<serviceError<<L"\r\n";
 if(service==ServiceGate::Active){Fail(L"OfficialSpaceStationServiceActive");done(L"空间站后台服务仍在运行，未读取或查询设备。");return;}
 log<<L"VID:PID=37D7:2401；FFEE:0000接收器标志；FFA0:0001；无编号 HID；33/33；USB REV="<<Hex(id.layout.revision,4)<<L"；MI="<<(Includes(id.path,L"MI_01")?L"01":L"02")<<L"\r\n";
 // Passive before consent; no device write. Close the metadata-selected read-only handle before RW open.
 unsigned pre=0;bool passiveShared=false;{
  Handle h(CreateFileW(id.path.c_str(),GENERIC_READ,0,nullptr,OPEN_EXISTING,FILE_FLAG_OVERLAPPED,nullptr));
  if(!h){
   const DWORD error=GetLastError();log<<OpenFailure(L"PassiveExclusiveOpenFailed",error)<<L"\r\n";
   if(!CanTrySharedOpen(error)||Cancelled()||BusyPrograms()){if(lastError.empty())Fail(OpenFailure(L"PassiveExclusiveOpenFailed",error));done(L"被动观测无法完成，未查询。");return;}
   // Standard Windows HID read-only sharing, no writes, no elevated access.
   h.value=CreateFileW(id.path.c_str(),GENERIC_READ,FILE_SHARE_READ|FILE_SHARE_WRITE,nullptr,OPEN_EXISTING,FILE_FLAG_OVERLAPPED,nullptr);
   if(!h){const DWORD err=GetLastError();Fail(OpenFailure(L"PassiveSharedOpenFailed",err));done(L"共享只读打开也失败，未查询。");return;}
   passiveShared=true;
  }
  log<<L"被动打开方式="<<(passiveShared?L"共享只读":L"独占只读")<<L"\r\n";
  if(!Recheck(id,h.value)||!Observe(h.value,id,2000,pre)){done(L"被动观测无法完成，未查询。");return;}
 }
 log<<L"查询前2秒可见EF格式帧（未验证内容）="<<pre<<L"\r\n";
 PostMessageW(mainWindow,MSG_APPROVE,0,0);HANDLE choices[]={cancelEvent,decisionEvent};
 if(WaitForMultipleObjects(2,choices,FALSE,INFINITE)!=WAIT_OBJECT_0+1||!approved.load()||Cancelled()){done(L"未授权查询，已停止。");return;}
 bool activeShared=false;
 Handle h(CreateFileW(id.path.c_str(),GENERIC_READ|GENERIC_WRITE,0,nullptr,OPEN_EXISTING,FILE_FLAG_OVERLAPPED,nullptr));
 if(!h){
  const DWORD error=GetLastError();log<<OpenFailure(L"ActiveExclusiveOpenFailed",error)<<L"\r\n";
  if(!CanTrySharedOpen(error)||Cancelled()||!SharedControlPreflight()){if(lastError.empty())Fail(OpenFailure(L"ActiveExclusiveOpenFailed",error));done(L"厂商接口无法独占打开，未查询。");return;}
  // Opening is not permission to claim; only identity/status queries below
  // are allowed before exact legacy identity and explicit session consent.
  h.value=CreateFileW(id.path.c_str(),GENERIC_READ|GENERIC_WRITE,FILE_SHARE_READ|FILE_SHARE_WRITE,nullptr,OPEN_EXISTING,FILE_FLAG_OVERLAPPED,nullptr);
  if(!h){const DWORD err=GetLastError();Fail(OpenFailure(L"ActiveSharedOpenFailed",err));done(L"共享接口也无法打开，未查询。");return;}
  activeShared=true;
 }
 log<<L"查询打开方式="<<(activeShared?L"共享HID":L"独占HID")<<L"\r\n";
 if(!Recheck(id,h.value)){done(L"厂商接口发生变化，未查询。");return;}
 Status(L"正在查询一次性身份、协议和现有报告状态…");
 Report identity{},arch{},status{};
 // Read identity first: never query additional commands on a contrary type.
 if(!Query(h.value,id,ReadCmd::Identity,attempts,sent,identity,activeShared)||!Ack(identity,ReadCmd::Identity)){done(L"身份回应未核实，不继续查询。");return;}
 auto m=DecodeIdentity(identity);log<<L"DeviceType="<<m.type<<L"；FW="<<Hex(m.fw,4)<<L"；接收器FW字段="<<Hex(m.receiverFw,4)<<L"；连接类型原码="<<m.connection<<L"\r\n";
 if(!SharedLegacyIdentity(m.type,m.fw,m.connection,m.receiverFw)&&!(m.type==130&&m.fw==0x7228&&m.connection==1)){done(L"型号、固件或连接身份不符合候选条件。");return;}
 if(activeShared&&!SharedLegacyIdentity(m.type,m.fw,m.connection,m.receiverFw)){
  done(L"共享读取候选仅适用于已核对的旧协议机型和接收器版本；未进行后续查询或接管。");return;
 }
 if(m.fw==0x7228&&!ModernAckChecksum(identity,ReadCmd::Identity)){done(L"现代身份回复累加校验未核实；不继续查询，不改变请求格式。 ");return;}
 if(!Query(h.value,id,ReadCmd::Architecture,attempts,sent,arch,activeShared)){done(L"协议未确认，不推断旧架构。");return;}
 // Log only fixed command result bytes, no identifiers or raw payload.
 log<<L"07架构回应=33字节Win32有效帧；状态首两字节="<<Hex(arch[4],2)<<L"/"<<Hex(arch[5],2)<<L"；现代肯定标记="<<Ack(arch,ReadCmd::Architecture)<<L"\r\n";
 auto family=DecodeArchitecture(arch,m);if(family==Architecture::Unknown){done(L"协议架构、版本或连接类型不匹配，停止。");return;}
 bool strict=family==Architecture::Modern;if(strict&&!ModernAckChecksum(arch,ReadCmd::Architecture)){done(L"现代架构回复累加校验未核实，停止。");return;}log<<L"协议="<<(strict?L"GPA6/现代，检查8位累加校验":L"旧7.1.x，回复和数据累加校验仅观察")<<L"\r\n";
 if(strict)log<<L"07版本三元组="<<U16(arch[6],arch[7])<<L"/"<<U16(arch[8],arch[9])<<L"/"<<U16(arch[10],arch[11])<<L"\r\n";
 if(!Query(h.value,id,ReadCmd::Status,attempts,sent,status,activeShared)){done(L"现有报告状态无法确定，停止。");return;}
 if(strict&&!ModernAckChecksum(status,ReadCmd::Status)){done(L"现代状态回复累加校验未核实，停止。");return;}
 auto st=DecodeStatus(status,strict);
 if(!st.valid){done(L"状态格式未验证；不推断接管。");return;}
 if(strict)log<<L"现代状态claimed="<<st.occupied<<L"；第三方许可="<<st.permission<<L"；raw开关及owner名称不在此回复中。\r\n";
 else log<<L"旧协议普通控制报告="<<st.controller<<L"；raw="<<st.raw<<L"；第三方许可="<<st.permission<<L"；接管标记非空="<<st.occupied<<L"\r\n";
 if(st.occupied){done(L"已有接管者，停止，不争抢。");return;}
 unsigned post=0;if(!Observe(h.value,id,2000,post)){done(L"查询后被动观察异常。");return;}
 log<<L"查询后2秒可见EF格式帧="<<post<<L"\r\n";
 if(!journal.Open(m.fw,m.receiverFw,m.connection,strict)){done(L"无法创建完整报告，未开始动作或申请临时会话。");return;}
 SessionLease session(h.value,id,log,strict);session.shared=activeShared;lease=&session;
 if(!post||(!strict&&!st.raw)){
  if(!st.permission){done(L"既有原生流未确认且第三方许可未开启；未改任何配置。请把报告发给开发者，不需反复测试。");return;}
  ResetEvent(decisionEvent);sessionApproved=false;
  PostMessageW(mainWindow,MSG_SESSION_APPROVE,0,0);HANDLE decide[]={cancelEvent,decisionEvent};
  if(WaitForMultipleObjects(2,decide,FALSE,INFINITE)!=WAIT_OBJECT_0+1||!sessionApproved.load()||Cancelled()){
   done(L"未同意临时原生会话；未发送接管请求。");return;
  }
  if(!session.Claim()){done(L"临时原生会话未确认，停止；未重复申请。");return;}
  unsigned acquired=0;if(!Observe(h.value,id,1000,acquired)||!acquired){done(L"临时会话后仍没有现成EF数据，停止并尝试验证释放。");return;}
  log<<L"临时会话后的可见EF帧="<<acquired<<L"\r\n";
 }
 std::array<PhaseStats,phases.size()> stats{};FreezeWatch watch{};
 all.last=GetTickCount64();
 for(size_t i=0;i<phases.size();++i){
  if(activeShared&&!SharedControlPreflight()){done(L"外部程序或官方后台状态发生变化，停止，不争抢。");return;}
  if(session.NeedRenew(phases[i].ms)){
   Status(L"请保持当前位置不动，正在维持本次临时原生连接…");
   if(!journal.Marker("renew_begin",i)||!session.Renew()||!journal.Marker("renew_end",i)){done(L"临时原生会话续期未确认，已保留本轮数据。");return;}
   // Explicit control pause at a phase boundary only; never integrate across it.
   all.last=GetTickCount64();watch=FreezeWatch{};
  }
  bool ok=Capture(h.value,id,i,stats[i],watch,all,strict,journal,activeShared);PhaseLine(log,phases[i],stats[i]);if(!ok){done(L"已保留已有阶段的汇总及逐帧数据；连接、时间或数据证据不完整，停止。");return;}}
 auto changed=ChangingFields({&stats[1],&stats[3],&stats[5],&stats[7],&stats[9]});
 bool gravity=stats[0].n&&stats[0].gravityNear>=stats[0].n*4/5&&stats[14].gravityNear>=stats[14].n*4/5;
 bool motion=gravity&&DirectionEvidence(stats[1],stats[3])&&DirectionEvidence(stats[5],stats[7])&&PoseEvidence(stats[9])&&changed[0]==3&&changed[1]==3&&!watch.frozen;
 bool lt=stats[10].lt.Analog()&&stats[10].rt.high<=8,rt=stats[11].rt.Analog()&&stats[11].lt.high<=8;
 bool both=stats[12].bothMid>=3&&stats[12].lt.last<=8&&stats[12].rt.last<=8;
 bool keys=(stats[13].seenButtons&0x90)==0x90&&stats[13].buttonChanges>=4&&all.holdStartedByDeadline&&all.holdLongest>=6500&&stats[13].n&&all.holdSeen>=stats[13].n/2;
 bool late=stats[15].lt.high>8&&stats[15].rt.high>8&&(stats[15].Span(0)>20||stats[15].Span(1)>20||stats[15].Span(2)>20);
 bool clean=all.tailZero==0&&all.zeroSix==0&&all.malformed==0&&(!strict||all.checksumBad==0)&&all.suspectDrops==0&&all.holdRecovered==0&&all.phantomRt==0;
 log<<L"静止重力="<<gravity<<L"；左右/姿态/六字段变化="<<motion<<L"；LT独立="<<lt<<L"；RT独立="<<rt<<L"；双扳机="<<both<<L"；按键="<<keys<<L"；后段复测="<<late<<L"；异常未见="<<clean<<L"\r\n";
 log<<L"现代Win32固定33字节只能检查完整填充缓冲区的8位累加校验，不能证明线上真实31/32长度。旧版本不把累加校验缺失当错误。主机时间不是硬件延迟；原始六轴符号/量纲待确认；模拟中间值不是全物理线性验证。\r\n";
 done(motion&&lt&&rt&&both&&keys&&late&&clean?L"已采集候选原生数据及90/450动作参考；角度、圈数和游戏仍未核实，请发送报告。":L"本轮有异常或部分证据不足，交开发者核查。");
}

// Simulated transport exercises the *same* claim/renew/cleanup methods used
// by the Windows candidate, including exact packets and both status layouts.
// This is not a real-device 0x1C ACK or ownership validation.
struct FakeLease {
 bool modern{},permission{true},occupied{},loseClaimAck{},rejectClaim{},loseReleaseAck{},corruptClaimAck{},dropStatus{},stickyRawOnRelease{};
 OwnerName owner{};unsigned claims{},releases{},status{},badRequests{};
 static void SetChecksum(Report&r){unsigned sum=0;for(size_t i=3;i<32;++i)sum+=r[i];r[32]=(unsigned char)(sum&255);}
 static bool Exchange(void*context,const Report& request,unsigned expected,Report&reply,bool){
  auto& d=*static_cast<FakeLease*>(context);reply=Request(ReadCmd::Status);reply[4]=1;reply[5]=0;
  if(expected==0x10){
   ++d.status;if(request!=Request(ReadCmd::Status)){++d.badRequests;return false;}
   if(d.dropStatus)return false;reply[6]=d.modern?d.occupied:!d.occupied;reply[7]=!d.modern&&(d.occupied||(d.stickyRawOnRelease&&d.releases));reply[10]=d.permission;
   if(!d.modern&&d.occupied)std::copy(d.owner.begin(),d.owner.end(),reply.begin()+11);
   SetChecksum(reply);return true;
  }
  if(expected!=0x1C){++d.badRequests;return false;}
  OwnerName requested{};std::copy(request.begin()+6,request.begin()+26,requested.begin());
  if(request!=LeasePacket(requested,request[5]!=0)||request[5]>1||requested[0]==0){++d.badRequests;return false;}
  bool okay=false;
  if(request[5]){
   ++d.claims;okay=!d.rejectClaim&&d.permission&&(!d.occupied||d.owner==requested);
   if(okay){d.owner=requested;d.occupied=true;}
  }else{
   ++d.releases;okay=!d.occupied||d.owner==requested;if(okay){d.owner={};d.occupied=false;}
  }
  reply={};reply[1]=0x5A;reply[2]=0xA5;reply[3]=0x1C;reply[4]=1;reply[6]=okay?1:0;SetChecksum(reply);
  if((request[5]&&d.loseClaimAck)||(!request[5]&&d.loseReleaseAck))return false;
  if(request[5]&&d.corruptClaimAck)reply[32]^=1;
  return true;
 }
};
static bool LeaseSelfTest(){
 Identity id{};std::wostringstream log;sessionApproved=true;targetChanged=false;
 for(bool modern:{false,true}){
  FakeLease a{};a.modern=modern;
  {SessionLease l(INVALID_HANDLE_VALUE,id,log,modern,FakeLease::Exchange,&a);
   if(!l.Claim()||!a.occupied||!l.policy.owned||a.claims!=1||!l.Renew()||a.claims!=2)return false;
   l.Close();l.Close();if(!l.policy.released||a.occupied||a.releases!=1||a.badRequests||l.commands!=3)return false;}
  FakeLease noPermission{};noPermission.modern=modern;noPermission.permission=false;
  {SessionLease l(INVALID_HANDLE_VALUE,id,log,modern,FakeLease::Exchange,&noPermission);if(l.Claim()||noPermission.claims!=0)return false;l.Close();if(noPermission.releases)return false;}
  FakeLease busy{};busy.modern=modern;busy.occupied=true;busy.owner[0]='X';
  {SessionLease l(INVALID_HANDLE_VALUE,id,log,modern,FakeLease::Exchange,&busy);if(l.Claim()||busy.claims!=0)return false;l.Close();if(busy.releases||!busy.occupied)return false;}
  FakeLease rejected{};rejected.modern=modern;rejected.rejectClaim=true;
  {SessionLease l(INVALID_HANDLE_VALUE,id,log,modern,FakeLease::Exchange,&rejected);if(l.Claim()||rejected.claims!=1||rejected.occupied)return false;l.Close();if(rejected.releases||!l.clearStatus)return false;}
  FakeLease missing{};missing.modern=modern;missing.loseClaimAck=true;
  {SessionLease l(INVALID_HANDLE_VALUE,id,log,modern,FakeLease::Exchange,&missing);if(l.Claim()||missing.claims!=1||!missing.occupied)return false;l.Close();
   // Legacy exact own owner allows release even with failed ACK; modern
   // claimed bit without ACK cannot prove owner, so never guess release.
   if(modern?(missing.releases!=0||!missing.occupied):(missing.releases!=1||missing.occupied))return false;}
  FakeLease renewLost{};renewLost.modern=modern;
  {SessionLease l(INVALID_HANDLE_VALUE,id,log,modern,FakeLease::Exchange,&renewLost);if(!l.Claim())return false;renewLost.loseClaimAck=true;if(l.Renew()||renewLost.claims!=2)return false;l.Close();
   if(modern?(renewLost.releases||!renewLost.occupied):(renewLost.releases!=1||renewLost.occupied))return false;}
  if(!modern){
   FakeLease sticky{};sticky.stickyRawOnRelease=true;
   {SessionLease l(INVALID_HANDLE_VALUE,id,log,false,FakeLease::Exchange,&sticky);if(!l.Claim())return false;l.Close();
    if(sticky.releases!=1||sticky.occupied||!l.clearStatus||l.controlStateRestored||l.policy.released)return false;}
  }
  FakeLease releaseLost{};releaseLost.modern=modern;releaseLost.loseReleaseAck=true;
  {SessionLease l(INVALID_HANDLE_VALUE,id,log,modern,FakeLease::Exchange,&releaseLost);if(!l.Claim())return false;l.Close();if(releaseLost.releases!=1||releaseLost.occupied||!l.clearStatus||l.policy.released)return false;}
  FakeLease noConsent{};noConsent.modern=modern;sessionApproved=false;
  {SessionLease l(INVALID_HANDLE_VALUE,id,log,modern,FakeLease::Exchange,&noConsent);if(l.Claim()||noConsent.claims||noConsent.status)return false;l.Close();}
  sessionApproved=true;
  FakeLease removed{};removed.modern=modern;
  {SessionLease l(INVALID_HANDLE_VALUE,id,log,modern,FakeLease::Exchange,&removed);if(!l.Claim())return false;targetChanged=true;l.Close();targetChanged=false;if(removed.releases||l.policy.released)return false;}
  FakeLease maxRenew{};maxRenew.modern=modern;
  {SessionLease l(INVALID_HANDLE_VALUE,id,log,modern,FakeLease::Exchange,&maxRenew);if(!l.Claim())return false;for(int i=0;i<5;++i)if(!l.Renew())return false;
   if(l.Renew()||maxRenew.claims!=6)return false;l.Close();if(maxRenew.releases!=1||maxRenew.occupied)return false;}
 }
 FakeLease bad{};bad.modern=true;bad.corruptClaimAck=true;
 {SessionLease l(INVALID_HANDLE_VALUE,id,log,true,FakeLease::Exchange,&bad);if(l.Claim()||bad.claims!=1||!bad.occupied)return false;l.Close();if(bad.releases||l.policy.owned)return false;}
 FakeLease switched{};switched.modern=false;
 {SessionLease l(INVALID_HANDLE_VALUE,id,log,false,FakeLease::Exchange,&switched);if(!l.Claim())return false;switched.owner={};switched.owner[0]='X';if(l.Renew())return false;l.Close();if(switched.releases||!switched.occupied)return false;}
 sessionApproved=false;targetChanged=false;return true;
}
static int SelfTest(){
 unsigned k=0;for(auto cmd:{ReadCmd::Identity,ReadCmd::Architecture,ReadCmd::Status}){auto r=Request(cmd);++k;if(!Allowed(cmd)||r[0]||r[1]!=0x5A||r[2]!=0xA5||r[3]!=(unsigned char)cmd||r[4]!=2||std::any_of(r.begin()+5,r.end(),[](unsigned n){return n!=0;}))return 1;}
 if(k!=3||Allowed((ReadCmd)0x11)||Allowed((ReadCmd)0x1C)||CommandBit(ReadCmd::Identity)!=1||CommandBit(ReadCmd::Architecture)!=2||CommandBit(ReadCmd::Status)!=4||CommandBit((ReadCmd)0x11)!=0)return 2;
 Report r{};r[1]=0x5A;r[2]=0xA5;r[3]=0xEF; r[16]=55;r[17]=180;r[18]=0xFE;r[19]=0xFF;r[20]=0x23;r[21]=1;r[22]=0;r[23]=0x80;r[28]=0;r[29]=0x10;unsigned sum=0;for(size_t i=3;i<=31;++i)sum+=r[i];r[32]=sum&255;
 if(Classify(r,33)!=Packet::State||Classify(r,32)!=Packet::Malformed||!Checksum(r)||!ValidFrame(r,true))return 3;
 auto sample=DecodeState(r);if(sample.lt!=55||sample.rt!=180||sample.motion!=Six{-2,291,-32768,0,0,4096})return 4;
 r[32]^=1;if(ValidFrame(r,true)||!ValidFrame(r,false))return 5;
 Report z{};z[1]=0x5A;z[2]=0xA5;z[3]=0xEF;z[4]=0x11; // checksum collision with a zero tail
 if(!Checksum(z)||!TailZero(z)||ValidFrame(z,false)||ValidFrame(z,true))return 6;
 Report arch=Request(ReadCmd::Architecture);arch[4]=1;arch[6]=22;arch[8]=110;arch[10]=10;
 if(DecodeArchitecture(arch,{130,0x7228,1,0})!=Architecture::Modern||DecodeArchitecture(arch,{130,0x7228,0,0})!=Architecture::Unknown||DecodeArchitecture(arch,{130,0x7230,1,0})!=Architecture::Unknown)return 7;
 arch[4]=0;if(DecodeArchitecture(arch,{130,0x7154,2,0x0467})!=Architecture::Legacy||DecodeArchitecture(arch,{130,0x7140,2,0x0467})!=Architecture::Unknown||DecodeArchitecture(arch,{130,0x71FA,2,0x0467})!=Architecture::Unknown||DecodeArchitecture(arch,{131,0x7154,2,0x0467})!=Architecture::Unknown)return 8;
 // Exhaustive result-byte classification, exact legacy receiver identity.
 // Values are synthetic, not a reconstruction of the V4 unlogged reply.
 const IdentityInfo exact{130,0x7154,2,0x0467};
 Report reply=Request(ReadCmd::Architecture);
 for(unsigned a=0;a<256;++a)for(unsigned b=0;b<256;++b){
  reply[4]=(unsigned char)a;reply[5]=(unsigned char)b;
  if(DecodeArchitecture(reply,exact)!=((a==1&&b==0)?Architecture::Unknown:Architecture::Legacy))return 48;
 }
 reply[4]=1;reply[5]=0;reply[6]=22;reply[8]=110;reply[10]=10;
 if(DecodeArchitecture(reply,exact)!=Architecture::Unknown)return 49;
 reply[4]=2;
 if(DecodeArchitecture(reply,{130,0x7154,1,0x0467})!=Architecture::Unknown||
    DecodeArchitecture(reply,{130,0x7154,2,0x0468})!=Architecture::Unknown||
    DecodeArchitecture(reply,{130,0x7228,1,0x0485})!=Architecture::Unknown)return 50;
 auto corrupt=reply;corrupt[0]=1;
 if(DecodeArchitecture(corrupt,exact)!=Architecture::Unknown)return 51;
 corrupt=reply;corrupt[2]=0;
 if(DecodeArchitecture(corrupt,exact)!=Architecture::Unknown)return 52;
 corrupt=reply;corrupt[3]=1;
 if(DecodeArchitecture(corrupt,exact)!=Architecture::Unknown)return 53;
 Report id=Request(ReadCmd::Identity);id[4]=1;id[6]=130;id[7]=1;id[16]=0x72;id[17]=0x28;id[18]=4;id[19]=0x85;
 auto m=DecodeIdentity(id);if(!Ack(id,ReadCmd::Identity)||m.type!=130||m.fw!=0x7228||m.connection!=1||m.receiverFw!=0x0485)return 9;
 Report st=Request(ReadCmd::Status);st[4]=1;st[6]=1;st[7]=1;st[10]=1;auto v=DecodeStatus(st);if(!v.valid||!v.raw||!v.controller||!v.permission||v.occupied)return 10;
 st[11]=0x58;if(!DecodeStatus(st).occupied)return 11;st[7]=2;if(DecodeStatus(st).valid)return 12;
 auto invalidStatus=Request(ReadCmd::Status);invalidStatus[4]=1;invalidStatus[10]=1;invalidStatus[1]=0;
 if(DecodeStatus(invalidStatus).valid)return 54;
 invalidStatus[1]=0x5A;invalidStatus[5]=1;
 if(DecodeStatus(invalidStatus).valid)return 55;
 if(!LayoutAllowed({33,33,0},0xFFA0,1,0)||LayoutAllowed({32,33,0},0xFFA0,1,0)||LayoutAllowed({33,64,0},0xFFA0,1,0)||LayoutAllowed({33,33,0},0xFFEE,1,0)||LayoutAllowed({33,33,0},0xFFA0,1,1))return 13;
 if(!PathMatches(LR"(\\?\HID#VID_37D7&PID_2401&MI_01#ONE#{G})",L"MI_01")||!PathMatches(LR"(\\?\HID#VID_37D7&PID_2401&MI_02#ONE#{G})",L"MI_02")||PathMatches(LR"(\\?\HID#VID_37D7&PID_6001&MI_01#ONE#{G})",L"MI_01"))return 14;
 const std::wstring root=LR"(USB\VID_37D7&PID_2401\R)",hub=LR"(USB\ROOT_HUB30\X)",mi0=LR"(USB\VID_37D7&PID_2401&MI_00\M0)",mi3=LR"(USB\VID_37D7&PID_2401&MI_03\M3)";
 std::wstring actual;std::vector<NodeEvidence> ns={{root,RootFromChain({root,hub})},{mi0,RootFromChain({mi0,root,hub})},{mi3,RootFromChain({mi3,root,hub})}};
 if(!CheckTopology(ns,actual)||actual!=root)return 15;ns.push_back({LR"(USB\VID_37D7&PID_2401\SECOND)",LR"(USB\VID_37D7&PID_2401\SECOND)"});if(CheckTopology(ns,actual))return 16;
 TriggerStats trig;for(unsigned n:{0u,32u,90u,140u,230u,255u,0u})trig.Add(n);if(!trig.Analog())return 17;
 TriggerStats digital;for(unsigned n:{0u,255u,0u})digital.Add(n);if(digital.Analog())return 18;
 PhaseStats stat;Sample s0{},s1{};s0.motion={0,0,0,0,0,4096};s1.motion={0,0,0,0,0,0};stat.Add(s0,false);stat.Add(s1,false);if(stat.gravityNear!=1||stat.zeros!=1)return 19;
 StreamStats stream;stream.last=60000;if(stream.Gap(60250)||!stream.Gap(60251)||!stream.Gap(61000)||stream.maxGap!=1000)return 20;
 FreezeWatch fw;Six zero{0,0,0,0,0,4096};if(fw.Add(zero,100)||fw.Add(zero,1000))return 21;
 DWORD duration=0;for(auto&p:phases)duration+=p.ms;if(duration<90000||duration>120000||phases.size()!=16)return 22;
 StreamStats held;held.Hold(true,100);held.Hold(false,120);held.Hold(false,121);held.Hold(true,130);held.Hold(false,150);held.Hold(true,280);if(held.suspectDrops!=2||held.holdRecovered!=1||held.holdSeen!=3||held.holdLongest!=0)return 23;held.Hold(true,10280);if(held.holdLongest!=10000)return 24;
 StreamStats staged;staged.CaptureButtonHold(true,500,500);staged.CaptureButtonHold(false,700,700);
 staged.CaptureButtonHold(true,4200,4200);staged.CaptureButtonHold(true,10900,10900);
 if(staged.holdSeen!=2||staged.suspectDrops||!staged.holdStartedByDeadline||staged.holdLongest!=6700)return 56;
 staged.CaptureButtonHold(false,10920,10920);staged.CaptureButtonHold(true,10950,10950);
 if(staged.suspectDrops!=1||staged.holdRecovered!=1)return 57;
 StreamStats lateHold;lateHold.CaptureButtonHold(true,5600,5600);
 if(!lateHold.holdStarted||lateHold.holdStartedByDeadline)return 58;
 
 Report ack=Request(ReadCmd::Architecture);ack[4]=1;ack[6]=22;ack[8]=110;ack[10]=10;
 unsigned ck=0;for(size_t i=3;i<12;++i)ck+=ack[i];ack[12]=(ck&255);
 if(!ModernAckChecksum(ack,ReadCmd::Architecture))return 25;
 ack[12]=0;ack[32]=(ck&255);if(!ModernAckChecksum(ack,ReadCmd::Architecture))return 26;
 ack[20]=1;if(ModernAckChecksum(ack,ReadCmd::Architecture))return 27;
 id[31]=0;id[32]=0;ck=0;for(size_t i=3;i<31;++i)ck+=id[i];id[31]=ck&255;if(!ModernAckChecksum(id,ReadCmd::Identity))return 28;
 id[31]^=1;if(ModernAckChecksum(id,ReadCmd::Identity))return 29;
 if(FrameQuality(r,true)!=BadChecksum||FrameQuality(r,false)!=0)return 30;
 if((FrameQuality(z,true)&(ZeroTail|ZeroMotion))!=(ZeroTail|ZeroMotion))return 31;
 Report modern=Request(ReadCmd::Status);modern[4]=1;modern[10]=1;
 auto modernStatus=DecodeStatus(modern,true);
 if(!modernStatus.valid||!modernStatus.permission||modernStatus.raw||modernStatus.occupied)return 32;
 modern[6]=1;if(!DecodeStatus(modern,true).occupied)return 33;
 modern[7]=1;if(DecodeStatus(modern,true).valid)return 34;
 FrameJournal journal;if(!QueryPerformanceFrequency(&journal.frequency)||journal.frequency.QuadPart<=0||!QueryPerformanceCounter(&journal.origin))return 35;
 long long tickA=0,usA=0,tickB=0,usB=0;
 if(!journal.Stamp(tickA,usA)||!journal.Stamp(tickB,usB)||tickB<tickA||usB<usA)return 36;
 // Public 7.1.4.0 measured examples from TJLawInOrbit/tux-invader;
 // decoder regressions only, never loosen actual 7.1.5.4/7.2.2.8 firmware gate.
 struct Fixture {Report report;Six axes;unsigned lt,rt,counter,flags;bool checksum;};
 const Fixture examples[]={
  {Report{0,0x5a,0xa5,0xef,0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x10,0x00,0x00,0xff,0x00,0x84,0x00,0xfa,0xff,0x16,0x00,0x1b,0xff,0x4d,0x02,0x3f,0x10,0x00,0x00,0x49},Six{132,-6,22,-229,589,4159},255,0,0,0,true},
  {Report{0,0x5a,0xa5,0xef,0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x20,0x00,0x00,0x00,0xff,0xae,0xff,0x7b,0xff,0xd5,0xff,0x50,0xff,0x69,0x02,0xbb,0x0f,0x00,0x00,0x8d},Six{-82,-133,-43,-176,617,4027},0,255,0,0,true},
  {Report{0,0x5a,0xa5,0xef,0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x05,0x00,0x01,0x00,0xfd,0xff,0x48,0x00,0x13,0x00,0x18,0x10,0x00,0x00,0x74},Six{5,1,-3,72,19,4120},0,0,0,0,true},
  {Report{0,0x5a,0xa5,0xef,0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00,0xfe,0xff,0xff,0xff,0xfb,0xff,0xff,0xff,0x00,0x10,0x00,0x00,0xf2},Six{0,-2,-1,-5,-1,4096},0,0,0,0,true},
  {Report{0,0x5a,0xa5,0xef,0xc4,0xff,0x00,0x00,0x10,0x00,0x1c,0x00,0x00,0x10,0x00,0x00,0xff,0x00,0x5e,0x00,0xf1,0xff,0x5b,0x00,0xf9,0xff,0x1e,0x06,0x13,0x0f,0x73,0x00,0x00},Six{94,-15,91,-7,1566,3859},255,0,115,0,false},
  {Report{0,0x5a,0xa5,0xef,0xc4,0xff,0x00,0x00,0x10,0x00,0x1c,0x00,0x00,0x20,0x00,0x00,0x00,0xff,0x4e,0x00,0xf9,0xff,0xf3,0xff,0xec,0xff,0x6f,0x07,0x86,0x0f,0x89,0x00,0x00},Six{78,-7,-13,-20,1903,3974},0,255,137,0,false},
  {Report{0,0x5a,0xa5,0xef,0x2c,0x00,0x3c,0x00,0x10,0x00,0xf4,0xff,0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00,0xff,0xff,0x02,0x00,0xfd,0xff,0x0c,0x10,0xc3,0x00,0x00},Six{0,0,-1,2,-3,4108},0,0,195,0,false},
  {Report{0,0x5a,0xa5,0xef,0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x01,0x00,0x02,0x00,0xff,0xff,0x04,0x00,0x03,0x00,0x0d,0x10,0xe6,0x00,0x00},Six{1,2,-1,4,3,4109},0,0,230,0,false}
 };
 for(const auto& f:examples){
  auto d=DecodeState(f.report);if(Classify(f.report,33)!=Packet::State||d.motion!=f.axes||d.lt!=f.lt||d.rt!=f.rt||f.report[30]!=f.counter||f.report[31]!=f.flags||Checksum(f.report)!=f.checksum||FrameQuality(f.report,false)!=0||ValidFrame(f.report,true)!=f.checksum)return 37;
 }
 // Real Windows file path and encoding: write a tiny synthetic report in the
 // EXE directory and delete only this uniquely created test artifact.
 {
  FrameJournal output;if(!output.Open(0x7228,0x0485,1,true))return 38;
  auto sampleReport=examples[0].report;
  bool ok=output.Marker("begin",0)&&output.State(0,33,sampleReport,DecodeState(sampleReport),0,false,false)&&output.Marker("end",0)&&output.Finish(L"自检摘要");
  wchar_t path[32768]{};DWORD pathN=GetModuleFileNameW(nullptr,path,(DWORD)std::size(path));
  if(!pathN||pathN>=std::size(path))return 39;std::wstring full(path,pathN);auto slash=full.find_last_of(L'\\');if(slash==std::wstring::npos)return 39;full.resize(slash+1);full+=output.name;
  CloseHandle(output.file.value);output.file.value=INVALID_HANDLE_VALUE;
  char bytes[4096]{};DWORD read=0;{
   Handle readback(CreateFileW(full.c_str(),GENERIC_READ,FILE_SHARE_READ,nullptr,OPEN_EXISTING,0,nullptr));
   ok=ok&&readback&&ReadFile(readback.value,bytes,sizeof(bytes),&read,nullptr)&&read>0;
  }
  std::string stored(bytes,read);
  ok=ok&&stored.find("frame,0,")!=std::string::npos&&stored.find(",132,-6,22,-229,589,4159,255,0,0,0,73,1,0,0,")!=std::string::npos&&stored.find("# SUMMARY_BEGIN")!=std::string::npos&&stored.find("# SUMMARY_END")!=std::string::npos;
  bool removed=DeleteFileW(full.c_str())!=FALSE;if(!ok||!removed)return 40;
 }
 if(!LeaseSelfTest())return 41;
 if(ClassifyService(false,0,ERROR_SERVICE_DOES_NOT_EXIST)!=ServiceGate::Absent||
    ClassifyService(true,SERVICE_STOPPED,0)!=ServiceGate::Stopped||
    ClassifyService(true,SERVICE_RUNNING,0)!=ServiceGate::Active||
    ClassifyService(true,SERVICE_START_PENDING,0)!=ServiceGate::Active||
    ClassifyService(true,SERVICE_STOP_PENDING,0)!=ServiceGate::Active||
    ClassifyService(true,SERVICE_PAUSED,0)!=ServiceGate::Active||
    ClassifyService(true,0,0)!=ServiceGate::Unknown||
    ClassifyService(false,0,ERROR_ACCESS_DENIED)!=ServiceGate::Unknown)return 42;
 if(!KnownOfficialProcess(Up(L"SpaceStationService.exe"))||KnownOfficialProcess(Up(L"notSpaceStationService.exe")))return 43;
 if(!Includes(OpenFailure(L"PassiveExclusiveOpenFailed",ERROR_SHARING_VIOLATION),L"code=32")||
    !Includes(OpenFailure(L"ActiveExclusiveOpenFailed",ERROR_ACCESS_DENIED),L"code=5"))return 44;
 if(!CanTrySharedOpen(ERROR_SHARING_VIOLATION)||!CanTrySharedOpen(ERROR_ACCESS_DENIED)||
    CanTrySharedOpen(ERROR_DEVICE_NOT_CONNECTED)||CanTrySharedOpen(ERROR_FILE_NOT_FOUND)||CanTrySharedOpen(ERROR_SUCCESS))return 45;
 if(!SharedLegacyIdentity(130,0x7154,2,0x0467)||SharedLegacyIdentity(130,0x7228,1,0x0485)||
    SharedLegacyIdentity(130,0x7154,1,0x0467)||SharedLegacyIdentity(130,0x7154,2,0x0468)||
    SharedLegacyIdentity(131,0x7154,2,0x0467))return 46;
 // Vendor identity layout checked against independently captured Windows
 // 7.1.5.4/0.4.6.7 receiver response; unrelated bytes omitted.
 Report legacy{};legacy[1]=0x5A;legacy[2]=0xA5;legacy[3]=1;legacy[4]=1;legacy[6]=130;legacy[7]=2;
 legacy[16]=0x71;legacy[17]=0x54;legacy[18]=0x04;legacy[19]=0x67;
 auto ident=DecodeIdentity(legacy);
 if(!Ack(legacy,ReadCmd::Identity)||!SharedLegacyIdentity(ident.type,ident.fw,ident.connection,ident.receiverFw))return 47;
 lastError.clear();return 0;
}
static int NativeNoDevice(){Handle event(CreateEventW(nullptr,TRUE,FALSE,nullptr));if(!event)return 1;cancelEvent=event.value;HidD_GetHidGuid(&hidGuid);Identity candidate;bool ready=Gate(candidate);return !ready&&lastError==L"NoVaderReceiver37D7_2401"?0:2;}
static HFONT font{},headerFont{};static HBRUSH backdrop{},fieldBrush{};static int dpi=96;
static int D(int x){return MulDiv(x,dpi,96);}
static HWND Ctrl(const wchar_t* cls,const wchar_t* text,DWORD style,int x,int y,int w,int h,int id=0,DWORD ex=0,HFONT use=nullptr){HWND child=CreateWindowExW(ex,cls,text,WS_CHILD|WS_VISIBLE|style,D(x),D(y),D(w),D(h),mainWindow,(HMENU)(INT_PTR)id,GetModuleHandleW(nullptr),nullptr);if(child)SendMessageW(child,WM_SETFONT,(WPARAM)(use?use:font),TRUE);return child;}
static void SetWorking(bool working){EnableWindow(startButton,!working&&!queryAttempted.load());EnableWindow(cancelButton,working);EnableWindow(copyButton,!working&&!finalReport.empty());EnableWindow(saveButton,!working&&!finalReport.empty());}
static bool SaveAuto(){
 wchar_t path[32768]{};DWORD n=GetModuleFileNameW(nullptr,path,(DWORD)std::size(path));if(n==0||n>=std::size(path))return false;std::wstring base(path,n);auto p=base.find_last_of(L"\\");if(p==std::wstring::npos)return false;base.resize(p+1);
 SYSTEMTIME t{};GetLocalTime(&t);wchar_t stamp[80]{};swprintf_s(stamp,L"Vader5-Report-%04u%02u%02u-%02u%02u%02u-%03u.txt",t.wYear,t.wMonth,t.wDay,t.wHour,t.wMinute,t.wSecond,t.wMilliseconds);
 Handle f(CreateFileW((base+stamp).c_str(),GENERIC_WRITE,0,nullptr,CREATE_NEW,FILE_ATTRIBUTE_NORMAL,nullptr));if(!f)return false;
 DWORD wrote{};const unsigned short bom=0xFEFF;DWORD bytes=(DWORD)(finalReport.size()*sizeof(wchar_t));return WriteFile(f.value,&bom,2,&wrote,nullptr)&&wrote==2&&WriteFile(f.value,finalReport.data(),bytes,&wrote,nullptr)&&wrote==bytes;
}
static void Save(){wchar_t name[MAX_PATH]=L"Vader5-原生六轴诊断.txt";OPENFILENAMEW o{};o.lStructSize=sizeof(o);o.hwndOwner=mainWindow;o.lpstrFile=name;o.nMaxFile=MAX_PATH;o.lpstrFilter=L"文本文件\0*.txt\0\0";o.Flags=OFN_OVERWRITEPROMPT|OFN_PATHMUSTEXIST;if(!GetSaveFileNameW(&o))return;Handle f(CreateFileW(name,GENERIC_WRITE,0,nullptr,CREATE_ALWAYS,FILE_ATTRIBUTE_NORMAL,nullptr));if(!f){MessageBoxW(mainWindow,L"未保存，可直接复制报告。",Title,MB_OK|MB_ICONWARNING);return;}DWORD n{};const unsigned short bom=0xFEFF;bool ok=WriteFile(f.value,&bom,2,&n,nullptr)&&n==2;DWORD bytes=(DWORD)(finalReport.size()*sizeof(wchar_t));ok=ok&&WriteFile(f.value,finalReport.data(),bytes,&n,nullptr)&&n==bytes;MessageBoxW(mainWindow,ok?L"报告已保存，可手动发给开发者。":L"保存失败，请复制报告。",Title,MB_OK|MB_ICONINFORMATION);}
static void Copy(){if(!OpenClipboard(mainWindow))return;HGLOBAL h=GlobalAlloc(GMEM_MOVEABLE,(finalReport.size()+1)*sizeof(wchar_t));if(h){void* p=GlobalLock(h);if(p){memcpy(p,finalReport.c_str(),(finalReport.size()+1)*sizeof(wchar_t));GlobalUnlock(h);EmptyClipboard();if(!SetClipboardData(CF_UNICODETEXT,h))GlobalFree(h);}else GlobalFree(h);}CloseClipboard();}
static LRESULT CALLBACK Wnd(HWND hwnd,UINT msg,WPARAM w,LPARAM l){
    switch(msg){
    case WM_CREATE:{mainWindow=hwnd;dpi=(int)GetDpiForWindow(hwnd);if(dpi<=0)dpi=96;
        font=CreateFontW(-D(17),0,0,0,FW_NORMAL,FALSE,FALSE,FALSE,DEFAULT_CHARSET,OUT_DEFAULT_PRECIS,CLIP_DEFAULT_PRECIS,CLEARTYPE_QUALITY,DEFAULT_PITCH,L"Microsoft YaHei UI");
        headerFont=CreateFontW(-D(21),0,0,0,FW_BOLD,FALSE,FALSE,FALSE,DEFAULT_CHARSET,OUT_DEFAULT_PRECIS,CLIP_DEFAULT_PRECIS,CLEARTYPE_QUALITY,DEFAULT_PITCH,L"Microsoft YaHei UI");
        Ctrl(L"STATIC",L"黑武士5 Pro · 2.4G 原生角度参考 V5",0,22,15,690,31,0,0,headerFont);
        intro=Ctrl(L"STATIC",L"① 仅用原装2.4G XInput接收器，不插线；不切换模式、不更改体感映射、不升级固件。\r\n② 若愿意临时读取，可先在空间站选择开启“允许第三方应用接管映射”，随后退出空间站、Steam及其他手柄工具。\r\n③ 画十字作起点，点开始。按提示做90/450参考（450为一整圈加四分之一圈），约2分钟。",0,22,51,700,106);
        progress=Ctrl(L"STATIC",L"准备好后，点击开始检测。",0,22,170,700,70,0,0,headerFont);
        dataBox=Ctrl(L"EDIT",L"检测结束后，完整报告会出现在这里。",ES_MULTILINE|ES_READONLY|WS_VSCROLL|ES_AUTOVSCROLL,22,247,700,205,0,WS_EX_CLIENTEDGE);
        startButton=Ctrl(L"BUTTON",L"开始检测",BS_DEFPUSHBUTTON,22,467,160,42,1);
        cancelButton=Ctrl(L"BUTTON",L"取消",BS_PUSHBUTTON,194,467,105,42,2);
        copyButton=Ctrl(L"BUTTON",L"复制报告",BS_PUSHBUTTON,465,467,120,42,3);
        saveButton=Ctrl(L"BUTTON",L"保存报告",BS_PUSHBUTTON,597,467,125,42,4);
        backdrop=CreateSolidBrush(RGB(20,24,30));fieldBrush=CreateSolidBrush(RGB(31,38,46));SetWorking(false);
        DEV_BROADCAST_DEVICEINTERFACE_W info{};info.dbcc_size=sizeof(info);info.dbcc_devicetype=DBT_DEVTYP_DEVICEINTERFACE;info.dbcc_classguid=hidGuid;notification=RegisterDeviceNotificationW(hwnd,&info,DEVICE_NOTIFY_WINDOW_HANDLE);return 0;}
    case WM_ERASEBKGND:{RECT r{};GetClientRect(hwnd,&r);FillRect((HDC)w,&r,backdrop?backdrop:GetSysColorBrush(COLOR_WINDOW));return 1;}
    case WM_CTLCOLORSTATIC:{auto dc=(HDC)w;SetTextColor(dc,RGB(229,235,241));SetBkColor(dc,(HWND)l==dataBox?RGB(31,38,46):RGB(20,24,30));return (LRESULT)((HWND)l==dataBox?fieldBrush:backdrop);}
    case WM_CTLCOLOREDIT:{auto dc=(HDC)w;SetTextColor(dc,RGB(229,235,241));SetBkColor(dc,RGB(31,38,46));return (LRESULT)fieldBrush;}
    case WM_COMMAND:
        if(LOWORD(w)==1&&!active.load()&&!queryAttempted.load()){
            if(worker.joinable())worker.join();finalReport.clear();SetWindowTextW(dataBox,L"");
            if(!notification){SetWindowTextW(progress,L"无法订阅设备变更，已拒绝查询。");if(uiNoDeviceTest)PostQuitMessage(4);return 0;}
            ResetEvent(cancelEvent);ResetEvent(decisionEvent);approved=false;sessionApproved=false;targetChanged=false;active=true;SetWorking(true);
            worker=std::thread([]{try{Run();}catch(...){auto t=new CompletedReport{L"诊断异常结束。已停止后续请求；本报告无法确认尝试次数。如已有完整报告片段，请一并发送，不需重测。",false};if(!PostMessageW(mainWindow,MSG_DONE,0,(LPARAM)t))delete t;}});return 0;
        }
        if(LOWORD(w)==2&&active.load()){SetEvent(cancelEvent);SetWindowTextW(progress,L"正在结束，请稍候…");return 0;}
        if(LOWORD(w)==3&&!active.load())Copy();if(LOWORD(w)==4&&!active.load())Save();return 0;
    case MSG_TEXT:{auto p=(std::wstring*)l;if(!Cancelled())SetWindowTextW(progress,p->c_str());delete p;return 0;}
    case MSG_PREFLIGHT_APPROVE:
        if(!Cancelled()&&!uiNoDeviceTest){
            int a=MessageBoxW(hwnd,L"检测到飞智空间站后台仍在运行。关闭窗口不一定退出服务。\r\n如果你愿意，可在 Windows 服务中手动临时停止 Flydigi Space Station Service（不要禁用或修改启动类型），然后点击是继续一次预检；测试后自行恢复服务。\r\n不方便请选否，这次没有查询设备。工具不会替你停止或更改服务。",Title,MB_YESNO|MB_ICONINFORMATION|MB_DEFBUTTON2);
            preflightApproved=a==IDYES&&!Cancelled();
        }
        if(!preflightApproved.load())SetEvent(cancelEvent);SetEvent(decisionEvent);return 0;
    case MSG_APPROVE:
        if(uiNoDeviceTest){approved=false;SetEvent(cancelEvent);SetEvent(decisionEvent);return 0;}
        if(!Cancelled()){
            int a=MessageBoxW(hwnd,L"已核实单一接收器厂商接口。允许本次分别查询型号固件、协议架构、当前报告状态（最多三条，各一次）？\r\n此处只读取，不改变设置；如果独占打开失败，可能使用标准共享接口，且仍限制为已核对的机型和固件。如果未有原生流且许可已开启，稍后另行询问是否短暂开启本次原生输入会话。",Title,MB_YESNO|MB_ICONQUESTION|MB_DEFBUTTON2);
            approved=a==IDYES&&!Cancelled();
        }
        if(!approved.load())SetEvent(cancelEvent);SetEvent(decisionEvent);return 0;
    case MSG_SESSION_APPROVE:
        if(!Cancelled()&&!uiNoDeviceTest){
            int a=MessageBoxW(hwnd,L"现有原生数据流未确认，但手柄已允许第三方接管。是否允许本次短暂申请原生六轴读取会话？\r\n仅本次使用；正常XInput输入可能暂时暂停。工具不会改持久设置、官方映射或固件，结束会验证释放。若退出状态无法确认，现代固件预计约60秒自然到期。\r\n不愿意可直接选否，程序仍保存报告。",Title,MB_YESNO|MB_ICONQUESTION|MB_DEFBUTTON2);
            sessionApproved=a==IDYES&&!Cancelled();
        }
        if(!sessionApproved.load())SetEvent(cancelEvent);SetEvent(decisionEvent);return 0;
    case MSG_DONE:{auto p=(CompletedReport*)l;finalReport=p->summary;bool compound=p->journalSaved;delete p;active=false;SetWindowTextW(dataBox,finalReport.c_str());bool saved=compound||SaveAuto();SetWindowTextW(progress,saved?L"检测已结束。报告已自动保存在程序所在文件夹。\r\n把本次 Vader5-Report 报告发给开发者即可。":L"检测已结束。未能自动保存摘要；请点击复制报告或保存报告。\r\n不自动联网、不启用游戏输出。");SetWorking(false);if(compound){EnableWindow(copyButton,FALSE);EnableWindow(saveButton,FALSE);}if(uiNoDeviceTest){bool pass=saved&&Includes(finalReport,L"NoVaderReceiver37D7_2401")&&Includes(finalReport,L"查询尝试=0/3")&&!queryAttempted.load();PostQuitMessage(pass?0:3);}return 0;}
    case WM_DEVICECHANGE:
        if(active.load()&&(w==DBT_DEVICEARRIVAL||w==DBT_DEVICEREMOVECOMPLETE)&&l){auto p=(DEV_BROADCAST_HDR*)l;if(p->dbch_devicetype==DBT_DEVTYP_DEVICEINTERFACE){auto d=(DEV_BROADCAST_DEVICEINTERFACE_W*)l;auto name=Up(d->dbcc_name);if(Includes(name,L"HID#VID_37D7&PID_2401")){targetChanged=true;SetEvent(cancelEvent);}}}
        return TRUE;
    case WM_CLOSE:if(active.load()){SetEvent(cancelEvent);SetWindowTextW(progress,L"正在结束，完成后再关闭。");return 0;}DestroyWindow(hwnd);return 0;
    case WM_DESTROY:if(notification)UnregisterDeviceNotification(notification);if(font)DeleteObject(font);if(headerFont)DeleteObject(headerFont);if(backdrop)DeleteObject(backdrop);if(fieldBrush)DeleteObject(fieldBrush);PostQuitMessage(0);return 0;
    }
    return DefWindowProcW(hwnd,msg,w,l);
}
int WINAPI wWinMain(HINSTANCE instance,HINSTANCE,LPWSTR args,int show){
    if(args&&wcscmp(args,L"--selftest")==0)return SelfTest();if(args&&wcscmp(args,L"--native-no-device")==0)return NativeNoDevice();
    if(args&&wcscmp(args,L"--ui-no-device-test")==0){uiNoDeviceTest=true;if(NativeNoDevice()!=0)return 2;}
    Handle single(CreateMutexW(nullptr,TRUE,L"Local\\FlydigiVader5.NativeDiagnostic.Single"));if(!single||GetLastError()==ERROR_ALREADY_EXISTS)return 1;
    Handle cancel(CreateEventW(nullptr,TRUE,FALSE,nullptr)),decision(CreateEventW(nullptr,TRUE,FALSE,nullptr));if(!cancel||!decision)return 1;cancelEvent=cancel.value;decisionEvent=decision.value;
    SetProcessDPIAware();dpi=(int)GetDpiForSystem();if(dpi<=0)dpi=96;
    HidD_GetHidGuid(&hidGuid);WNDCLASSW c{};c.hInstance=instance;c.lpfnWndProc=Wnd;c.hbrBackground=(HBRUSH)(COLOR_WINDOW+1);c.lpszClassName=L"NativeVader5Diagnostic";c.hCursor=LoadCursorW(nullptr,IDC_ARROW);c.hIcon=LoadIconW(nullptr,IDI_APPLICATION);if(!RegisterClassW(&c))return 1;
    DWORD style=WS_OVERLAPPED|WS_CAPTION|WS_SYSMENU|WS_MINIMIZEBOX;RECT r{0,0,D(744),D(527)};AdjustWindowRectEx(&r,style,FALSE,0);
    HWND h=CreateWindowW(c.lpszClassName,Title,style,CW_USEDEFAULT,CW_USEDEFAULT,r.right-r.left,r.bottom-r.top,nullptr,nullptr,instance,nullptr);if(!h)return 1;ShowWindow(h,show);UpdateWindow(h);if(uiNoDeviceTest)PostMessageW(h,WM_COMMAND,1,0);
    MSG msg{};while(GetMessageW(&msg,nullptr,0,0)>0){TranslateMessage(&msg);DispatchMessageW(&msg);}if(worker.joinable()){SetEvent(cancelEvent);worker.join();}return (int)msg.wParam;
}
