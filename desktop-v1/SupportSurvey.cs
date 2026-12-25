namespace G7Pro;

internal enum SupportCategory { Success, Device, Motion, Controls, Game, Isolation, Other }
internal enum SupportObservation
{
    Unknown, HomeInputOk, InGameOk, AllStepsOk, Receiver, Bluetooth, Wired,
    NoAngle, AngleIntermittent, AngleWrong, Accelerator, Brake, Buttons, MultipleControls,
    WheelMissing, InvalidConfig, NoGameOutput, InputAlternates, DoubleInput, LostAfterIsolation,
    StartupOrDriver, Configuration, UpdateOrOther
}
internal sealed record SupportAnswer(SupportCategory Category, SupportObservation Observation = SupportObservation.Unknown,
    string GameId = null, GamePlatform Platform = GamePlatform.Unknown, bool ShareForzaStructure=false, string ForzaLocalFile=null);

// Only fixed, localized phrases and stable codes are included in the automatically generated report.
// The player's answers are self-reported observations, not conclusions from probes.
internal static class SupportSurvey
{
    internal sealed record Choice(SupportObservation Id, string Label);
    internal sealed record Topic(SupportCategory Id, string Label, string Question, string Focus,
        bool GameContext, params Choice[] Choices);
    private static Choice C(SupportObservation id,string label)=>new(id,label);
    internal static readonly IReadOnlyList<Topic> Topics=Array.AsReadOnly(new Topic[]
    {
        new(SupportCategory.Success,"使用正常 / 分享成功","你已经确认了哪一项？","核对输入、实际匹配和驱动写入；仅玩家声明游戏体验。",true,
            C(SupportObservation.HomeInputOk,"软件输入已正常"),C(SupportObservation.InGameOk,"游戏内已经能玩"),C(SupportObservation.AllStepsOk,"设备、配置和游戏都正常")),
        new(SupportCategory.Device,"找不到手柄 / 无法连接","你用哪种方式连接电脑？","重点核对 PnP、HID、XInput 和 GameInput 的枚举及绑定结果。",true,
            C(SupportObservation.Receiver,"2.4G 无线接收器"),C(SupportObservation.Bluetooth,"蓝牙"),C(SupportObservation.Wired,"USB 数据线")),
        new(SupportCategory.Motion,"已连接，体感不动 / 异常","软件里转动手柄，方向盘表现如何？","重点核对选定转向来源、体感链路、启动阶段及暂停原因。",true,
            C(SupportObservation.NoAngle,"角度始终不动"),C(SupportObservation.AngleIntermittent,"时动时不动"),C(SupportObservation.AngleWrong,"方向 / 幅度不对")),
        new(SupportCategory.Controls,"油门 / 刹车 / 其他按键异常","哪一项没有正常响应？","重点核对输入接口、分配、扳机／按键来源及 vJoy 能力。",true,
            C(SupportObservation.Accelerator,"油门 RT"),C(SupportObservation.Brake,"刹车 LT"),C(SupportObservation.Buttons,"按键 / 换挡"),C(SupportObservation.MultipleControls,"多项都异常")),
        new(SupportCategory.Game,"进入游戏后不工作","游戏里面发生了什么？","重点核对所选游戏版本、配置写入、前台白名单匹配与驱动写入；写入不证明游戏读取。",true,
            C(SupportObservation.WheelMissing,"游戏找不到方向盘"),C(SupportObservation.InvalidConfig,"提示方向盘配置无效"),C(SupportObservation.NoGameOutput,"能识别但操作没反应")),
        new(SupportCategory.Isolation,"按键乱跳 / 重复输入（防抢）","最明显的现象是什么？","重点核对 HidHide 现有规则、目标游戏与设备；不会自动改动驱动。",true,
            C(SupportObservation.InputAlternates,"两种按键图标来回跳"),C(SupportObservation.DoubleInput,"一次操作出现两次输入"),C(SupportObservation.LostAfterIsolation,"设了防抢后设备失效")),
        new(SupportCategory.Other,"其他 / 不确定","大概在哪一步遇到问题？","重点核对全部启动、输入、驱动和游戏状态；无明确原因时保留未知。",true,
            C(SupportObservation.StartupOrDriver,"打开软件 / 安装驱动"),C(SupportObservation.Configuration,"设置设备或游戏"),C(SupportObservation.UpdateOrOther,"更新 / 其他功能"))
    });

    internal static bool ForzaAvailable(SupportCategory c,string id,GamePlatform platform) => c==SupportCategory.Game && (id is "fh5" or "fm2023") && (platform is GamePlatform.Steam or GamePlatform.Xbox);
    internal static Topic Find(SupportCategory id)=>Topics.FirstOrDefault(t=>t.Id==id);
    internal static SupportAnswer Normalize(SupportAnswer answer)
    {
        if(answer==null||Find(answer.Category) is not { } t)return null;
        return new(t.Id,t.Choices.Any(c=>c.Id==answer.Observation)?answer.Observation:SupportObservation.Unknown,
            t.GameContext&&GameCatalog.IsBuiltIn(answer.GameId)?answer.GameId:null,
            t.GameContext&&Enum.IsDefined(answer.Platform)?answer.Platform:GamePlatform.Unknown,
            answer.ShareForzaStructure&&ForzaAvailable(answer.Category,answer.GameId,answer.Platform),
            answer.ShareForzaStructure&&ForzaAvailable(answer.Category,answer.GameId,answer.Platform)&& answer.ForzaLocalFile is {Length:>0 and <=1024}?answer.ForzaLocalFile:null);
    }
    internal static string[] Lines(SupportAnswer answer)
    {
        if(Normalize(answer) is not { } safe)return ["玩家反馈：未分类（非软件检测结果）。"];
        var t=Find(safe.Category);
        var c=t.Choices.FirstOrDefault(x=>x.Id==safe.Observation);
        var lines=new List<string>{
            "玩家反馈（由玩家选择，不是软件检测结果）：",
            $"主类：[{t.Id}] {t.Label}",
            $"{t.Question} [{safe.Observation}] {c?.Label??"不确定／未核对"}",
            $"排查重点：{t.Focus}"
        };
        if(t.GameContext)
        {
            // The automatic section separately lists the saved and actually matched game; never replace either.
            lines.Add("反馈所指游戏（玩家自述）："+SupportDiagnostics.Label(safe.GameId));
            lines.Add("反馈所指平台（玩家自述）："+GameCatalog.PlatformName(safe.Platform));
        }
        lines.Add("");
        return lines.ToArray();
    }
    internal static string[] Focus(SupportAnswer answer,InputAttempt attempt,bool thisRun,string[] evidence)
    {
        if(Normalize(answer) is not { } safe)return [];
        string when=attempt==null?"无启动记录":thisRun?"本次":"上一次本地记录";
        var lines=new List<string>{"相关自动检测摘要（完整证据仍在下方）：",
            "对应启动记录："+when+(attempt==null?"":"；"+InputReport.PhaseText(attempt.Phase)+"；"+attempt.Result+"；["+attempt.Fault+"]")};
        if(safe.Category==SupportCategory.Motion)
            lines.Add("体感连接（该启动记录）："+(attempt?.MotionOpened==true?"已打开":"未确认")+
                "；曾暂停："+(attempt==null?"未知":attempt.Pause.ToString()));
        if(safe.Category==SupportCategory.Controls)
            lines.Add("输入接口（该启动记录）："+(attempt?.G7Buttons is G7ControlsRoute route&&route!=G7ControlsRoute.NotConfirmed?route.ToString():"未确认 G7 专用油刹／按键接口，其他输入见下方"));
        if(safe.Category is SupportCategory.Game or SupportCategory.Success)
            lines.Add("该启动记录的前台匹配："+ (attempt?.LastMatchedGame is ReportGame matched&&matched!=ReportGame.None?
                (attempt.CatalogGame==null?matched.ToString():SupportDiagnostics.Label(attempt.CatalogGame)):"无匹配记录")+
                "；驱动写入："+(attempt?.LastMatchedGameWrite==true?"API 已接受，不等于游戏读取":"未记录成功"));
        var prefixes=safe.Category switch {
            SupportCategory.Device=>new[]{"PnP 相关候选节点：","PnP 枚举：","XInput 槽位 ","GameInput v3"},
            SupportCategory.Isolation=>new[]{"HidHide："},
            SupportCategory.Controls=>new[]{"XInput 槽位 ","GameInput v3","vJoy：","vJoy 设备"},
            SupportCategory.Game=>new[]{"Pad2Wheel 前台白名单：","vJoy：","vJoy 设备"},
            _=>Array.Empty<string>()
        };
        var relevant=(evidence??[]).Where(line=>prefixes.Any(p=>line.StartsWith(p,StringComparison.Ordinal))).Take(7);
        lines.AddRange(relevant);
        lines.Add("");
        return lines.ToArray();
    }
}
