using G7Probe;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Microsoft.Win32;
using G7Pro;
namespace G7Pro {
internal sealed record GenericSwitchLabels(int Kind,int[] Labels);
internal sealed record GenericControllerLabels(int[] Axes,int[] Buttons,GenericSwitchLabels[] Switches);
internal sealed record Sample(float[] Axes,byte[] Buttons,int[] Switches);
internal static class ProbeLog {internal static void Noop(string s){}}
internal sealed class Window(string name,int axis,int buttons,int switches)
{
    internal string Name=name;
    internal int Count;
    internal float[] Min=Enumerable.Repeat(1f,axis).ToArray(),Max=new float[axis],Sum=new float[axis];
    internal bool[] ButtonSeen=new bool[buttons];
    internal int[] SwitchMask=new int[switches];
    internal void Add(Sample s){
      Count++;
      for(int i=0;i<axis;i++){Min[i]=Math.Min(Min[i],s.Axes[i]);Max[i]=Math.Max(Max[i],s.Axes[i]);Sum[i]+=s.Axes[i];}
      for(int i=0;i<buttons;i++)ButtonSeen[i]|=s.Buttons[i]!=0;
      for(int i=0;i<switches;i++)SwitchMask[i]|=1<<s.Switches[i];
    }
    internal float Mean(int i)=>Count==0?float.NaN:Sum[i]/Count;
    internal string Report()=>Count==0?$"{Name} samples=0":$"{Name} samples={Count} axes[min,max,mean]="+string.Join(";",Min.Select((x,i)=>FormattableString.Invariant($"{i}:{x:F3},{Max[i]:F3},{Mean(i):F3}")))+
      " pressed_button_indexes="+string.Join(",",ButtonSeen.Select((b,i)=>(b,i)).Where(x=>x.b).Select(x=>x.i))+
      " switch_position_masks="+string.Join(",",SwitchMask.Select(x=>$"0x{x:X}"));
}
internal static class Evaluate {
 internal static string Result(Window[] w){
   if(w.Length!=5||w.Any(x=>x.Count<10))return "NO_DATA_OR_INCOMPLETE";
   int[] changed(Window x)=>Enumerable.Range(0,w[0].Min.Length).Where(i=>Math.Abs(x.Mean(i)-w[0].Mean(i))>=.18f).ToArray();
   var l=changed(w[1]);var r=changed(w[2]);var both=changed(w[3]);
   if(l.Length==1 && r.Length==1 && l[0]==r[0])return "SHARED_AXIS";
   if(l.Length!=1||r.Length!=1||!both.Contains(l[0])||!both.Contains(r[0])||both.Length!=2)return "INCONCLUSIVE";
   int[] axes=[l[0],r[0]];
   for(int j=0;j<2;j++){int i=axes[j];var neutral=w[0].Mean(i);var active=w[j+1].Mean(i);
     if(w[0].Max[i]-w[0].Min[i]>.08||w[4].Max[i]-w[4].Min[i]>.08||Math.Abs(w[4].Mean(i)-neutral)>.08||
        Math.Abs(w[j+1].Max[i]-w[j+1].Min[i])>.12||Math.Abs(w[3].Max[i]-w[3].Min[i])>.12||
        Math.Abs(w[3].Mean(i)-active)>.12||Math.Abs(w[2-j].Mean(i)-neutral)>.08)return "INCONCLUSIVE";
   }
   return $"INDEPENDENT_OBSERVED LT={l[0]} RT={r[0]}";
 }
 internal static bool Verify(){
   Window[] Make(float[][] states)=>states.Select((v,i)=>{var w=new Window(i.ToString(),2,1,1);for(int j=0;j<20;j++)w.Add(new(v,[0],[0]));return w;}).ToArray();
   var good=Make([[0,0],[1,0],[0,1],[1,1],[0,0]]);
   var shared=Make([[.5f,0],[1,0],[0,0],[.5f,0],[.5f,0]]);
   var no=Make([[0,0],[0,0],[0,0],[0,0],[0,0]]);
   no[2].Count=0;
   var wrong=Make([[0,0],[1,0],[0,1],[0,1],[0,0]]);
   return Result(good)=="INDEPENDENT_OBSERVED LT=0 RT=1"&&Result(shared)=="SHARED_AXIS"&&Result(no)=="NO_DATA_OR_INCOMPLETE"&&Result(wrong)=="INCONCLUSIVE";
 }
}
internal static class Program {
 static int Main(string[] args){
   CultureInfo.CurrentCulture=CultureInfo.InvariantCulture;Console.OutputEncoding=Encoding.UTF8;
   if(args.SequenceEqual(new[]{"--self-test"})){bool ok=Evaluate.Verify();Console.WriteLine("Probe aggregate self-test: "+ok);return ok?0:1;}
   if(args.Length!=0)return 2;
   var report=new List<string>{"P2W read-only 109C probe | 1.0.0 | no output"};
   Console.WriteLine("G7 Pro 只读诊断（约 20 秒）。关闭 Pad2Wheel 和游戏，只保留需要检测的 G7 Pro。不会改设置、启动体感或输出。\n准备好按回车开始；关闭窗口可取消。");
   if(Console.ReadLine()==null)return 2;
   try{
     bool? installed=null;
     try{using var key=Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\HidHide");installed=key!=null;}catch{}
     report.Add("HidHide registered="+installed);
     try{using var hide=HidHide.Open();var rules=hide.Read();bool? allowed=null;try{allowed=rules.Apps.Contains(HidHide.NativePath(Environment.ProcessPath),StringComparer.OrdinalIgnoreCase)!=rules.Inverse;}catch{}
       report.Add($"HidHide active={rules.Active} any_hidden={rules.Devices.Length>0} probe_path_allowed={allowed}");}
     catch{report.Add("HidHide rules_readable=false");}
     using var p=NativeProbe.Open();
     var labels=p.Labels;
     report.Add($"physical=3537:109C proven=true endpoint={p.Vendor:X4}:{p.Product:X4} kinds={p.Kinds:X8}");
     report.Add($"axes_count={labels.Axes.Length} labels="+string.Join(",",labels.Axes));
     report.Add($"buttons_count={labels.Buttons.Length} labels="+string.Join(",",labels.Buttons));
     report.Add($"switches_count={labels.Switches.Length} labels="+string.Join(";",labels.Switches.Select(x=>x.Kind+":"+string.Join(",",x.Labels))));
     string[] names=["neutral","left","right","both","released"];
     string[] prompts=["松开所有按键、摇杆及扳机。","只把左扳机捏到底并保持。","只把右扳机捏到底并保持。","同时把左右扳机捏到底并保持。","松开所有按键、摇杆及扳机。"];
     var windows=new List<Window>();
     for(int i=0;i<names.Length;i++){
       Console.WriteLine(prompts[i]+" 现在做，保持到下一条提示。");
       Thread.Sleep(1500);
       var win=new Window(names[i],labels.Axes.Length,labels.Buttons.Length,labels.Switches.Length);
       var watch=Stopwatch.StartNew();
       while(watch.ElapsedMilliseconds<1800){if(p.Read(out var s))win.Add(s);Thread.Sleep(25);}
       if(!p.StillSame())throw new UserIssue("接收器在采样时断开或改变。");
       windows.Add(win);report.Add(win.Report());
     }
     report.Add("result="+Evaluate.Result(windows.ToArray()));
   }catch(UserIssue e){report.Add("probe_stopped="+e.Message);}
   catch(Exception e){report.Add($"probe_error_hresult=0x{e.HResult:X8}");}
   try{
     var path=Path.Combine(AppContext.BaseDirectory,"G7-109C-诊断-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+".txt");
     using(var writer=new StreamWriter(new FileStream(path,FileMode.CreateNew,FileAccess.Write),new UTF8Encoding(true)))foreach(var line in report)writer.WriteLine(line);
     Console.WriteLine("完成。请把同目录生成的 G7-109C-诊断 TXT 发回。");
   }catch{Console.WriteLine("无法保存文件，可复制下面的结果：");foreach(var line in report)Console.WriteLine(line);}
   Console.WriteLine("按回车关闭。");Console.ReadLine();return 0;
 }
}
}
namespace G7Probe {internal sealed class UserIssue(string message):Exception(message);}
