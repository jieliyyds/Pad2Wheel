using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using G7Probe;

// Native libraries below are fixed Windows system modules, not package/CWD DLLs.

namespace G7Pro;

// Transient PnP identifiers are used only for local correlation; exported strings
// contain model IDs and report-local ordinals, never path/container/serial data.
internal static unsafe class InputDiagnosticInventory
{
    internal sealed record Node(string Id, string Parent, Guid Group, string Service, string Name, string[] Hardware, uint? Problem);
    internal sealed record Id(string Bus, string Vid, string Pid, string Mi, string Collection)
    {
        public override string ToString() => $"{Bus} VID={Vid} PID={Pid} MI={Mi} COL={Collection}";
    }
    private static readonly Regex IdPart = new(@"(?i)(?:VID_|VID&0002)([0-9A-F]{4})[&_](?:PID_|PID&)([0-9A-F]{4})(?=[&#\\]|$)",RegexOptions.CultureInvariant);
    private static readonly Regex MiPart = new(@"(?i)&MI_([0-9A-F]{2})(?=[&#\\]|$)",RegexOptions.CultureInvariant);
    private static readonly Regex ColPart = new(@"(?i)&COL([0-9A-F]{2})(?=[&#\\]|$)",RegexOptions.CultureInvariant);
    private static readonly Regex UsagePart = new(@"(?i)^HID_DEVICE_UP:([0-9A-F]{4})_U:([0-9A-F]{4})$",RegexOptions.CultureInvariant);
    private static string FixedGroup(Match m,int n=1) => m.Success ? m.Groups[n].Value.ToUpperInvariant() : "--";
    internal static Id ParseId(string value)
    {
        var v=(value??"").Replace('#','\\');
        if(v.StartsWith(@"\\?\",StringComparison.Ordinal))v=v[4..];
        var parts=v.Split('\\');
        string bus=parts[0].ToUpperInvariant() switch { "USB"=>"USB","HID"=>"HID","BTHENUM"=>"BTHENUM","BTHLEDEVICE"=>"BTHLEDEVICE","XUSB"=>"XUSB","XBOXGIP"=>"XBOXGIP","ROOT"=>"ROOT","SWD"=>"SWD",_=>"unknown"};
        string model=parts.Length>=2 ? parts[1] : "";
        var match=IdPart.Match(model);
        return new(bus,FixedGroup(match),FixedGroup(match,2),FixedGroup(MiPart.Match(model)),FixedGroup(ColPart.Match(model)));
    }
    private static string InstanceFromInterface(string path)
    {
        if(path == null || !path.StartsWith(@"\\?\",StringComparison.Ordinal))return null;
        string[] p=path[4..].Split('#');
        if(p.Length!=4 || !Guid.TryParse(p[3],out _))return null;
        return string.Join('\\',p.Take(3));
    }
    private static string[] Usages(Node n) => (n.Hardware??[]).Select(x=>UsagePart.Match(x)).Where(m=>m.Success)
        .Select(m=>FixedGroup(m)+":"+FixedGroup(m,2)).Distinct().Order().ToArray();
    private static string PublicService(string s) => (s??"").ToLowerInvariant() switch
    {
        "dc1-controller"=>"dc1-controller","xusb21"=>"xusb21","xusb22"=>"xusb22","xboxgip"=>"xboxgip",
        "hidusb"=>"hidusb","hidbth"=>"hidbth","hidclass"=>"hidclass","usbccgp"=>"usbccgp",
        "winusb"=>"winusb","vjoy"=>"vjoy","bthleenum"=>"bthleenum", _=>"unknown/other"
    };
    private static bool ControllerService(string s) => PublicService(s) is "dc1-controller" or "xusb21" or "xusb22" or "xboxgip" or "vjoy";
    // Do not export arbitrary user-editable friendly names, even if part of a
    // matching name. Known tokens become fixed family labels instead.
    private static string ConnectionEvidence(Id id) => (id.Bus,id.Vid,id.Pid) switch
    {
        ("USB","3537","10FC") => "GameSir G7 Pro 天王星 8K，已知 2.4G 接收器型号（存在不等于体感已连接）",
        ("USB","3537","1004" or "109C") => "GameSir G7 Pro，已知 2.4G 接收器型号（存在不等于手柄配对）",
        ("BTHENUM" or "BTHLEDEVICE",_,_) => "Windows 蓝牙枚举节点（未确认与当前手柄绑定）",
        ("USB",_,_) => "USB 总线，直连与无线接收器未区分",
        _ => "接口节点；物理传输未知，请参照父节点"
    };
    internal static string PublicName(string s)
    {
        s??="";
        if(Regex.IsMatch(s,@"(?i)G7[ -]*Pro[ -]*8K|G7[ -]*Pro.*天王星")) return "GameSir G7 Pro 8K";
        if(Regex.IsMatch(s,@"(?i)G7[ -]*Pro"))return "GameSir G7 Pro";
        if(Regex.IsMatch(s,@"(?i)GameSir|盖世小鸡"))return "GameSir";
        if(Regex.IsMatch(s,@"(?i)Flydigi|Direwolf|IceWolf|Vader|飞智"))return "Flydigi";
        if(Regex.IsMatch(s,@"(?i)DualSense|DualShock|PlayStation"))return "PlayStation";
        if(Regex.IsMatch(s,@"(?i)Xbox|XInput|XUSB"))return "Xbox / XInput";
        if(Regex.IsMatch(s,@"(?i)vJoy"))return "vJoy";
        if(Regex.IsMatch(s,@"(?i)joystick|game[ -]*pad|game[ -]*controller|游戏控制器|游戏手柄"))return "通用游戏控制器";
        return "未确认/未导出原始名称";
    }
    private static bool GameUsage(string u)=>u is "0001:0004" or "0001:0005" or "0001:0008";
    private static bool VendorKnown(Id i)=>i.Vid is "3537" or "37D7" || (i.Vid=="04B4" && i.Pid=="2412");
    private static bool Candidate(Node n)
    {
        var id=ParseId(n.Id);
        return VendorKnown(id) || ControllerService(n.Service) || Usages(n).Any(GameUsage) ||
            (id.Bus is "USB" or "HID" or "BTHENUM" or "BTHLEDEVICE" or "XBOXGIP" or "XUSB" &&
              PublicName(n.Name)!="未确认/未导出原始名称");
    }
    internal sealed class Inventory
    {
        private readonly Node[] shown;
        private readonly Dictionary<string,int> ordinals;
        internal Inventory(IEnumerable<Node> nodes) {
            var all=nodes.DistinctBy(n=>n.Id,StringComparer.OrdinalIgnoreCase).ToDictionary(n=>n.Id,StringComparer.OrdinalIgnoreCase);
            var selected=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var node in all.Values.Where(Candidate)) {
                Node n=node;
                for(int i=0;i<16 && n!=null;i++) {
                    var model=ParseId(n.Id);
                    // Do not expose arbitrary hub, host or system ancestry.
                    if(i>0 && (model.Bus is not ("USB" or "HID" or "BTHENUM" or "BTHLEDEVICE" or "XUSB" or "XBOXGIP") || model.Vid=="--"))break;
                    if(!selected.Add(n.Id))break;
                    n=n.Parent!=null && all.TryGetValue(n.Parent,out var parent)?parent:null;
                }
            }
            Total=selected.Count;
            shown=selected.Select(k=>all[k]).OrderBy(n=>ParseId(n.Id).Vid=="3537"?0:1)
                .ThenBy(n=>ParseId(n.Id).ToString(),StringComparer.Ordinal).ThenBy(n=>n.Id,StringComparer.OrdinalIgnoreCase).Take(80).ToArray();
            ordinals=shown.Select((n,i)=>(n.Id,i)).ToDictionary(x=>x.Id,x=>x.i+1,StringComparer.OrdinalIgnoreCase);
        }
        internal int Total {get;}
        internal string Link(string path)
        {
            string instance=InstanceFromInterface(path);
            return instance!=null && ordinals.TryGetValue(instance,out var n) ? "#"+n : "未确认";
        }
        internal string[] Lines()
        {
            var result=new List<string>{$"PnP 相关候选节点：{Total}（当前连接，非已支持清单）"};
            var groups=new Dictionary<Guid,int>();
            foreach(var n in shown) {
                string group="未知";
                if(n.Group!=Guid.Empty && n.Group!=new Guid("00000000-0000-0000-ffff-ffffffffffff")) {
                    if(!groups.TryGetValue(n.Group,out int g)){g=groups.Count+1;groups.Add(n.Group,g);}
                    group=g.ToString();
                }
                string parent=n.Parent!=null&&ordinals.TryGetValue(n.Parent,out int p)?"#"+p:"未知/未列出";
                string usage=string.Join(",",Usages(n));
                result.Add($"#{ordinals[n.Id]} {ParseId(n.Id)}；连接线索={ConnectionEvidence(ParseId(n.Id))}；名称类别（仅名称线索）={PublicName(n.Name)}；服务={PublicService(n.Service)}；HID Usage={(usage==""?"未知":usage)}；设备组={group}；父节点={parent}；PnP 问题码={n.Problem?.ToString()??"未知"}");
            }
            if(Total>shown.Length)result.Add("候选过多，仅列前 80 个。");
            if(Total==0)result.Add("未发现相关 PnP 节点。");
            return result.ToArray();
        }
    }
    internal static string[] Capture(Action<string[]> publish = null)
    {
        var lines=new List<string>{"本次导出时的只读实时检测（与首页缓存、启动/游戏输出结果分开）："};
        void Checkpoint()=>publish?.Invoke(lines.ToArray());
        Checkpoint();
        Inventory inventory=null;
        try { inventory=new Inventory(ReadNodes());lines.AddRange(inventory.Lines()); }
        catch { lines.Add("PnP 枚举：失败或不可访问（不代表没有控制器）。"); }
        lines.Add("设备组和父节点用于本次报告内关联，不是唯一身份；XInput 槽位无法仅凭数量对应物理设备。");
        Checkpoint();
        try { lines.AddRange(RawHid(inventory)); } catch {lines.Add("Raw Input HID：读取失败或不可访问。");}
        Checkpoint();
        for(uint i=0;i<4;i++) {
            try { lines.Add(XInputSlot(i)); }
            catch {lines.Add($"XInput 槽位 {i}：接口读取失败。");}
        }
        Checkpoint();
        try { lines.AddRange(G7GameInput.PassiveDiagnostic(inventory)); } catch {lines.Add("GameInput v3：枚举失败或不可访问。");}
        Checkpoint();
        try { lines.AddRange(VJoyStatus()); } catch {lines.Add("vJoy：组件或状态读取失败（非输出测试）。");}
        Checkpoint();
        try {
            using var h=HidHide.Open();
            var rules=h.Read();
            string allowed="未知";
            try { allowed=(rules.Apps.Contains(HidHide.NativePath(Environment.ProcessPath),StringComparer.OrdinalIgnoreCase)!=rules.Inverse)?"是":"否"; }catch{}
            lines.Add($"HidHide：已读规则；active={rules.Active}；有隐藏设备={rules.Devices.Length>0}；已知 vJoy 位于隐藏名单={rules.KnownVJoyListed}（未检测实际游戏可见性）；P2W 路径允许={allowed}");
        } catch {
            try { using var key=Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\HidHide");lines.Add("HidHide："+(key!=null?"已注册，规则不可读":"未找到服务记录")); }catch{lines.Add("HidHide：状态不可读。");}
        }
        lines.Add("未进行主动陀螺仪、按键/扳机映射或游戏输出验证；Raw Input 是 HID 枚举，不等于 DirectInput 绑定实测。");
        Checkpoint();
        return lines.ToArray();
    }

    private static IEnumerable<Node> ReadNodes()
    {
        const uint present=0x100;
        for(int retry=0;retry<2;retry++){
            if(CM_Get_Device_ID_List_SizeW(out uint length,null,present)!=0 || length is <1 or >1048576)continue;
            var data=new char[length];
            fixed(char* p=data)if(CM_Get_Device_ID_ListW(null,p,length,present)!=0)continue;
            // Read USB/HID/game nodes only; avoid spending time on unrelated systems.
            var result=new List<Node>();
            foreach(string id in new string(data).Split('\0',StringSplitOptions.RemoveEmptyEntries)){
                var model=ParseId(id);
                if(model.Bus is not ("USB" or "HID" or "BTHENUM" or "BTHLEDEVICE" or "XUSB" or "XBOXGIP" or "ROOT" or "SWD"))continue;
                if(CM_Locate_DevNodeW(out uint dev,id,0)!=0)continue;
                string name=Property(dev,0xD).FirstOrDefault()??Property(dev,1).FirstOrDefault()??"";
                string service=Property(dev,5).FirstOrDefault()??"";
                string[] hardware=Property(dev,2).Concat(Property(dev,3)).ToArray();
                string parent=null;
                if(CM_Get_Parent(out uint p,dev,0)==0){
                    var sb=new StringBuilder(512);
                    if(CM_Get_Device_IDW(p,sb,sb.Capacity,0)==0)parent=sb.ToString();
                }
                var key=new DevPropertyKey{Fmtid=new Guid("8C7ED206-3F8A-4827-B3AB-AE9E1FAEFC6C"),Pid=2};
                byte[] bytes=new byte[16]; uint count=16;
                Guid container=CM_Get_DevNode_PropertyW(dev,ref key,out uint type,bytes,ref count,0)==0&&type==13&&count==16?new Guid(bytes):Guid.Empty;
                uint? problem=CM_Get_DevNode_Status(out _,out uint code,dev,0)==0?code:null;
                result.Add(new(id,parent,container,service,name,hardware,problem));
            }
            return result;
        }
        throw new InvalidOperationException();
    }
    private static string[] Property(uint node,uint prop) {
        byte[] bytes=new byte[8192];uint size=(uint)bytes.Length;
        if(CM_Get_DevNode_Registry_PropertyW(node,prop,out uint type,bytes,ref size,0)!=0 || type is not (1 or 7) || size>bytes.Length || size%2!=0)return [];
        return Encoding.Unicode.GetString(bytes,0,(int)size).Split('\0',StringSplitOptions.RemoveEmptyEntries);
    }
    [StructLayout(LayoutKind.Sequential)]private struct DevPropertyKey{internal Guid Fmtid;internal uint Pid;}
    [DllImport("cfgmgr32.dll", CharSet=CharSet.Unicode,ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint CM_Get_Device_ID_List_SizeW(out uint size,string filter,uint flags);
    [DllImport("cfgmgr32.dll", CharSet=CharSet.Unicode,ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint CM_Get_Device_ID_ListW(string filter,char* list,uint size,uint flags);
    [DllImport("cfgmgr32.dll", CharSet=CharSet.Unicode,ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint CM_Locate_DevNodeW(out uint node,string id,uint flags);
    [DllImport("cfgmgr32.dll", CharSet=CharSet.Unicode,ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint CM_Get_Device_IDW(uint node,StringBuilder id,int size,uint flags);
    [DllImport("cfgmgr32.dll",ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint CM_Get_Parent(out uint parent,uint node,uint flags);
    [DllImport("cfgmgr32.dll", CharSet=CharSet.Unicode,ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint CM_Get_DevNode_Registry_PropertyW(uint node,uint property,out uint type,[Out] byte[] buffer,ref uint size,uint flags);
    [DllImport("cfgmgr32.dll", CharSet=CharSet.Unicode,ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint CM_Get_DevNode_PropertyW(uint node,ref DevPropertyKey key,out uint type,[Out] byte[] buffer,ref uint size,uint flags);
    [DllImport("cfgmgr32.dll",ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint CM_Get_DevNode_Status(out uint status,out uint problem,uint node,uint flags);

    [StructLayout(LayoutKind.Sequential)]private struct RawDevice{internal nint Handle;internal uint Type;}
    [StructLayout(LayoutKind.Explicit,Size=32)]private struct RawInfo
    {
        [FieldOffset(0)]internal uint Size;
        [FieldOffset(4)]internal uint Type;
        [FieldOffset(8)]internal uint Vendor;
        [FieldOffset(12)]internal uint Product;
        [FieldOffset(16)]internal uint Revision;
        [FieldOffset(20)]internal ushort UsagePage;
        [FieldOffset(22)]internal ushort Usage;
    }
    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint GetRawInputDeviceList(RawDevice* devices,ref uint count,uint size);
    [DllImport("user32.dll",ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint GetRawInputDeviceInfoW(nint dev,uint cmd,void* data,ref uint size);
    private static string[] RawHid(Inventory inventory)
    {
        for(int retry=0;retry<2;retry++){
            uint count=0,size=(uint)sizeof(RawDevice);
            if(GetRawInputDeviceList(null,ref count,size)==uint.MaxValue || count>4096)continue;
            if(count==0)return ["Raw Input HID：没有节点。"];
            var devices=new RawDevice[count];
            fixed(RawDevice* p=devices)if(GetRawInputDeviceList(p,ref count,size)==uint.MaxValue || count>devices.Length)continue;
            var result=new List<string>();
            int unknown=0;
            foreach(var d in devices.Take((int)count).Where(x=>x.Type==2)){
                var info=new RawInfo{Size=(uint)sizeof(RawInfo)};uint bytes=info.Size;
                if(GetRawInputDeviceInfoW(d.Handle,0x2000000b,&info,ref bytes)==uint.MaxValue || info.Type!=2){unknown++;continue;}
                if(!(info.Vendor is 0x3537 or 0x37D7 || info.Vendor==0x04B4 && info.Product==0x2412 || info.UsagePage==1 && info.Usage is 4 or 5 or 8))continue;
                string link="未确认";uint chars=0;
                if(GetRawInputDeviceInfoW(d.Handle,0x20000007,null,ref chars)!=uint.MaxValue&&chars is >0 and <=32768){
                    char[] path=new char[chars];
                    fixed(char* c=path)if(GetRawInputDeviceInfoW(d.Handle,0x20000007,c,ref chars)!=uint.MaxValue)
                        link=inventory?.Link(new string(path).TrimEnd('\0'))??"未确认";
                }
                if(result.Count<80)result.Add($"Raw HID VID={info.Vendor:X4} PID={info.Product:X4} REV={info.Revision:X4} Usage={info.UsagePage:X4}:{info.Usage:X4} PnP={link}");
            }
            return new[]{$"Raw Input HID：相关接口 {result.Count}（最多列 80），元数据读取失败 {unknown}。"}.Concat(result).ToArray();
        }
        throw new InvalidOperationException();
    }

    // Preserve numeric return codes from the prior BAT without reading exported
    // button values. Type/subtype/flags are capabilities, not live state.
    [StructLayout(LayoutKind.Sequential,Size=16)]private struct XState { }
    [StructLayout(LayoutKind.Explicit,Size=20)]private struct XCapa
    {
        [FieldOffset(0)]internal byte Type;
        [FieldOffset(1)]internal byte Subtype;
        [FieldOffset(2)]internal ushort Flags;
    }
    [DllImport("xinput1_4.dll",ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint XInputGetState(uint slot,out XState state);
    [DllImport("xinput1_4.dll",ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint XInputGetCapabilities(uint slot,uint flags,out XCapa capabilities);
    private static string XInputSlot(uint slot)
    {
        uint rc=XInputGetState(slot,out _);
        if(rc!=0)return $"XInput 槽位 {slot}："+(rc==1167?"未连接":"读取失败")+$"；code={rc}";
        try {
            uint cap=XInputGetCapabilities(slot,0,out var c);
            return cap==0?$"XInput 槽位 {slot}：可读；code=0；type={c.Type} subtype={c.Subtype} flags=0x{c.Flags:X4}":
                $"XInput 槽位 {slot}：可读；code=0；能力读取失败 code={cap}";
        }catch{return $"XInput 槽位 {slot}：可读；code=0；能力查询接口不可用";}
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate bool VEnabled();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate bool VMatch(out ushort dll,out ushort driver);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int VStatus(uint id);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate bool VAxis(uint id,uint usage);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate bool VRange(uint id,uint usage,out int value);
    private static string[] VJoyStatus(){
        nint module=DesktopVJoy.Instance.Module;
        T Get<T>(string symbol) where T:Delegate=>Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(module,symbol));
        var result=new List<string>();
        bool enabled=Get<VEnabled>("vJoyEnabled")();bool match=Get<VMatch>("DriverMatch")(out ushort dll,out ushort driver);
        result.Add($"vJoy：enabled={enabled} DLL={dll:X4} Driver={driver:X4} match={match}（要求 0222）");
        try {
            int status=Get<VStatus>("GetVJDStatus")(1);
            result.Add($"vJoy 设备1状态="+(status switch{0=>"本进程持有",1=>"空闲可用",2=>"被占用",3=>"不存在",_=>"未知"}));
            if(enabled && status is >=0 and <=2){
                foreach(uint axis in new uint[]{0x30,0x31,0x32}){
                    bool exists=Get<VAxis>("GetVJDAxisExist")(1,axis);
                    bool valid=exists&&Get<VRange>("GetVJDAxisMin")(1,axis,out int min)&&Get<VRange>("GetVJDAxisMax")(1,axis,out int max)&&min>=0&&max>min;
                    result.Add($"vJoy {(char)('X'+axis-0x30)} 轴存在={exists} 范围有效={valid}");
                }
                result.Add($"vJoy 按钮数={Get<VStatus>("GetVJDButtonNumber")(1)}");
                try {int ffb=Get<VStatus>("IsDeviceFfb")(1);result.Add("vJoy FFB 能力："+(ffb==0?"关闭":ffb==1?"开启":"未知")+"（仅设备标识能力，不是物理反馈）");}
                catch {result.Add("vJoy FFB 能力：未知（SDK 接口不可用）。");}
                try {result.Add($"vJoy 离散 POV 数={Get<VStatus>("GetVJDDiscPovNumber")(1)}");}catch{result.Add("vJoy 离散 POV 数：未知。");}
            }
        }catch{result.Add("vJoy 设备能力：部分读取失败。");}
        try
        {
            const string key=@"System\CurrentControlSet\Control\MediaProperties\PrivateProperties\Joystick\OEM\VID_1234&PID_BEAD";
            string Mark(RegistryKey root){using var k=root.OpenSubKey(key,false);return k?.GetValue("OEMData") is byte[] data&&data.Length>0?(data[0]&0x40)!=0?"已标记":"未标记":"无数据";}
            result.Add("vJoy 赛车标记：HKCU="+Mark(Registry.CurrentUser)+"；HKLM="+Mark(Registry.LocalMachine)+"（只读，非游戏识别确认）");
        }catch{result.Add("vJoy 赛车标记：未知。");}
        return result.ToArray();
    }

    internal static bool VerifyFixtures()
    {
        const string root=@"USB\VID_3537&PID_10FC\secret-serial";
        const string hid=@"HID\VID_3537&PID_10FC&MI_01&COL02\secret-child";
        const string other=@"USB\VID_AAAA&PID_BBBB\test-user";
        const string keyboard=@"HID\VID_1234&PID_4567\test-user";
        const string known=@"USB\VID_3537&PID_1004\secret2";
        Guid group=Guid.NewGuid();
        var x=new Inventory([new(root,null,group,"usbccgp","G7 Pro 8K secret-user",[],0),
            new(hid,root,group,"hidusb","custom private-user",["HID_DEVICE_UP:0001_U:0005"],0),
            new(other,null,Guid.Empty,"xusb22","custom private-user",[],null),
            new(keyboard,null,Guid.Empty,"hidusb","unknown",["HID_DEVICE_UP:0001_U:0006"],0),
            new(known,null,Guid.NewGuid(),"dc1-controller","G7 Pro",[],0)]);
        string text=string.Join("\n",x.Lines());
        return x.Total==4 && text.Contains("PID=10FC")&&text.Contains("MI=01 COL=02")&&text.Contains("VID=AAAA PID=BBBB")&&text.Contains("PID=1004")&&
            text.Contains("0001:0005")&&!text.Contains("PID=4567")&&!text.Contains("secret")&&!text.Contains("private-user")&&!text.Contains("test-user")&&
            !text.Contains(group.ToString())&& x.Link(@"\\?\HID#VID_3537&PID_10FC&MI_01&COL02#secret-child#{4d1e55b2-f16f-11cf-88cb-001111000030}").StartsWith("#")&&
            x.Link("unproven")=="未确认"&&new Inventory([]).Total==0&&ParseId(@"HID\UNRELATED\VID_3537&PID_10FC").Vid=="--";
    }
}

internal sealed unsafe partial class G7GameInput
{
    // Separate read-only discovery, does not call original G7 Open/Discover,
    // acquire a device, set focus policy, select a binding, or read state values.
    internal static string[] PassiveDiagnostic(InputDiagnosticInventory.Inventory inventory)
    {
        if(!Environment.Is64BitProcess)return ["GameInput v3：需要 x64。"];
        nint api=CreateRuntime();
        if(api==0)return ["GameInput v3：运行时不可用。"];
        try {
            int callbacks=0,metadataFailed=0;
            var endpoints=new Dictionary<nint,string>();
            DeviceCallback visit=(_,_,dev,_,status,_)=>{
                if(dev==0)return;
                Interlocked.Increment(ref callbacks);
                lock(endpoints){
                    if((status & Connected)==0){endpoints.Remove(dev);return;}
                    try{
                        DeviceInfo* info=null;
                        if(((delegate* unmanaged[Stdcall]<nint,DeviceInfo**,int>)Method(dev,3))(dev,&info)<0 || info==null){metadataFailed++;return;}
                        string link=inventory?.Link(Marshal.PtrToStringUTF8(info->Path))??"未确认";
                        var labels=ReadGenericLabels(info);
                        string summary=labels==null?"轴/按钮/帽标签未提供":$"轴={labels.Axes.Length} 按钮={labels.Buttons.Length} 帽={labels.Switches.Length}；{labels.Describe()}";
                        if(endpoints.Count<32||endpoints.ContainsKey(dev))
                            endpoints[dev]=$"GameInput VID={info->Vendor:X4} PID={info->Product:X4} REV={info->Revision:X4} Usage={info->UsagePage:X4}:{info->UsageId:X4} kinds=0x{info->Supported:X8}；PnP={link}；{summary}";
                    }catch{metadataFailed++;}
                }
            };
            bool complete=true;
            try{ObserveCallbacks(api,visit,default);}
            catch{complete=false;}
            lock(endpoints)return new[]{$"GameInput v3：枚举完成={complete}；回调={callbacks}；当前候选={endpoints.Count}（最多 32）；元数据失败={metadataFailed}。"}.Concat(endpoints.Values.Order()).ToArray();
        }finally{Marshal.Release(api);}
    }
}
