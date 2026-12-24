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

    // Parent chain, not friendly name or XInput slot, proves a candidate USB
    // root. A Bluetooth emulation / unproven or cyclic chain is never sampled.
    private static InputDiagnosticInventory.Node Root(InputDiagnosticInventory.Node n,
        IReadOnlyDictionary<string,InputDiagnosticInventory.Node> map)
    {
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for(int i=0;i<16&&n!=null&&seen.Add(n.Id);i++)
        {
            var id=InputDiagnosticInventory.ParseId(n.Id);
            if(id.Bus is "BTHENUM" or "BTHLEDEVICE")return null;
            if(id.Bus=="USB"&&id.Mi=="--"&&IsCandidate(id))return n;
            n=n.Parent!=null&&map.TryGetValue(n.Parent,out var p)?p:null;
        }
        return null;
    }
    private static bool ContainerValid(Guid g)=>g!=Guid.Empty&&g!=new Guid("00000000-0000-0000-ffff-ffffffffffff");
    private static bool UniqueRoots(IEnumerable<InputDiagnosticInventory.Node> nodes)
    {
        var roots=nodes.DistinctBy(n=>n.Id,StringComparer.OrdinalIgnoreCase).ToArray();
        if(roots.Length==1)return true;
        if(roots.Length!=2)return false;
        // Some documented D dongles expose a 20BC input node plus a 20DD
        // receiver. Accept two roots only with matching real Container ID
        // and exactly this documented VID/PID pair, never two same models.
        var a=InputDiagnosticInventory.ParseId(roots[0].Id);var b=InputDiagnosticInventory.ParseId(roots[1].Id);
        return ContainerValid(roots[0].Group)&&roots[0].Group==roots[1].Group&&
            a.Pid==b.Pid&&(a.Pid is "515C" or "5127")&&a.Vid!=b.Vid&&(a.Vid is "20BC" or "20DD")&&(b.Vid is "20BC" or "20DD");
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
    private sealed record Endpoint(int Number,string Path,InputDiagnosticInventory.Id Id,Descriptor Descriptor,InputDiagnosticInventory.Node Root)
    {
        internal string Label=>$"接口 #{Number} {Id}；"+(Descriptor?.Label??"HID 句柄/描述符不可读");
    }
    private sealed class Channel(Endpoint endpoint,FileStream stream):IDisposable
    {
        internal readonly Endpoint Endpoint=endpoint;
        internal readonly FileStream Stream=stream;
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
        if(c.Faulted)return;
        var result=c.Phases[phase];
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

    internal static string[] TryRun(HomeInputScan scan,bool phone,IProgress<string> prompt,CancellationToken token,Func<bool> busy)
    {
        var paths=WindowsPorts.Hid().Select(x=>x.Path).Where(CandidatePath).Distinct(StringComparer.OrdinalIgnoreCase).Take(33).ToArray();
        InputDiagnosticInventory.Node[] nodes;
        try{nodes=InputDiagnosticInventory.ReadNodes().ToArray();}
        catch{return paths.Length==0?null:["北通鲲鹏40实验采样：无法验证设备拓扑；未读取报告。"];}
        var relevant=nodes.Where(n=>IsCandidate(InputDiagnosticInventory.ParseId(n.Id))).ToArray();
        if(paths.Length==0&&relevant.Length==0)return null;
        var lines=new List<string>{"北通鲲鹏40 2.4G 实验性只读诊断（包括共享 KP20A ID，仅候选，不宣称型号确认）",
            "没有发送控制命令/写特性报告/改固件/更改驱动/输出 vJoy；没有保存逐帧、设备路径或序列号。",
            "没有假定传感器偏移、字节序、比例或 XInput 属于指定物理手柄。"};
        if(paths.Length>32){lines.Add("候选接口过多，未打开；请断开其他手柄。");return [..lines];}
        var map=nodes.DistinctBy(x=>x.Id,StringComparer.OrdinalIgnoreCase).ToDictionary(x=>x.Id,StringComparer.OrdinalIgnoreCase);
        var endpoints=new List<Endpoint>();
        foreach(var path in paths)
        {
            token.ThrowIfCancellationRequested();
            var id=InputDiagnosticInventory.ParseId(path);
            var instance=InputDiagnosticInventory.InstanceFromInterface(path);
            var root=instance!=null&&map.TryGetValue(instance,out var n)?Root(n,map):null;
            Descriptor desc=null;
            try{using var h=WindowsPorts.Open(path,false);desc=Describe(h,id);}catch{}
            var ep=new Endpoint(endpoints.Count+1,path,id,desc,root);endpoints.Add(ep);
            lines.Add(ep.Label+"；USB祖先="+(root==null?"未确认":"已确认"));
        }
        var roots=relevant.Select(n=>Root(n,map)).Where(n=>n!=null).ToArray();
        if(phone||!scan.Complete||!scan.XInputComplete||scan.Slots.Length>1||scan.Receivers.Length>0||!UniqueRoots(roots)||
            endpoints.Any(e=>e.Root==null)||endpoints.Any(e=>e.Root!=null&&!roots.Any(r=>string.Equals(r.Id,e.Root.Id,StringComparison.OrdinalIgnoreCase))))
        {lines.Add("无法确认单一目标 USB 拓扑或存在其他输入；未读取 HID 报告。请退出游戏，停止方向盘服务与手机转向，移开其他手柄再试。");return [..lines];}
        var qualified=endpoints.Where(e=>e.Descriptor?.SampleEligible==true).ToArray();
        if(qualified.Length==0||qualified.Length>MaxInterfaces)
        {
            lines.Add(qualified.Length==0?"未发现可安全读取的厂商/传感器 HID 报告接口；仍可能需要设备协议握手，或接收器未公开体感。":
                "合格接口数量过多；未读取报告。");
            return [..lines];
        }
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
                    Task.WhenAll(channels.Select(c=>Sample(c,phase,gate.Token,busy))
                        .Append(slot>=0?ObserveControls(slot,controls,gate.Token,busy):Task.CompletedTask))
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
        Guid group=Guid.NewGuid();
        var root=new InputDiagnosticInventory.Node(@"USB\VID_20DD&PID_515C\secret1",null,group,"usbccgp","private-name",[],0);
        var other=root with {Id=@"USB\VID_20BC&PID_515C\secret2"};
        var duplicate=root with {Id=@"USB\VID_20DD&PID_515C\secret3"};
        var child=new InputDiagnosticInventory.Node(@"HID\VID_20DD&PID_515C&MI_01\private-fixture",root.Id,group,"hidusb","private-name",[],0);
        var map=new[]{root,child}.ToDictionary(x=>x.Id,StringComparer.OrdinalIgnoreCase);
        if(Root(child,map)!=root||Root(child with{Parent=null},map)!=null||!UniqueRoots([root])||
            !UniqueRoots([root,other])||UniqueRoots([root,duplicate])||UniqueRoots([root,other with {Group=Guid.NewGuid()}])||UniqueRoots([]))return false;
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
