// Independent, opt-in Apex 4 V1 DInput receiver native-input diagnostic.
// Only sends GetInfo (05 EC) after consent, exact HID identity and exclusive open.
// No vJoy, XInput, virtual driver, config, firmware, rumble or automatic mode change.
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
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
#include <cwchar>
#include <string>
#include <vector>
#include <thread>
#include <sstream>
#include <iomanip>
#include <limits>
#include <initializer_list>
#include <cmath>

static constexpr const wchar_t* Title=L"Pad2Wheel · 飞智八爪鱼4 原生六轴验证";
static constexpr UINT MSG_TEXT=WM_APP+1, MSG_DONE=WM_APP+2, MSG_APPROVE=WM_APP+3;
static HWND mainWindow{},intro{},progress{},dataBox{},startButton{},cancelButton{},copyButton{},saveButton{};
static HANDLE cancelEvent{},decisionEvent{};
static std::atomic<bool> active{false},approved{false},queryAttempted{false};
static std::thread worker;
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

static constexpr unsigned TargetVid=0x04B4,TargetPid=0x2412,TargetPage=0xFFA0;
using Report=std::array<unsigned char,64>;
using Six=std::array<int,6>;
struct Layout{USHORT input{},output{},revision{};};
struct Identity{std::wstring path,root;Layout layout;};
static bool Same(const Identity&a,const Identity&b){return !a.path.empty()&&a.path==b.path&&a.root==b.root&&a.layout.input==b.layout.input&&a.layout.output==b.layout.output&&a.layout.revision==b.layout.revision;}
static std::wstring HardwarePart(const std::wstring& id){auto a=id.find(L'\\');if(a==std::wstring::npos)return L"";auto b=id.find(L'\\',a+1);return id.substr(a+1,b==std::wstring::npos?b:b-a-1);}
static bool Token(const std::wstring& part,const wchar_t* token){auto k=part.find(token);if(k==std::wstring::npos)return false;auto e=k+wcslen(token);return (k==0||part[k-1]==L'&')&&(e==part.size()||part[e]==L'&');}
static bool TargetModel(const std::wstring& id){return Token(HardwarePart(id),L"VID_04B4&PID_2412");}
static bool Mi(const std::wstring& id,const wchar_t* token){return Token(HardwarePart(id),token);}
static bool BluetoothAlias(const std::wstring& id){return (Prefix(id,L"BTHENUM\\")||Prefix(id,L"BTHLEDEVICE\\"))&&Includes(HardwarePart(id),L"VID&000204B4_PID&2412");}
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
    root.clear();bool mi0=false,mi2=false;
    for(const auto& n:nodes){
        if(BluetoothAlias(n.id))return Fail(L"CompetingBluetoothAlias");
        if(!TargetModel(n.id))continue;
        if(n.root.empty())return Fail(L"PhysicalUsbAncestryUnproven");
        if(root.empty())root=n.root;else if(root!=n.root)return Fail(L"MultiplePhysicalFlydigiRoots");
        if(Prefix(n.id,L"USB\\")&&Mi(n.id,L"MI_00"))mi0=true;
        if(Prefix(n.id,L"USB\\")&&Mi(n.id,L"MI_02"))mi2=true;
    }
    if(root.empty())return Fail(L"NoDInputReceiver04B4_2412");
    if(!mi0||!mi2)return Fail(L"DInputCompositeInterfacesMissing");
    return true;
}
static bool MultiString(const std::vector<wchar_t>& data,std::vector<std::wstring>& out){size_t pos=0;out.clear();while(pos<data.size()){auto it=std::find(data.begin()+pos,data.end(),L'\0');if(it==data.end())return false;size_t end=(size_t)(it-data.begin());if(end==pos)return true;out.emplace_back(data.data()+pos,end-pos);pos=end+1;}return false;}
static bool PresentNodes(std::vector<std::wstring>& ids){for(int i=0;i<3;++i){ULONG chars{};auto rc=CM_Get_Device_ID_List_SizeW(&chars,nullptr,CM_GETIDLIST_FILTER_PRESENT);if(rc!=CR_SUCCESS)return Fail(Code(L"PnpListSize",rc));if(!chars||chars>1048576)return Fail(L"PnpListSizeUnexpected");std::vector<wchar_t> data(chars);rc=CM_Get_Device_ID_ListW(nullptr,data.data(),chars,CM_GETIDLIST_FILTER_PRESENT);if(rc==CR_BUFFER_SMALL)continue;if(rc!=CR_SUCCESS)return Fail(Code(L"PnpList",rc));return MultiString(data,ids)||Fail(L"PnpListMalformed");}return Fail(L"PnpListChanging");}
static bool TargetInterfaces(std::wstring id,std::vector<std::wstring>& paths){for(int i=0;i<3;++i){ULONG chars{};auto rc=CM_Get_Device_Interface_List_SizeW(&chars,&hidGuid,id.data(),CM_GET_DEVICE_INTERFACE_LIST_PRESENT);if(rc!=CR_SUCCESS)return Fail(Code(L"TargetHidListSize",rc));if(!chars||chars>65536)return Fail(L"TargetHidListSizeUnexpected");std::vector<wchar_t> data(chars);rc=CM_Get_Device_Interface_ListW(&hidGuid,id.data(),data.data(),chars,CM_GET_DEVICE_INTERFACE_LIST_PRESENT);if(rc==CR_BUFFER_SMALL)continue;if(rc!=CR_SUCCESS)return Fail(Code(L"TargetHidList",rc));return MultiString(data,paths)||Fail(L"TargetHidListMalformed");}return Fail(L"TargetHidListChanging");}
static bool AddTargetPath(const std::wstring& candidate,std::wstring& path){auto c=Up(candidate);const std::wstring prefix=LR"(\\?\HID#)";if(!Prefix(c,prefix.c_str()))return Fail(L"TargetHidPathShapeMismatch");auto end=c.find(L'#',prefix.size());if(end==std::wstring::npos)return Fail(L"TargetHidPathShapeMismatch");auto part=c.substr(prefix.size(),end-prefix.size());if(!Token(part,L"VID_04B4&PID_2412")||!Token(part,L"MI_02")||Includes(part,L"&IG_"))return Fail(L"TargetHidPathShapeMismatch");if(path.empty()){path=c;return true;}return path==c||Fail(L"MultipleMI02HidPaths");}
static bool BusyPrograms(){Handle snap(CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS,0));if(!snap){Fail(Code(L"ProcessSnapshotError",GetLastError()));return true;}PROCESSENTRY32W p{};p.dwSize=sizeof(p);if(!Process32FirstW(snap.value,&p)){Fail(Code(L"ProcessListError",GetLastError()));return true;}do{auto s=Up(p.szExeFile);if(s==L"FLYDIGI SPACE STATION.EXE"||s==L"FLYDIGISPACESTATION.EXE"||s==L"FLYDIGIPCSPACE.EXE"){Fail(L"OfficialSpaceStationStillRunning");return true;}if(s==L"PAD2WHEEL.EXE"||s==L"G7PRO.EXE"||s==L"G7PRO.MOTION.EXE"){Fail(L"Pad2WheelStillRunning");return true;}if(s==L"XHAPTICS.EXE"||s==L"X-HAPTIC-ENGINE-FUSION.EXE"){Fail(L"OtherKnownHapticToolRunning");return true;}}while(Process32NextW(snap.value,&p));if(GetLastError()!=ERROR_NO_MORE_FILES){Fail(Code(L"ProcessListError",GetLastError()));return true;}return false;}
// The measured descriptor: 06 A0 FF 09 01 A1 01 09 03 85 04 ... 95 1F 81 02
// 09 05 85 05 ... 95 1F 91 02 C0. One 32-byte input, one output ID 05.
// Windows DInput reports also document output interface lengths of 32 or 64.
// A new layout fails closed before the harmless identity request is attempted.
static bool LayoutAllowed(const Layout& l,USHORT page,USHORT usage,USHORT feature){return page==TargetPage&&usage==1&&l.input==32&&(l.output==32||l.output==64)&&feature==0;}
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
    if(!fields(HidP_Input,c.NumberInputValueCaps,c.NumberInputButtonCaps,4))return Fail(L"InputFieldsNotVerified04_FFA0");
    if(!fields(HidP_Output,c.NumberOutputValueCaps,c.NumberOutputButtonCaps,5))return Fail(L"OutputFieldsNotVerified05_FFA0");
    return true;
}
static bool Gate(Identity& out,HANDLE existing=INVALID_HANDLE_VALUE){
    lastError.clear();if(Cancelled())return Fail(L"CancelledOrTargetChanged");if(BusyPrograms())return false;
    std::vector<std::wstring> ids;if(!PresentNodes(ids))return false;std::vector<NodeEvidence> nodes;
    for(auto id:ids){id=Up(id);if(Cancelled())return Fail(L"CancelledOrTargetChanged");if(BluetoothAlias(id))return Fail(L"CompetingBluetoothAlias");if(!TargetModel(id))continue;DEVINST d{};auto rc=CM_Locate_DevNodeW(&d,id.data(),CM_LOCATE_DEVNODE_NORMAL);if(rc!=CR_SUCCESS)return Fail(Code(L"TargetLocateError",rc));nodes.push_back({id,PhysicalRoot(d)});}
    std::wstring root;if(!CheckTopology(nodes,root))return false;std::wstring path;
    for(const auto& n:nodes)if(Mi(n.id,L"MI_02")){std::vector<std::wstring> paths;if(!TargetInterfaces(n.id,paths))return false;for(const auto& p:paths)if(!AddTargetPath(p,path))return false;}
    if(path.empty())return Fail(L"MI02VendorHidMissing");Layout layout{};
    if(existing!=INVALID_HANDLE_VALUE){if(!Descriptor(existing,layout))return false;}
    else{Handle h(CreateFileW(path.c_str(),0,FILE_SHARE_READ|FILE_SHARE_WRITE,nullptr,OPEN_EXISTING,FILE_FLAG_OVERLAPPED,nullptr));if(!h)return Fail(Code(L"MetadataOpenError",GetLastError()));if(!Descriptor(h.value,layout))return false;}
    out={path,root,layout};return true;
}
static bool Recheck(const Identity& x,HANDLE h){Identity y;return Gate(y,h)&&(Same(x,y)||Fail(L"TargetIdentityChanged"));}

// State 04 FE and command reply 04 FF are deliberately disjoint. Byte 15
// can equal EC in an ordinary accelerometer report; never classify it alone.
enum class Packet{Malformed,State,Identity,Other};
static Packet Classify(const Report& r,DWORD n){if(n!=32||r[0]!=4)return Packet::Malformed;if(r[1]==0xFE)return Packet::State;if(r[1]==0xFF&&r[15]==0xEC)return Packet::Identity;return Packet::Other;}
struct ModelInfo{unsigned type{},firmware{},connection{},sensor{};};
static ModelInfo DecodeIdentity(const Report& r){return {r[3],(unsigned)(r[9]|(r[10]<<8)),r[13],r[14]};}
static bool Supported(const ModelInfo& m){return m.type==84&&m.connection==0&&m.firmware!=0;}
static bool KnownFirmware(unsigned x){return x==0x6830||x==0x6835||x==0x6837;}
static Report Request(){Report r{};r[0]=5;r[1]=0xEC;return r;}
static int S16(unsigned low,unsigned high){unsigned w=low|(high<<8);return w>=32768?(int)w-65536:(int)w;}
struct Sample{Six motion{};unsigned lt{},rt{},buttons{},paddles{};};
static Sample DecodeState(const Report& r){
    // Names/order match SDL's physical axes (pitch, yaw, roll; acc X,Y,Z).
    // We retain signed sensor COUNTS, never turn them into degrees/seconds.
    // The nearby byte 4..6 mouse deltas and bytes 17/19 sticks are NOT gyro.
    return {{{S16(r[26],r[27]),S16(r[18],r[20]),S16(r[29],r[30]),S16(r[11],r[12]),S16(r[13],r[14]),S16(r[15],r[16])}},r[23],r[24],(unsigned)(r[9]|(r[10]<<8)|((r[8]&8)<<13)),(unsigned)(r[7]&0x3C)};
}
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
        const double a=std::hypot((double)s.motion[3],(double)s.motion[4],(double)s.motion[5]);if(a>=500&&a<=1100)++gravityNear;
        if(!stale)for(size_t j=0;j<3;++j){if(s.motion[j]>20)++positive[j];if(s.motion[j]<-20)++negative[j];}
        lt.Add(s.lt);rt.Add(s.rt);if(s.lt>8&&s.rt>8)++both;if(s.lt>=15&&s.lt<=240&&s.rt>=15&&s.rt<=240)++bothMid;
        seenButtons|=s.buttons;seenPaddles|=s.paddles;if(n&&s.buttons!=previousButtons)++buttonChanges;previousButtons=s.buttons;++n;
    }
    int Span(size_t i)const{return n?hi[i]-lo[i]:0;}
};
static int Dominant(unsigned positive,unsigned negative){if(positive>=3&&positive>=2*negative)return 1;if(negative>=3&&negative>=2*positive)return -1;return 0;}
static bool DirectionEvidence(const PhaseStats& right,const PhaseStats& left){for(size_t i=0;i<3;++i){int r=Dominant(right.positive[i],right.negative[i]),l=Dominant(left.positive[i],left.negative[i]);if(r&&r==-l)return true;}return false;}
static bool PoseEvidence(const PhaseStats& p){unsigned movingAxes=0;for(size_t j=3;j<6;++j)if(p.Span(j)>=100)++movingAxes;return p.n>=8&&movingAxes>=2&&p.gravityNear>=p.n/2;}
static std::array<unsigned,2> ChangingFields(std::initializer_list<const PhaseStats*> motions){
    std::array<unsigned,2> count{};for(size_t j=0;j<6;++j){int low=32767,high=-32768;for(auto p:motions)if(p&&p->n){low=std::min(low,p->lo[j]);high=std::max(high,p->hi[j]);}if(high>=low&&high-low>=(j<3?20:100))++count[j/3];}return count;
}
// Only actual received state packets are accumulated; no sample extrapolation.
// Host arrival timestamps are approximate and not hardware latency/IMU time.
enum class Io{Complete,Timeout,Interrupted,Error};
static Io Transfer(HANDLE h,Report& r,bool write,DWORD length,DWORD timeout,DWORD& n){
    n=0;if(Cancelled())return Io::Interrupted;Handle event(CreateEventW(nullptr,TRUE,FALSE,nullptr));if(!event)return Io::Error;
    OVERLAPPED ov{};ov.hEvent=event.value;BOOL ok=write?WriteFile(h,r.data(),length,&n,&ov):ReadFile(h,r.data(),length,&n,&ov);
    if(ok)return Io::Complete;if(GetLastError()!=ERROR_IO_PENDING)return Io::Error;
    HANDLE choices[]={cancelEvent,event.value};DWORD wait=WaitForMultipleObjects(2,choices,FALSE,timeout);
    if(wait==WAIT_OBJECT_0+1)return GetOverlappedResult(h,&ov,&n,FALSE)?Io::Complete:Io::Error;
    // Retire the outstanding IO before stack report/event are destroyed. No
    // resend after uncertain write. If completion wins cancel, classify it.
    CancelIoEx(h,&ov);if(WaitForSingleObject(event.value,1000)==WAIT_TIMEOUT)Status(L"正在等待 Windows 完成取消；不会继续发送查询。");
    BOOL retired=GetOverlappedResult(h,&ov,&n,TRUE);auto rc=retired?ERROR_SUCCESS:GetLastError();
    if(Cancelled())return Io::Interrupted;if(retired)return Io::Complete;
    return wait==WAIT_TIMEOUT&&rc==ERROR_OPERATION_ABORTED?Io::Timeout:Io::Error;
}
static bool MayQuery(bool consent,bool cancel,int attempts){return consent&&!cancel&&attempts>=0&&attempts<3;}
static bool PriorDrain(HANDLE h,const Identity& id){
    auto begin=GetTickCount64();unsigned nRead=0;
    while(GetTickCount64()-begin<250){Report r{};DWORD n{};auto io=Transfer(h,r,false,id.layout.input,20,n);
        if(io==Io::Timeout)continue;if(io!=Io::Complete)return Fail(L"PreQueryReadError");if(++nRead>8192)return Fail(L"PreQueryFlood");
        auto p=Classify(r,n);if(p==Packet::Identity)return Fail(L"PreexistingIdentityReply");if(p==Packet::Malformed)return Fail(L"MalformedReportBeforeIdentity");}
    return true;
}
static bool QueryIdentity(HANDLE h,const Identity& id,int& attempts,ModelInfo& model,bool& gotIdentity){
    // An already-streaming V1 device sometimes loses GetInfo. Only identical
    // read-only queries after a response timeout, spaced at least 1.5 s. A
    // wrong model, malformed response or write fault ends immediately.
    for(int retry=0;retry<3;++retry){
        if(!Recheck(id,h)||!PriorDrain(h,id))return false;
        if(!MayQuery(approved.load(),Cancelled(),attempts)||BusyPrograms())return Fail(lastError.empty()?L"ConsentOrAttemptGate":lastError);
        auto req=Request();DWORD n{};++attempts;queryAttempted=true;
        auto io=Transfer(h,req,true,id.layout.output,350,n);
        if(io!=Io::Complete||n!=id.layout.output)return Fail(L"IdentityWriteFailedOrUncertain");
        auto begin=GetTickCount64();unsigned reports=0;
        while(GetTickCount64()-begin<1500){Report r{};auto result=Transfer(h,r,false,id.layout.input,50,n);
            if(result==Io::Timeout)continue;if(result!=Io::Complete)return Fail(L"IdentityReadError");if(++reports>16384)return Fail(L"IdentityReportFlood");
            auto kind=Classify(r,n);if(kind==Packet::Malformed)return Fail(L"MalformedIdentityStream");
            if(kind!=Packet::Identity)continue;model=DecodeIdentity(r);gotIdentity=true;
            if(model.type!=84)return Fail(L"UnsupportedDeviceType_NoStateTest");
            if(model.connection!=0)return Fail(L"NotTwoPointFourGReceiver_NoStateTest");
            if(!Supported(model))return Fail(L"FirmwareIdentityMissing_NoStateTest");
            return Recheck(id,h);
        }
    }
    return Fail(L"IdentityReplyTimeout");
}
static bool Warmup(HANDLE h,const Identity& id){auto begin=GetTickCount64();while(GetTickCount64()-begin<5000){Report r{};DWORD n{};auto io=Transfer(h,r,false,id.layout.input,100,n);if(io==Io::Timeout)continue;if(io!=Io::Complete)return Fail(L"WarmupReadError");auto kind=Classify(r,n);if(kind==Packet::State)return true;if(kind==Packet::Malformed)return Fail(L"WarmupMalformedReport");if(kind==Packet::Identity)return Fail(L"UnexpectedLaterIdentityReply");}return Fail(L"NoStateStreamAfterIdentity");}
struct Phase {const wchar_t* name;const wchar_t* hint;DWORD ms;};
static constexpr std::array<Phase,11> phases={{
    {L"静止",L"摆正手柄，松开按键和扳机（保持不动）",2000},
    {L"右转",L"双手像握方向盘一样缓慢向右转约60°，停住；不要拨摇杆",3200},
    {L"回中",L"缓慢把手柄回到正中",1700},
    {L"左转",L"缓慢向左转约60°，停住；不要拨摇杆",3200},
    {L"换姿态",L"回正，然后手柄前倾约45°、后倾约45°，再回正",4800},
    {L"水平旋转",L"手柄面朝上，像平放转盘一样水平向左、向右旋转各约45°",4000},
    {L"静止复测",L"手柄回正、静止，松开所有键",1700},
    {L"LT",L"手柄不动：慢慢压左扳机 LT 到一半，再到底，最后完全松开",4500},
    {L"RT",L"手柄不动：慢慢压右扳机 RT 到一半，再到底，最后完全松开",4500},
    {L"双扳机",L"同时轻压两个扳机到一半，保持一秒，再一起松开",3500},
    {L"按键",L"依次按下并松开 A、B 和方向键上下左右",5500}
}};
static bool Capture(HANDLE h,const Identity& id,size_t index,PhaseStats& stats,FreezeWatch& watch){
    if(!Recheck(id,h))return false;const auto& p=phases[index];
    auto begin=GetTickCount64(),lastState=begin,lastUi=begin-1000;
    while(GetTickCount64()-begin<p.ms){auto now=GetTickCount64();if(now-lastUi>=800){lastUi=now;Status(L"步骤 "+std::to_wstring(index+1)+L"/"+std::to_wstring(phases.size())+L" · "+std::to_wstring((p.ms-(std::min<ULONGLONG>)(p.ms,now-begin)+999)/1000)+L"秒\r\n"+p.hint);}
        if(Cancelled())return Fail(L"CancelledOrTargetChanged");Report r{};DWORD n{};
        auto io=Transfer(h,r,false,id.layout.input,70,n);
        if(io==Io::Timeout){if(GetTickCount64()-lastState>600)return Fail(L"StateStreamGap");continue;}
        if(io!=Io::Complete)return Fail(L"StateReadError");auto kind=Classify(r,n);if(kind==Packet::Malformed)return Fail(L"MalformedStateReport");
        if(kind==Packet::Identity)return Fail(L"UnexpectedIdentityReplyDuringTest");if(kind!=Packet::State){if(GetTickCount64()-lastState>600)return Fail(L"StateStreamGap");continue;}
        auto sample=DecodeState(r);now=GetTickCount64();lastState=now;const bool stale=watch.Add(sample.motion,now);stats.Add(sample,stale,watch.gyroUnchanged);
        if(stats.n>p.ms*20)return Fail(L"StateReportFlood");
    }
    stats.elapsed=GetTickCount64()-begin;return stats.n>=8&&Recheck(id,h)||Fail(lastError.empty()?L"InsufficientStatePackets":lastError);
}
static void PhaseLine(std::wostringstream& log,const Phase& p,const PhaseStats& s){
    log<<p.name<<L"：帧="<<s.n<<L"；全零六轴="<<s.zeros<<L"；冻结非零="<<s.frozen<<L"；陀螺仪子向量长时不变="<<s.gyroUnchanged<<L"；重力候选范围="<<s.gravityNear;
    if(s.elapsed)log<<L"；主机收到帧/秒≈"<<(s.n*1000/s.elapsed);
    log<<L"\r\n  gyro原生跨度(P/Y/R)="<<s.Span(0)<<L"/"<<s.Span(1)<<L"/"<<s.Span(2)<<L"；accel原生跨度(X/Y/Z)="<<s.Span(3)<<L"/"<<s.Span(4)<<L"/"<<s.Span(5)<<L"\r\n";
    if(s.n){log<<L"  六个原生字段 min/max/均值=";for(size_t i=0;i<6;++i){if(i)log<<L" | ";log<<s.lo[i]<<L"/"<<s.hi[i]<<L"/"<<s.sum[i]/s.n;}log<<L"\r\n";}
    log<<L"  gyro正向计数="<<s.positive[0]<<L"/"<<s.positive[1]<<L"/"<<s.positive[2]<<L"；负向="<<s.negative[0]<<L"/"<<s.negative[1]<<L"/"<<s.negative[2]<<L"\r\n";
    if(s.n)log<<L"  LT="<<s.lt.low<<L".."<<s.lt.high<<L"（不同中间值="<<s.lt.mid<<L"；按后松开="<<(s.lt.releaseAfterPress?L"是":L"否")<<L"）；RT="<<s.rt.low<<L".."<<s.rt.high<<L"（不同中间值="<<s.rt.mid<<L"；按后松开="<<(s.rt.releaseAfterPress?L"是":L"否")<<L"）；同时压="<<s.both<<L"；同时中间值="<<s.bothMid<<L"；按钮掩码="<<Hex(s.seenButtons,5)<<L"；按钮变化="<<s.buttonChanges<<L"\r\n";
}
static void ReportDone(std::wostringstream& log){auto p=new std::wstring(log.str());if(!PostMessageW(mainWindow,MSG_DONE,0,(LPARAM)p))delete p;}
static void Run(){
    lastError.clear();int attempts=0;std::wostringstream log;
    log<<L"Pad2Wheel · 八爪鱼4 原生六轴独立诊断 mini 1\r\n仅目标 04B4:2412 MI02 FFA0:0001；先核实 05 EC 身份，只有 DeviceType84 / 2.4G 才读输入。\r\n无配置、模式、配对、固件、驱动、震动或 vJoy 写入；只允许经同意后发送最多3次同一设备身份读取。\r\n报告不含路径、MAC、序列号或逐帧。不读取或更改板载体感设置；只证实本次实际原生流是否活跃。\r\n";
    auto done=[&](const wchar_t* why){log<<why<<L"\r\n";if(!lastError.empty())log<<L"详细原因="<<lastError<<L"\r\n";log<<L"身份查询尝试次数="<<attempts<<L"（最多3）；无其它设备指令。\r\n";ReportDone(log);};
    Handle lock(CreateMutexW(nullptr,FALSE,L"Global\\OpenBot.G7ProWheelM1.Control"));if(!lock){done(L"无法核实其他方向盘实例状态，未查询。");return;}
    auto got=WaitForSingleObject(lock.value,0);if(got!=WAIT_OBJECT_0&&got!=WAIT_ABANDONED){done(L"另有方向盘程序运行，未查询。");return;}
    struct Release{HANDLE h;~Release(){ReleaseMutex(h);}} release{lock.value};
    Identity id;Status(L"正在核对独立 USB 根、DInput MI02 厂商接口及描述符（不写设备）…");
    if(!Gate(id)){done(L"未找到可安全查询的单一目标；无需改驱动，请发送详细原因。");return;}
    log<<L"门禁：单一 USB 根；MI02；VID:PID=04B4:2412；HID Usage=FFA0:0001；Input/Output="<<id.layout.input<<L"/"<<id.layout.output<<L"；USB REV="<<Hex(id.layout.revision,4)<<L"（不是手柄固件版本）。\r\n";
    PostMessageW(mainWindow,MSG_APPROVE,0,0);HANDLE choices[]={cancelEvent,decisionEvent};
    if(WaitForMultipleObjects(2,choices,FALSE,INFINITE)!=WAIT_OBJECT_0+1||!approved.load()||Cancelled()){done(L"玩家未授权身份查询，未发送。");return;}
    Handle h(CreateFileW(id.path.c_str(),GENERIC_READ|GENERIC_WRITE,0,nullptr,OPEN_EXISTING,FILE_FLAG_OVERLAPPED,nullptr));if(!h){Fail(Code(L"ExclusiveHidOpenError",GetLastError()));done(L"目标厂商接口无法独占访问，不抢占其他软件。");return;}
    if(!Recheck(id,h.value)){done(L"目标改变，未查询。");return;}
    Status(L"正在读取一次性手柄身份，暂时不要动作（最长约5秒）…");
    ModelInfo model{};bool gotIdentity=false;bool confirmed=QueryIdentity(h.value,id,attempts,model,gotIdentity);
    if(gotIdentity)log<<L"真实回复 04 FF / EC：DeviceType="<<model.type<<L"；固件代码=0x"<<Hex(model.firmware,4)<<L"；链路="<<model.connection<<L"（0=2.4G，1=有线）；传感器代码="<<model.sensor<<L"。\r\n";
    if(!confirmed){done(L"没有核实普通八爪鱼4的身份，停止；不采样未知型号。");return;}
    log<<L"型号：普通八爪鱼4(84)，2.4G DInput；固件"<<(KnownFirmware(model.firmware)?L"属于公开实测6.8.3.0/.5/.7之一":L"此前未获验证，仅被动诊断，不建议升级")<<L"。同一个独占 HID 句柄读取全部控制与六轴。\r\n";
    Status(L"等待原生数据流开始（保持手柄静止，最长5秒）…");if(!Warmup(h.value,id)){done(L"身份已确认，但原生报告未建立，未继续测试。");return;}
    std::array<PhaseStats,phases.size()> stats{};FreezeWatch watch{};
    for(size_t i=0;i<phases.size();++i){bool ok=Capture(h.value,id,i,stats[i],watch);PhaseLine(log,phases[i],stats[i]);if(!ok){done(L"已保留此前及当前阶段的只读证据；连接/数据异常，停止。无需反复试验。");return;}}
    // A frozen nonzero full six-vector is never considered valid motion, even
    // if the OS delivers new packets. Stationary zero gyro plus gravity is fine.
    bool gravity=stats[0].n&&stats[0].gravityNear>=stats[0].n*4/5;
    bool dir=DirectionEvidence(stats[1],stats[3]),pose=PoseEvidence(stats[4]);auto changed=ChangingFields({&stats[1],&stats[3],&stats[4],&stats[5]});bool criticalGravity=stats[1].gravityNear>=stats[1].n/2&&stats[3].gravityNear>=stats[3].n/2&&stats[5].gravityNear>=stats[5].n/2&&stats[6].gravityNear>=stats[6].n*4/5;bool motion=gravity&&criticalGravity&&dir&&pose&&!watch.frozen&&stats[4].zeros<stats[4].n/2&&changed[0]==3&&changed[1]==3;
    bool lt=stats[7].lt.Analog()&&stats[7].rt.high<=8;
    bool rt=stats[8].rt.Analog()&&stats[8].lt.high<=8;
    bool both=stats[9].bothMid>=3&&stats[9].lt.last<=8&&stats[9].rt.last<=8;
    bool keys=(stats[10].seenButtons&0x3F)==0x3F&&(stats[10].previousButtons&0x3F)==0&&stats[10].buttonChanges>=5;
    log<<L"\r\n候选证据汇总：静止重力="<<(gravity?L"有":L"未确认")<<L"；动作/回正重力持续="<<(criticalGravity?L"有":L"未确认")<<L"；左右原生角速度反号="<<(dir?L"有":L"未确认")<<L"；换姿态重力向量变化="<<(pose?L"有":L"未确认")<<L"；疑似非零六轴冻结="<<(watch.frozen?L"发现（体感不合格）":L"未见")<<L"；显著变化原生字段：gyro="<<changed[0]<<L"/3，accel="<<changed[1]<<L"/3；原生体感活跃="<<(motion?L"本次有证据":L"未通过")<<L"。\r\n";
    log<<L"独立 LT 模拟="<<(lt?L"有":L"未确认")<<L"；独立 RT 模拟="<<(rt?L"有":L"未确认")<<L"；双扳机中间值且松开="<<(both?L"有":L"未确认")<<L"；A/B/方向键="<<(keys?L"有":L"未确认")<<L"。\r\n";
    log<<L"模拟中间值证明非纯开关，但不能证明整段物理位移线性；主机帧率不是硬件采样率或端到端延迟；六轴原生计数未校准为真实角度。\r\n";
    done(motion&&lt&&rt&&both&&keys?L"本次原生输入关键证据通过，交给开发者复核；仅确认测试中实际变化的轴，未逐轴校准，更未验证方向盘转向或游戏输出。":L"部分原生输入证据不足，已完整保留；不宣称支持，不要求改固件或重复测试。");
}

static int SelfTest(){
    auto req=Request();if(req[0]!=5||req[1]!=0xEC||std::any_of(req.begin()+2,req.end(),[](unsigned x){return x!=0;}))return 1;
    if(!MayQuery(true,false,0)||!MayQuery(true,false,2)||MayQuery(false,false,0)||MayQuery(true,true,0)||MayQuery(true,false,3))return 2;
    // Public hardware identity structure (Linux 6.8.3.5 capture, MAC omitted).
    Report identity{};identity[0]=4;identity[1]=0xFF;identity[2]=0xF0;identity[3]=84;identity[9]=0x35;identity[10]=0x68;identity[13]=0;identity[14]=2;identity[15]=0xEC;
    if(Classify(identity,32)!=Packet::Identity||Classify(identity,31)!=Packet::Malformed)return 3;
    auto m=DecodeIdentity(identity);if(!Supported(m)||m.firmware!=0x6835||m.sensor!=2||!KnownFirmware(m.firmware))return 4;
    identity[1]=0xFE;if(Classify(identity,32)!=Packet::State)return 5; // byte 15 still EC: must never be mistaken for identity.
    identity[1]=0xFF;identity[3]=103;if(Supported(DecodeIdentity(identity)))return 6;
    identity[3]=84;identity[13]=1;if(Supported(DecodeIdentity(identity)))return 7;
    identity[13]=0;identity[9]=identity[10]=0;if(Supported(DecodeIdentity(identity))||KnownFirmware(0x6840))return 8;
    // Deliberately independent values on native sensor fields and mouse/sticks.
    Report state{};state[0]=4;state[1]=0xFE;state[4]=255;state[5]=1;state[6]=255;state[17]=255;state[19]=1;
    state[26]=0x34;state[27]=0x12;state[18]=0xFE;state[20]=0xFF;state[29]=0;state[30]=0x80;
    state[11]=0x38;state[12]=0xFF;state[13]=1;state[14]=0;state[15]=0x20;state[16]=3;state[23]=75;state[24]=190;state[9]=0x31;state[7]=0x0C;
    auto s=DecodeState(state);if(s.motion!=Six{4660,-2,-32768,-200,1,800}||s.lt!=75||s.rt!=190||s.buttons!=0x31||s.paddles!=0x0C)return 9;
    state[4]=state[5]=state[6]=state[17]=state[19]=0;if(DecodeState(state).motion!=s.motion)return 10;
    FreezeWatch frozen;Six w{1,-2,3,0,0,800};if(frozen.Add(w,100)||frozen.Add(w,249)||!frozen.Add(w,250)||!frozen.frozen)return 11;
    FreezeWatch stationary;Six normal{0,0,0,0,0,800};if(stationary.Add(normal,100)||stationary.Add(normal,1800)||stationary.frozen)return 12;
    FreezeWatch changing;if(changing.Add(w,100)||changing.Add(w,249))return 13;w[1]=12;if(changing.Add(w,250)||changing.Add(w,399)||changing.frozen)return 14;
    TriggerStats analog;for(unsigned x:{0u,40u,80u,120u,200u,255u,0u})analog.Add(x);if(!analog.Analog()||analog.mid!=4)return 15;
    TriggerStats digital;for(unsigned x:{0u,255u,0u})digital.Add(x);if(digital.Analog())return 16;
    TriggerStats noRelease;for(unsigned x:{0u,35u,70u,110u,255u})noRelease.Add(x);if(noRelease.Analog())return 17;
    PhaseStats right,left;Sample rp{},lp{};rp.motion={100,0,0,0,0,800};lp.motion={-100,0,0,0,0,800};for(int i=0;i<8;++i){right.Add(rp,false);left.Add(lp,false);}if(!DirectionEvidence(right,left)||DirectionEvidence(right,right)||right.gravityNear!=8)return 18;
    PhaseStats stale;for(int i=0;i<8;++i)stale.Add(lp,true);if(DirectionEvidence(right,stale)||stale.frozen!=8)return 19;
    const std::wstring root=LR"(USB\VID_04B4&PID_2412\ROOT)",hub=LR"(USB\ROOT_HUB30\FIXTURE)",mi0=LR"(USB\VID_04B4&PID_2412&MI_00\M0)",mi2=LR"(USB\VID_04B4&PID_2412&MI_02\M2)",hid=LR"(HID\VID_04B4&PID_2412&MI_02\VENDOR)";
    std::vector<NodeEvidence> nodes={{root,RootFromChain({root,hub})},{mi0,RootFromChain({mi0,root,hub})},{mi2,RootFromChain({mi2,root,hub})},{hid,RootFromChain({hid,mi2,root,hub})},{LR"(ROOT\VJOY\X)",L""},{LR"(HID\UNRELATED\USB)",L""}};
    std::wstring actual;lastError.clear();if(!CheckTopology(nodes,actual)||actual!=root)return 20;
    auto two=nodes;two.push_back({LR"(USB\VID_04B4&PID_2412\OTHER)",LR"(USB\VID_04B4&PID_2412\OTHER)"});if(CheckTopology(two,actual)||lastError!=L"MultiplePhysicalFlydigiRoots")return 21;
    auto missing=nodes;missing[3].root=RootFromChain({hid,mi2});if(CheckTopology(missing,actual)||lastError!=L"PhysicalUsbAncestryUnproven")return 22;
    auto bt=nodes;bt.push_back({LR"(BTHENUM\VID&000204B4_PID&2412\BT)",L""});if(CheckTopology(bt,actual)||lastError!=L"CompetingBluetoothAlias")return 23;
    if(RootFromChain({hid,LR"(BTHENUM\VID_04B4&PID_2412\BT)",hub})!=L"")return 24;
    std::wstring path;if(!AddTargetPath(LR"(\\?\HID#VID_04B4&PID_2412&MI_02#ONE#{G})",path)||!AddTargetPath(LR"(\\?\hid#vid_04b4&pid_2412&mi_02#one#{g})",path))return 25;
    if(AddTargetPath(LR"(\\?\HID#VID_04B4&PID_2412&MI_02#TWO#{G})",path)||lastError!=L"MultipleMI02HidPaths")return 26;
    if(AddTargetPath(LR"(\\?\HID#VID_04B4&PID_2412&MI_03#ONE#{G})",path)||lastError!=L"TargetHidPathShapeMismatch")return 27;
    if(!LayoutAllowed({32,32,0},0xFFA0,1,0)||!LayoutAllowed({32,64,0},0xFFA0,1,0)||LayoutAllowed({64,32,0},0xFFA0,1,0)||LayoutAllowed({32,32,0},0xFFEE,1,0)||LayoutAllowed({32,32,0},0xFFA0,1,32)||LayoutAllowed({32,12,0},0xFFA0,1,0))return 28;
    std::vector<std::wstring> v;if(!MultiString({L'a',0,L'b',0,0},v)||v.size()!=2||v[1]!=L"b"||!MultiString({0},v)||!v.empty()||MultiString({L'a',0},v))return 29;
    Identity a{L"P",L"R",{32,32,1}},same{L"P",L"R",{32,32,1}},other{L"P",L"R",{32,64,1}};
    if(!Same(a,same)||Same(a,other))return 30;
    PhaseStats noisy=right;noisy.negative[0]=noisy.positive[0];if(DirectionEvidence(noisy,left))return 31;
    PhaseStats pose;Sample p0{},p1{};p0.motion={0,0,0,0,0,800};p1.motion={0,0,0,400,0,693};for(int i=0;i<8;++i){pose.Add(p0,false);pose.Add(p1,false);}if(!PoseEvidence(pose)||PoseEvidence(right))return 32;
    FreezeWatch partial;Six a0{1,2,3,0,0,800},a1{1,2,3,2,0,800};if(partial.Add(a0,100)||partial.Add(a1,250)||!partial.gyroUnchanged||partial.frozen)return 33;
    PhaseStats six;Sample x0{},x1{};x0.motion={-50,50,-50,-200,200,770};x1.motion={50,-50,50,200,-200,600};six.Add(x0,false);six.Add(x1,false);if(ChangingFields({&six})!=std::array<unsigned,2>{3,3}||ChangingFields({&right})!=std::array<unsigned,2>{0,0})return 34;
    lastError.clear();return 0;
}
static int NativeNoDevice(){Handle event(CreateEventW(nullptr,TRUE,FALSE,nullptr));if(!event)return 1;cancelEvent=event.value;HidD_GetHidGuid(&hidGuid);Identity candidate;bool ready=Gate(candidate);return !ready&&lastError==L"NoDInputReceiver04B4_2412"?0:2;}
static HFONT font{},headerFont{};static HBRUSH backdrop{},fieldBrush{};static int dpi=96;
static int D(int x){return MulDiv(x,dpi,96);}
static HWND Ctrl(const wchar_t* cls,const wchar_t* text,DWORD style,int x,int y,int w,int h,int id=0,DWORD ex=0,HFONT use=nullptr){HWND child=CreateWindowExW(ex,cls,text,WS_CHILD|WS_VISIBLE|style,D(x),D(y),D(w),D(h),mainWindow,(HMENU)(INT_PTR)id,GetModuleHandleW(nullptr),nullptr);if(child)SendMessageW(child,WM_SETFONT,(WPARAM)(use?use:font),TRUE);return child;}
static void SetWorking(bool working){EnableWindow(startButton,!working&&!queryAttempted.load());EnableWindow(cancelButton,working);EnableWindow(copyButton,!working&&!finalReport.empty());EnableWindow(saveButton,!working&&!finalReport.empty());}
static void Save(){wchar_t name[MAX_PATH]=L"Apex4-原生六轴诊断.txt";OPENFILENAMEW o{};o.lStructSize=sizeof(o);o.hwndOwner=mainWindow;o.lpstrFile=name;o.nMaxFile=MAX_PATH;o.lpstrFilter=L"文本文件\0*.txt\0\0";o.Flags=OFN_OVERWRITEPROMPT|OFN_PATHMUSTEXIST;if(!GetSaveFileNameW(&o))return;Handle f(CreateFileW(name,GENERIC_WRITE,0,nullptr,CREATE_ALWAYS,FILE_ATTRIBUTE_NORMAL,nullptr));if(!f){MessageBoxW(mainWindow,L"未保存，可直接复制报告。",Title,MB_OK|MB_ICONWARNING);return;}DWORD n{};const unsigned short bom=0xFEFF;bool ok=WriteFile(f.value,&bom,2,&n,nullptr)&&n==2;DWORD bytes=(DWORD)(finalReport.size()*sizeof(wchar_t));ok=ok&&WriteFile(f.value,finalReport.data(),bytes,&n,nullptr)&&n==bytes;MessageBoxW(mainWindow,ok?L"报告已保存，可手动发给开发者。":L"保存失败，请复制报告。",Title,MB_OK|MB_ICONINFORMATION);}
static void Copy(){if(!OpenClipboard(mainWindow))return;HGLOBAL h=GlobalAlloc(GMEM_MOVEABLE,(finalReport.size()+1)*sizeof(wchar_t));if(h){void* p=GlobalLock(h);if(p){memcpy(p,finalReport.c_str(),(finalReport.size()+1)*sizeof(wchar_t));GlobalUnlock(h);EmptyClipboard();if(!SetClipboardData(CF_UNICODETEXT,h))GlobalFree(h);}else GlobalFree(h);}CloseClipboard();}
static LRESULT CALLBACK Wnd(HWND hwnd,UINT msg,WPARAM w,LPARAM l){
    switch(msg){
    case WM_CREATE:{mainWindow=hwnd;dpi=(int)GetDpiForWindow(hwnd);if(dpi<=0)dpi=96;
        font=CreateFontW(-D(17),0,0,0,FW_NORMAL,FALSE,FALSE,FALSE,DEFAULT_CHARSET,OUT_DEFAULT_PRECIS,CLIP_DEFAULT_PRECIS,CLEARTYPE_QUALITY,DEFAULT_PITCH,L"Microsoft YaHei UI");
        headerFont=CreateFontW(-D(21),0,0,0,FW_BOLD,FALSE,FALSE,FALSE,DEFAULT_CHARSET,OUT_DEFAULT_PRECIS,CLIP_DEFAULT_PRECIS,CLEARTYPE_QUALITY,DEFAULT_PITCH,L"Microsoft YaHei UI");
        Ctrl(L"STATIC",L"八爪鱼4 · 2.4G 原生输入验证",0,22,15,690,31,0,0,headerFont);
        intro=Ctrl(L"STATIC",L"① 仅连接八爪鱼4原装接收器，手柄屏幕选 DInput（接收器图标）。\r\n② 保持手柄现有板载配置。退出空间站、Pad2Wheel、Steam和其他手柄工具；不要更改体感映射或升级固件。\r\n③ 点开始，按画面引导操作约40秒。本工具不会改你的配置或启用 vJoy。",0,22,51,700,106);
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
            if(!notification){SetWindowTextW(progress,L"无法订阅设备变更，已拒绝查询。");return 0;}
            ResetEvent(cancelEvent);ResetEvent(decisionEvent);approved=false;active=true;SetWorking(true);
            worker=std::thread([]{try{Run();}catch(...){auto t=new std::wstring(L"诊断异常结束。已停止后续请求；本报告无法确认尝试次数。");if(!PostMessageW(mainWindow,MSG_DONE,0,(LPARAM)t))delete t;}});return 0;
        }
        if(LOWORD(w)==2&&active.load()){SetEvent(cancelEvent);SetWindowTextW(progress,L"正在结束，请稍候…");return 0;}
        if(LOWORD(w)==3&&!active.load())Copy();if(LOWORD(w)==4&&!active.load())Save();return 0;
    case MSG_TEXT:{auto p=(std::wstring*)l;if(!Cancelled())SetWindowTextW(progress,p->c_str());delete p;return 0;}
    case MSG_APPROVE:
        if(!Cancelled()){
            int a=MessageBoxW(hwnd,L"已核实唯一的 Flydigi DInput 厂商接口。是否允许本次发送最多3次相同的 05 EC 身份读取（仅在首个未回复时重试）？\r\n只读取型号、固件和连接方式；确认普通八爪鱼4后才观察原生输入。不改任何配置、固件或模式。",Title,MB_YESNO|MB_ICONQUESTION|MB_DEFBUTTON2);
            approved=a==IDYES&&!Cancelled();
        }
        if(!approved.load())SetEvent(cancelEvent);SetEvent(decisionEvent);return 0;
    case MSG_DONE:{auto p=(std::wstring*)l;finalReport=*p;delete p;active=false;SetWindowTextW(dataBox,finalReport.c_str());SetWindowTextW(progress,L"检测已结束。请复制或保存报告，发给开发者即可。\r\n不自动联网、不启用游戏输出。");SetWorking(false);return 0;}
    case WM_DEVICECHANGE:
        if(active.load()&&(w==DBT_DEVICEARRIVAL||w==DBT_DEVICEREMOVECOMPLETE)&&l){auto p=(DEV_BROADCAST_HDR*)l;if(p->dbch_devicetype==DBT_DEVTYP_DEVICEINTERFACE){auto d=(DEV_BROADCAST_DEVICEINTERFACE_W*)l;auto name=Up(d->dbcc_name);if(Includes(name,L"HID#VID_04B4&PID_2412"))SetEvent(cancelEvent);}}
        return TRUE;
    case WM_CLOSE:if(active.load()){SetEvent(cancelEvent);SetWindowTextW(progress,L"正在结束，完成后再关闭。");return 0;}DestroyWindow(hwnd);return 0;
    case WM_DESTROY:if(notification)UnregisterDeviceNotification(notification);if(font)DeleteObject(font);if(headerFont)DeleteObject(headerFont);if(backdrop)DeleteObject(backdrop);if(fieldBrush)DeleteObject(fieldBrush);PostQuitMessage(0);return 0;
    }
    return DefWindowProcW(hwnd,msg,w,l);
}
int WINAPI wWinMain(HINSTANCE instance,HINSTANCE,LPWSTR args,int show){
    if(args&&wcscmp(args,L"--selftest")==0)return SelfTest();if(args&&wcscmp(args,L"--native-no-device")==0)return NativeNoDevice();
    Handle single(CreateMutexW(nullptr,TRUE,L"Local\\FlydigiApex4.NativeDiagnostic.Single"));if(!single||GetLastError()==ERROR_ALREADY_EXISTS)return 1;
    Handle cancel(CreateEventW(nullptr,TRUE,FALSE,nullptr)),decision(CreateEventW(nullptr,TRUE,FALSE,nullptr));if(!cancel||!decision)return 1;cancelEvent=cancel.value;decisionEvent=decision.value;
    SetProcessDPIAware();dpi=(int)GetDpiForSystem();if(dpi<=0)dpi=96;
    HidD_GetHidGuid(&hidGuid);WNDCLASSW c{};c.hInstance=instance;c.lpfnWndProc=Wnd;c.hbrBackground=(HBRUSH)(COLOR_WINDOW+1);c.lpszClassName=L"NativeApex4Diagnostic";c.hCursor=LoadCursorW(nullptr,IDC_ARROW);c.hIcon=LoadIconW(nullptr,IDI_APPLICATION);if(!RegisterClassW(&c))return 1;
    DWORD style=WS_OVERLAPPED|WS_CAPTION|WS_SYSMENU|WS_MINIMIZEBOX;RECT r{0,0,D(744),D(527)};AdjustWindowRectEx(&r,style,FALSE,0);
    HWND h=CreateWindowW(c.lpszClassName,Title,style,CW_USEDEFAULT,CW_USEDEFAULT,r.right-r.left,r.bottom-r.top,nullptr,nullptr,instance,nullptr);if(!h)return 1;ShowWindow(h,show);UpdateWindow(h);
    MSG msg{};while(GetMessageW(&msg,nullptr,0,0)>0){TranslateMessage(&msg);DispatchMessageW(&msg);}if(worker.joinable()){SetEvent(cancelEvent);worker.join();}return (int)msg.wParam;
}
