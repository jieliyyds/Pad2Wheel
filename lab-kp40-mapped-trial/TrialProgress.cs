using System.Globalization;
using System.Text;
namespace Kp40Mapped.Trial;

// The user explicitly confirms they are holding the natural center when
// clicking the initial start and consent dialog. A bounded real stable window
// can fulfill that confirmation without a second click. If it expires,
// the session stops; retry requires a fresh explicit start and prompt.
internal sealed class CenterIntent
{
    internal const int WindowMs=60000;
    private long until=-1;
    internal void Begin(long now,bool explicitCenteredConsent){until=explicitCenteredConsent&&now>=0&&now<=long.MaxValue-WindowMs?now+WindowMs:-1;}
    internal bool Waiting(long now)=>until>=0&&now>=until-WindowMs&&now<=until;
    internal long Remaining(long now)=>Waiting(now)?until-now:0;
    internal bool TryComplete(PreviewSession session,long now,bool manualClick)
    {
        if(!Waiting(now))return false;
        if(!session.CanRecenter(now))return false;
        if(!session.Recenter(now,true)){until=-1;return false;}
        until=-1;return true;
    }
}
internal enum Phase { Starting, Center, Challenge, Ready, PendingGame, Playing, Ended }
internal enum CalibrationOutcome { Stopped, CenterCueTimeout, CenterTimeout, DirectionCueRejected, DirectionTimeout, DirectionCueTimeout, MappingConfirmed, OppositeDirection, DirectionEvidenceRejected }
internal sealed record CalibrationSummary(Phase PhaseBeforeStop, bool CenterAccepted, CenterEvidence Center, int[] CenterBlockCounts, long MaxCenterHold, ChallengeStage? DirectionStage, ChallengeBlock DirectionBlock, int DirectionSteps, bool Reverse, CalibrationOutcome Outcome);
internal sealed record TrialSummary(string Game,string StopReason,int Samples,long MaxGap,bool MappingConfirmed,
    double Deadzone,long Acquires,long Writes,long NonNeutralWrites,long SteeringWrites,long PedalWrites,long Releases,bool CleanupUnconfirmed,bool DriverBlocked,
    int PhysicalMenuBefore,int PhysicalMenuDuring,int PhysicalViewBefore,int PhysicalViewDuring,CalibrationSummary? Calibration=null);
internal static class TrialReport
{
    internal const string Version="KP40 官方映射试玩 V3（仅三轴，不是原生六轴）";
    internal static string Build(TrialSummary s)
    {
        // Never include raw messages in reports. Map the known stop cases to
        // fixed anonymous descriptions, independent of OS exception detail.
        string reason=StopLabel(s);
        string basename=GameWhitelist.Names.Contains(s.Game)?s.Game:"未记录";
        var text=new StringBuilder();
        text.AppendLine(Version);
        text.AppendLine("实验说明=实际vJoy只输出转向/油门/刹车百分比；不输出任何虚拟按钮；不证明游戏使用了vJoy输入。");
        text.AppendLine("游戏="+basename);
        text.AppendLine("普通XInput新鲜样本="+s.Samples+"；最长主机间隔ms="+s.MaxGap);
        text.AppendLine("本会话双向输入关联="+(s.MappingConfirmed?"已验证":"尚未验证")+"；独立映射死区="+(s.Deadzone*100).ToString("F1",CultureInfo.InvariantCulture)+"%");
        text.AppendLine("vJoy初始中性确认获取次数="+s.Acquires+"；实际成功UpdateVJD三轴写入次数="+s.Writes+"；非零三轴写入="+s.NonNeutralWrites+"；非零转向写入="+s.SteeringWrites+"；有效油刹写入="+s.PedalWrites);
        text.AppendLine("确认中性后释放次数="+s.Releases+"；清理未确认="+(s.CleanupUnconfirmed?"是":"否")+"；驱动调用超时="+(s.DriverBlocked?"是":"否"));
        text.AppendLine("物理XInput START标志观测（输出前/输出期间）="+s.PhysicalMenuBefore+"/"+s.PhysicalMenuDuring+
            "；BACK标志观测（输出前/输出期间）="+s.PhysicalViewBefore+"/"+s.PhysicalViewDuring+
            "。仅聚合输入标志，不等于游戏菜单动作；虚拟按键输出始终为零。");
        if(s.Calibration is { } c)
        {
            text.AppendLine($"最终停止前阶段={c.PhaseBeforeStop}；中心已确认={(c.CenterAccepted?"是":"否")}；方向完成步骤={c.DirectionSteps}/4；方向阶段={c.DirectionStage?.ToString()??"未进入"}；方向阻碍={c.DirectionBlock}；已选反转={(c.Reverse?"是":"否")}");
            text.AppendLine($"最后中心阻碍={c.Center.Block}；最后静稳份数/时长ms={c.Center.Count}/{c.Center.HoldMs}；中心最大连续静稳ms={c.MaxCenterHold}");
            text.AppendLine("中心阻碍聚合（提示后的新鲜样本）="+string.Join("；",Enum.GetValues<CenterBlock>().Select(b=>$"{b}={c.CenterBlockCounts[(int)b]}")));
            text.AppendLine("校准终止类别="+c.Outcome);
        }
        if(s.Writes==0)text.AppendLine("本轮没有vJoy实际写入；不能据此判断游戏方向盘兼容。");
        text.AppendLine("最终停止原因="+reason);
        text.AppendLine("不用为本报告再运行；发送一次本文件，或复制报告。若仍有菜单/双轴冲突，请说明现象。");
        return text.ToString();
    }
    private static string StopLabel(TrialSummary s)
    {
        if(s.CleanupUnconfirmed)return "CleanupUnconfirmed：中性或释放未确认，已锁死。";
        if(s.DriverBlocked)return "DriverTimeout：调用超时，禁止继续；未保证中性。";
        var r=s.StopReason??"";
        if(r.Contains("用户停止")||r.Contains("关闭工具"))return "UserStop：用户停止或关闭。";
        if(r.Contains("驱动和组件")||r.Contains("2.2.2.0"))return "DriverVersion：驱动/API版本或匹配未通过。";
        if(r.Contains("vJoy不可用、已被占用或获取时状态改变"))return "AcquireOrGateFailed：虚拟设备不可用、占用或获取时输出条件改变。";
        if(r.Contains("输出授权或新鲜度失效"))return "OutputGateOrFreshness：输出授权或输入新鲜度失效。";
        if(r.Contains("输入断流、时间或身份变化"))return "InputTimingOrIdentity：连续性、时间或设备身份核对失败。";
        if(r.Contains("未抢占")||r.Contains("已有方向盘")||r.Contains("先正常退出北通客户端")||r.Contains("已被别的程序占用"))return "Busy：其他控制程序或vJoy设备占用。";
        if(r.Contains("退出或变化")||r.Contains("所选游戏进程"))return "GameChanged：选定游戏退出或发生变化。";
        if(r.Contains("拓扑")||r.Contains("身份")||r.Contains("槽")||r.Contains("唯一"))return "InputIdentity：输入身份、槽位或接收器核对未通过。";
        if(r.Contains("采样")||r.Contains("断流")||r.Contains("时间"))return "InputTiming：普通输入新鲜度或连续性失效。";
        if(r.Contains("反方向")||r.Contains("方向步骤")||r.Contains("方向核对")||r.Contains("证据不足")||r.Contains("中心"))return "MappingIncomplete：转向或中心证据不足。";
        if(r.Contains("休眠")||r.Contains("会话"))return "SessionChanged：系统电源或会话变化。";
        if(r.Contains("窗口")||r.Contains("前台")||r.Contains("白名单")||r.Contains("授权"))return "ForegroundOrConsent：窗口或明确授权失效。";
        if(r.Contains("输入读取")||r.Contains("设备枚举"))return "InputRead：普通输入读取或枚举失败。";
        // A source/calibration failure may say that vJoy was NOT acquired.
        // Such evidence must retain the concrete source failure, not be
        // misclassified as a vJoy driver failure.
        if(r.Contains("vJoy")||r.Contains("方向盘数据"))return "VJoyUnavailable：虚拟设备获取、状态或输出异常。";
        return "OtherStop：Windows或输入异常；工具窗口显示现场提示。";
    }
    internal static string? SaveUnique(string directory,string report)
    {
        // Explicitly scoped to EXE's directory, no overwrites. If writing
        // fails, remove only the file this invocation just created.
        try
        {
            for(int i=0;i<10;i++)
            {
                string path=Path.Combine(directory,"KP40-Mapped-V3-"+DateTime.Now.ToString("yyyyMMdd-HHmmss",CultureInfo.InvariantCulture)+(i==0?"":"-"+i)+".txt");
                FileStream stream;
                try{stream=new(path,FileMode.CreateNew,FileAccess.Write,FileShare.Read);}
                catch(IOException) when(File.Exists(path)){continue;}
                try
                {
                    using(stream){byte[] bytes=new UTF8Encoding(false).GetBytes(report);stream.Write(bytes);stream.Flush(true);}
                    return path;
                }
                catch{try{File.Delete(path);}catch{}return null;}
            }
        }
        catch(Exception){}
        return null;
    }
}
