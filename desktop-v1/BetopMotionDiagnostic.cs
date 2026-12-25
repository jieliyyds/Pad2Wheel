using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using G7Probe;
using G7Pro.Extensions;
using Microsoft.Win32.SafeHandles;

namespace G7Pro;

// Experimental KP40 2.4G diagnostic, NOT an input provider. Only model IDs
// backed by public Linux input records are considered; even these IDs are
// candidates (5125/5127 are shared with KP20A). No write access, feature
// reports, pairing, rumble, firmware, vJoy or inferred gyro offsets/units.
internal static class BetopMotionDiagnostic
{
    internal static bool IsCandidate(ushort vid,ushort pid) => vid==0x20DD && pid is 0x5127 or 0x5145 or 0x5146 or 0x5154 or 0x5155 or 0x515B or 0x515C or 0x515D or 0x515E or 0x5169 or 0x516A ||
        vid==0x20BC && pid is 0x5125 or 0x5127 or 0x5145 or 0x5146 or 0x5154 or 0x5155 or
            0x515B or 0x515C or 0x515D or 0x515E or 0x5169 or 0x516A;
    private static bool IsCandidate(InputDiagnosticInventory.Id id) =>
        ushort.TryParse(id.Vid,NumberStyles.HexNumber,CultureInfo.InvariantCulture,out var v) &&
        ushort.TryParse(id.Pid,NumberStyles.HexNumber,CultureInfo.InvariantCulture,out var p) && IsCandidate(v,p);
    internal static bool CandidatePath(string path)
    {
        if(path==null || !path.StartsWith(@"\\?\HID#VID_",StringComparison.OrdinalIgnoreCase) ||
            path.Contains("&IG_",StringComparison.OrdinalIgnoreCase))return false;
        var instance=InputDiagnosticInventory.InstanceFromInterface(path);
        return instance!=null&&IsCandidate(InputDiagnosticInventory.ParseId(instance));
    }

    // A 20BC:5127 controller can expose USB\VID_20BC&PID_5127 (hidusb,
    // no MI) below MI_00 (xusb22), with both underneath the real USB
    // composite parent (usbccgp). "No MI" alone is not a physical root.
    // Continue to the highest same VID/PID USB node before a confirmed
    // non-BETOP USB ancestor. Do not conflate distinct roots with the same
    // model or matching Windows Container ID.
    private sealed record RootResolution(InputDiagnosticInventory.Node Root,string Code);
    private static RootResolution Root(InputDiagnosticInventory.Node current,
        IReadOnlyDictionary<string,InputDiagnosticInventory.Node> map)
    {
        if(current==null)return new(null,"InterfaceNodeMissing");
        var model=InputDiagnosticInventory.ParseId(current.Id);
        if(!IsCandidate(model))return new(null,"CandidateIdNotKnown");
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        InputDiagnosticInventory.Node highest=null;
        for(int depth=0;depth<32;depth++)
        {
            if(!seen.Add(current.Id))return new(null,"AncestorCycle");
            var id=InputDiagnosticInventory.ParseId(current.Id);
            if(id.Bus is "BTHENUM" or "BTHLEDEVICE")return new(null,"BluetoothAncestor");
            if(id.Vid!=model.Vid||id.Pid!=model.Pid)
            {
                // A present non-BETOP USB hub/root marks the boundary of
                // this candidate's physical tree; stop at the last proven
                // same-model USB ancestor, not the low HID alias.
                if(id.Bus=="USB"&&id.Vid is not ("20BC" or "20DD")&&
                    (id.Vid!="--"&&id.Pid!="--"||current.Id.StartsWith(@"USB\ROOT_HUB",StringComparison.OrdinalIgnoreCase)))
                    return highest==null?new(null,"UsbRootMissing"):new(highest,"VerifiedUsbRoot");
                return new(null,"AncestorModelConflict");
            }
            if(id.Bus is not ("USB" or "HID" or "XUSB" or "XBOXGIP"))
                return new(null,"NonUsbAncestor");
            if(id.Bus=="USB"&&id.Mi=="--")highest=current;
            if(current.Parent==null||!map.TryGetValue(current.Parent,out var parent))
                return new(null,"AncestorChainIncomplete");
            current=parent;
        }
        return new(null,"AncestorDepthExceeded");
    }
    private static InputDiagnosticInventory.Node[] DistinctRoots(IEnumerable<InputDiagnosticInventory.Node> nodes)
        =>nodes.Where(n=>n!=null).DistinctBy(n=>n.Id,StringComparer.OrdinalIgnoreCase).ToArray();

    // The gate returns specific, fixed failure reasons, never device instance
    // IDs (paths/serials) or arbitrary native text. A true extra physical
    // root is still ambiguous even when both expose the same VID/PID/group.
    private static string[] GateReasons(HomeInputScan scan,bool phone,RootResolution[] resolutions,Endpoint[] endpoints)
    {
        var reasons=new List<string>();
        var roots=DistinctRoots(resolutions.Select(x=>x.Root));
        if(phone)reasons.Add("PhoneSteeringActive：请先关闭手机转向。");
        if(!scan.Complete)reasons.Add("DeviceScanIncomplete：本次设备枚举未完成。");
        if(!scan.XInputComplete)reasons.Add("XInputScanIncomplete：XInput 逻辑槽枚举未完成。");
        if(scan.Slots.Length>1)reasons.Add($"MultipleXInputSlots：检测到 {scan.Slots.Length} 个可读 XInput 槽。");
        if(scan.Receivers.Length>0)reasons.Add($"OtherG7ReceiversPresent：检测到 {scan.Receivers.Length} 个其他 G7 候选接收器。");
        if(roots.Length==0)reasons.Add("NoVerifiedUsbRoot：没有确认目标物理 USB 祖先。");
        if(roots.Length>1)reasons.Add($"MultiplePhysicalUsbRoots：检测到 {roots.Length} 个独立物理 USB 祖先，不凭相同型号或设备组并为一只手柄。");
        foreach(var g in resolutions.Where(x=>x.Root==null).GroupBy(x=>x.Code).OrderBy(x=>x.Key))
            reasons.Add($"CandidateTopologyIncomplete：{g.Key}，{g.Count()} 个候选节点。");
        foreach(var e in endpoints.Where(e=>e.Topology.Root==null))
            reasons.Add($"InterfaceTopologyUnproven：接口 #{e.Number} {e.Topology.Code}。");
        foreach(var e in endpoints.Where(e=>e.Topology.Root!=null&&!roots.Any(r=>string.Equals(r.Id,e.Topology.Root.Id,StringComparison.OrdinalIgnoreCase))))
            reasons.Add($"InterfaceRootMismatch：接口 #{e.Number} 祖先不在本次候选物理根中。");
        return [..reasons];
    }

    [StructLayout(LayoutKind.Sequential)] private struct Attributes
    { internal uint Size;internal ushort Vendor,Product,Version; }
    [StructLayout(LayoutKind.Explicit,Size=64)] private struct Caps
    {
        [FieldOffset(0)]internal ushort Usage;[FieldOffset(2)]internal ushort Page;
        [FieldOffset(4)]internal ushort Input;[FieldOffset(6)]internal ushort Output;
        [FieldOffset(8)]internal ushort Feature;
        [FieldOffset(46)]internal ushort InputButtons;[FieldOffset(48)]internal ushort InputValues;
    }
    [StructLayout(LayoutKind.Explicit,Size=72)] private struct Field
    { [FieldOffset(0)]internal ushort Page;[FieldOffset(2)]internal byte Id; }
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("hid.dll")]private static extern byte HidD_GetAttributes(SafeFileHandle h,ref Attributes a);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("hid.dll")]private static extern byte HidD_GetPreparsedData(SafeFileHandle h,out nint data);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("hid.dll")]private static extern byte HidD_FreePreparsedData(nint data);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("hid.dll")]private static extern int HidP_GetCaps(nint data,out Caps caps);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("hid.dll")]private static extern int HidP_GetValueCaps(int type,[Out] Field[] fields,ref ushort count,nint data);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("hid.dll")]private static extern int HidP_GetButtonCaps(int type,[Out] Field[] fields,ref ushort count,nint data);
    private const int Ok=0x00110000,MaxReport=128,MaxInterfaces=8,MaxIds=8,MaxSamples=4096;
    private sealed record Descriptor(Attributes Id,Caps Caps,byte[] ReportIds,bool FieldSafe,bool FieldsKnown)
    {
        internal bool SampleEligible => FieldSafe&&FieldsKnown&&ReportIds.Length is >0 and <=MaxIds&&
            Caps.Input is >=2 and <=MaxReport&&AllowedPage(Caps.Page);
        internal string Label => $"VID={Id.Vendor:X4} PID={Id.Product:X4} REV={Id.Version:X4} Usage={Caps.Page:X4}:{Caps.Usage:X4} 输入/输出/Feature长度={Caps.Input}/{Caps.Output}/{Caps.Feature} 输入报告ID="+
            (FieldsKnown?string.Join(",",ReportIds.Select(x=>$"0x{x:X2}")):"未知")+"；"+(SampleEligible?"合格只读候选":"仅元数据，不读取输入");
        internal bool SameInput(Descriptor other)=>other!=null&&other.Id.Vendor==Id.Vendor&&other.Id.Product==Id.Product&&
            other.Id.Version==Id.Version&&other.Caps.Page==Caps.Page&&other.Caps.Usage==Caps.Usage&&
            other.Caps.Input==Caps.Input&&other.ReportIds.SequenceEqual(ReportIds)&&other.SampleEligible;
    }
    // 0x00FF is documented on real KP40B battery/command collections; it is
    // unusual, but not the same as standard 0xFF00 vendor space.
    private static bool AllowedPage(ushort page)=>page==0x00FF||page==0x20||page>=0xFF00;
    private static bool FieldSafe(Field f)=>AllowedPage(f.Page);
    private static Descriptor Describe(SafeFileHandle h,InputDiagnosticInventory.Id expected)
    {
        if(h.IsInvalid)return null;
        var a=new Attributes{Size=(uint)Marshal.SizeOf<Attributes>()};
        if(HidD_GetAttributes(h,ref a)==0||!IsCandidate(a.Vendor,a.Product)||
            a.Vendor.ToString("X4")!=expected.Vid||a.Product.ToString("X4")!=expected.Pid||
            HidD_GetPreparsedData(h,out var d)==0)return null;
        try
        {
            if(HidP_GetCaps(d,out var c)!=Ok)return null;
            ushort v=c.InputValues,b=c.InputButtons;
            if(v>256||b>256)return new(a,c,[],false,false);
            Field[] values=new Field[v],buttons=new Field[b];
            if(v>0&&HidP_GetValueCaps(0,values,ref v,d)!=Ok||
                b>0&&HidP_GetButtonCaps(0,buttons,ref b,d)!=Ok)return new(a,c,[],false,false);
            if(v>values.Length||b>buttons.Length)return new(a,c,[],false,false);
            var fields=values.Take(v).Concat(buttons.Take(b)).ToArray();
            return new(a,c,fields.Select(f=>f.Id).Distinct().Order().ToArray(),fields.All(FieldSafe),true);
        }
        finally{HidD_FreePreparsedData(d);}
    }
    private sealed record Endpoint(int Number,string Path,InputDiagnosticInventory.Id Id,Descriptor Descriptor,RootResolution Topology)
    {
        internal string Label=>$"接口 #{Number} {Id}；"+(Descriptor?.Label??"HID 句柄/描述符不可读");
    }
    private sealed class Channel(Endpoint endpoint,Stream stream):IDisposable
    {
        internal readonly Endpoint Endpoint=endpoint;
        internal readonly Stream Stream=stream;
        internal readonly PhaseResult[] Phases=Enumerable.Range(0,PhaseNames.Length).Select(_=>new PhaseResult(endpoint.Descriptor.Caps.Input)).ToArray();
        internal bool Faulted;
        public void Dispose()=>Stream.Dispose();
    }

    // Aggregate only intra-phase spans + relative mean shifts. Neither
    // absolute sample values nor sample sequences leave this probe.
    private sealed class Summary(int length)
    {
        internal int Count {get;private set;}
        private readonly int[] low=Enumerable.Repeat(int.MaxValue,3*length).ToArray();
        private readonly int[] high=Enumerable.Repeat(int.MinValue,3*length).ToArray();
        private readonly long[] sum=new long[3*length];
        private void AddValue(int index,int value)
        {low[index]=Math.Min(low[index],value);high[index]=Math.Max(high[index],value);sum[index]+=value;}
        internal void Add(ReadOnlySpan<byte> frame)
        {
            if(frame.Length!=length||Count>=MaxSamples)return;
            for(int i=1;i<frame.Length;i++)
            {
                AddValue(i,frame[i]);
                if(i+1<frame.Length)
                {
                    AddValue(length+i,BinaryPrimitives.ReadInt16LittleEndian(frame[i..]));
                    AddValue(2*length+i,BinaryPrimitives.ReadInt16BigEndian(frame[i..]));
                }
            }
            Count++;
        }
        internal string Describe(Summary baseline)
        {
            if(Count<3)return "统计不足(<3帧)";
            string Offsets(int offset,int limit)
            {
                var values=new List<(string Text,long Score,int Offset)>();
                for(int i=1;i<limit;i++)
                {
                    int k=offset+i;
                    int span=high[k]-low[k];
                    // No absolute minimum/maximum/mean. Delta against the
                    // player's own stationary average cannot expose static IDs.
                    int? delta=baseline?.Count>=3 ? (int)Math.Round((double)sum[k]/Count-(double)baseline.sum[k]/baseline.Count):null;
                    if(span!=0||delta.GetValueOrDefault()!=0)
                        values.Add((i.ToString(CultureInfo.InvariantCulture)+":"+span.ToString(CultureInfo.InvariantCulture)+
                            (delta.HasValue?"/"+delta.Value.ToString(CultureInfo.InvariantCulture):"/?"),
                            (long)span+Math.Abs((long)delta.GetValueOrDefault()),i));
                }
                if(values.Count==0)return "无变化";
                // Report size stays bounded even if an unusual descriptor has
                // many independent streams; retain strongest changes and order
                // them by offset for analysis. This is not sensor ranking.
                const int limitOutput=48;
                var selected=values.OrderByDescending(x=>x.Score).ThenBy(x=>x.Offset).Take(limitOutput).OrderBy(x=>x.Offset);
                return string.Join(",",selected.Select(x=>x.Text))+(values.Count>limitOutput?$"（另有{values.Count-limitOutput}个变化偏移）":"");
            }
            return $"变化字节(偏移:跨度/相对静止均值差)={Offsets(0,length)}；有符号16位LE候选={Offsets(length,length-1)}；BE候选={Offsets(2*length,length-1)}";
        }
    }
    private sealed class PhaseResult(int length)
    {
        internal readonly Dictionary<byte,Summary> Reports=[];
        internal int Frames,Rejected,Report02;
        // Fixed labels are documented on KP20EB/KP40B, not proven meanings on
        // this device. Unknown payload byte values are not exported.
        internal readonly Dictionary<byte,Summary> Known02=[];
        internal Summary Other02;
        internal string Fault="";
        internal void Observe(ReadOnlySpan<byte> frame,byte[] allowed)
        {
            if(frame.Length!=length||!allowed.Contains(frame[0])){Rejected++;return;}
            Frames++;
            if(frame[0]==2)
            {
                Report02++;
                // Documented KP40B sync-like subtype, not a general gyro
                // classification. Keep original stats and separate counts.
                if(frame[1] is 0x15 or 0x25 or 0x55 or 0x69)
                {
                    if(!Known02.TryGetValue(frame[1],out var subtype))Known02.Add(frame[1],subtype=new(length));
                    subtype.Add(frame);
                }
                else (Other02??=new(length)).Add(frame);
            }
            if(!Reports.TryGetValue(frame[0],out var stats))
            {
                if(Reports.Count>=MaxIds){Rejected++;return;}
                Reports.Add(frame[0],stats=new(length));
            }
            stats.Add(frame);
        }
    }
    private static readonly string[] PhaseNames=[
        "摆正静止，不按按键与扳机",
        "从中位像方向盘向右转约90度，然后停住（不回正）",
        "从右侧转回中位，再向左转约90度，然后停住",
        "回到中位，保持静止",
        "手柄保持静止，仅反复按下/松开 LT",
        "手柄保持静止，仅反复按下/松开 RT",
        "保持静止，仅依次按下/松开 A、B 和方向键"
    ];
    private static readonly int[] PhaseSeconds=[4,4,4,3,4,4,3];

    private static async Task Sample(Channel c,int phase,CancellationToken phaseToken,Func<bool> busy)
    {
        var result=c.Phases[phase];
        if(c.Faulted){result.Fault="本接口先前已断开/读取失败，本阶段未读取";return;}
        byte[] buffer=new byte[c.Endpoint.Descriptor.Caps.Input];
        try
        {
            while(!phaseToken.IsCancellationRequested&&!busy())
            {
                int n=await c.Stream.ReadAsync(buffer.AsMemory(),phaseToken).ConfigureAwait(false);
                if(n<=0){result.Fault="设备断开/EOF";c.Faulted=true;break;}
                result.Observe(buffer.AsSpan(0,n),c.Endpoint.Descriptor.ReportIds);
            }
        }
        catch(OperationCanceledException) when(phaseToken.IsCancellationRequested){}
        catch(Exception e){result.Fault=e.GetType().Name;c.Faulted=true;}
    }

    private static async Task ObserveControls(int slot,ActiveDiagnosticSummary result,CancellationToken token,Func<bool> busy)
    {
        try
        {
            while(!token.IsCancellationRequested&&!busy())
            {
                if(Pad.Single(Pad.ReadSlot,out var p)!=slot)return;
                result.Add([p.Brake,p.Throttle],p.Buttons);
                await Task.Delay(80,token).ConfigureAwait(false);
            }
        }
        catch(OperationCanceledException) when(token.IsCancellationRequested){}
        catch{} // unavailable control samples are reported, not treated as zeros
    }

    private static Task StartPhaseReaders(IEnumerable<Channel> channels,int phase,CancellationToken token,Func<bool> busy,Func<Task> controlReader)
    {
        // Do not await the first HID's synchronous buffer completions before
        // starting the others. Each channel and XInput comparator gets its own
        // worker; shared cancellation still bounds the phase.
        var tasks=channels.Select(c=>Task.Factory.StartNew(()=>Sample(c,phase,token,busy),
            CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default).Unwrap()).ToList();
        if(controlReader!=null)
            tasks.Add(Task.Factory.StartNew(controlReader,CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default).Unwrap());
        return Task.WhenAll(tasks);
    }

    internal static string[] TryRun(HomeInputScan scan,bool phone,IProgress<string> prompt,CancellationToken token,Func<bool> busy,bool query=false)
    {
        var paths=WindowsPorts.Hid().Select(x=>x.Path).Where(CandidatePath).Distinct(StringComparer.OrdinalIgnoreCase).Take(33).ToArray();
        InputDiagnosticInventory.Node[] nodes;
        try{nodes=InputDiagnosticInventory.ReadNodes().ToArray();}
        catch{return paths.Length==0?null:["北通鲲鹏40实验采样：无法验证设备拓扑；未读取报告。"];}
        var relevant=nodes.Where(n=>IsCandidate(InputDiagnosticInventory.ParseId(n.Id))).ToArray();
        if(paths.Length==0&&relevant.Length==0)return null;
        var lines=new List<string>{query?"北通鲲鹏40 2.4G 实验性定向传感器查询（仅 20BC:5127）":"北通鲲鹏40 2.4G 实验性只读诊断（包括共享 KP20A ID，仅候选，不宣称型号确认）",
            query?"明确选择了传感器查询；不会更改模式、配对、固件、驱动或 vJoy；不会保存逐帧/路径/序列号。":"没有发送控制命令/写特性报告/改固件/更改驱动/输出 vJoy；没有保存逐帧、设备路径或序列号。",
            "没有假定传感器偏移、字节序、比例或 XInput 属于指定物理手柄。"};
        if(paths.Length>32){lines.Add("候选接口过多，未打开；请断开其他手柄。");return [..lines];}
        var map=nodes.DistinctBy(x=>x.Id,StringComparer.OrdinalIgnoreCase).ToDictionary(x=>x.Id,StringComparer.OrdinalIgnoreCase);
        var endpoints=new List<Endpoint>();
        foreach(var path in paths)
        {
            token.ThrowIfCancellationRequested();
            var id=InputDiagnosticInventory.ParseId(path);
            var instance=InputDiagnosticInventory.InstanceFromInterface(path);
            var topology=Root(instance!=null&&map.TryGetValue(instance,out var n)?n:null,map);
            Descriptor desc=null;
            try{using var h=WindowsPorts.Open(path,false);desc=Describe(h,id);}catch{}
            var ep=new Endpoint(endpoints.Count+1,path,id,desc,topology);endpoints.Add(ep);
            lines.Add(ep.Label+"；USB祖先="+(topology.Root==null?"未确认":"已确认最高同型号 USB 祖先")+" ["+topology.Code+"]");
        }
        var resolutions=relevant.Select(n=>Root(n,map)).ToArray();
        var roots=DistinctRoots(resolutions.Select(x=>x.Root));
        lines.Add($"拓扑核对：候选 PnP 节点={resolutions.Length}；有确认 USB 祖先={resolutions.Count(x=>x.Root!=null)}；独立物理 USB 祖先={roots.Length}；XInput 槽={scan.Slots.Length}；G7 候选={scan.Receivers.Length}；手机转向="+(phone?"开启":"关闭"));
        var rejected=GateReasons(scan,phone,resolutions,[..endpoints]);
        if(rejected.Length>0)
        {
            lines.Add("只读输入采样被拦截（具体项如下）；未读取 HID 报告。");
            lines.AddRange(rejected);
            return [..lines];
        }
        lines.Add("通过单一物理 USB 祖先核对；接下来确认合格厂商/传感器接口是否可读。");
        var qualified=endpoints.Where(e=>e.Descriptor?.SampleEligible==true).ToArray();
        if(qualified.Length==0||qualified.Length>MaxInterfaces)
        {
            lines.Add(qualified.Length==0?"未发现可安全读取的厂商/传感器 HID 报告接口；仍可能需要设备协议握手，或接收器未公开体感。":
                "合格接口数量过多；未读取报告。");
            return [..lines];
        }
        if(query)return RunKnownQuery(scan,endpoints.ToArray(),roots,lines,prompt,token,busy);
        var channels=new List<Channel>();
        try
        {
            foreach(var e in qualified)
            {
                token.ThrowIfCancellationRequested();
                if(busy())throw new InvalidOperationException();
                try
                {
                    // Recheck descriptor on the newly opened read-only handle.
                    var h=WindowsPorts.Open(e.Path,true);
                    try
                    {
                        if(!e.Descriptor.SameInput(Describe(h,e.Id)))throw new InvalidDataException();
                        channels.Add(new(e,new FileStream(h,FileAccess.Read,1,true)));
                    }
                    catch{h.Dispose();throw;}
                }
                catch(Exception ex){lines.Add($"接口 #{e.Number} 只读打开失败：{ex.GetType().Name}");}
            }
            if(channels.Count==0){lines.Add("没有可读的报告句柄，不能确定体感信息。");return [..lines];}
            int slot=scan.Slots.Length==1?scan.Slots[0]:-1;
            for(int phase=0;phase<PhaseNames.Length;phase++)
            {
                token.ThrowIfCancellationRequested();
                if(busy())throw new InvalidOperationException();
                prompt.Report($"北通只读检测 {phase+1}/{PhaseNames.Length}：{PhaseNames[phase]}（{PhaseSeconds[phase]}秒）");
                using var gate=CancellationTokenSource.CreateLinkedTokenSource(token);
                gate.CancelAfter(TimeSpan.FromSeconds(PhaseSeconds[phase]));
                var controls=new ActiveDiagnosticSummary();
                try
                {
                    StartPhaseReaders(channels,phase,gate.Token,busy,
                        slot>=0?()=>ObserveControls(slot,controls,gate.Token,busy):null)
                        .WaitAsync(TimeSpan.FromSeconds(PhaseSeconds[phase]+2),token).GetAwaiter().GetResult();
                }
                catch(TimeoutException)
                {
                    lines.Add("Windows HID读取未在取消后及时结束；结束本次采样并关闭只读句柄。此前已完成阶段证据保留。");
                    return [..lines];
                }
                // Wait the full phase even if every interface reports EOF.
                if(!gate.IsCancellationRequested)gate.Token.WaitHandle.WaitOne();
                token.ThrowIfCancellationRequested();
                if(busy())throw new InvalidOperationException();
                lines.Add($"阶段 {phase+1}（{PhaseNames[phase]}）：单一 XInput 逻辑槽样本={controls.Samples} LT={controls.Span(0,8)} RT={controls.Span(1,8)}，按键种数={controls.Buttons}（不证明与候选 HID 同一物理手柄）");
                foreach(var c in channels)
                {
                    var p=c.Phases[phase];
                    lines.Add($"接口 #{c.Endpoint.Number} 收到完整匹配帧={p.Frames}，拒绝帧={p.Rejected}，ID02总帧={p.Report02}（仅报告ID，不是已确认体感）"+(p.Fault==""?"":"；"+p.Fault));
                    foreach(var pair in p.Reports.OrderBy(x=>x.Key))
                    {
                        c.Phases[0].Reports.TryGetValue(pair.Key,out var baseline);
                        lines.Add($"  报告 0x{pair.Key:X2} 样本={pair.Value.Count}；"+pair.Value.Describe(baseline));
                        if(pair.Key==2)
                        {
                            var baselinePhase=c.Phases[0];
                            foreach(var subtype in p.Known02.OrderBy(x=>x.Key))
                            {
                                baselinePhase.Known02.TryGetValue(subtype.Key,out var b);
                                lines.Add($"  ID02+0x{subtype.Key:X2}固定 subtype 候选（同厂参考，不认定含义）：样本={subtype.Value.Count}；"+subtype.Value.Describe(b));
                            }
                            if(p.Known02.Count>0&&p.Other02!=null)
                                lines.Add($"  ID02其他 subtype（值不导出）：样本={p.Other02.Count}；"+p.Other02.Describe(baselinePhase.Other02));
                        }
                    }
                }
            }
            lines.Add(channels.Any(c=>c.Phases.Any(p=>p.Frames>0))
                ?"收到被动报告；仅统计候选变化，尚未认定陀螺仪通道、物理轴、比例、时间或可玩性。":
                "只读句柄已打开，但未收到完整报告；不能据此宣布接收器不支持陀螺仪。可能需要设备特定握手或协议，其内容尚无证据。");
            return [..lines];
        }
        finally{foreach(var c in channels)try{c.Dispose();}catch{}}
    }

    // Probe3: exact, opt-in status query only. No factory init or mode switch.
    private static bool ExactQueryTarget(Endpoint e)=>e.Id.Bus=="HID"&&e.Id.Mi=="01"&&e.Id.Vid=="20BC"&&e.Id.Pid=="5127"&&
        e.Topology.Root!=null&&e.Descriptor is {SampleEligible:true} d&&d.Id.Vendor==0x20BC&&d.Id.Product==0x5127&&d.Id.Version==0x0100&&
        d.Caps.Page==0x00ff&&d.Caps.Usage==3&&d.Caps.Input==64&&d.Caps.Output==64&&d.Caps.Feature==0&&d.ReportIds.SequenceEqual(new byte[]{2});
    private static readonly byte[] NibbleCipher=[0,10,6,15,1,12,2,9,14,3,7,13,4,11,5,8];
    private static byte Decode(byte b)=>(byte)((Array.IndexOf(NibbleCipher,(byte)(b>>4))<<4)|((b&15)^8));
    private static byte Encode(byte b)=>(byte)((NibbleCipher[b>>4]<<4)|((b&15)^8));
    private static byte[] SensorRequest()
    {
        // Official kp40.js getTestData -> raw [02,35]. Native encryption
        // applies AFTER padding to registered size. Report ID is unchanged.
        var report=Enumerable.Repeat(Encode(0),64).ToArray();report[0]=2;report[1]=Encode(0x35);return report;
    }
    private static short[] DecodeSensor(ReadOnlySpan<byte> report)
    {
        if(report.Length!=64||report[0]!=2||report[1]!=Encode(0x35))return null;
        var axes=new short[6];
        for(int i=0;i<6;i++)axes[i]=unchecked((short)(Decode(report[2+2*i])|(Decode(report[3+2*i])<<8)));
        return axes;
    }
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    private static extern SafeFileHandle CreateFile(string path,uint access,uint sharing,nint security,uint creation,uint flags,nint template);
    private sealed class SensorStats
    {
        internal int Count;
        private readonly int[] lo=Enumerable.Repeat(int.MaxValue,6).ToArray(),hi=Enumerable.Repeat(int.MinValue,6).ToArray();
        private readonly long[] sum=new long[6];
        internal void Add(short[] v){for(int i=0;i<6;i++){lo[i]=Math.Min(lo[i],v[i]);hi[i]=Math.Max(hi[i],v[i]);sum[i]+=v[i];}Count++;}
        internal string Describe(SensorStats baseline)=>Count<2?"统计不足":string.Join(",",Enumerable.Range(0,6).Select(i=>
            (i<3?"GYR":"ACC")+(i%3+1)+"跨度="+(hi[i]-lo[i])+"/静止均值差="+(baseline?.Count>=2?Math.Round((double)sum[i]/Count-(double)baseline.sum[i]/baseline.Count).ToString(CultureInfo.InvariantCulture):"未知")));
    }
    private static bool InitialSensorEvidence(ReadOnlySpan<byte> reply,short[] axes)=>axes!=null&&!reply.SequenceEqual(SensorRequest())&&axes.Any(v=>v!=0);
    private sealed class SensorEchoException:Exception {}
    private static string[] RunKnownQuery(HomeInputScan scan,Endpoint[] endpoints,InputDiagnosticInventory.Node[] roots,List<string> lines,IProgress<string> prompt,CancellationToken token,Func<bool> busy)
    {
        // No broad hardware write path: one exact interface, one physical
        // root, one XInput slot. Exclusive read/write handle fails if another
        // application holds this vendor endpoint. Existing gameplay untouched.
        if(endpoints.Length!=1||roots.Length!=1||scan.Slots.Length!=1||!ExactQueryTarget(endpoints[0]))
        {lines.Add("定向查询拒绝：目标描述符/接口数量/XInput 条件不是已验证的唯一 20BC:5127；未发送。");return [..lines];}
        var e=endpoints[0];int requests=0,accepted=0;
        try
        {
            token.ThrowIfCancellationRequested();if(busy())throw new InvalidOperationException();
            using var h=CreateFile(e.Path,0xc0000000,0,0,3,0x40000000,0);
            if(h.IsInvalid||!ExactQueryTarget(e with {Descriptor=Describe(h,e.Id)}))
            {lines.Add("定向查询拒绝：独占句柄或重新验证失败；请退出其他手柄管理软件。未发送。");return [..lines];}
            using var stream=new FileStream(h,FileAccess.ReadWrite,1,true);
            short[] SampleOne()
            {
                token.ThrowIfCancellationRequested();if(busy()||Pad.Single(Pad.ReadSlot,out _)!=scan.Slots[0])throw new InvalidOperationException();
                using var limit=CancellationTokenSource.CreateLinkedTokenSource(token);limit.CancelAfter(450);
                // Windows queues HID input reports; do one synchronous logical
                // request/reply at a time, without concurrent FileStream use.
                byte[] reply=new byte[64];
                try
                {
                    requests++;stream.WriteAsync(SensorRequest().AsMemory(),limit.Token).AsTask().WaitAsync(TimeSpan.FromMilliseconds(850),token).GetAwaiter().GetResult();
                    int n=stream.ReadAsync(reply.AsMemory(),limit.Token).AsTask().WaitAsync(TimeSpan.FromMilliseconds(850),token).GetAwaiter().GetResult();
                    // Any unknown report stops, no fallback command or retry.
                    var a=DecodeSensor(reply.AsSpan(0,n));if(a==null)throw new InvalidDataException();
                    if(accepted==0&&!InitialSensorEvidence(reply,a))throw new SensorEchoException();
                    accepted++;return a;
                }
                finally{limit.Cancel();}
            }
            prompt.Report("北通定向读取验证：保持手柄静止，等待首个 0x35 响应。");
            _=SampleOne();
            string[] actions=["摆正静止","持续缓慢向右转动再回正","持续缓慢向左转动再回正","回到中心保持静止"];
            SensorStats baseline=null;
            for(int phase=0;phase<actions.Length;phase++)
            {
                prompt.Report($"北通传感器查询 {phase+1}/{actions.Length}：{actions[phase]}（约 4 秒）");
                var stats=new SensorStats();
                for(int i=0;i<12;i++)
                {
                    if(token.WaitHandle.WaitOne(270))token.ThrowIfCancellationRequested();
                    stats.Add(SampleOne());
                }
                baseline??=stats;
                lines.Add($"阶段 {phase+1}（{actions[phase]}）：已解码六轴响应={stats.Count}，原始计数单位，{stats.Describe(baseline)}");
            }
            lines.Add("收到匹配传感器回复头并按官方布局解码；恒定/全零数据不能证明体感成功；仍需动作变化确认轴向、比例、时序和游戏联动，尚未接入方向盘。");
        }
        catch(OperationCanceledException) when(!token.IsCancellationRequested){lines.Add("定向查询超时，已停止，不重试。常规模式是否支持查询仍未知。");}
        catch(TimeoutException){lines.Add("定向读取未及时结束，已停止，不重试。常规模式是否支持查询仍未知。");}
        catch(SensorEchoException){lines.Add("首个响应是回显或六轴全零；不能证明传感器数据。已停止，不重复查询。");}
        catch(InvalidDataException){lines.Add("收到非预期长度或子类型，已停止，不记录原始报文，不重试。");}
        catch(OperationCanceledException){lines.Add("玩家取消，已停止查询。");}
        catch(Exception ex){lines.Add("定向查询结束："+ex.GetType().Name+"；不重试。");}
        finally{lines.Add($"已发送传感器查询尝试={requests}，精确响应={accepted}；仅 0x35，未发送模式/配对/固件/配置指令。");}
        return [..lines];
    }
    internal static bool VerifyKnownQueryFixture()
    {
        var frame=SensorRequest();if(frame.Length!=64||frame[0]!=2||frame[1]!=0xfd||frame.Skip(2).Any(b=>b!=8))return false;
        for(int i=0;i<256;i++)if(Decode(Encode((byte)i))!=i)return false;
        if(InitialSensorEvidence(frame,DecodeSensor(frame)))return false;
        short[] expected=[-300,1200,-32768,32767,0,-1];
        for(int i=0;i<expected.Length;i++){frame[2+i*2]=Encode(unchecked((byte)expected[i]));frame[3+i*2]=Encode(unchecked((byte)(expected[i]>>8)));}
        if(!InitialSensorEvidence(frame,DecodeSensor(frame))||!DecodeSensor(frame).SequenceEqual(expected)||DecodeSensor(frame.AsSpan(0,63))!=null)return false;
        frame[1]=0x35;return DecodeSensor(frame)==null;
    }

    // Recreates (anonymized) the player's 20BC:5127 topology in report 2:
    // HID gamepad -> USB hidusb no-MI alias -> USB MI_00 xusb22 ->
    // USB physical composite root -> non-BETOP USB hub;
    // HID vendor -> USB MI_01 -> SAME composite root.
    internal static bool VerifyTopologyFixture()
    {
        Guid group=Guid.NewGuid();
        var hub=new InputDiagnosticInventory.Node(@"USB\VID_05E3&PID_0610\fixture-hub",null,Guid.NewGuid(),"usbhub3","private fixture",[],0);
        var root=new InputDiagnosticInventory.Node(@"USB\VID_20BC&PID_5127\fixture-root",hub.Id,group,"usbccgp","private fixture",[],0);
        var mi0=new InputDiagnosticInventory.Node(@"USB\VID_20BC&PID_5127&MI_00\fixture-0",root.Id,group,"xusb22","private fixture",[],0);
        var alias=new InputDiagnosticInventory.Node(@"USB\VID_20BC&PID_5127\fixture-alias",mi0.Id,group,"hidusb","private fixture",[],0);
        var gamepad=new InputDiagnosticInventory.Node(@"HID\VID_20BC&PID_5127\fixture-gamepad",alias.Id,group,"hidusb","private fixture",[],0);
        var mi1=new InputDiagnosticInventory.Node(@"USB\VID_20BC&PID_5127&MI_01\fixture-1",root.Id,group,"hidusb","private fixture",[],0);
        var vendor=new InputDiagnosticInventory.Node(@"HID\VID_20BC&PID_5127&MI_01\fixture-vendor",mi1.Id,group,"hidusb","private fixture",[],0);
        var candidateNodes=new[]{root,mi0,alias,gamepad,mi1,vendor};
        var map=candidateNodes.Append(hub).ToDictionary(x=>x.Id,StringComparer.OrdinalIgnoreCase);
        var valid=candidateNodes.Select(x=>Root(x,map)).ToArray();
        if(valid.Any(x=>x.Root!=root||x.Code!="VerifiedUsbRoot")||DistinctRoots(valid.Select(x=>x.Root)).Length!=1)return false;
        var scan=new HomeInputScan([], [0],true,null,false);
        var desc=new Descriptor(new(){Vendor=0x20BC,Product=0x5127,Version=0x0100},
            new(){Page=0x00FF,Usage=3,Input=64,Output=64},[2],true,true);
        var e=new Endpoint(1,"fixture-private-path",InputDiagnosticInventory.ParseId(vendor.Id),desc,Root(vendor,map));
        if(GateReasons(scan,false,valid,[e]).Length!=0||!ExactQueryTarget(e)||ExactQueryTarget(e with {Id=InputDiagnosticInventory.ParseId(gamepad.Id)})||
            ExactQueryTarget(e with {Descriptor=desc with {Id=new(){Vendor=0x20BC,Product=0x5127,Version=0x0101}}})||
            ExactQueryTarget(e with {Descriptor=desc with {Caps=new(){Page=0x00FF,Usage=3,Input=64,Output=63}}}))return false;
        // Real independent second root of same model and same Container ID still blocked.
        var second=root with {Id=@"USB\VID_20BC&PID_5127\fixture-other"};
        var another=root with {Id=@"USB\VID_20DD&PID_5127\fixture-complement"};
        var rootsMap=map.Values.Append(second).Append(another).ToDictionary(x=>x.Id,StringComparer.OrdinalIgnoreCase);
        bool separatelyBlocked(InputDiagnosticInventory.Node n)=>GateReasons(scan,false,[..valid,Root(n,rootsMap)],[e])
            .Any(x=>x.StartsWith("MultiplePhysicalUsbRoots",StringComparison.Ordinal));
        if(!separatelyBlocked(second)||!separatelyBlocked(another))return false;
        var incomplete=root with {Parent=null};
        var incompleteMap=map.Values.Where(x=>x.Id!=root.Id).Append(incomplete).ToDictionary(x=>x.Id,StringComparer.OrdinalIgnoreCase);
        if(Root(vendor,incompleteMap).Code!="AncestorChainIncomplete"||Root(vendor with {Parent="missing"},map).Code!="AncestorChainIncomplete"||
            Root(root with {Parent=root.Id},map).Code!="AncestorCycle")return false;
        var malformedHub=hub with {Id=@"USB\BAD_UNKNOWN\fixture-usb"};
        var malformedMap=map.Values.Append(malformedHub).ToDictionary(x=>x.Id,StringComparer.OrdinalIgnoreCase);
        var rootHub=hub with {Id=@"USB\ROOT_HUB30\fixture-usb"};
        var rootHubMap=map.Values.Append(rootHub).ToDictionary(x=>x.Id,StringComparer.OrdinalIgnoreCase);
        if(Root(root with {Parent=malformedHub.Id},malformedMap).Code!="AncestorModelConflict"||
            Root(root with {Parent=rootHub.Id},rootHubMap).Code!="VerifiedUsbRoot")return false;
        var bt=new InputDiagnosticInventory.Node(@"BTHENUM\VID_20BC&PID_5127\fixture-bt",null,group,"hidbth","private fixture",[],0);
        var conflictingMap=map.Values.Append(another).ToDictionary(x=>x.Id,StringComparer.OrdinalIgnoreCase);
        if(Root(bt,map).Code!="BluetoothAncestor"||Root(root with {Parent=another.Id},conflictingMap).Code!="AncestorModelConflict")return false;
        var reject=GateReasons(scan with {Slots=[0,1],Complete=false,XInputComplete=false},true,
            [..valid,new(null,"AncestorChainIncomplete")],[e with {Topology=new(null,"InterfaceNodeMissing")}]);
        return reject.Any(x=>x.StartsWith("PhoneSteeringActive"))&&reject.Any(x=>x.StartsWith("MultipleXInputSlots"))&&
            reject.Any(x=>x.StartsWith("DeviceScanIncomplete"))&&reject.Any(x=>x.StartsWith("XInputScanIncomplete"))&&
            reject.Any(x=>x.StartsWith("CandidateTopologyIncomplete"))&&reject.Any(x=>x.StartsWith("InterfaceTopologyUnproven"))&&
            reject.All(x=>!x.Contains("fixture",StringComparison.OrdinalIgnoreCase));
    }
    private sealed class PeerReadStream(byte[] data,ManualResetEventSlim started,ManualResetEventSlim peer):MemoryStream(data)
    {
        private bool firstRead=true;
        public override ValueTask<int> ReadAsync(Memory<byte> buffer,CancellationToken token=default)
        {
            if(firstRead)
            {
                firstRead=false;started.Set();
                if(!peer.Wait(TimeSpan.FromSeconds(4),token))throw new TimeoutException();
            }
            return base.ReadAsync(buffer,token);
        }
    }
    internal static bool VerifyConcurrentReaders()
    {
        var desc=new Descriptor(new(){Vendor=0x20BC,Product=0x5127},
            new(){Page=0x00FF,Usage=3,Input=4},[2],true,true);
        var id=InputDiagnosticInventory.ParseId(@"HID\VID_20BC&PID_5127&MI_01\fixture");
        var endpoint=new Endpoint(1,"fixture",id,desc,new(null,"fixture"));
        // Both test streams simulate a synchronous driver completion path
        // which cannot make progress until the other worker has started.
        using var first=new ManualResetEventSlim();
        using var second=new ManualResetEventSlim();
        using var a=new Channel(endpoint,new PeerReadStream([2,0x69,11,0,2,0x69,12,0],first,second));
        using var b=new Channel(endpoint with {Number=2},new PeerReadStream([2,0x25,21,0,2,0x25,22,0],second,first));
        int comparator=0;
        using var cts=new CancellationTokenSource(TimeSpan.FromSeconds(6));
        StartPhaseReaders([a,b],0,cts.Token,()=>false,()=>{Interlocked.Increment(ref comparator);return Task.CompletedTask;})
            .WaitAsync(TimeSpan.FromSeconds(8)).GetAwaiter().GetResult();
        return a.Phases[0].Frames==2&&b.Phases[0].Frames==2&&comparator==1;
    }

    private static bool VerifySubtypeFixture()
    {
        var p=new PhaseResult(4);
        p.Observe([2,0x69,8,0],[2]);p.Observe([2,0x25,9,0],[2]);p.Observe([2,0x76,11,0],[2]);
        return p.Frames==3&&p.Report02==3&&p.Reports[2].Count==3&&p.Known02.Count==2&&
            p.Known02[0x69].Count==1&&p.Known02[0x25].Count==1&&p.Other02.Count==1;
    }
    internal static bool VerifyFixtures()
    {
        string path=@"\\?\HID#VID_20DD&PID_515C&MI_01#private-fixture#{4d1e55b2-f16f-11cf-88cb-001111000030}";
        if(!CandidatePath(path)||!CandidatePath(path.Replace("515C","5127"))||CandidatePath(path.Replace("515C","515CA"))||CandidatePath(path.Replace("515C","515C&IG_00"))||
            CandidatePath(path.Replace("20DD","045E"))||CandidatePath(path.Replace("515C","5162"))||CandidatePath(path.Replace("HID#","BTHENUM#")))return false;
        var descriptor=new Descriptor(new(){Vendor=0x20DD,Product=0x515C},new(){Page=0xFF80,Usage=1,Input=64},[1],true,true);
        if(!descriptor.SampleEligible||!(descriptor with {Caps=new(){Page=0x00FF,Usage=3,Input=64}}).SampleEligible||(descriptor with {Caps=new(){Page=1,Usage=2,Input=64}}).SampleEligible||
            (descriptor with {Caps=new(){Page=0xFF80,Usage=1,Input=129}}).SampleEligible||
            (descriptor with {FieldSafe=false}).SampleEligible||(descriptor with {FieldsKnown=false}).SampleEligible)return false;
        var baseline=new PhaseResult(5);var moved=new PhaseResult(5);
        for(int i=0;i<6;i++){baseline.Observe([1,0,0,5,6],[1]);moved.Observe([1,(byte)(i*3),0,5,6],[1]);}
        moved.Observe([2,1,2,3,4],[1]);moved.Observe([1,1],[1]);
        string text=moved.Reports[1].Describe(baseline.Reports[1]);
        return moved.Frames==6&&moved.Rejected==2&&text.Contains("1:15/8")&&
            !text.Contains("3:")&&!text.Contains("4:")&&!text.Contains("private")&&!text.Contains("secret")&&
            new PhaseResult(5).Reports.Count==0 &&
            VerifySubtypeFixture();
    }
}
