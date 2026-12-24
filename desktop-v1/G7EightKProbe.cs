using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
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
    private static string Probe(string root,IProgress<string> stage,CancellationToken token)
    {
        var report=new StringBuilder("Pad2Wheel 天王星 8K 验证\n设备：3537:10FC\n输出：无\n");
        var inv=HomeDeviceProbe.Receivers();
        if(!inv.Valid||inv.Receivers.Length!=1||!inv.Receivers.Any(x=>x.Product==0x10FC&&x.Root==root))return report.Append("设备变化或多个接收器；未打开。 ").ToString();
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
        if(!Descriptor(handle,out _)||Ancestor(matches[0])!=root)return report.Append("接口不可读写或身份变化；未发送。 ").ToString();
        using var stream=new FileStream(handle,FileAccess.ReadWrite,64,true);
        byte[] heartbeat=new byte[64];heartbeat[0]=0x0F;heartbeat[1]=0xF2;
        byte[] data=new byte[64];
        for(int phase=0;phase<4;phase++)
        {
            stage.Report(phase switch {0=>"保持手柄摆正静止（3 秒）",1=>"像方向盘一样向右转动约 90 度并停住（5 秒）",2=>"向左转回原位置并停住（5 秒）",_=>"再次保持静止（3 秒）"});
            var watch=Stopwatch.StartNew();long next=0,last=-1; double[] sums=[0,0,0]; long observed=0; int count=0,invalid=0;int[] min=[32767,32767,32767],max=[-32768,-32768,-32768];
            while(watch.ElapsedMilliseconds<(phase is 1 or 2?5000:3000))
            {
                token.ThrowIfCancellationRequested();
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);timeout.CancelAfter(500);
                try
                {
                    if(watch.ElapsedMilliseconds>=next){stream.WriteAsync(heartbeat,timeout.Token).AsTask().GetAwaiter().GetResult();stream.FlushAsync(timeout.Token).GetAwaiter().GetResult();next=watch.ElapsedMilliseconds+1000;}
                    int n=stream.ReadAsync(data,timeout.Token).AsTask().GetAwaiter().GetResult();
                    if(!Decode(data.AsSpan(0,n),out var a)){invalid++;continue;}
                    count++;int[] v=[a.X,a.Y,a.Z];long current=watch.ElapsedTicks;long delta=last<0?0:current-last;last=current;
                    if(delta>Stopwatch.Frequency/10)delta=0; observed+=delta;
                    for(int i=0;i<3;i++){min[i]=Math.Min(min[i],v[i]);max[i]=Math.Max(max[i],v[i]);sums[i]+=v[i]*(double)delta/Stopwatch.Frequency;}
                }catch(OperationCanceledException) when(!token.IsCancellationRequested){invalid++;}
            }
            report.AppendLine($"阶段 {phase+1}：0x12={count}，非匹配/等待={invalid}，三通道原始变化幅度={(count==0?"未知":string.Join(",",min.Zip(max,(a,b)=>b-a)))}；有效覆盖秒={observed/(double)Stopwatch.Frequency:F2}；三通道原始积分={string.Join(",",sums.Select(x=>x.ToString("F2",System.Globalization.CultureInfo.InvariantCulture)))}");
        }
        return report.Append("仅候选协议采样，单位及轴向未确认。请复制报告供适配核验。 ").ToString();
    }
    internal static int Verify(string folder)
    {
        Directory.CreateDirectory(folder);string output=Path.Combine(folder,"g7-8k-probe-smoke.txt");
        try
        {
            byte[] frame=new byte[64];frame[0]=0x12;frame[14]=0xFF;frame[15]=0xFE;frame[16]=0x01;frame[17]=0x02;frame[18]=0x80;
            if(!Decode(frame,out var raw)||raw!=(-2,258,-32768)||Decode(frame.AsSpan(0,63),out _))throw new InvalidDataException("frame shape");
            frame[0]=0x10;if(Decode(frame,out _))throw new InvalidDataException("wrong report ID");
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
            File.WriteAllText(output,"PASS: 10FC report guard, signed axis decode, distinct home row, no implicit driving, legacy 1004/109C routes unchanged. Synthetic only.");return 0;
        }catch(Exception e){File.WriteAllText(output,e.ToString());return 1;}
    }
    internal static void Show(Window owner,string root)
    {
        var panel=new StackPanel{Margin=new Thickness(20)};
        var dialog=new Window{Owner=owner,Title="天王星 8K 兼容验证",Width=650,Height=490,WindowStartupLocation=WindowStartupLocation.CenterOwner,Content=panel};
        var status=new TextBlock{Text="请保持手柄连接。检测会向对应 HID 接口发送临时心跳，不改设置或固件、不输出游戏。",TextWrapping=TextWrapping.Wrap};panel.Children.Add(status);
        var result=new TextBox{IsReadOnly=true,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Height=250,Margin=new Thickness(0,12,0,12)};panel.Children.Add(result);
        var start=new Button{Content="开始检测",Height=36};var copy=new Button{Content="复制报告",IsEnabled=false,Height=36};panel.Children.Add(start);panel.Children.Add(copy);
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
            copy.IsEnabled=true;status.Text="检测结束，请复制报告。";
        };
        dialog.ShowDialog();
    }
}
