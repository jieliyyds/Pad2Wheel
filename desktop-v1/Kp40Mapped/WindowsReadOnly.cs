#nullable enable
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Kp40Mapped;

// Zero-access HID metadata handle only. No vendor frame, feature report, process write, service action,
// configuration, virtual device, or network operation. CM metadata and the
// ordinary documented XInput read API only.
internal interface ISlotReader
{
    uint Get(uint index, out SlotState state);
}
[StructLayout(LayoutKind.Sequential)]
internal struct SlotState
{
    internal uint Packet;
    internal ushort Keys;
    internal byte LT, RT;
    internal short LX, LY, RX, RY;
}
internal sealed class WindowsSlotReader : ISlotReader
{
    [DllImport("xinput1_4.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint XInputGetState(uint index, out SlotState state);
    public uint Get(uint index, out SlotState state) => XInputGetState(index, out state);
}
internal static class UniqueSlot
{
    internal static bool Read(ISlotReader reader, Func<long> clock, out int slot, out SlotState one, out long at)
    {
        slot = -1; one = default; at=-1; bool ok = true; int present = 0;
        // Every logical slot once, even when an early fault or duplicate
        // appears. The one candidate supplies all channels from the same read.
        for (uint i = 0; i < 4; ++i)
        {
            uint result = reader.Get(i, out var state);
            if (result == 1167) continue;
            if (result != 0) { ok = false; continue; }
            if (++present == 1) { slot = (int)i; one = state; at=clock(); }
        }
        if (ok && present == 1 && at>=0) return true;
        slot = -1; one = default; at=-1; return false;
    }
}

// Pure unambiguous topology policy; the OS metadata host below supplies it.
internal readonly record struct NodeEvidence(string Id, string Root, string Service);
internal static class ExactTopology
{
    internal static string HardwarePart(string id) => id.Split('\\') is { Length: >= 2 } parts ? parts[1] : "";
    internal static bool Token(string part, string token)
    {
        int p = part.IndexOf(token, StringComparison.OrdinalIgnoreCase);
        return p >= 0 && (p == 0 || part[p-1] == '&') &&
            (p+token.Length == part.Length || part[p+token.Length] == '&');
    }
    internal static bool Model(string id) => Token(HardwarePart(id), "VID_20BC&PID_5127");
    private static bool Usb(string id) => id.StartsWith(@"USB\", StringComparison.OrdinalIgnoreCase);
    private static bool Relevant(string id) => new[] {"USB","HID","BTHENUM","BTHLEDEVICE","XUSB","XBOXGIP"}
        .Contains(id.Split('\\')[0], StringComparer.OrdinalIgnoreCase);
    internal static bool KnownOther(string id)
    {
        if (Model(id) || !Relevant(id)) return false;
        string hw = HardwarePart(id).ToUpperInvariant();
        return new[] {"VID_20BC&PID_","VID_20DD&PID_","VID_3537&PID_","VID&000220BC_PID&","VID&000220DD_PID&","VID&00023537_PID&"}
            .Any(hw.Contains);
    }
    internal static bool GamingService(string service) =>
        new[] {"XUSB","XUSB21","XUSB22","DC1-CONTROLLER","XBOXGIP","VIGEMBUS","VXBOX","VIRTUALXINPUT"}
        .Contains(service.ToUpperInvariant());
    internal static bool VirtualXbox(string id) =>
        new[] {"VIGEMBUS","VIRTUALGAMEPAD","VIRTUALXINPUT","ROOT\\XBOX","NEFARIUS\\VIGEM"}
        .Any(id.ToUpperInvariant().Contains);
    internal static bool ExplicitOtherController(string id)=>!Model(id)&&Relevant(id)&&
        (HardwarePart(id).Contains("&IG_",StringComparison.OrdinalIgnoreCase)||
         id.StartsWith(@"XUSB\",StringComparison.OrdinalIgnoreCase)||
         id.StartsWith(@"XBOXGIP\",StringComparison.OrdinalIgnoreCase));
    internal static bool NeedsOtherService(string id)
    {
        // An unknown ordinary slot can still be virtual; this is detection
        // of specific conflicts, never a direct proof XInput belongs to root.
        var hw = HardwarePart(id);
        return Relevant(id) && (Usb(id) || hw.Contains("&IG_", StringComparison.OrdinalIgnoreCase) ||
             id.StartsWith(@"XUSB\",StringComparison.OrdinalIgnoreCase) || id.StartsWith(@"XBOXGIP\",StringComparison.OrdinalIgnoreCase));
    }
    internal static string? PhysicalRoot(IReadOnlyList<string> chain)
    {
        string? highest = null; var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string id in chain)
        {
            if (string.IsNullOrEmpty(id) || !seen.Add(id)) return null;
            if (!Model(id))
            {
                var hw = HardwarePart(id).ToUpperInvariant();
                return Usb(id) && !hw.Contains("VID_20BC") && !hw.Contains("VID_20DD") &&
                   (hw.Contains("ROOT_HUB") || hw.Contains("VID_") && hw.Contains("PID_")) ? highest : null;
            }
            if (!new[] {"USB","HID","XUSB","XBOXGIP"}.Contains(id.Split('\\')[0],StringComparer.OrdinalIgnoreCase)) return null;
            if (Usb(id) && !HardwarePart(id).Contains("&MI_",StringComparison.OrdinalIgnoreCase))
                highest = id.ToUpperInvariant();
        }
        return null;
    }
    internal static bool Select(IReadOnlyList<NodeEvidence> nodes, IReadOnlyCollection<string> hardwareIds, out string root)
    {
        root = ""; int mi0=0,mi1=0; bool physical=false;
        foreach (var n in nodes)
        {
            if (!Model(n.Id))
            {
                if (KnownOther(n.Id) || VirtualXbox(n.Id) || ExplicitOtherController(n.Id) || GamingService(n.Service)) return false;
                continue;
            }
            if (string.IsNullOrEmpty(n.Root) || (root.Length != 0 && !root.Equals(n.Root,StringComparison.OrdinalIgnoreCase))) return false;
            root = n.Root;
            if (n.Id.Equals(root,StringComparison.OrdinalIgnoreCase)) physical = true;
            if (Usb(n.Id) && Token(HardwarePart(n.Id),"MI_00"))
            {
                if (!new[] {"XUSB","XUSB21","XUSB22"}.Contains(n.Service.ToUpperInvariant())) return false;
                ++mi0;
            }
            if (Usb(n.Id) && Token(HardwarePart(n.Id),"MI_01")) ++mi1;
        }
        return physical && mi0==1 && mi1==1 && hardwareIds.Any(x => x.Equals(@"USB\VID_20BC&PID_5127&REV_0100",StringComparison.OrdinalIgnoreCase));
    }
}
internal readonly record struct ReadResult(Snapshot? Sample, string Failure);
internal sealed class WindowsReadOnly(ISlotReader? slots = null) : IReadOnlyMappedInput
{
    internal static long Milliseconds(long hostTicks)=>Stopwatch.GetElapsedTime(0,hostTicks).Ticks / TimeSpan.TicksPerMillisecond;
    internal static long Now => Milliseconds(Stopwatch.GetTimestamp());
    private readonly ISlotReader reader = slots ?? new WindowsSlotReader();

    public ReadResult Read()
    {
        if (!OperatingSystem.IsWindows()) return new(null, "需要 Windows");
        try
        {
            if (Busy()) return new(null,"先正常退出北通客户端、更新工具和其他 Pad2Wheel 实例；不强制结束");
            if (!Metadata(out string root,out string path)) return new(null,"未确认唯一北通原装接收器拓扑 / REV0100 / MI01 描述符 / XUSB 服务，或存在冲突");
            long hostTicks=-1;
            if (!UniqueSlot.Read(reader,()=>Milliseconds(hostTicks=Stopwatch.GetTimestamp()),out int slot,out var state,out long at)) return new(null,"XInput 槽缺失、冲突或读取失败");
            if (!Metadata(out string afterRoot,out string afterPath) || !root.Equals(afterRoot,StringComparison.OrdinalIgnoreCase) ||
                !path.Equals(afterPath,StringComparison.OrdinalIgnoreCase) || Busy()) return new(null,"读取期间设备拓扑发生变化，已停止");
            static string Fingerprint(string s)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s.ToUpperInvariant())));
            // The API does NOT disclose the corresponding device path. Never
            // upgrade this inference into DirectPhysicalBinding.
            return new(new(new(Fingerprint(root),Fingerprint(path),slot,BindingProof.UniqueTopologyInference),at,state.Packet,state.LX,state.LT,state.RT,state.Keys,hostTicks),"");
        }
        catch (Exception) { return new(null,"Windows 只读设备枚举失败，已停止"); }
    }
    private static bool Busy()
    {
        Process[] processes = Process.GetProcesses();
        try
        {
            foreach (Process p in processes)
            {
                if(p.Id==Environment.ProcessId)continue;
                string name = p.ProcessName.ToUpperInvariant();
                if (name is "BETOPGAME" or "AIPAN70" or "BETOPFIRMWAREEXT" or "BOOTCOMMANDER" or "PAD2WHEEL" or "G7PRO" or "G7PRO.MOTION" or "KP40-MAPPED-TRIAL" or "KP40-MAPPED-TRIAL-V2" or "KP40-MAPPED-TRIAL-V3" or "KP40-STEERING-DIAGNOSTIC-V8" or "KP40-SIXAXIS-DIAGNOSTIC") return true;
                if (name.StartsWith("BETOP") && new[] {"UPDATE","UPGRADE","FIRMWARE","FLASH"}.Any(name.Contains)) return true;
            }
            return false;
        }
        finally { foreach (Process p in processes) p.Dispose(); }
    }
    private static bool Metadata(out string root,out string path)
    {
        root = "";path="";
        if (!Present(out var ids)) return false;
        var nodes = new List<NodeEvidence>(); string[]? hardware = null; string? inferredRoot = null;
        var paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);HidGuid(out Guid hid);
        foreach (string id in ids)
        {
            bool target=ExactTopology.Model(id);
            if (!target)
            {
                if (ExactTopology.KnownOther(id) || ExactTopology.VirtualXbox(id) || ExactTopology.ExplicitOtherController(id)) return false;
                if (ExactTopology.NeedsOtherService(id) && Locate(out uint other,id,0)==0 &&
                    Registry(other,5,out var service) && service.Length==1 && ExactTopology.GamingService(service[0])) return false;
                continue;
            }
            if (Locate(out uint current,id,0)!=0 || !Chain(current,out var chain)) return false;
            string? physical=ExactTopology.PhysicalRoot(chain);
            if (physical is null || inferredRoot!=null && !physical.Equals(inferredRoot,StringComparison.OrdinalIgnoreCase)) return false;
            if (inferredRoot==null)
            {
                inferredRoot=physical;
                if (Locate(out uint rootNode,physical,0)!=0 || !Registry(rootNode,2,out hardware)) return false;
            }
            string svc="";
            if (id.StartsWith(@"USB\",StringComparison.OrdinalIgnoreCase) && ExactTopology.Token(ExactTopology.HardwarePart(id),"MI_00"))
            {
                if (!Registry(current,5,out var service) || service.Length!=1) return false;
                svc=service[0];
            }
            if(ExactTopology.Token(ExactTopology.HardwarePart(id),"MI_01"))
            {
                if(!Interfaces(hid,id,out var links))return false;
                foreach(string link in links)
                {
                    if(!ExactPath(link))return false;
                    paths.Add(link);
                }
            }
            nodes.Add(new(id,physical,svc));
        }
        if(hardware==null || !ExactTopology.Select(nodes,hardware,out root) || paths.Count!=1)return false;
        path=paths.Single();return Descriptor(path);
    }
    private static bool Present(out string[] ids)
    {
        ids=[];
        for(int attempt=0;attempt<3;++attempt)
        {
            if(ListSize(out uint count,null,0x100)!=0 || count is <1 or >1048576) return false;
            var buffer=new char[count];
            uint code=List(null,buffer,count,0x100);
            if(code==26) continue; // CR_BUFFER_SMALL
            if(code!=0 || buffer[^1]!='\0') return false;
            ids=new string(buffer).Split('\0',StringSplitOptions.RemoveEmptyEntries);return true;
        }
        return false;
    }
    private static bool Chain(uint node,out List<string> ids)
    {
        ids=[];var seen=new HashSet<uint>();
        for(int i=0;i<32;++i)
        {
            if(!seen.Add(node) || IdSize(out uint length,node,0)!=0 || length is <1 or >4096) return false;
            var buffer=new char[length+1];if(Id(node,buffer,(uint)buffer.Length,0)!=0 || buffer[^1]!='\0') return false;
            string id=new string(buffer).TrimEnd('\0').ToUpperInvariant();ids.Add(id);
            if(!ExactTopology.Model(id))return true;
            if(Parent(out node,node,0)!=0)return false;
        }
        return false;
    }
    private static bool Registry(uint node,uint property,out string[] strings)
    {
        strings=[];
        var bytes=new byte[property==2?65536:1024];uint size=(uint)bytes.Length;
        if(Property(node,property,out uint type,bytes,ref size,0)!=0 || size<2 || size>bytes.Length || size%2!=0 || type is not (1 or 7)) return false;
        string value=Encoding.Unicode.GetString(bytes,0,(int)size);
        if(!value.EndsWith('\0') || type==7 && !value.EndsWith("\0\0",StringComparison.Ordinal)) return false;
        strings=value.Split('\0',StringSplitOptions.RemoveEmptyEntries);return strings.Length!=0;
    }


    private static bool ExactPath(string path)
    {
        const string prefix=@"\\?\HID#";
        if(!path.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))return false;
        int end=path.IndexOf('#',prefix.Length);if(end<0)return false;
        string hw=path[prefix.Length..end];
        return ExactTopology.Token(hw,"VID_20BC&PID_5127")&&ExactTopology.Token(hw,"MI_01")&&
            !hw.Contains("&IG_",StringComparison.OrdinalIgnoreCase);
    }
    private static bool Interfaces(Guid guid,string instance,out string[] paths)
    {
        paths=[];
        for(int i=0;i<3;++i)
        {
            if(InterfaceSize(out uint count,ref guid,instance,0)!=0||count is <1 or >65536)return false;
            var buffer=new char[count];uint code=InterfaceList(ref guid,instance,buffer,count,0);
            if(code==26)continue;
            if(code!=0||buffer[^1]!='\0')return false;
            paths=new string(buffer).Split('\0',StringSplitOptions.RemoveEmptyEntries);return true;
        }
        return false;
    }
    // Same read-only Windows HID metadata ABI as the existing 8K inventory,
    // narrowed to the V8 verified KP40 descriptor. DesiredAccess is ZERO;
    // report contents, outputs and feature requests are never read or sent.
    [StructLayout(LayoutKind.Sequential)] private struct Attributes
    { internal uint Size; internal ushort Vendor,Product,Version; }
    [StructLayout(LayoutKind.Explicit,Size=64)] private struct Caps
    {
        [FieldOffset(0)] internal ushort Usage; [FieldOffset(2)] internal ushort Page;
        [FieldOffset(4)] internal ushort Input; [FieldOffset(6)] internal ushort Output;
        [FieldOffset(8)] internal ushort Feature;
        [FieldOffset(46)] internal ushort Buttons; [FieldOffset(48)] internal ushort Values;
    }
    [StructLayout(LayoutKind.Explicit,Size=72)] private struct Field
    { [FieldOffset(0)] internal ushort Page; [FieldOffset(2)] internal byte ReportId; }
    private static bool Descriptor(string path)
    {
        using var handle=MetadataHandle(path,0,3,0,3,0,0);
        if(handle.IsInvalid)return false;
        Attributes attributes=new(){Size=(uint)Marshal.SizeOf<Attributes>()};
        if(HidAttributes(handle,ref attributes)==0||attributes.Vendor!=0x20BC||attributes.Product!=0x5127||attributes.Version!=0x0100)return false;
        if(HidPreparsed(handle,out nint data)==0||data==0)return false;
        try
        {
            if(HidCaps(data,out Caps c)!=0x110000||c.Page!=0x00FF||c.Usage!=3||c.Input!=64||c.Output!=64||c.Feature!=0||
                c.Buttons>256||c.Values>256)return false;
            var buttons=new Field[c.Buttons];var values=new Field[c.Values];ushort b=c.Buttons,v=c.Values;
            if((b!=0&&HidButtons(0,buttons,ref b,data)!=0x110000)||(v!=0&&HidValues(0,values,ref v,data)!=0x110000)||
                b>buttons.Length||v>values.Length||b+v==0)return false;
            return buttons.Take(b).Concat(values.Take(v)).All(field=>field.Page==0x00FF&&field.ReportId==2);
        }
        finally {HidFree(data);}
    }
    [DllImport("cfgmgr32.dll",EntryPoint="CM_Get_Device_Interface_List_SizeW",CharSet=CharSet.Unicode,ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint InterfaceSize(out uint size,ref Guid guid,string id,uint flags);
    [DllImport("cfgmgr32.dll",EntryPoint="CM_Get_Device_Interface_ListW",CharSet=CharSet.Unicode,ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint InterfaceList(ref Guid guid,string id,[Out] char[] buffer,uint size,uint flags);
    [DllImport("kernel32.dll",EntryPoint="CreateFileW",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern SafeFileHandle MetadataHandle(string path,uint access,uint sharing,nint security,uint creation,uint flags,nint template);
    [DllImport("hid.dll",EntryPoint="HidD_GetHidGuid",ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern void HidGuid(out Guid guid);
    [DllImport("hid.dll",EntryPoint="HidD_GetAttributes",ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern byte HidAttributes(SafeFileHandle handle,ref Attributes attributes);
    [DllImport("hid.dll",EntryPoint="HidD_GetPreparsedData",ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern byte HidPreparsed(SafeFileHandle handle,out nint data);
    [DllImport("hid.dll",EntryPoint="HidD_FreePreparsedData",ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern byte HidFree(nint data);
    [DllImport("hid.dll",EntryPoint="HidP_GetCaps",ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int HidCaps(nint data,out Caps caps);
    [DllImport("hid.dll",EntryPoint="HidP_GetButtonCaps",ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int HidButtons(int type,[Out] Field[] fields,ref ushort count,nint data);
    [DllImport("hid.dll",EntryPoint="HidP_GetValueCaps",ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int HidValues(int type,[Out] Field[] fields,ref ushort count,nint data);

    [DllImport("cfgmgr32.dll",EntryPoint="CM_Get_Device_ID_List_SizeW",CharSet=CharSet.Unicode,ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint ListSize(out uint size,string? filter,uint flags);
    [DllImport("cfgmgr32.dll",EntryPoint="CM_Get_Device_ID_ListW",CharSet=CharSet.Unicode,ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint List(string? filter,[Out] char[] buffer,uint size,uint flags);
    [DllImport("cfgmgr32.dll",EntryPoint="CM_Locate_DevNodeW",CharSet=CharSet.Unicode,ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint Locate(out uint node,string id,uint flags);
    [DllImport("cfgmgr32.dll",EntryPoint="CM_Get_Parent",ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint Parent(out uint parent,uint node,uint flags);
    [DllImport("cfgmgr32.dll",EntryPoint="CM_Get_Device_ID_Size",ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint IdSize(out uint length,uint node,uint flags);
    [DllImport("cfgmgr32.dll",EntryPoint="CM_Get_Device_IDW",CharSet=CharSet.Unicode,ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint Id(uint node,[Out] char[] buffer,uint capacity,uint flags);
    [DllImport("cfgmgr32.dll",EntryPoint="CM_Get_DevNode_Registry_PropertyW",CharSet=CharSet.Unicode,ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint Property(uint node,uint property,out uint type,[Out] byte[] bytes,ref uint size,uint flags);
}
