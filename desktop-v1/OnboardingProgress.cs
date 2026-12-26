namespace G7Pro;

// A presentation-only snapshot. Reading it cannot start a service, modify a
// saved profile, change routing, or count a viewed guide page as completed.
internal sealed record OnboardingProgress(
    bool DriverReady, bool InputReady, bool CenterReady, bool Live,
    bool Whitelist, bool NeedsDiagnostics, bool Running, bool GameForeground)
{
    internal static bool InputReadyNow(Telemetry input,bool cleanupUnconfirmed) =>
        input.Running && input.Fresh && !input.Ambiguous && input.ExternalIssue == null && !cleanupUnconfirmed;
    private static bool CenterAfterInput(Telemetry input,bool inputReady) =>
        inputReady && input.Stage == 4 && !input.Recenter && !input.ResumePending;
    internal static bool CenterReadyNow(Telemetry input,bool cleanupUnconfirmed) =>
        CenterAfterInput(input,InputReadyNow(input,cleanupUnconfirmed));

    internal static OnboardingProgress Read(Telemetry input, InputAttempt attempt, GameProfile game,
        bool driverCheckedNow, bool cleanupUnconfirmed)
    {
        bool running = input.Running;
        bool inputReady=InputReadyNow(input,cleanupUnconfirmed);
        bool centered=CenterAfterInput(input,inputReady);
        bool failed = !running && attempt is {Result: InputResult.Failed or InputResult.Blocked} &&
            attempt.Fault is not (InputFault.None or InputFault.WaitingForPair or InputFault.WaitingAdmin or InputFault.ChooseSource);
        bool diagnostic = failed || cleanupUnconfirmed || running &&
            (input.Ambiguous || input.ExternalIssue != null || !input.Fresh && (input.Stage >= 3 || input.Recenter));
        return new(driverCheckedNow || running && attempt?.VJoyChecked == true, inputReady, centered,
            centered && input.Live, game is {Allowed:true, Process.Length:>0}, diagnostic,
            running, !string.IsNullOrEmpty(input.Game));
    }

    internal int NextStep => !Running && !DriverReady && !NeedsDiagnostics ? 0 :
        !InputReady ? 1 : !CenterReady ? 2 : 3;

    internal string HomeLabel => NeedsDiagnostics ? "遇到问题 · 使用指引" :
        !Running ? "使用指引  ›" :
        !InputReady ? "等待设备 · 使用指引" :
        !CenterReady ? "待校准 · 使用指引" :
        Live ? "使用指引  ›" : "去游戏 · 使用指引";

    internal string Detail(int step) => step switch
    {
        0 => DriverReady ? "当前检查：vJoy 已确认。" : "当前检查：vJoy 未确认；下方可检测。HidHide 不是必装步骤。",
        1 => InputReady ? "当前输入：已连通并收到实时数据。" : NeedsDiagnostics ? "当前输入：检测到问题，可直接查看并导出诊断。" :
            Running ? "当前输入：等待有效数据。" : "当前输入：尚未启动；请先连接设备。",
        2 => CenterReady ? "当前校准：已回中。" : !InputReady ? "当前校准：等待输入连通。" : "当前校准：请完成校准并回中。",
        _ => Live ? "当前输出：vJoy 正在输出，仍需在游戏内确认实际响应。" :
            GameForeground ? "当前输出：已匹配游戏；请完成校准并松开输入。" :
            Whitelist ? "当前白名单：手动配置中的游戏已启用；请选择实际游戏并切到前台。" :
            "当前白名单：当前游戏未启用或未选择主程序，请进游戏配置核对。"
    };
}
