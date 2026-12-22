using Microsoft.Win32;
using System.Runtime.InteropServices;
using System.Text;
using G7Probe;
namespace G7Pro;
internal sealed unsafe class NativeProbe : IDisposable
{
    private const uint Controller=0xE, Connected=1, AsyncEnumeration=1, Background=0x40, DiscoveryKinds=Controller;
    private static readonly Guid InterfaceId = new("20EFC1C7-5D9A-43BA-B26F-B807FA48609C");
    private static readonly object RuntimeLock = new();
    private static nint runtime;
    private nint input, device;
    private string root="";
    internal GenericControllerLabels Labels {get;private set;}
    internal ushort Vendor, Product;
    internal uint Kinds;
    internal static NativeProbe Open()
    {
        if(!Environment.Is64BitProcess || !OperatingSystem.IsWindows())throw new UserIssue("需要 Windows x64。");
        if(!DeviceTopology.PresentGameSirReceivers().Contains((ushort)0x109C))throw new UserIssue("未发现 109C 接收器。");
        var p=new NativeProbe();
        try {
            p.input=CreateRuntime();
            if(p.input==0)throw new UserIssue("GameInput v3 不可用。");
            using var discovery=new G7Discovery(Marshal.AddRef,Marshal.Release);
            DeviceCallback visit=(_,_,dev,_,state,_)=>{
              if(dev==0)return;
              if((state & Connected)==0){discovery.Disconnected(dev);return;}
              try{
                DeviceInfo* i=null;
                if(((delegate* unmanaged[Stdcall]<nint,DeviceInfo**,int>)Method(dev,3))(dev,&i)<0 || i==null)return;
                if((i->Supported & 6)!=6)return;
                var path=DeviceTopology.GameSirReceiver(Marshal.PtrToStringUTF8(i->Path));
                if(path!=null)discovery.Connected(dev,path);
              }catch{discovery.Fault();}
            };
            ObserveCallbacks(p.input,visit,default);
            var result=discovery.Take(default);
            p.device=result.Device;p.root=result.PhysicalRoot;
            DeviceInfo* info=null;
            if(((delegate* unmanaged[Stdcall]<nint,DeviceInfo**,int>)Method(p.device,3))(p.device,&info)<0 || info==null ||
                !string.Equals(DeviceTopology.GameSirReceiver(Marshal.PtrToStringUTF8(info->Path)),p.root,StringComparison.OrdinalIgnoreCase))
                throw new UserIssue("接收器核对失败。");
            p.Labels=ReadGenericLabels(info);
            p.Vendor=info->Vendor;p.Product=info->Product;p.Kinds=info->Supported;
            if(p.Labels==null)throw new UserIssue("没有可读取的通用控制器元数据。");
            ((delegate* unmanaged[Stdcall]<nint,uint,void>)Method(p.input,16))(p.input,Background);
            return p;
        }catch{p.Dispose();throw;}
    }
    internal bool Read(out Sample sample)
    {
      sample=null;
      if(device==0 || (((delegate* unmanaged[Stdcall]<nint,uint>)Method(device,5))(device)&Connected)==0)return false;
      nint reading=0;
      if(((delegate* unmanaged[Stdcall]<nint,uint,nint,nint*,int>)Method(input,4))(input,Controller,device,&reading)<0 || reading==0)return false;
      try{
        uint a=((delegate* unmanaged[Stdcall]<nint,uint>)Method(reading,6))(reading);
        uint b=((delegate* unmanaged[Stdcall]<nint,uint>)Method(reading,8))(reading);
        uint c=((delegate* unmanaged[Stdcall]<nint,uint>)Method(reading,10))(reading);
        if(a!=Labels.Axes.Length || b!=Labels.Buttons.Length || c!=Labels.Switches.Length)return false;
        var av=new float[a];var bv=new byte[b];var sv=new int[c];
        fixed(float* ap=av)fixed(byte* bp=bv)fixed(int* sp=sv){
          if(((delegate* unmanaged[Stdcall]<nint,uint,float*,uint>)Method(reading,7))(reading,a,ap)!=a ||
             ((delegate* unmanaged[Stdcall]<nint,uint,byte*,uint>)Method(reading,9))(reading,b,bp)!=b ||
             (c>0 && ((delegate* unmanaged[Stdcall]<nint,uint,int*,uint>)Method(reading,11))(reading,c,sp)!=c))return false;
        }
        if(av.Any(x=>!float.IsFinite(x)||x<0||x>1) || bv.Any(x=>x>1)||sv.Any(x=>x<0||x>8))return false;
        sample=new(av,bv,sv);return true;
      }finally{Marshal.Release(reading);}
    }
    internal bool StillSame(){
      if(device==0)return false;
      DeviceInfo* info=null;
      return (((delegate* unmanaged[Stdcall]<nint,uint>)Method(device,5))(device)&Connected)!=0 &&
          ((delegate* unmanaged[Stdcall]<nint,DeviceInfo**,int>)Method(device,3))(device,&info)>=0 && info!=null &&
          string.Equals(DeviceTopology.GameSirReceiver(Marshal.PtrToStringUTF8(info->Path)),root,StringComparison.OrdinalIgnoreCase);
    }
    public void Dispose(){if(device!=0){Marshal.Release(device);device=0;}if(input!=0){Marshal.Release(input);input=0;}}
    private static void ObserveCallbacks(nint api, DeviceCallback visit, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        ObserveCallbacks(api, visit, cancel,
            Marshal.GetDelegateForFunctionPointer<RegisterDeviceCallback>(Method(api, 8)),
            Marshal.GetDelegateForFunctionPointer<UnregisterCallback>(Method(api, 12)));
    }

    private static void ObserveCallbacks(nint api, DeviceCallback visit, CancellationToken cancel,
        RegisterDeviceCallback register, UnregisterCallback unregister, Action<CancellationToken> fixtureWait = null)
    {
        cancel.ThrowIfCancellationRequested();
        ulong callbackToken = 0;
        try
        {
            int hr = register(api, 0, DiscoveryKinds, Connected, AsyncEnumeration, 0, visit, out callbackToken);
            if (hr < 0 || callbackToken == 0)
            {
                ProbeLog.Noop($"G7 GameInput registration failed: HRESULT=0x{hr:X8} valid_token={callbackToken != 0}");
                throw new UserIssue("GameInput 没能核对手柄或它的物理连接。没有输出。");
            }
            // BlockingEnumeration can return zero while GameInput is still discovering PnP nodes.
            // Keep the subscription alive for a complete observation window, never choose the first arrival.
            G7Discovery.ObserveWindow(cancel, fixtureWait);
        }
        finally
        {
            try
            {
                // Always called from the owning worker, never from a GameInput callback.
                // v3 drains any active invocation before this method returns.
                if (callbackToken != 0 && unregister(api, callbackToken) == 0)
                {
                    ProbeLog.Noop("G7 GameInput callback unregister did not find a registration");
                    throw new UserIssue("GameInput 没能核对手柄或它的物理连接。没有输出。");
                }
            }
            finally { GC.KeepAlive(visit); }
        }
    }

    private static GenericControllerLabels ReadGenericLabels(DeviceInfo* info)
    {
        var c=info->ControllerInfo;
        if(c==null || c->AxisCount>64 || c->ButtonCount>128 || c->SwitchCount>16)return null;
        var axis=c->AxisLabels==null ? Enumerable.Repeat(-1,(int)c->AxisCount).ToArray() :
            new ReadOnlySpan<int>(c->AxisLabels,(int)c->AxisCount).ToArray();
        var buttons=c->ButtonLabels==null ? Enumerable.Repeat(-1,(int)c->ButtonCount).ToArray() :
            new ReadOnlySpan<int>(c->ButtonLabels,(int)c->ButtonCount).ToArray();
        var switches=new GenericSwitchLabels[c->SwitchCount];
        for(int i=0;i<switches.Length;i++)
        {
            if(c->SwitchInfo==null){switches[i]=new(-1,Enumerable.Repeat(-1,8).ToArray());continue;}
            var sw=c->SwitchInfo+i;
            switches[i]=new(sw->Kind,new ReadOnlySpan<int>(sw->Labels,8).ToArray());
        }
        return new(axis,buttons,switches);
    }

    private static nint CreateRuntime()
    {
        lock (RuntimeLock)
        {
            if (runtime != 0) return Initialize(runtime);
            // Microsoft documents System32 and the machine-wide 32-bit-registry
            // RedistDir. Do not probe the current/extracted/working folder.
            var paths = new List<string> { Path.Combine(Environment.SystemDirectory, "GameInputRedist.dll"),
                Path.Combine(Environment.SystemDirectory, "GameInput.dll") };
            using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32);
            using var registry = machine.OpenSubKey(@"SOFTWARE\Microsoft\GameInput");
            if (registry?.GetValue("RedistDir", null, RegistryValueOptions.DoNotExpandEnvironmentNames) is string dir &&
                Path.IsPathFullyQualified(dir) && !dir.StartsWith(@"\\", StringComparison.Ordinal))
            {
                string canonical = Path.GetFullPath(dir);
                string[] allowed = [Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                    Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)];
                if (allowed.Any(parent => parent.Length != 0 &&
                    canonical.StartsWith(Path.TrimEndingDirectorySeparator(parent) + Path.DirectorySeparatorChar,
                        StringComparison.OrdinalIgnoreCase)))
                    paths.Insert(1, Path.Combine(canonical, "GameInputRedist.dll"));
            }
            foreach (string path in paths)
            {
                nint module = LoadLibraryExW(path, 0, 0x900); // DLL directory and System32 only
                if (module == 0) continue;
                nint source = Initialize(module);
                if (source != 0) { runtime = module; return source; }
                FreeLibrary(module);
            }
            return 0;
        }
    }

    private static nint Initialize(nint module)
    {
        if (!NativeLibrary.TryGetExport(module, "GameInputInitialize", out nint entry)) return 0;
        Guid iid = InterfaceId;
        nint result = 0;
        return ((delegate* unmanaged[Stdcall]<Guid*, nint*, int>)entry)(&iid, &result) < 0 ? 0 : result;
    }

    private static nint Method(nint receiver, int index) => ((nint**)receiver)[0][index];

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void DeviceCallback(ulong token, nint context, nint device, ulong timestamp, uint current, uint previous);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int RegisterDeviceCallback(nint api, nint device, uint inputKind, uint statusFilter,
        uint enumerationKind, nint context, DeviceCallback visit, out ulong token);

    // Windows x64 C++ bool is a byte, not an HRESULT or Win32 BOOL.
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate byte UnregisterCallback(nint api, ulong token);

    [StructLayout(LayoutKind.Sequential)]
    private struct DeviceInfo
    {
        internal ushort Vendor, Product, Revision, UsagePage, UsageId;
        private fixed ushort Versions[8];
        private fixed byte AppLocalIds[64];
        private uint Family;
        internal uint Supported;
        private uint Motors, SystemButtons;
        private Guid ContainerId;
        private nint DisplayName;
        internal nint Path;
        private nint KeyboardInfo, MouseInfo, SensorsInfo;
        internal ControllerInfo* ControllerInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ControllerInfo
    {
        internal uint AxisCount;
        internal int* AxisLabels;
        internal uint ButtonCount;
        internal int* ButtonLabels;
        internal uint SwitchCount;
        internal SwitchInfo* SwitchInfo;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct SwitchInfo
    {
        internal fixed int Labels[8];
        internal int Kind;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GamepadState
    {
        internal uint Buttons;
        internal float LeftTrigger, RightTrigger, LX, LY, RX, RY;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint LoadLibraryExW(string name, nint file, uint flags);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool FreeLibrary(nint module);

    private static class DeviceTopology
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct InterfaceData { internal uint Size; internal Guid Class; internal uint Flags; internal nint Reserved; }
        [StructLayout(LayoutKind.Sequential)]
        private struct DevInfo { internal uint Size; internal Guid Class; internal uint Node; internal nint Reserved; }

        internal static HashSet<ushort> PresentGameSirReceivers()
        {
            const uint filter = 0x101; // CM_GETIDLIST_FILTER_ENUMERATOR | CM_GETIDLIST_FILTER_PRESENT
            if (CM_Get_Device_ID_List_SizeW(out uint chars, "USB", filter) != 0 || chars is < 2 or > 262144)
                return [];
            char[] ids = new char[chars];
            fixed (char* data = ids)
                if (CM_Get_Device_ID_ListW("USB", data, chars, filter) != 0) return [];
            var result = new HashSet<ushort>();
            foreach (string id in new string(ids).Split('\0', StringSplitOptions.RemoveEmptyEntries))
            {
                if (TargetIdentity.OwnPhysicalDevice(id, 0x109C)) result.Add(0x109C);
                if (TargetIdentity.OwnPhysicalDevice(id, 0x6701) ||
                    id.StartsWith(TargetIdentity.HardwareId(0x6701) + @"&MI_00", StringComparison.OrdinalIgnoreCase))
                    result.Add(0x6701);
            }
            return result;
        }

        internal static string GameSirReceiver(string path)
        {
            if (string.IsNullOrEmpty(path) || !path.StartsWith(@"\\?\", StringComparison.Ordinal)) return null;
            nint list = SetupDiCreateDeviceInfoList(0, 0);
            if (list == -1) return null;
            try
            {
                InterfaceData deviceInterface = new() { Size = (uint)sizeof(InterfaceData) };
                if (!SetupDiOpenDeviceInterfaceW(list, path, 0, ref deviceInterface)) return null;
                DevInfo deviceInfo = new() { Size = (uint)sizeof(DevInfo) };
                SetupDiGetDeviceInterfaceDetailW(list, ref deviceInterface, 0, 0, out uint size, ref deviceInfo);
                if (size is < 8 or > 32768) return null;
                nint detail = Marshal.AllocHGlobal((int)size);
                try
                {
                    Marshal.WriteInt32(detail, 8); // SP_DEVICE_INTERFACE_DETAIL_DATA_W, Windows x64.
                    if (!SetupDiGetDeviceInterfaceDetailW(list, ref deviceInterface, detail, size, out _, ref deviceInfo))
                        return null;
                }
                finally { Marshal.FreeHGlobal(detail); }
                uint node = deviceInfo.Node;
                for (int depth = 0; depth < 16; depth++)
                {
                    var id = new StringBuilder(256);
                    if (CM_Get_Device_IDW(node, id, id.Capacity, 0) != 0) return null;
                    string instance = id.ToString();
                    if (TargetIdentity.OwnPhysicalDevice(instance, 0x109C))
                    {
                        byte[] service = new byte[256];
                        uint bytes = (uint)service.Length;
                        if (CM_Get_DevNode_Registry_PropertyW(node, 5, out uint type, service, ref bytes, 0) != 0 ||
                            type != 1 || bytes < 2 || bytes > service.Length) return null;
                        return Encoding.Unicode.GetString(service, 0, (int)bytes).TrimEnd('\0')
                            .Equals("dc1-controller", StringComparison.OrdinalIgnoreCase) ? instance : null;
                    }
                    if (CM_Get_Parent(out uint parent, node, 0) != 0 || parent == node) return null;
                    node = parent;
                }
                return null;
            }
            finally { SetupDiDestroyDeviceInfoList(list); }
        }

        [DllImport("setupapi.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern nint SetupDiCreateDeviceInfoList(nint cls, nint hwnd);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern bool SetupDiOpenDeviceInterfaceW(nint set, string path, uint flags, ref InterfaceData data);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern bool SetupDiGetDeviceInterfaceDetailW(nint set, ref InterfaceData iface,
            nint detail, uint bufferSize, out uint required, ref DevInfo device);
        [DllImport("setupapi.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern bool SetupDiDestroyDeviceInfoList(nint set);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern uint CM_Get_Device_ID_List_SizeW(out uint size, string filter, uint flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern uint CM_Get_Device_ID_ListW(string filter, char* list, uint size, uint flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern uint CM_Get_Device_IDW(uint node, StringBuilder id, int capacity, uint flags);
        [DllImport("cfgmgr32.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern uint CM_Get_Parent(out uint parent, uint node, uint flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern uint CM_Get_DevNode_Registry_PropertyW(uint node, uint property, out uint type,
            [Out] byte[] value, ref uint size, uint flags);
    }
}
