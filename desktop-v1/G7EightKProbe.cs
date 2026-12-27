using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Threading;
using G7Probe;
using G7Pro.Extensions;
using Microsoft.Win32.SafeHandles;

namespace G7Pro;

// 10FC is confirmed by the tester as a G7 Pro 8K wireless physical device.
// 10C6 enhanced gyro report is documented by PandaPro8K, not proven on 10FC.
// This probe only verifies candidate packets; it does not claim units or route game output.
internal static class G7EightKProbe
{
    internal static bool Decode(ReadOnlySpan<byte> data, out (short X,short Y,short Z) raw)
    {
        raw=default;
        if(data.Length!=64 || data[0]!=0x12)return false;
        raw=(BinaryPrimitives.ReadInt16BigEndian(data[14..]),BinaryPrimitives.ReadInt16BigEndian(data[16..]),BinaryPrimitives.ReadInt16BigEndian(data[18..]));
        return true;
    }
    [StructLayout(LayoutKind.Explicit,Size=64)] private struct Caps
    {
        [FieldOffset(0)]public ushort Usage; [FieldOffset(2)]public ushort Page;
        [FieldOffset(4)]public ushort Input; [FieldOffset(6)]public ushort Output;
        [FieldOffset(48)]public ushort InputValues; [FieldOffset(54)]public ushort OutputValues;
        [FieldOffset(46)]public ushort InputButtons; [FieldOffset(52)]public ushort OutputButtons;
    }
    [StructLayout(LayoutKind.Explicit,Size=72)] private struct Field { [FieldOffset(2)] public byte Id; }
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("hid.dll")] private static extern byte HidD_GetPreparsedData(SafeFileHandle h,out nint data);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("hid.dll")] private static extern byte HidD_FreePreparsedData(nint data);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("hid.dll")] private static extern int HidP_GetCaps(nint data,out Caps caps);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("hid.dll")] private static extern int HidP_GetValueCaps(int ty,[Out] Field[] fields,ref ushort count,nint data);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("hid.dll")] private static extern int HidP_GetButtonCaps(int ty,[Out] Field[] fields,ref ushort count,nint data);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("cfgmgr32.dll",CharSet=CharSet.Unicode)] private static extern int CM_Locate_DevNodeW(out uint node,string id,uint flags);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("cfgmgr32.dll",CharSet=CharSet.Unicode)] private static extern int CM_Get_Device_IDW(uint node,StringBuilder id,int capacity,uint flags);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("cfgmgr32.dll")] private static extern int CM_Get_Parent(out uint parent,uint node,uint flags);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]private static extern SafeFileHandle CreateFile(string path,uint access,uint share,nint security,uint disposition,uint flags,nint template);
    private const int Ok=0x110000;
    internal static string Ancestor(string path)
    {
        if(!WindowsPorts.IsEightKPath(path))return null;
        var parts=path[4..].Split('#');
        if(parts.Length!=4 || CM_Locate_DevNodeW(out uint n,string.Join("\\",parts.Take(3)),0)!=0)return null;
        for(int depth=0;depth<16;depth++)
        {
            var b=new StringBuilder(512);
            if(CM_Get_Device_IDW(n,b,b.Capacity,0)!=0)return null;
            if(TargetIdentity.OwnPhysicalDevice(b.ToString(),0x10FC))return TargetIdentity.Fingerprint(b.ToString());
            if(CM_Get_Parent(out uint p,n,0)!=0||p==n)return null;
            n=p;
        }
        return null;
    }
    private static bool HasReport(nint d,int ty,ushort values,ushort buttons,byte id)
    {
        if(values>256||buttons>256)return false;
        var v=new Field[values]; var b=new Field[buttons];
        if(values>0&&HidP_GetValueCaps(ty,v,ref values,d)!=Ok)return false;
        if(buttons>0&&HidP_GetButtonCaps(ty,b,ref buttons,d)!=Ok)return false;
        return v.Take(values).Concat(b.Take(buttons)).Any(x=>x.Id==id);
    }
    private static bool Descriptor(SafeFileHandle h,out Caps caps)
    {
        caps=default;
        if(h.IsInvalid||HidD_GetPreparsedData(h,out nint d)==0)return false;
        try {return HidP_GetCaps(d,out caps)==Ok && caps.Page==0xFFF0 && caps.Usage==0x0040 && caps.Input==64 && caps.Output==64 &&
                HasReport(d,0,caps.InputValues,caps.InputButtons,0x12) && HasReport(d,1,caps.OutputValues,caps.OutputButtons,0x0F);}
        finally {HidD_FreePreparsedData(d);}
    }
    internal static string Run(string root,IProgress<string> stage,CancellationToken token)
    {
        // A process-local probe additionally shares the global driving lock with the existing engine.
        using var gate=new Mutex(false,@"Global\OpenBot.G7ProWheelM1.Control");
        if(!MainWindow.TryTake(gate))return "请先停止方向盘程序，再检测。";
        // Mutex is thread-affine: caller runs this synchronous method on a dedicated worker.
        try {return Probe(root,stage,token);}
        finally {gate.ReleaseMutex();}
    }
    // Keep only the union of the two source-backed candidate IMU byte ranges:
    // 13..24 and 14..25, each in both byte orders. Neither range is verified
    // for 10FC. Never export a whole report, serial, HID path or button data.
    private const int FirstCandidateByte=13, CandidateBytes=13, MaxSamples=65536;
    private const double MaxIntegratedGapMs=100, TailMs=1500;
    private const long SustainedReportLossMs=2000;
    private readonly record struct Capture(long Ticks,byte[] Candidate);
    private readonly record struct CandidateLayout(int Offset,bool LittleEndian)
    {
        public override string ToString()=>$"offset {Offset}, {(LittleEndian?"LE":"BE")}";
    }
    private static readonly CandidateLayout[] layouts=[new(14,false),new(14,true),new(13,true),new(13,false)];
    private readonly record struct Phase(string Id,string Instruction,int DurationMs);
    private static readonly Phase[] phases=[
        new("face-up","1/10  将手柄正面朝上放平，保持不动。",3500),
        new("flat-cw","2/10  保持平放，从正上方看顺时针转约 90°（四分之一圈），停住。",5000),
        new("flat-ccw","3/10  保持平放，逆时针转回起始位置，停住。",5000),
        new("right-up","4/10  将右侧抬高、左侧朝下，立起约 90°，停住。",5000),
        new("left-up","5/10  经过放平，反向将左侧抬高、右侧朝下，停住。",5500),
        new("flat-return","6/10  将手柄再次正面朝上放平，停住。",5000),
        new("top-up","7/10  将扳机所在的上缘抬高，立起约 90°，停住。",5000),
        new("bottom-up","8/10  经过放平，反向将握把底部抬高，停住。",5500),
        new("face-down","9/10  将手柄按键面朝下放置，停住（勿按键）。",5000),
        new("final-face-up","10/10  将手柄正面朝上放平，保持不动。",5000)
    ];
    private static bool TargetPresent(string root) =>
        TargetPresent(root,HomeDeviceProbe.Receivers());
    private static bool TargetPresent(string root,(HomeReceiver[] Receivers,bool OtherXbox,bool Valid) inv)=>
        !string.IsNullOrEmpty(root)&&inv.Valid&&inv.Receivers.Length==1&&
        inv.Receivers[0].Product==0x10FC&&inv.Receivers[0].Root==root;

    private static bool CaptureCandidate(ReadOnlySpan<byte> data,long ticks,out Capture capture)
    {
        capture=default;
        if(data.Length!=64||data[0]!=0x12||ticks<0)return false;
        capture=new(ticks,data.Slice(FirstCandidateByte,CandidateBytes).ToArray());return true;
    }
    private static short[] ReadCandidate(Capture sample,CandidateLayout layout)
    {
        var values=new short[6];
        for(int i=0;i<6;i++)
        {
            var value=sample.Candidate.AsSpan(layout.Offset-FirstCandidateByte+2*i,2);
            values[i]=layout.LittleEndian?BinaryPrimitives.ReadInt16LittleEndian(value):BinaryPrimitives.ReadInt16BigEndian(value);
        }
        return values;
    }
    private static bool SustainedReportLoss(long nowMs,long lastReportMs)=>
        lastReportMs>=0&&nowMs>=lastReportMs&&nowMs-lastReportMs>=SustainedReportLossMs;
    private static double Ms(long ticks)=>ticks*1000d/Stopwatch.Frequency;
    private static string F(double value)=>value.ToString("F2",System.Globalization.CultureInfo.InvariantCulture);
    private static string Values(IEnumerable<double> values)=>string.Join(",",values.Select(F));
    private static double Quantile(List<double> sorted,double p)=>sorted.Count==0?0:sorted[Math.Clamp((int)Math.Ceiling(p*sorted.Count)-1,0,sorted.Count-1)];

    private static void AppendStage(StringBuilder report,string id,List<Capture> samples,int invalid,int heartbeatCount,long endTick)
    {
        report.AppendLine($"阶段 {id}：0x12={samples.Count}; 非匹配/等待={invalid}; 心跳={heartbeatCount}");
        if(samples.Count==0){report.AppendLine("无候选报告；不是六轴为零。");return;}
        double elapsed=Ms(samples[^1].Ticks-samples[0].Ticks);
        if(samples.Any(x=>x.Candidate.Length!=CandidateBytes)||samples.Zip(samples.Skip(1),(a,b)=>b.Ticks>a.Ticks).Any(x=>!x))
        {report.AppendLine("记录形状或时间次序无效；不得用于积分。");return;}
        var gaps=samples.Zip(samples.Skip(1),(x,y)=>Ms(y.Ticks-x.Ticks)).ToList();
        gaps.Sort();
        report.AppendLine($"主机读完成时间：跨度ms={F(elapsed)}; 报告速率Hz={(elapsed>0?F((samples.Count-1)*1000/elapsed):"未知")}; Δt p50/p95/max ms={(gaps.Count==0?"未知":F(Quantile(gaps,.5))+"/"+F(Quantile(gaps,.95))+"/"+F(gaps[^1]))}; >100ms间隔={gaps.Count(g=>g>MaxIntegratedGapMs)}");
        // Fixed terminal window relative to the scheduled end, NOT simply the
        // last N packets. Preserve timing and do not silently accept a stale
        // tail that stopped arriving before the end of a pose.
        long tailStart=endTick-(long)(TailMs*Stopwatch.Frequency/1000);
        var tail=samples.Where(x=>x.Ticks>=tailStart&&x.Ticks<=endTick).ToArray();
        report.AppendLine($"末段1500ms：报告数={tail.Length}; 覆盖ms={(tail.Length>1?F(Ms(tail[^1].Ticks-tail[0].Ticks)):"未知")}; 结束距最后样本ms={F(Ms(endTick-samples[^1].Ticks))}");
        foreach(var layout in layouts)
        {
            short[][] values=samples.Select(s=>ReadCandidate(s,layout)).ToArray();
            short[][] endpoint=tail.Select(s=>ReadCandidate(s,layout)).ToArray();
            double[] integral=new double[6];
            double coverage=0; int repeats=0,saturated=0;
            for(int j=0;j<values.Length;j++)
            {
                if(values[j].Any(x=>x==short.MinValue||x==short.MaxValue))saturated++;
                if(j==0)continue;
                if(values[j].SequenceEqual(values[j-1]))repeats++;
                double dt=Ms(samples[j].Ticks-samples[j-1].Ticks);
                if(dt<=0||dt>MaxIntegratedGapMs)continue;
                coverage+=dt;
                for(int i=0;i<6;i++)integral[i]+=(values[j-1][i]+values[j][i])*0.5*dt/1000;
            }
            string ranges=string.Join(",",Enumerable.Range(0,6).Select(i=>$"{values.Min(v=>v[i])}..{values.Max(v=>v[i])}"));
            string terminal=endpoint.Length==0?"未知":Values(Enumerable.Range(0,6).Select(i=>endpoint.Average(v=>(double)v[i])))+"; span="+string.Join(",",Enumerable.Range(0,6).Select(i=>(int)endpoint.Max(v=>v[i])-endpoint.Min(v=>v[i])));
            report.AppendLine($"  {layout}: 六候选通道 min..max={ranges}; 末段均值/幅度={terminal}; 六候选原始积分(counts·s)={Values(integral)}; 积分覆盖ms={F(coverage)}; 逐帧六候选完全相同={repeats}; 边界饱和={saturated}");
        }
    }
    private static string Probe(string root,IProgress<string> stage,CancellationToken token)
    {
        var report=new StringBuilder("Pad2Wheel 天王星 8K 验证（仅匿名候选统计）\n设备：3537:10FC\n输出：无，不发送给 vJoy 或游戏\n不是正式兼容证明。时间为主机读取完成时间；没有设备采样时钟。\n");
        if(!TargetPresent(root))return report.Append("设备变化或多个接收器；未打开。 ").ToString();
        var matches=new List<string>(); int candidates=0;
        foreach(var (_,path) in WindowsPorts.Hid(onlyEightK:true))
        {
            if(Ancestor(path)!=root)continue;
            candidates++;
            using var meta=CreateFile(path,0,3,0,3,0,0);
            if(Descriptor(meta,out var caps))matches.Add(path);
            report.AppendLine($"HID {candidates}: usage={caps.Page:X4}:{caps.Usage:X4}; input={caps.Input}; output={caps.Output}; candidate={matches.Contains(path)}");
        }
        if(matches.Count!=1)return report.Append($"增强报告接口匹配数：{matches.Count}（需唯一）；未发送。 ").ToString();
        using var handle=CreateFile(matches[0],0xC0000000,3,0,3,0x40000000,0);
        if(!Descriptor(handle,out _)||Ancestor(matches[0])!=root||!TargetPresent(root))
            return report.Append("接口不可读写或身份变化；未发送。 ").ToString();
        using var stream=new FileStream(handle,FileAccess.ReadWrite,64,true);
        byte[] heartbeat=new byte[64];heartbeat[0]=0x0F;heartbeat[1]=0xF2;
        byte[] data=new byte[64];
        var watch=Stopwatch.StartNew();long next=0;
        int total=0;long lastReportMs=-1;
        foreach(var phase in phases)
        {
            token.ThrowIfCancellationRequested();
            stage.Report(phase.Instruction+"  全程勿按实体键、扳机或拨动摇杆。");
            long end=watch.ElapsedTicks+(long)(phase.DurationMs*(Stopwatch.Frequency/1000d));
            var samples=new List<Capture>(2048);int invalid=0,heartbeats=0,lastSeconds=-1;
            try
            {
                while(watch.ElapsedTicks<end)
                {
                    token.ThrowIfCancellationRequested();
                    if(SustainedReportLoss(watch.ElapsedMilliseconds,lastReportMs))
                    {
                        AppendStage(report,phase.Id,samples,invalid,heartbeats,watch.ElapsedTicks);
                        return report.Append("已有响应后连续2秒未读到有效形状的 0x12 报告；已停止，不再要求余下动作。").ToString();
                    }
                    int seconds=Math.Max(1,(int)Math.Ceiling(Ms(end-watch.ElapsedTicks)/1000));
                    if(seconds!=lastSeconds)
                    {
                        lastSeconds=seconds;
                        stage.Report(phase.Instruction+"  剩余 "+seconds+" 秒；全程勿按实体键、扳机或拨动摇杆。");
                    }
                    using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);timeout.CancelAfter(500);
                    try
                    {
                        if(watch.ElapsedMilliseconds>=next)
                        {
                            if(!TargetPresent(root)||Ancestor(matches[0])!=root||!Descriptor(handle,out _))
                            {
                                AppendStage(report,phase.Id,samples,invalid,heartbeats,watch.ElapsedTicks);
                                return report.Append("检测中身份/接口变化，已停止；未继续发送。").ToString();
                            }
                            token.ThrowIfCancellationRequested();
                            if(SustainedReportLoss(watch.ElapsedMilliseconds,lastReportMs))
                            {
                                AppendStage(report,phase.Id,samples,invalid,heartbeats,watch.ElapsedTicks);
                                return report.Append("已有响应后连续2秒未读到有效形状的 0x12 报告；已停止，不再要求余下动作。").ToString();
                            }
                            stream.WriteAsync(heartbeat,timeout.Token).AsTask().GetAwaiter().GetResult();
                            stream.FlushAsync(timeout.Token).GetAwaiter().GetResult();
                            next=watch.ElapsedMilliseconds+1000;heartbeats++;
                        }
                        int n=stream.ReadAsync(data,timeout.Token).AsTask().GetAwaiter().GetResult();
                        if(n==0)
                        {
                            AppendStage(report,phase.Id,samples,invalid,heartbeats,watch.ElapsedTicks);
                            return report.Append("接口关闭或读取结束；已停止。").ToString();
                        }
                        long now=watch.ElapsedTicks;
                        if(!CaptureCandidate(data.AsSpan(0,n),now,out var sample)){invalid++;continue;}
                        lastReportMs=watch.ElapsedMilliseconds;
                        // Late reads are counted as missed rather than silently
                        // assigned to a different physical instruction.
                        if(now>end){invalid++;continue;}
                        if(total>=MaxSamples)
                        {
                            AppendStage(report,phase.Id,samples,invalid,heartbeats,watch.ElapsedTicks);
                            return report.Append("报告数量超过安全上限；停止，未完整采样。").ToString();
                        }
                        samples.Add(sample);total++;
                    }catch(OperationCanceledException) when(!token.IsCancellationRequested)
                    {
                        invalid++;
                        // A canceled/ambiguous heartbeat must not lead to a burst
                        // of retries. Keep the pre-existing one-second cadence.
                        if(watch.ElapsedMilliseconds>=next)next=watch.ElapsedMilliseconds+1000;
                    }
                }
            }
            catch(IOException)
            {
                AppendStage(report,phase.Id,samples,invalid,heartbeats,watch.ElapsedTicks);
                return report.Append("接口读取/心跳失败；已停止，无游戏输出。").ToString();
            }
            AppendStage(report,phase.Id,samples,invalid,heartbeats,end);
            if(samples.Count==0)
                return report.Append("本阶段无 0x12 有效形状报告；不再要求余下动作。请回传本报告。").ToString();
        }
        return report.Append("仅候选协议统计；单位、轴向、有效采样率及真实驾驶均未确认。请复制报告供适配核验。").ToString();
    }
    internal static int Verify(string folder)
    {
        Directory.CreateDirectory(folder);string output=Path.Combine(folder,"g7-8k-probe-smoke.txt");
        try
        {
            byte[] frame=new byte[64];frame[0]=0x12;frame[14]=0xFF;frame[15]=0xFE;frame[16]=0x01;frame[17]=0x02;frame[18]=0x80;
            if(!Decode(frame,out var raw)||raw!=(-2,258,-32768)||Decode(frame.AsSpan(0,63),out _))throw new InvalidDataException("frame shape");
            frame[0]=0x10;if(Decode(frame,out _))throw new InvalidDataException("wrong report ID");
            // These are anonymous synthetic candidate-layout and report
            // contract checks, not measured 10FC motion or physical units.
            var expected=new short[]{-1234,2345,-99,8192,-4096,73};
            foreach(var layout in layouts)
            {
                var packet=new byte[64];packet[0]=0x12;Array.Fill(packet,(byte)0xAA,1,63);
                for(int i=0;i<6;i++)
                {
                    var field=packet.AsSpan(layout.Offset+2*i,2);
                    if(layout.LittleEndian)BinaryPrimitives.WriteInt16LittleEndian(field,expected[i]);
                    else BinaryPrimitives.WriteInt16BigEndian(field,expected[i]);
                }
                if(!CaptureCandidate(packet,0,out var capture)||capture.Candidate.Length!=13||!ReadCandidate(capture,layout).SequenceEqual(expected))
                    throw new InvalidDataException("candidate range/endian");
                packet[0]=0x10;
                if(CaptureCandidate(packet,0,out _)||CaptureCandidate(packet.AsSpan(0,63),0,out _)||CaptureCandidate(new byte[65],0,out _))
                    throw new InvalidDataException("capture frame guard");
                packet[0]=0x12;
                if(CaptureCandidate(packet,-1,out _))throw new InvalidDataException("negative capture time");
                var before=ReadCandidate(capture,layout);Array.Clear(packet,0,packet.Length);
                if(!ReadCandidate(capture,layout).SequenceEqual(before))throw new InvalidDataException("capture ownership");
            }
            var samples=new List<Capture>();var blank=new byte[64];blank[0]=0x12;
            blank[13]=0xA7;blank[24]=0xB9;
            foreach(double t in new[]{0d,5d,10d,210d})
            {
                if(!CaptureCandidate(blank,(long)(t*Stopwatch.Frequency/1000),out var sample))
                    throw new InvalidDataException("fixture capture");
                samples.Add(sample);
            }
            var report=new StringBuilder();
            AppendStage(report,"fixture",samples,2,1,(long)(220d*Stopwatch.Frequency/1000));
            string rendered=report.ToString();
            if(!rendered.Contains("0x12=4")||!rendered.Contains(">100ms间隔=1")||
                !rendered.Contains("积分覆盖ms=10.00")||!rendered.Contains("六候选原始积分(counts·s)=0.00,0.00,0.00,0.00,0.00,-181.76")||
                !rendered.Contains("逐帧六候选完全相同=3")||
                !rendered.Contains("offset 13, LE")||!rendered.Contains("offset 14, BE")||
                rendered.Contains(Convert.ToHexString(blank),StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("summary timing, duplication, or privacy");
            var reversed=new StringBuilder();
            AppendStage(reversed,"reversed",[samples[1],samples[0]],0,0,samples[1].Ticks);
            if(!reversed.ToString().Contains("时间次序无效")||reversed.ToString().Contains("原始积分"))
                throw new InvalidDataException("disordered time gate");
            if(SustainedReportLoss(99999,-1)||SustainedReportLoss(2999,1000)||!SustainedReportLoss(3000,1000)||SustainedReportLoss(999,1000))
                throw new InvalidDataException("continuous valid-shape report loss gate");
            var empty=new StringBuilder();AppendStage(empty,"empty",[],0,0,0);
            if(!empty.ToString().Contains("不是六轴为零"))throw new InvalidDataException("no-sample claim");
            var target=new[]{new HomeReceiver(0x10FC,"TEST")};
            if(!TargetPresent("TEST",(target,false,true))||TargetPresent("TEST",(target,false,false))||
                TargetPresent("DIFFERENT",(target,false,true))||TargetPresent("TEST",([],false,true))||
                TargetPresent("TEST",([new(0x10C6,"TEST")],false,true))||
                TargetPresent("TEST",([new(0x10FC,"TEST"),new(0x10FC,"OTHER")],false,true)))
                throw new InvalidDataException("exact unique root");
            // The synthetic root cannot match a real device fingerprint;
            // Probe returns before opening any HID handle, even if a real
            // controller happens to be connected to the CI host.
            string noDevice=Probe("__NO_REAL_DEVICE_8K_VERIFY__",new Progress<string>(),CancellationToken.None);
            if(!noDevice.Contains("未打开")||noDevice.Contains("HID 1")||noDevice.Contains("阶段"))
                throw new InvalidDataException("no device zero-write gate");
            const string ig=@"\\?\hid#vid_3537&pid_10fc&mi_01&ig_00#opaque#{guid}";
            const string unsuffixed=@"\\?\hid#vid_3537&pid_10fc#opaque#{guid}";
            const string other=@"\\?\hid#vid_045e&pid_028e&ig_00#opaque#{guid}";
            const string prefix=@"\\?\hid#vid_3537&pid_10fc0#opaque#{guid}";
            if(!WindowsPorts.AllowedHidPath(ig,true)||WindowsPorts.AllowedHidPath(ig)||
                !WindowsPorts.AllowedHidPath(unsuffixed,true)||WindowsPorts.AllowedHidPath(other,true)||
                WindowsPorts.AllowedHidPath(prefix,true)||WindowsPorts.AllowedHidPath(other))throw new InvalidDataException("HID enumeration policy");
            var x=new HomeInputScan([new(0x10FC,"TEST")],[0],true,null,false);
            if(x.G7()!=null||x.Xbox()!=null||x.DetectedRows(false,false).Count(row=>row.Row.Kind==HomeInputKind.G7EightK&&row.Row.Ticket?.Root=="TEST")!=1)throw new InvalidDataException("8K detection/routing");
            var dual=new HomeInputScan([new(0x1004,"OLD"),new(0x10FC,"TEST")],[0,1],true,null,false);
            if(dual.G7()!=null||dual.Xbox()!=null||dual.DetectedRows(false,false).Single(row=>row.Row.Kind==HomeInputKind.G7EightK).Row.Status.Contains("请先断开")!=true)throw new InvalidDataException("mixed ambiguity");
            var normal=new HomeInputScan([new(0x1004,"OLD")],[0],true,null,false);
            var alternate=new HomeInputScan([new(0x109C,"ALT")],[],true,"ALT",false);
            if(normal.G7()?.Product!=0x1004||alternate.G7()?.Product!=0x109C||new HomeInputScan([],[],true,null,false).DetectedRows(false,false).Any(row=>row.Row.Kind==HomeInputKind.G7EightK))throw new InvalidDataException("legacy/empty detection");
            VerifyMenu(folder);
            File.WriteAllText(output,"PASS: 10FC exact root/unique descriptor gate; candidate ranges, both endians, privacy-minimal aggregate report, ordering/coverage/duplicates, all six raw integrals, sustained report loss, no-device zero writes, actual WPF picker-to-probe, distinct home row, no implicit driving, legacy 1004/109C unchanged. Synthetic only.");return 0;
        }catch(Exception e){File.WriteAllText(output,e.ToString());return 1;}
    }
    // Exercise the actual shipped WPF picker and diagnostic dialog using an
    // impossible synthetic receiver fingerprint. A real 10FC must never be
    // opened by this fixture. Verify no implicit driving ticket or mapping.
    private static void VerifyMenu(string folder)
    {
        Application.Current.ShutdownMode=ShutdownMode.OnExplicitShutdown;
        string scratch=Path.Combine(folder,"g7-eightk-menu-fixture-"+Guid.NewGuid().ToString("N"));
        MainWindow window=null;
        try
        {
            var profiles=new Profiles(scratch);
            window=new MainWindow(profiles,true);
            window.VerifyPage("home",new Telemetry("未启动"));
            const string fakeRoot="__NO_REAL_DEVICE_8K_VERIFY__";
            var scan=new HomeInputScan([new(0x10FC,fakeRoot)],[0],true,null,false);
            HomeInputTicket ticket=null;Exception failure=null;
            int state=0,ticks=0;
            static IEnumerable<DependencyObject> All(DependencyObject node)
            {
                yield return node;
                foreach(var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>())
                    foreach(var item in All(child))yield return item;
            }
            var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(30)};
            timer.Tick+=(_,_) =>
            {
                var picker=Application.Current.Windows.OfType<Window>().FirstOrDefault(w=>w.IsVisible&&w.Title=="连接设备");
                var diag=Application.Current.Windows.OfType<Window>().FirstOrDefault(w=>w.IsVisible&&w.Title=="天王星 8K 兼容验证");
                try
                {
                    if(++ticks>300)throw new InvalidOperationException("8K menu fixture timed out.");
                    if(state==0&&picker!=null)
                    {
                        var buttons=All(picker).OfType<Button>().ToArray();
                        Button Find(string id)=>buttons.SingleOrDefault(b=>AutomationProperties.GetAutomationId(b)==id);
                        var row=Find("device-found-G7EightK-0");
                        if(row==null||Find("home-connect-refresh")?.IsEnabled!=true)return;
                        if(!row.IsEnabled||Find("home-connect-start")?.IsEnabled!=false)
                            throw new InvalidDataException("8K row must not implicitly route game");
                        state=1;
                        // Open the nested modal from a queued callback so the
                        // timer can inspect the dialog during its dispatcher loop.
                        picker.Dispatcher.BeginInvoke(new Action(()=>row.RaiseEvent(new RoutedEventArgs(Button.ClickEvent))));
                    }
                    else if(state==1&&diag!=null)
                    {
                        var controls=All(diag).OfType<Button>().ToArray();
                        var start=controls.Single(b=>AutomationProperties.GetAutomationId(b)=="g7-eightk-start");
                        var copy=controls.Single(b=>AutomationProperties.GetAutomationId(b)=="g7-eightk-copy");
                        if(!start.IsEnabled||copy.IsEnabled)throw new InvalidDataException("initial 8K dialog controls");
                        state=2;
                        diag.Dispatcher.BeginInvoke(new Action(()=>start.RaiseEvent(new RoutedEventArgs(Button.ClickEvent))));
                    }
                    else if(state==2&&diag!=null)
                    {
                        var copy=All(diag).OfType<Button>().Single(b=>AutomationProperties.GetAutomationId(b)=="g7-eightk-copy");
                        if(!copy.IsEnabled)return;
                        var result=All(diag).OfType<TextBox>().Single(t=>AutomationProperties.GetAutomationId(t)=="g7-eightk-report");
                        if(!result.IsReadOnly||!result.Text.Contains("未打开")||result.Text.Contains("HID 1")||result.Text.Contains("阶段"))
                            throw new InvalidDataException("actual 8K no-device report");
                        state=3;diag.Close();
                    }
                    else if(state==3&&picker!=null&&diag==null)
                    {
                        var start=All(picker).OfType<Button>().Single(b=>AutomationProperties.GetAutomationId(b)=="home-connect-start");
                        if(start.IsEnabled)throw new InvalidDataException("diagnostic changed driving selection");
                        state=4;timer.Stop();picker.Close();
                    }
                }
                catch(Exception error)
                {
                    failure=error;timer.Stop();
                    diag?.Close();picker?.Close();
                }
            };
            timer.Start();
            window.VerifyHomeConnections(_=>scan,t=>ticket=t);
            timer.Stop();
            if(failure!=null)throw failure;
            if(state!=4||ticket!=null||profiles.Devices!=DeviceMap.Default||File.Exists(Path.Combine(profiles.Root,"devices.json")))
                throw new InvalidDataException("8K menu fixture must not drive or persist a map");
        }
        finally{window?.Close();if(Directory.Exists(scratch))Directory.Delete(scratch,true);}
    }
    internal static void Show(Window owner,string root)
    {
        var panel=new StackPanel{Margin=new Thickness(20)};
        var dialog=new Window{Owner=owner,Title="天王星 8K 兼容验证",Width=690,Height=570,WindowStartupLocation=WindowStartupLocation.CenterOwner,Content=panel};
        var status=new TextBlock{Text="只保留本次的天王星 8K 接收器并退出游戏、官方手柄软件。点开始后按 10 条提示操作，每一步停住等待下一条；约 50 秒。全程勿按实体键、扳机或拨动摇杆。只发送临时心跳，不改设置、配对、驱动或固件，不输出游戏；报告只包含匿名候选统计。",TextWrapping=TextWrapping.Wrap};panel.Children.Add(status);
        var result=new TextBox{IsReadOnly=true,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Height=250,Margin=new Thickness(0,12,0,12)};panel.Children.Add(result);
        var start=new Button{Content="开始检测",Height=36};var copy=new Button{Content="复制报告",IsEnabled=false,Height=36};panel.Children.Add(start);panel.Children.Add(copy);
        AutomationProperties.SetAutomationId(start,"g7-eightk-start");
        AutomationProperties.SetAutomationId(copy,"g7-eightk-copy");
        AutomationProperties.SetAutomationId(result,"g7-eightk-report");
        using var cancel=new CancellationTokenSource();
        CancellationToken token=cancel.Token;bool running=false,closePending=false;
        dialog.Closing+=(_,e)=>
        {
            if(!running)return;
            e.Cancel=true;closePending=true;cancel.Cancel();status.Text="正在结束检测，请稍等…";
        };
        copy.Click+=(_,_)=>Clipboard.SetText(result.Text);
        start.Click+=async(_,_)=>
        {
            running=true;start.IsEnabled=false;copy.IsEnabled=false;
            var progress=new Progress<string>(s=>{if(running&&!closePending)status.Text=s;});
            try{result.Text=await Task.Run(()=>Run(root,progress,token));}
            catch(OperationCanceledException){result.Text="已取消检测。";}
            catch(Exception e){result.Text="天王星 8K：检测失败（"+e.GetType().Name+"），没有输出游戏。";}
            finally{running=false;}
            if(closePending){dialog.Close();return;}
            copy.IsEnabled=true;status.Text="检测结束，请复制报告（不要自行判断原始数值）。";
        };
        dialog.ShowDialog();
    }
}
