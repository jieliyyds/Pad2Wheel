using System.IO;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using G7Probe;

namespace G7Pro;

internal enum InputRunRoute { Unassigned, G7, Phone, External, Kp40MappedExperiment }
internal enum G7ControlsRoute { NotConfirmed, XInput, GameInput109C, GameInput1004 }
internal enum InputPhase { None, StartGate, ControlLock, VJoyPreflight, ChannelBinding, MotionOpen, InputRunning, VJoyAcquire, VJoyOutput, Shutdown }
internal enum SupportSource { Unknown, G7Receiver1004, G7Receiver109C, XInputOnly, Phone, PhoneWith1004, Assigned, Kp40OfficialMapped }
internal enum SupportConfigStage { PreviewFailed, CommitFailed, Committed, Unchanged }
internal sealed record ConfigReceipt(int Schema,string BuiltinId,SupportConfigStage Stage);
internal enum InputResult { Pending, Running, Stopped, Blocked, Failed }
internal enum ReportGame { None, FH4, FH5, Motorsport2023, Other }
internal enum InputFault
{
    None, Unknown, ChooseSource, WaitingForPair, BusyClosing, OtherInstance, WaitingAdmin, AdminRejected,
    VJoyMissing, VJoyDisabled, VJoyVersion, VJoyBusy, VJoyDevice, VJoyAxes, VJoyButtons, VJoyWrite,
    XInputAbsent, XInputMultiple, G7Receiver, G7Mode, G7MotionUnavailable,
    GameInputUnavailable, GameInputNoMatch, GameInputAmbiguous, GameInputNotReady, GameInputIdentityError,
    MotionPaused, InputsPaused, Cleanup,
    GameInputNoConnectedCallback, GameInputTopologyRejected, GameInputMissingGamepad, GameInputGenericMapping
}
internal enum MappedStopCode { UserStop, DeviceOrTiming, CenterOrDirection, Driver, Foreground, Cleanup, Unknown }
internal enum MappedAuthCode { None, Pending, Acquired, Live, SelectionDenied, TargetRevoked, Timeout, OtherWindow, ForegroundLost, Recentred, Recalibration }
internal enum MappedFinalPhase { Starting, AwaitCalibration, Center, Direction, Ready, PendingGame, WaitingFreshNeutral, Writing }
internal enum MappedPendingCode { None, ExplicitEnableRequired, SelectingGame, SwitchToSelectedGame, WaitingForegroundLease, ReleaseOrCenter, FreshSampleChanged, NewNeutralAfterAcquire, Sending, AuthorizationDenied, TargetUnavailable, SwitchTimeout, OtherWindow, ForegroundLost, Stopped, TargetNotFound, ForegroundUnavailable }
internal enum MappedTargetCode { NotArmed, Searching, NoCandidate, UnreadableIdentity, Ambiguous, RuleMismatch, Found, OwnForeground, ShellTransition, ForegroundUnavailable, OtherForeground, AwaitLease, Matched, ProcessEnded, Retired, ReadFailed }
internal sealed record MappedAttemptSummary(long Acquires,long Writes,long Nonzero,long Steering,long Pedals,long Releases,bool Confirmed,bool Blocked,MappedStopCode StopCode=MappedStopCode.Unknown,long Samples=0,long MaxHostGapMs=0,long StartBefore=0,long BackBefore=0,long StartDuring=0,long BackDuring=0,bool MappingConfirmed=false,
    Kp40Mapped.Kp40InputFault InputFault=Kp40Mapped.Kp40InputFault.None,MappedAuthCode Authorization=MappedAuthCode.None,MappedFinalPhase FinalPhase=MappedFinalPhase.Starting,MappedPendingCode Pending=MappedPendingCode.None,MappedCalibrationReceipt Calibration=null,long ArmRequests=0,long ArmsAccepted=0,long TargetMatches=0,long AcquireAttempts=0,long ThrottleWrites=0,long BrakeWrites=0,
    long UniqueTargetFinds=0,long AcquirePermissions=0,MappedTargetCode TargetCode=MappedTargetCode.NotArmed,bool InProgress=false)
{
    internal bool Valid=>Enum.IsDefined(StopCode)&&Enum.IsDefined(InputFault)&&Enum.IsDefined(Authorization)&&Enum.IsDefined(FinalPhase)&&Enum.IsDefined(Pending)&&Enum.IsDefined(TargetCode)&&UniqueTargetFinds>=0&&AcquirePermissions>=0&&(!InProgress||!Confirmed&&UniqueTargetFinds<=ArmsAccepted&&AcquireAttempts<=AcquirePermissions&&Acquires<=AcquireAttempts)&&(Calibration==null||Calibration.Valid)&&ArmRequests>=ArmsAccepted&&ArmsAccepted>=0&&TargetMatches>=0&&AcquireAttempts>=0&&ThrottleWrites>=0&&BrakeWrites>=0&&ThrottleWrites<=Pedals&&BrakeWrites<=Pedals&&Samples>=0&&MaxHostGapMs>=0&&StartBefore>=0&&BackBefore>=0&&StartDuring>=0&&BackDuring>=0&&Acquires>=0&&Writes>=0&&Nonzero>=0&&Steering>=0&&Pedals>=0&&Releases>=0&&Nonzero<=Writes&&Steering<=Nonzero&&Pedals<=Nonzero&&Releases<=Acquires;
    internal string Label=>$"北通官方映射实验（匿名）：获取/中性={Acquires}；真实成功写入={Writes}；非零三轴={Nonzero}；非零转向={Steering}；非零油刹={Pedals}；确认释放={Releases}；清理确认={(InProgress?"尚未结束":Confirmed.ToString())}；驱动超时={Blocked}；停止分类={(InProgress?"运行中":StopCode.ToString())}；映射验证={MappingConfirmed}；已接受普通输入={Samples}；最长观察间隔={MaxHostGapMs}ms；START/BACK观察数（未输出）={StartBefore}/{BackBefore}，实际输出期间={StartDuring}/{BackDuring}；输入终止码={InputFault}；最近授权事件={Authorization}；{(InProgress?"当前阶段":"停止前阶段")}={FinalPhase}；最后等待原因={Pending}；收到启用请求={ArmRequests}；接受授权={ArmsAccepted}；唯一所选游戏身份发现={UniqueTargetFinds}；所选游戏匹配观察={TargetMatches}；最近前台/识别结果={TargetCode}；允许获取决策={AcquirePermissions}；实际获取尝试={AcquireAttempts}；有效油门写入={ThrottleWrites}；有效刹车写入={BrakeWrites}。{Calibration?.Label}。{(Writes==0?(InProgress?"截至此报告，本轮没有vJoy实际写入；不能判断游戏兼容。":"本轮没有vJoy实际写入；不能判断游戏兼容。"):"已确认API写入，不证明游戏实际响应。")}";
}
internal sealed record InputAttempt(int Schema, string Build, InputRunRoute Route, InputPhase Phase,
    InputResult Result, InputFault Fault = InputFault.None, bool VJoyChecked = false,
    bool MotionOpened = false, InputFault Pause = InputFault.None, G7ControlsRoute G7Buttons = G7ControlsRoute.NotConfirmed,
    ReportGame LastMatchedGame = ReportGame.None, bool LastMatchedGameWrite = false, string CatalogGame = null, GamePlatform MatchedPlatform = GamePlatform.Unknown, SupportSource SelectedInput = SupportSource.Unknown,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] MappedAttemptSummary MappedResult=null);

// Diagnostic snapshots contain only a finite set of labels, read-only version numbers and booleans.
// Live controller values, serials, raw paths, raw logs, stack traces, usernames, network data and
// game processes never enter this serializer. A disk problem never affects controller operation.
internal sealed class InputReport(Profiles profiles)
{
    private const int Schema = 1;
    private readonly object sync = new();
    private readonly InputAttempt earlier = profiles?.ReadInputAttempt();
    private InputAttempt current;
    private MappedAttemptSummary currentMappedProgress;
    // New diagnostic context records only a bounded, public catalog label and result; never the selected file.
    private readonly ConfigReceipt earlierConfig = profiles?.ReadConfigReceipt();
    private ConfigReceipt currentConfig;
    internal static bool ValidConfig(ConfigReceipt r) => r is { Schema:1 } &&
        (r.BuiltinId==null || GameCatalog.IsBuiltIn(r.BuiltinId)) && Enum.IsDefined(r.Stage);
    internal void ConfigEvent(string gameId, SupportConfigStage stage)
    {
        var receipt = new ConfigReceipt(1,GameCatalog.IsBuiltIn(gameId)?gameId:null,stage);
        if(!ValidConfig(receipt))return;
        lock(sync)
        {
            if(receipt==currentConfig)return;
            currentConfig=receipt;
        }
        // Called on explicit configuration UI actions only, never the input/output loop.
        profiles?.WriteConfigReceipt(receipt);
    }
    internal string ConfigStatus()
    {
        ConfigReceipt r; bool thisRun;
        lock(sync){thisRun=currentConfig!=null;r=currentConfig??earlierConfig;}
        if(r==null)return "最近游戏配置写入／失败：无记录（不是 vJoy 驱动写入）。";
        string status=r.Stage switch {
            SupportConfigStage.PreviewFailed=>"预览失败，未写入",
            SupportConfigStage.CommitFailed=>"确认写入阶段失败，写入结果未确认",
            SupportConfigStage.Committed=>"已写入（仅文件操作，不证明游戏读取）",
            SupportConfigStage.Unchanged=>"文件无需更改，未重复写入", _=>"未知"
        };
        return "最近游戏配置写入／失败（"+(thisRun?"本次打开软件":"上一次记录，不是本次")+"）："+
            (r.BuiltinId==null?"自定义游戏（名称未导出）":SupportDiagnostics.Label(r.BuiltinId))+"；"+status;
    }
    // Only sanitized scalar values; never retain scanner tickets, paths or roots.
    private string[] latestPreflight;
    internal void CaptureMappedResult(long acquisitions,long writes,long nonzero,long steering,long pedals,long releases,bool confirmed,bool blocked,MappedStopCode reason,long samples=0,long maxHostGap=0,long startBefore=0,long backBefore=0,long startDuring=0,long backDuring=0,bool mappingConfirmed=false,Kp40Mapped.Kp40InputFault inputFault=Kp40Mapped.Kp40InputFault.None,MappedAuthCode authorization=MappedAuthCode.None,MappedFinalPhase finalPhase=MappedFinalPhase.Starting,MappedPendingCode pending=MappedPendingCode.None,MappedCalibrationReceipt calibration=null,long armRequests=0,long armsAccepted=0,long targetMatches=0,long acquireAttempts=0,long throttleWrites=0,long brakeWrites=0)
    {
        var summary=new MappedAttemptSummary(acquisitions,writes,nonzero,steering,pedals,releases,confirmed,blocked,reason,samples,maxHostGap,startBefore,backBefore,startDuring,backDuring,mappingConfirmed,inputFault,authorization,finalPhase,pending,calibration,armRequests,armsAccepted,targetMatches,acquireAttempts,throttleWrites,brakeWrites);
        if(!summary.Valid)return;
        lock(sync)if(current is {Route:InputRunRoute.Kp40MappedExperiment}){current=current with {MappedResult=summary};Persist();}
    }
    // Live progress is only a bounded immutable in-memory snapshot. Never write
    // the disk or perform game/device IO from this path; terminal receipt owns
    // the single durable commit with the final cleanup result.
    internal void ObserveMappedResult(MappedAttemptSummary summary)
    {
        if(summary is not {Valid:true,InProgress:true})return;
        // There is one Engine worker, retired before another run can Begin.
        // A single reference publication does not contend with persisted report IO.
        Volatile.Write(ref currentMappedProgress,summary);
    }
    internal void FinishMapped(InputPhase phase,InputFault fault,MappedAttemptSummary summary)
    {
        lock(sync)if(current is {Route:InputRunRoute.Kp40MappedExperiment})
        {
            current=current with{Phase=phase,Result=fault==InputFault.None?InputResult.Stopped:InputResult.Failed,Fault=fault,
                MappedResult=summary is {Valid:true,InProgress:false}?summary:null};
            Volatile.Write(ref currentMappedProgress,null);
            Persist();
        }
    }
    internal void CapturePreflightFailure()
    { lock (sync) latestPreflight = ["本次首页检测未完成；未确认输入或输出。"]; }
    internal void CapturePreflight(HomeInputScan scan)
    {
        var lines = new List<string> { "本次首页检测（不是启动/输出结果）：",
            $"USB 枚举完成：{scan.Complete}；G7 候选：{scan.Receivers.Length}；XInput 可读槽位：{scan.Slots.Length}",
            "G7 物理型号：" + string.Join(", ", scan.Receivers.Select(r => $"3537:{r.Product:X4}").Distinct()),
            "G7 油刹按键确认：" + (scan.GenericCaptureNeeded && scan.G7()!=null ? "兼容接口已找到；输入待识别" : scan.G7() != null ? "是" : "否") };
        if(scan.MappedProof.HasValue||!string.IsNullOrEmpty(scan.MappedFailure))lines.Add("北通官方映射实验："+(scan.MappedProof.HasValue?"唯一拓扑/逻辑槽候选已确认（非直接物理归属）":"未确认，未启用"));
        if (scan.ProbeFault != InputFault.None)
            lines.Add($"GameInput 检测原因：{FaultText(scan.ProbeFault)} [{scan.ProbeFault}]");
        if (scan.GameInputProbe is { } probe)
        {
            lines.Add($"GameInput 通知：{probe.Callbacks}；已连接：{probe.Connected}；无元数据：{probe.MetadataRejected}；已验证：{probe.Proven}");
            foreach (var e in probe.Endpoints)
            {
                lines.Add($"GameInput 候选 VID:PID={e.Vendor:X4}:{e.Product:X4} kinds=0x{e.Kinds:X8}；{e.Result}");
                if(e.Labels!=null)lines.Add("通用控制器标签（非实时输入）：" + e.Labels.Describe());
            }
        }
        lock (sync) latestPreflight = lines.ToArray();
    }

    internal static readonly string Build = ValidBuild(
        Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion)
        ?? "0.0.0";

    internal static string ValidBuild(string s) => s is { Length: > 0 and <= 96 } &&
        char.IsAsciiDigit(s[0]) && s.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '+' or '-') ? s : null;

    internal static bool Valid(InputAttempt value) => value != null && value.Schema == Schema && ValidBuild(value.Build) != null &&
        Enum.IsDefined(value.Route) && Enum.IsDefined(value.Phase) && Enum.IsDefined(value.Result) &&
        Enum.IsDefined(value.Fault) && Enum.IsDefined(value.Pause) && Enum.IsDefined(value.G7Buttons) && Enum.IsDefined(value.LastMatchedGame) &&
        Enum.IsDefined(value.MatchedPlatform) && Enum.IsDefined(value.SelectedInput) && (value.CatalogGame == null || GameCatalog.IsBuiltIn(value.CatalogGame)) &&
        (!value.LastMatchedGameWrite || value.LastMatchedGame != ReportGame.None) &&
        (value.MappedResult==null||value.Route==InputRunRoute.Kp40MappedExperiment&&value.MappedResult.Valid);

    internal static InputRunRoute Route(Source source) => source switch
    {
        Source.G7 => InputRunRoute.G7, Source.Kp40Mapped=>InputRunRoute.Kp40MappedExperiment,
        Source.Phone => InputRunRoute.Phone, Source.External => InputRunRoute.External, _ => InputRunRoute.Unassigned
    };
    internal static InputRunRoute Route(ChannelSetup setup) => setup?.Rig?.Routes.Any(x => x.Role == Role.Steering) == true
        ? InputRunRoute.External : setup?.Steering switch
    {
        ChannelSetup.G7ProMotion => InputRunRoute.G7, ChannelSetup.Kp40MappedMotion=>InputRunRoute.Kp40MappedExperiment,
        ChannelSetup.PhoneMotion => InputRunRoute.Phone, ChannelSetup.Off when setup.Rig != null => InputRunRoute.External,
        _ => InputRunRoute.Unassigned
    };

    private static SupportSource InputSelection(HomeInputTicket ticket) => ticket switch
    {
        { Kind:HomeInputKind.Kp40Mapped }=>SupportSource.Kp40OfficialMapped,
        { Kind:HomeInputKind.G7, Product:0x1004 } => SupportSource.G7Receiver1004,
        { Kind:HomeInputKind.G7, Product:0x109C } => SupportSource.G7Receiver109C,
        { Kind:HomeInputKind.G7PhonePad, Product:0x1004 } => SupportSource.PhoneWith1004,
        { Kind:HomeInputKind.Xbox } => SupportSource.XInputOnly,
        { Kind:HomeInputKind.Phone } => SupportSource.Phone,
        { Kind:HomeInputKind.Configured } => SupportSource.Assigned, _ => SupportSource.Unknown
    };

    internal void Begin(InputRunRoute route, HomeInputTicket ticket = null)
    {
        lock (sync)
        {
            Volatile.Write(ref currentMappedProgress,null);
            current = new(Schema, Build, route, InputPhase.ControlLock, InputResult.Pending, SelectedInput:InputSelection(ticket));
            Persist();
        }
    }

    internal void Block(InputRunRoute route, InputFault reason)
    {
        lock (sync)
        {
            Volatile.Write(ref currentMappedProgress,null);
            current = new(Schema, Build, route, InputPhase.StartGate, InputResult.Blocked, reason);
            Persist();
        }
    }

    internal void At(InputPhase phase)
    {
        lock (sync) if (current != null) current = current with { Phase = phase };
    }
    internal void CheckedVJoy()
    {
        lock (sync) if (current != null) current = current with { VJoyChecked = true, Phase = InputPhase.ChannelBinding };
    }
    internal void G7Controls(G7ControlsRoute route)
    {
        lock (sync) if (current is { Route: InputRunRoute.G7 }) current = current with { G7Buttons = route };
    }
    // Retain the last matched foreground even after the user switches back to export the diagnostic.
    // Never store game paths, custom names, raw process identifiers or control values.
    internal void MatchedGame(string id, GamePlatform platform = GamePlatform.Unknown)
    {
        lock(sync) if(current is { Result:InputResult.Running })
            current = current with { LastMatchedGame = id switch
            {
                "fh4" => ReportGame.FH4, "fh5" => ReportGame.FH5, "fm2023" => ReportGame.Motorsport2023,
                _ => ReportGame.Other
            }, LastMatchedGameWrite = false, CatalogGame=GameCatalog.IsBuiltIn(id)?id:null, MatchedPlatform=Enum.IsDefined(platform)?platform:GamePlatform.Unknown };
    }
    internal void WroteGameOutput()
    {
        lock(sync) if(current is { Result:InputResult.Running, LastMatchedGame: not ReportGame.None })
            current = current with { LastMatchedGameWrite = true };
    }
    internal void OpenedMotion()
    {
        lock (sync)
        {
            if (current == null) return;
            // Do not perform any disk I/O in or near the live input loop.
            current = current with { MotionOpened = true, Phase = InputPhase.InputRunning, Result = InputResult.Running };
        }
    }
    internal void Pause(InputFault reason)
    {
        lock (sync) if (current != null && current.Result == InputResult.Running)
            current = current with { Pause = reason };
    }

    internal void Finish(InputPhase phase, InputFault reason = InputFault.None)
    {
        lock (sync)
        {
            if (current == null) return;
            current = current with { Phase = phase, Result = reason == InputFault.None ? InputResult.Stopped : InputResult.Failed, Fault = reason };
            Persist();
        }
    }
    private void Persist() => profiles?.WriteInputAttempt(current);

    internal InputAttempt Current { get { lock (sync) return current; } }

    internal static UserIssue Issue(InputFault fault, string localizedMessage)
    {
        var error = new UserIssue(localizedMessage);
        error.Data["Pad2Wheel.InputFault"] = fault;
        return error;
    }

    internal static InputFault Classify(Exception error, InputPhase phase)
    {
        if (error?.Data["Pad2Wheel.InputFault"] is InputFault f && f != InputFault.None && Enum.IsDefined(f)) return f;
        if (error is not UserIssue) return InputFault.Unknown;
        // Legacy vJoy/G7/provider messages stay local. Match known fixed prefixes, never export the payload.
        string message = error.Message;
        if (message.StartsWith("没找到 vJoy。", StringComparison.Ordinal)) return InputFault.VJoyMissing;
        if (message.StartsWith("Windows 还没启用 vJoy。", StringComparison.Ordinal)) return InputFault.VJoyDisabled;
        if (message.StartsWith("vJoy 驱动和组件", StringComparison.Ordinal) ||
            message.StartsWith("vJoy 的组件版本", StringComparison.Ordinal)) return InputFault.VJoyVersion;
        if (message.StartsWith("vJoy 1 号已被", StringComparison.Ordinal) ||
            message.StartsWith("vJoy 1 号还没能打开", StringComparison.Ordinal)) return InputFault.VJoyBusy;
        if (message.StartsWith("没找到可用的 vJoy 1 号", StringComparison.Ordinal)) return InputFault.VJoyDevice;
        if (message.StartsWith("vJoy 1 号需要打开", StringComparison.Ordinal)) return InputFault.VJoyAxes;
        if (message.StartsWith("请在 vJoy 设", StringComparison.Ordinal)) return InputFault.VJoyButtons;
        if (message.StartsWith("方向盘数据没写进去", StringComparison.Ordinal) ||
            message.StartsWith("Windows 没确认方向已回中", StringComparison.Ordinal)) return InputFault.VJoyWrite;
        if (message.StartsWith("Xbox 接口还没有找到手柄", StringComparison.Ordinal)) return InputFault.XInputAbsent;
        if (message.StartsWith("有多个 Xbox 手柄", StringComparison.Ordinal)) return InputFault.XInputMultiple;
        if (message.StartsWith("Windows 没找到这次选择的 G7 Pro", StringComparison.Ordinal)) return InputFault.G7Receiver;
        if (message.StartsWith("Xbox 接口没有找到手柄；已装的 Microsoft GameInput", StringComparison.Ordinal)) return InputFault.GameInputUnavailable;
        if (message.StartsWith("Xbox 接口没有找到手柄，GameInput 也没有找到", StringComparison.Ordinal)) return InputFault.GameInputNoMatch;
        if (message.StartsWith("GameInput 找到多个匹配的", StringComparison.Ordinal)) return InputFault.GameInputAmbiguous;
        if (message.StartsWith("GameInput 没能核对手柄", StringComparison.Ordinal)) return InputFault.GameInputIdentityError;
        if (message.StartsWith("找到了 G7 Pro 接收器，但 GameInput 尚未返回", StringComparison.Ordinal)) return InputFault.GameInputNotReady;
        if (message.StartsWith("体感数据等待超时", StringComparison.Ordinal)) return InputFault.G7MotionUnavailable;

        return InputFault.Unknown;
    }

    internal static string FaultText(InputFault fault) => fault switch
    {
        InputFault.None => "无",
        InputFault.ChooseSource => "没有保存可用的转向分配。请到设备与通道核对并保存。",
        InputFault.WaitingForPair => "还在等待手机配对，未开始虚拟方向盘。",
        InputFault.BusyClosing => "上一次设备仍在释放。等停止完成再启动。",
        InputFault.OtherInstance => "另一份 Pad2Wheel 正在控制方向盘。先关闭另一份的底座。",
        InputFault.WaitingAdmin => "等待现有 G7 体感服务的 Windows 权限确认，尚未开始驱动检查。",
        InputFault.AdminRejected => "Windows 未完成 G7 启动授权，尚未开始驱动检查。",
        InputFault.VJoyMissing => "未找到默认位置的 vJoy 组件。",
        InputFault.VJoyDisabled => "vJoy 未启用或驱动暂不可用。",
        InputFault.VJoyVersion => "vJoy 驱动与组件不是本版要求的 2.2.2.0。",
        InputFault.VJoyBusy => "vJoy 设备 1 当前不可取得，可能被另一程序占用。",
        InputFault.VJoyDevice => "vJoy 设备 1 当前不可用。",
        InputFault.VJoyAxes => "vJoy 设备 1 的 X/Y/Z 轴没齐，或范围无效。",
        InputFault.VJoyButtons => "vJoy 按钮低于最低 14 个，建议设 16 个。",
        InputFault.VJoyWrite => "vJoy 输出或回中没有收到 Windows 的确认。",
        InputFault.XInputAbsent => "Xbox 按键/扳机接口当前没读到手柄；这不是体感检测结果。",
        InputFault.XInputMultiple => "多个 Xbox 接口同时响应；不能确认是哪只手柄。",
        InputFault.G7Receiver => "没能确认已选的 G7 Pro 接收器。",
        InputFault.G7Mode => "目前没确认 G7 Pro 处于本版本能够读取体感的模式。",
        InputFault.G7MotionUnavailable => "G7 Pro 的体感读取未就绪。",
        InputFault.GameInputUnavailable => "XInput 未读到 G7，当前 Windows 的 GameInput v3 不可用。",
        InputFault.GameInputNoMatch => "XInput 未读到 G7，GameInput 也没有确认可配对的原装 G7 接收器。",
        InputFault.GameInputNoConnectedCallback => "GameInput 枚举期间未收到已连接的控制器通知；还没到物理接收器核对。",
        InputFault.GameInputTopologyRejected => "GameInput 找到了输入候选，但未核对出 G7 Pro 实体接收器和对应驱动。",
        InputFault.GameInputGenericMapping => "已核对 G7 Pro 实体接收器；通用输入没有可确认的双扳机及全部必要按键标签，未输出。",
        InputFault.GameInputMissingGamepad => "已核对到 G7 Pro 实体接收器，但输入没有标准 Gamepad 能力，未映射油刹。",
        InputFault.GameInputAmbiguous => "GameInput 匹配到多只 G7，无法安全选定对象。",
        InputFault.GameInputIdentityError => "GameInput 无法核对接收器的物理连接。",
        InputFault.GameInputNotReady => "GameInput 已确认 G7 接收器，但未读到有效的按键和油刹。",

        InputFault.MotionPaused => "体感数据断续，已按保护规则暂停；恢复后根据主画面提示回中。",
        InputFault.InputsPaused => "按键或扳机读数中断或不明确，已按保护规则暂停。",
        InputFault.Cleanup => "停止时，回中、关服务或释放设备有一项未确认。",
        _ => "本阶段失败，原因未归类。"
    };

    internal static string PhaseText(InputPhase phase) => phase switch
    {
        InputPhase.StartGate => "启动前置检查",
        InputPhase.ControlLock => "程序独占检查",
        InputPhase.VJoyPreflight => "vJoy 驱动与设备配置（尚未测试手柄）",
        InputPhase.ChannelBinding => "扳机、按键和输入分配",
        InputPhase.MotionOpen => "体感设备连接与初次数据",
        InputPhase.InputRunning => "持续读取输入",
        InputPhase.VJoyAcquire => "取得 vJoy 输出",
        InputPhase.VJoyOutput => "vJoy 写入与回中",
        InputPhase.Shutdown => "停止与释放",
        _ => "未进入启动链路"
    };

    private static string SourceText(InputRunRoute source) => source switch
    {
        InputRunRoute.G7 => "手柄专用体感（G7 通道）",
        InputRunRoute.Kp40MappedExperiment=>"北通鲲鹏40官方映射实验（比例，不是六轴）",
        InputRunRoute.Phone => "手机体感", InputRunRoute.External => "外设转向", _ => "未分配"
    };
    private static string StateText(InputResult state, bool earlierInstance) => state switch
    {
        InputResult.Pending or InputResult.Running when earlierInstance => "上一实例未记录结束",
        InputResult.Pending => "正在启动",
        InputResult.Running => "已打开体感链路",
        InputResult.Stopped => "已正常停止",
        InputResult.Blocked => "启动前置条件未满足",
        InputResult.Failed => "失败后停止",
        _ => "未确认"
    };

    internal string Preview(InputRunRoute assigned, Telemetry t, string[] liveEvidence = null, SupportAnswer answer = null)
    {
        InputAttempt now;
        lock(sync)
        {
            now=current;
            if(now is {Route:InputRunRoute.Kp40MappedExperiment,Result:InputResult.Running}&&
                Volatile.Read(ref currentMappedProgress) is {Valid:true,InProgress:true} running)
                now=now with{MappedResult=running};
        }
        InputAttempt attempt = now ?? (Valid(earlier) ? earlier : null);
        var lines = new List<string> {
            "Pad2Wheel · 输入诊断（仅本地预览）",
            $"本次运行的软件版本：{Build}",
            $"Windows：{Environment.OSVersion.Version} / {(Environment.Is64BitOperatingSystem ? "x64" : "非 x64")}",
            "已保存转向来源：" + SourceText(assigned),
            ""
        };
        if(answer!=null){lines.AddRange(SupportSurvey.Lines(answer));lines.AddRange(SupportSurvey.Focus(answer,attempt,now!=null,liveEvidence));}
        lock (sync) if (latestPreflight != null) { lines.AddRange(latestPreflight); lines.Add(""); }
        if(liveEvidence != null) { lines.AddRange(liveEvidence); lines.Add(""); }
        if (now == null) lines.Add("本次打开软件尚未启动；这里不会把其他文件夹的日志算作本次失败。");
        if (attempt != null)
        {
            lines.Add(now == null ? "上一次本地记录（不是本次）：" : "本次最近状态：");
            if (now == null) lines.Add("当时的软件版本：" + attempt.Build);
            lines.Add($"转向来源：{SourceText(attempt.Route)}");
            lines.Add($"启动结果：{StateText(attempt.Result, now == null)}");
            lines.Add($"阶段：{PhaseText(attempt.Phase)}");
            lines.Add($"安全原因：{FaultText(attempt.Fault)} [{attempt.Fault}]");
            lines.Add("vJoy 启动检查：" + (attempt.VJoyChecked ? "通过（不是游戏输出确认）" : "未确认通过"));
            lines.Add((attempt.Route==InputRunRoute.Kp40MappedExperiment?"已打开官方映射链路：":"已打开体感链路：") + (attempt.MotionOpened ? "是" : "未确认"));
            if(attempt.MappedResult is {Valid:true} mapped)lines.Add(mapped.Label);
            if (attempt.Route == InputRunRoute.G7) lines.Add("G7 按键和扳机来源：" + (attempt.G7Buttons switch
            {
                G7ControlsRoute.XInput => "系统 XInput",
                G7ControlsRoute.GameInput109C => "Microsoft GameInput（3537:109C 接收器）",
                G7ControlsRoute.GameInput1004 => "Microsoft GameInput（3537:1004 接收器，独立输入识别）",
                _ => "未确认"
            }));

            lines.Add("当时选择的输入与连接方式：" + (attempt.SelectedInput switch
            {
                SupportSource.Kp40OfficialMapped=>"20BC:5127 REV0100，唯一拓扑推定的普通XInput（非直接物理槽绑定）",
                SupportSource.G7Receiver1004 => "GameSir G7 Pro 3537:1004（2.4G 接收器，启动选择，不证明游戏已读取）",
                SupportSource.G7Receiver109C => "GameSir G7 Pro 3537:109C（2.4G 接收器，启动选择，不证明游戏已读取）",
                SupportSource.PhoneWith1004 => "手机转向 + G7 Pro 3537:1004 接收器油刹",
                SupportSource.XInputOnly => "XInput 槽位；物理型号与 USB/蓝牙/接收器未确认",
                SupportSource.Phone => "手机转向；无已验证的物理手柄绑定",
                SupportSource.Assigned => "已保存外设分配；不能仅凭分配断定品牌或传输",
                _ => "未知（未记录设备选择）"
            }));
            lines.Add((attempt.Route==InputRunRoute.Kp40MappedExperiment?"最近一次允许获取时的白名单游戏匹配（纯前台观察见上）：" : "最近一次白名单游戏匹配：") + (attempt.LastMatchedGame == ReportGame.None ? "未记录" : attempt.LastMatchedGame.ToString()));
            if(attempt.LastMatchedGame!=ReportGame.None)
            {
                string safe=attempt.CatalogGame ?? (attempt.LastMatchedGame switch {ReportGame.FH4=>"fh4",ReportGame.FH5=>"fh5",ReportGame.Motorsport2023=>"fm2023",_=>null});
                lines.Add("匹配游戏（当时）："+(safe==null?"其他／未保留可公开身份":SupportDiagnostics.Label(safe))+"；当时所选平台："+GameCatalog.PlatformName(attempt.MatchedPlatform));
            }
            lines.Add("最近一次匹配下的 vJoy API 写入：" + (attempt.LastMatchedGameWrite ?
                "成功（仅驱动接口接受，不能证明游戏已读取）" : "未记录成功写入"));
            if (attempt.Pause != InputFault.None) lines.Add($"本次曾暂停：{FaultText(attempt.Pause)} [{attempt.Pause}]");
            if (now != null && t != null)
                lines.Add("预览当时的状态：" + (t.Live ? "正在向 vJoy 写入（游戏读取未确认）" : t.Fresh ? "有输入，当前未输出" : "当前无有效输入或服务已停止"));
        }
        lines.Add("");
        lines.Add("不含原日志、设备序列号、用户名、目录、网络地址、任意原始设备名称、按键数值或原始游戏配置。仅在自愿检查时附有限匿名结构统计。不联网发送。");
        return string.Join(Environment.NewLine, lines) + Environment.NewLine;
    }

    internal static void SavePreview(string path, string preview) => File.WriteAllText(path, preview, new UTF8Encoding(true));
    internal static InputAttempt Read(string text) => JsonSerializer.Deserialize<InputAttempt>(text);
    internal static string Store(InputAttempt attempt) => JsonSerializer.Serialize(attempt);
}
