using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace G7Pro;

internal sealed partial class MainWindow
{
    private readonly InputIsolation isolation;
    private bool isolationBusy;
    private const string ExternalIsolationHelp =
        "HidHide 当前使用外部设置，Pad2Wheel 不会覆盖。请在原工具核对模式：普通模式只放行读实体手柄的程序，不要把游戏当放行项；反向模式才列要屏蔽的游戏。不要隐藏 vJoy。";

    private const string IsolationHelp =
        "先试游戏。若手柄 / 方向盘提示来回切，同时出现转向被打断或按一次走两格，游戏可能同时收到了两套输入。只偶尔换图标、操作正常，可以不处理。\n\n" +
        "① 先在游戏里用虚拟方向盘操作。若仍重复，退出游戏，在 Pad2Wheel 停止试车。\n" +
        "② 本页「开启」会复用所选游戏路径，确认后只对该游戏隐藏指定实体手柄，不隐藏 vJoy。设置游戏白名单并不会自动开启防抢。\n" +
        "③ 自动设置目前只认 G7 Pro 2.4G（3537:1004）。其他设备或已有自己的 HidHide 规则，请勿照抄：可先导出输入诊断，不需要运行脚本。\n\n" +
        "改完重开游戏再试；退出游戏后可在本页关闭。没有「方向盘」或提示「无效方向盘配置」不等于抢输入，先检查游戏自己的设备和必填绑定。";

    private void SetupActions(Canvas binding, GameProfile game)
    {
        if (game.Id=="ets2" || game.Id=="fh4" && game.Platform is GamePlatform.Unknown or GamePlatform.Steam or GamePlatform.Xbox)
        {
            Add(binding, Text("游戏配置", 22, strong: true), 24, 16, 460);
            var write = Action("写入游戏配置…", () => OpenGameConfig(game), true);
            Identify(write,"write-game-profile");
            Add(binding, write, 24, 51, 231, 38);
            Add(binding, Text("保留本地快照 · 本版不覆盖式还原", 12, colors.Muted), 272, 62, 229, 25);
            Add(binding, Text(game.Id=="fh4" ? "Steam / Xbox App：选版本与文件，预览确认后仅修改勾选轴。" :
                "先预览，确认后才写入；只修改勾选的方向盘轴。", 13, colors.Muted), 24, 99, 480, 26);
        }
        else if(game.Id=="fm2023")
        {
            Add(binding, Text("游戏配置", 22, strong: true), 24, 16, 460);
            Add(binding, Text("PC 参考 · 检测本机 vJoy 能力，并引导游戏内绑定。不改游戏文件。", 13, colors.Muted), 24, 51, 468, 45);
            var prepare=Action("方向盘准备与绑定…",()=>OpenFm2023Help(game),true);
            Identify(prepare,"forza-input-help");
            Add(binding,prepare,24,94,240,32);
        }
        else if(game.Id=="fh5")
        {
            Add(binding, Text("游戏配置", 22, strong: true), 24, 16, 460);
            Add(binding, Text("PC 参考 · 未实测。可导出既有方向盘转向候选，不自动写入游戏文件。", 13, colors.Muted), 24, 51, 468, 45);
            var troubleshoot = Action("方向盘识别与配置排查", () => MessageBox.Show(this,
                "1. 确认 vJoy 1 已配置 X/Y/Z、至少 14 键；Pad2Wheel 完成启动、回中，打开这款游戏的白名单。\n2. Steam 版先在本游戏属性 → 控制器禁用 Steam 输入；Xbox App 版跳过这项。\n3. 游戏保持前台，用键盘进入设置 → 控制 → 方向盘，将焦点移到布局，再用键盘左右方向键切到自定义方向盘布局 1–5。依次绑定 X 转向、Y 油门、Z 刹车，并补齐游戏提示的每个必填动作。\n4. 若提示无效方向盘配置，先检查必填动作是否遗漏。若轴压根读不到或手柄抢输入，按需检查本页防抢；不要隐藏 vJoy 本身。\n5. 回到 Pad2Wheel 导出诊断；报告会区分白名单匹配与 vJoy API 成功写入。成功写入不代表游戏已接受。不要套用 FH4 配置文件。",
                "游戏输入排查（PC 参考）", MessageBoxButton.OK, MessageBoxImage.Information));
            Identify(troubleshoot,"forza-input-help");
            Add(binding, troubleshoot, 24, 94, 240, 32);
            if(game.Id=="fh5")
            {
                var candidate=Action("转向候选与备份…",()=>OpenFh5SteeringCandidate(game),tip:"只改现有 vJoy 方向盘布局的转向，保留其余绑定。不是 Xbox 原生默认预设。");
                Identify(candidate,"fh5-steering-candidate");
                candidate.IsEnabled=game.Platform is GamePlatform.Steam or GamePlatform.Xbox;
                ToolTipService.SetShowOnDisabled(candidate,true);
                if(!candidate.IsEnabled)candidate.ToolTip="先选择实际 Steam 或 Xbox App 版本。";
                Add(binding,candidate,272,94,231,32);
            }
        }
        else
        {
            Add(binding, Text("游戏配置", 22, strong: true), 24, 16, 460);
            Add(binding, Text(game.Id=="acevo" ?
                "ACE EVO · PC 参考，尚未实测。若可选，加载游戏官方 Xbox 预设；保留原生按键，优先只改 vJoy X 转向，油刹及换挡按需调整。不写游戏文件。" : game.Guide switch
            {
                "fh5" => "FH5 · PC 参考，未实测。设置 → 控制，创建自定义方向盘配置。选中 vJoy 后逐轴绑定，补齐必填项再保存。不会写游戏文件。",
                "beam" => "BeamNG.drive · PC 参考，未实测。Options → Controls，按转向、油门、刹车逐项添加绑定，核对正反向。不会改写 .diff 文件。",
                _ => "在游戏里选择虚拟方向盘，并按下表手动绑定。"
            }, 14, colors.Muted), 24, 56, 468, 74);
        }

        Add(binding, new Border { Background = colors.Edge }, 24, 132, 479, 1);
        Add(binding, Text("重复输入 · 按需处理", 17, strong: true), 24, 148, 182);
        var help = Action("按键图标来回跳？", () => MessageBox.Show(this, IsolationHelp, "按一次却响应两次？",
            MessageBoxButton.OK, MessageBoxImage.Information), tip: "图标在手柄与方向盘之间切换，或按一次走两格时查看。");
        Identify(help, "game-input-conflict-help");
        Add(binding, help, 215, 145, 183, 36);
        var state = IsolationState(game.Id, out string error);
        var summary = Text(error ?? (state.Interrupted ? "上次切换中断 · 请恢复原规则" : state.Paused && state.Configured ? "已配置 · 总闸已暂停" :
            state.Configured ? "已为这款游戏配置防抢" : "游戏正常就不用开；自动设置仅限 G7 Pro 2.4G（1004）。"), 12, error is null ? colors.Muted : colors.Warm);
        Add(binding, summary, 24, 183, 479, 22);
        string executable = state.File ?? game.Executable;
        var path = Text(executable is null ? "未选择主程序" : "已记住主程序：" + Path.GetFileName(executable), 13, colors.Muted);
        path.TextWrapping = TextWrapping.NoWrap;
        path.ToolTip = executable;
        if(executable!=null&&!GameExecutable.IsTargetMatch(game,executable,game.Platform))
        {
            path.Text="旧路径需重选比赛程序";
            path.ToolTip=GameExecutable.TargetHelp(game)+" "+executable;
        }
        Add(binding, path, 24, 212, 246, 25);
        bool external = false;
        var toggle = Action(state.Interrupted ? "恢复" : state.Configured ? "关闭" : "开启", () =>
        {
            if (state.Interrupted) RepairIsolation();
            else if (external) Banner(ExternalIsolationHelp);
            else ChangeIsolation(game.Id, false);
        }, state.Configured, tip: state.Interrupted ? "仅恢复本软件上次切换前的规则" : state.Configured ? "关闭这款游戏的防抢输入" : "遇到重复输入时再开启");
        toggle.IsEnabled = error is null && (state.Interrupted || game.Process.Length > 0);
        if (!toggle.IsEnabled) toggle.ToolTip = error ?? "请先为这款游戏选择主程序。";
        ToolTipService.SetShowOnDisabled(toggle, true);
        Add(binding, toggle, 423, 145, 80, 38);
        if (!verifying && error is null && !state.Interrupted) binding.Loaded += async (_, _) =>
        {
            try
            {
                external = await Task.Run(isolation.HasExternalRules);
                if (external)
                {
                    summary.Text = "HidHide 已有外部设置 · 请到原设置工具管理";
                    summary.ToolTip = ExternalIsolationHelp;
                    summary.Foreground = colors.Warm;
                    toggle.Content = "说明";
                    toggle.ToolTip = ExternalIsolationHelp;
                    AutomationProperties.SetName(toggle, "查看外部防抢规则说明");
                    toggle.IsEnabled = true;
                }
            }
            catch (Exception failure) when (!state.Configured &&
                failure.InnerException is System.ComponentModel.Win32Exception {NativeErrorCode: 2 or 3})
            {
                summary.Text = "HidHide 驱动未就绪 · 没有重复输入可以跳过。";
                summary.Foreground = colors.Muted;
                summary.ToolTip = ConfigError(failure);
                toggle.IsEnabled = false;
                toggle.ToolTip = "遇到重复输入再点下方官方页面安装；已安装的先按安装提示重启。";
            }
            catch (Exception failure)
            {
                summary.Text = ConfigError(failure);
                summary.ToolTip = summary.Text;
                summary.Foreground = colors.Warm;
            }
            try
            {
                if (executable is null && await Task.Run(() => GameExecutable.DiscoverTargets(game,game.Platform).Select(x=>x.File).Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToArray() is {Length:1} foundPaths ? foundPaths[0] : null) is { } found)
                {
                    path.Text = Path.GetFileName(found) + " · 自动找到";
                    path.ToolTip = found;
                }
            }
            catch (Exception failure) { path.ToolTip = ConfigError(failure); }
        };
        var choose = Action(executable is null ? "选择程序" : "重选程序", () =>
        {
            if (Profiles.IsCustom(game.Id) && !isolation.SavedFor(game.Id))
            {
                if (isolationBusy || engine.Busy) { Banner("请先停止体感服务，再选择主程序。"); return; }
                EditGame(Find(game.Id));
            }
            else ChangeIsolation(game.Id, true);
        });
        choose.IsEnabled = error is null && !state.Interrupted;
        Add(binding, choose, 271, 206, 91, 31);
        Add(binding, Action("HidHide 官方页面", () =>
            Process.Start(new ProcessStartInfo(InputIsolation.DownloadPage) { UseShellExecute = true })), 370, 206, 133, 31);
        Add(binding, new Border { Background = colors.Edge }, 24, 242, 479, 1);
    }

    private InputIsolation.SwitchState IsolationState(string gameId, out string error)
    {
        try
        {
            error = null;
            return isolation.Saved(gameId);
        }
        catch (Exception failure)
        {
            error = ConfigError(failure);
            return new(false, false, null, false);
        }
    }

    private void AddIsolationMaster(Canvas host)
    {
        var state = IsolationState(null, out string error);
        Add(host, Text("防抢总闸", 14, strong: true), 20, 12, 170);
        var summary = Text(error is not null ? "防抢备份需要检查" : state.Interrupted ? "上次切换中断 · 请恢复原规则" : !state.HasGames ? "Pad2Wheel 尚未管理防抢" :
            state.Paused ? "已暂停 · 保留游戏名单" : "生效中", 12, error is null ? colors.Muted : colors.Warm);
        Add(host, summary, 20, 42, 206, 42);
        bool external = false;
        var toggle = Action(state.Interrupted ? "恢复" : state.Paused ? "恢复" : "暂停", () =>
        {
            if (state.Interrupted) RepairIsolation();
            else if (external) Banner(ExternalIsolationHelp);
            else ToggleIsolationMaster();
        }, tip: state.Interrupted ? "仅恢复本软件上次切换前的规则" : state.HasGames ? "暂停或恢复 Pad2Wheel 管理的游戏防抢" : "可在游戏页面开启 Pad2Wheel 防抢。");
        toggle.IsEnabled = (state.HasGames || state.Interrupted) && error is null;
        if (error is not null) toggle.ToolTip = error;
        ToolTipService.SetShowOnDisabled(toggle, true);
        Add(host, toggle, 219, 15, 85, 35);
        if (!verifying && error is null && !state.HasGames && !state.Interrupted) host.Loaded += async (_, _) =>
        {
            try
            {
                external = await Task.Run(isolation.HasExternalRules);
                if (!external) return;
                summary.Text = "HidHide 已有外部设置";
                summary.Foreground = colors.Warm;
                toggle.Content = "说明";
                toggle.ToolTip = ExternalIsolationHelp;
                AutomationProperties.SetName(toggle, "查看外部防抢规则说明");
                toggle.IsEnabled = true;
            }
            catch (Exception failure)
            {
                summary.ToolTip = ConfigError(failure);
                toggle.ToolTip = summary.ToolTip;
            }
        };
    }

    private async void RepairIsolation()
    {
        if (MessageBox.Show(this, "恢复到上次中断前的防抢规则。请先关闭相关游戏；检测到其他工具改过的规则时不会覆盖。",
            "恢复防抢规则？", MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
        await RunIsolation(() => Task.Run(() => WithIsolationLock(() =>
            isolation.RecoverInterrupted(requireStopped: ServiceAccess.RequireStopped))));
    }

    private async void ToggleIsolationMaster()
    {
        await RunIsolation(async () =>
        {
            var pause = !isolation.Saved(null).Paused;
            string requiredRoot = pause ? null : RequireIsolationSource(store, homeRunMap, isolationTicket);
            if (!pause && MessageBox.Show(this,
                "仅对以前勾选的游戏隐藏原来的 G7 Pro 2.4G（1004）；其他设备不变。恢复后可再次暂停。",
                "恢复已保存的游戏防抢？",MessageBoxButton.OKCancel,MessageBoxImage.Question,MessageBoxResult.Cancel) != MessageBoxResult.OK) return null;
            return await Task.Run(() => WithIsolationLock(() =>
                isolation.Pause(pause, requireStopped: ServiceAccess.RequireStopped, requiredRoot: requiredRoot)));
        });
    }

    private async void ChangeIsolation(string id, bool reselect)
    {
        await RunIsolation(async () =>
        {
            var game = Find(id);
            var saved = isolation.Saved(id);
            if (GameCatalog.ProcessNames(game).Any(GameConfig.Running)) return "请退出这款游戏，再切换防抢输入或选择程序。";
            string file = saved.File ?? game.Executable;
            if (!reselect && saved.Configured)
            {
                if (GameExecutable.IsTargetMatch(game, file, game.Platform)) SaveExecutable(id, file);
                return await Task.Run(() => WithIsolationLock(() =>
                    isolation.Change(game, null, false, requireStopped: ServiceAccess.RequireStopped)));
            }

            if (!reselect && (!GameExecutable.IsTargetMatch(game, file, game.Platform) || !File.Exists(file)))
                file = await Task.Run(() => GameExecutable.DiscoverTargets(game,game.Platform).Select(x=>x.File).Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToArray() is {Length:1} foundPaths ? foundPaths[0] : null);
            if (reselect || file is null)
            {
                var picker = new OpenFileDialog
                {
                    FileName = game.Process, Filter = $"游戏主程序|{string.Join(";",GameCatalog.ProcessNames(game))}", CheckFileExists = true,
                    InitialDirectory = GameExecutable.IsMatch(game, file) ? Path.GetDirectoryName(file) : ""
                };
                if (picker.ShowDialog(this) != true) return null;
                file = picker.FileName;
            }
            if (!GameExecutable.IsTargetMatch(game, file, game.Platform))
                return GameExecutable.TargetHelp(game);
            if (reselect && !saved.Configured)
            {
                SaveExecutable(id, file);
                return "已记住这款游戏的主程序。";
            }
            string requiredRoot = RequireIsolationSource(store, homeRunMap, isolationTicket);
            if (await Task.Run(isolation.HasExternalRules)) return ExternalIsolationHelp;
            var devices = saved.Paused ? null : await Task.Run(isolation.InspectReceiver);
            if (devices != null) InputIsolation.RequireSelectedRoot(devices, requiredRoot);
            string target = devices == null ? "总闸已暂停，仅更新名单。恢复后才会对已登记的接收器生效。" :
                "对这款游戏隐藏 G7 Pro 2.4G 实体接收器（3537:1004），保留 vJoy。其他未设置的游戏不变；可在本页关闭。";
            if (MessageBox.Show(this, file + "\n\n" + target, "确认游戏与 G7 Pro 2.4G 防抢范围",
                MessageBoxButton.OKCancel, MessageBoxImage.Information, MessageBoxResult.Cancel) != MessageBoxResult.OK) return null;
            string result = await Task.Run(() => WithIsolationLock(() =>
            {
                if (devices != null && !HideRules.SetEquals(devices,isolation.InspectReceiver()))
                    throw new InvalidOperationException("接收器已变化，请重新核对。");
                return isolation.Change(game, file, true, devices, requireStopped: ServiceAccess.RequireStopped, requiredRoot: requiredRoot);
            }));
            try { SaveExecutable(id, file); }
            catch (Exception failure) { result += "\n防抢名单已记住路径。另存到游戏配置时遇到问题：" + ConfigError(failure); }
            return result;
        });
    }

    // A plugged-in but unused 1004 must not be chosen when the user is on a
    // different input route, even if it is the only 1004 Windows enumerates.
    internal static bool EligibleIsolationSource(DeviceMap map) => map?.Steering == Source.G7 ||
        (map?.Steering == Source.Phone && map.PadPlan == "g7" && map.UsesPad);

    internal static string RequireIsolationSource(Profiles profiles, DeviceMap chosen, HomeInputTicket ticket)
    {
        // No sample/preview map and no imaginary "default G7" on first run.
        string error = "尚未确认使用这只手柄。请在首页选择 G7 Pro 连接方案，其他型号不会自动开启防抢。";
        var map = chosen ?? profiles.Devices;
        if (!EligibleIsolationSource(map)) throw new InvalidOperationException(error);
        if (chosen is not null && ticket?.Kind != HomeInputKind.Configured)
        {
            if (ticket is { Kind: HomeInputKind.G7 or HomeInputKind.G7PhonePad, Product: 0x1004 } &&
                G7Probe.TargetIdentity.ValidFingerprint(ticket.Root)) return ticket.Root;
            throw new InvalidOperationException(error);
        }
        if (!profiles.HasExplicitIsolationMap(map)) throw new InvalidOperationException(error);
        return null; // Persisted role, not persisted device identity. Inspect + confirm the exact live unit.
    }

    private static string WithIsolationLock(Func<string> change)
    {
        // Same lock as the virtual wheel and service shutdown, including other app instances.
        using var lockout = new Mutex(false, @"Global\OpenBot.G7ProWheelM1.Control");
        if (!TryTake(lockout))
            throw new InvalidOperationException("请停止正在运行的方向盘或等待防抢操作完成，再切换。");
        try { return change(); }
        finally { lockout.ReleaseMutex(); }
    }

    private void SaveExecutable(string id, string file)
    {
        var game = Find(id);
        if (game.Executable != file)
        {
            store.Save(game with { Executable = file });
            Route();
        }
    }

    private async Task RunIsolation(Func<Task<string>> change)
    {
        if (isolationBusy) return;
        if (engine.Busy) { Banner("请先停止体感服务，再切换防抢输入。"); return; }
        isolationBusy = true;
        string message;
        try { message = await change(); }
        catch (Exception error) { message = ConfigError(error); }
        finally { isolationBusy = false; }
        if (closing || message is null) return;
        Rebuild();
        Banner(message);
    }

    private bool openingGameConfig;
    // Verification only: the actual picker/review UI and all writes still run
    // through the normal entrypoint, with synthetic files and fixture pickers.
    internal Func<GameConfig.Fh4Discovery> VerifyFh4Discovery { get; set; }
    internal Func<string> VerifyManualConfigFile { get; set; }
    internal Action<Window> VerifyConfigPickerOpened { get; set; }
    internal Action<Window> VerifyConfigReviewOpened { get; set; }

    private async void OpenGameConfig(GameProfile game)
    {
        if (openingGameConfig) return;
        openingGameConfig=true;
        try
        {
            if (engine.Busy) { Banner("请先安全停止，再核对游戏文件。"); return; }
            if (GameCatalog.ProcessNames(game).Any(GameConfig.Running)) { Banner("请完全退出游戏，再导入配置。"); return; }
            bool forza=game.Id=="fh4";
            GameConfig.Fh4Discovery fh4 = null;
            string[] matches = [];
            if (forza)
                fh4 = verifying && VerifyFh4Discovery!=null ? VerifyFh4Discovery() : await Task.Run(GameConfig.DiscoverFh4);
            else matches=await Task.Run(()=>GameConfig.Discover(game));
            if (closing) return;
            var choices = forza
                ? fh4.Targets.Select(t=>ConfigChoice.From(game,t.Path,t.Platform)).ToList()
                : matches.Select(path=>ConfigChoice.From(game,path,null)).ToList();
            var dialog=Dialog("导入方向盘轴", 780, forza ? 447 : 385);
            var body=(Canvas)dialog.Content;
            Add(body, Text(forza ? "先选择你实际游玩的 PC 版本，再选对应的配置文件。不会跨版本覆盖。" :
                "请核对账号与存档路径。下一步先预览，确认前不会写入。", 15), 24, 66, 730, 35);
            var options=new ListBox { DisplayMemberPath=nameof(ConfigChoice.Label), FontSize=13,
                Background=colors.Recess, Foreground=colors.Ink, BorderBrush=colors.Edge };
            Identify(options,"game-profile-targets");
            ScrollViewer.SetHorizontalScrollBarVisibility(options,ScrollBarVisibility.Auto);
            ScrollViewer.SetVerticalScrollBarVisibility(options,ScrollBarVisibility.Auto);
            Add(body,options,24,forza?146:108,732,forza?134:151);
            var note=Text("",13,colors.Muted);
            Add(body,note,24,forza?288:267,732,forza?99:49);
            ComboBox platform=null;
            GameConfig.Fh4Platform? SelectedPlatform() => platform?.SelectedItem is PlatformChoice c ? c.Platform : null;
            string DescribePlatform()
            {
                if (!forza) return choices.Count==0 ? "未自动找到文件，可以手动选择。" : "请选一个配置文件。";
                if (SelectedPlatform() is not GameConfig.Fh4Platform selected)
                    return "Steam 与 Xbox App 分开显示。请选择实际游玩的版本；不会自动选择目标。";
                if (selected == GameConfig.Fh4Platform.Steam)
                    return "选择 Steam 1293830 对应账号的输入配置。如果没找到，手动选择 InputTranslationManager_Profiles.Profiles。";
                string blocked = fh4.SelectorPresent || fh4.WgsPresent
                    ? "已发现 "+(fh4.SelectorPresent&&fh4.WgsPresent ? "LastUsedProfile 和 WGS" : fh4.SelectorPresent ? "LastUsedProfile" : "WGS")+"，但它们不是本工具可写入的目标。" : "";
                return "Xbox App / 微软商店：仅接受兼容的 vJoy 方向盘 XML。"+blocked+"  已知目录："+fh4.XboxFolder+
                    "。没有兼容文件时请先在游戏内创建自定义方向盘 1，再退出后重试。";
            }
            var apply=Action("下一步 · 预览",() =>
            {
                if(options.SelectedItem is not ConfigChoice entry || !entry.Eligible)return;
                try
                {
                    if (!ReviewChange(dialog,game,entry.Path,entry.Platform)) return;
                    dialog.Close();
                    if(!verifying) Banner("已保存并复核勾选的轴。请进游戏确认方向与油刹。本地快照已保留。");
                }
                catch(Exception error) { note.Text=ConfigError(error); }
            },true);
            Identify(apply,"game-profile-preview");
            apply.IsEnabled=false;
            options.SelectionChanged+=(_,_) =>
            {
                var selected=options.SelectedItem as ConfigChoice;
                apply.IsEnabled=selected?.Eligible==true;
                note.Text=selected==null ? DescribePlatform() : selected.Eligible
                    ? "已选："+selected.Path+"。只在下一步预览确认后写入。"+(forza&&selected.Platform==GameConfig.Fh4Platform.Xbox?" Xbox 版尚未真机验证。":"")
                    : "不可写入："+selected.Status+"  原文件未修改。";
            };
            var manual=Action("手动选择文件…",()=>
            {
                try
                {
                    if(forza && SelectedPlatform() is null) return;
                    string path;
                    if(verifying && VerifyManualConfigFile!=null) path=VerifyManualConfigFile();
                    else
                    {
                        string initial=choices.FirstOrDefault(c=>c.Platform==SelectedPlatform())?.Path;
                        var picker=new OpenFileDialog { FileName=GameConfig.FileName(game), Filter=GameConfig.FilePickerFilter(game), CheckFileExists=true,
                            DereferenceLinks=false, InitialDirectory=initial!=null?Path.GetDirectoryName(initial):forza&&SelectedPlatform()==GameConfig.Fh4Platform.Xbox&&Directory.Exists(fh4.XboxFolder)?fh4.XboxFolder:"" };
                        path=picker.ShowDialog(dialog)==true?picker.FileName:null;
                    }
                    if(path==null)return;
                    options.SelectedIndex=-1; apply.IsEnabled=false;
                    if(!GameConfig.IsConfigurationFile(game,path))
                    { note.Text="请选择可识别的方向盘配置 XML；不写入 WGS 存档、LastUsedProfile 或其他文件。"; return; }
                    if(forza && GameConfig.KnownFh4Platform(path) is GameConfig.Fh4Platform actual && actual!=SelectedPlatform())
                    { note.Text="这个路径属于 "+GameConfig.Fh4PlatformName(actual)+"。请先切换到对应版本。"; return; }
                    var chosen=ConfigChoice.From(game,path,SelectedPlatform(),manual:true);
                    choices.RemoveAll(c=>c.Path.Equals(chosen.Path,StringComparison.OrdinalIgnoreCase));
                    choices.Add(chosen);
                    options.ItemsSource=choices.Where(c=>!forza||c.Platform==SelectedPlatform()).ToList();
                    options.SelectedItem=chosen;
                }
                catch(Exception error){note.Text=ConfigError(error);}
            });
            Identify(manual,"game-profile-manual");
            void RebuildChoices()
            {
                options.ItemsSource=choices.Where(c=>!forza||c.Platform==SelectedPlatform()).ToList();
                options.SelectedIndex=-1; apply.IsEnabled=false;
                manual.IsEnabled=!forza||SelectedPlatform()!=null;
                note.Text=DescribePlatform();
            }
            if(forza)
            {
                var variants=new[] { GameConfig.Fh4Platform.Steam, GameConfig.Fh4Platform.Xbox };
                platform=new ComboBox { ItemsSource=variants.Select(v=>new PlatformChoice(v,
                    GameConfig.Fh4PlatformName(v)+"  ·  "+choices.Count(c=>c.Platform==v)+" 个候选")).ToList(),
                    DisplayMemberPath=nameof(PlatformChoice.Label), FontSize=14 };
                Identify(platform,"game-profile-platform");
                Add(body,platform,24,107,732,34);
                platform.SelectionChanged+=(_,_)=>RebuildChoices();
                if(game.Platform==GamePlatform.Steam){platform.SelectedIndex=0;platform.IsEnabled=false;}
                else if(game.Platform==GamePlatform.Xbox){platform.SelectedIndex=1;platform.IsEnabled=false;}
            }
            RebuildChoices();
            Add(body,manual,24,forza?392:328,163,38);
            Add(body,apply,591,forza?392:328,165,38);
            if(verifying)VerifyConfigPickerOpened?.Invoke(dialog);
            ShowOwnedDimmed(dialog);
        }
        catch(Exception error) { Banner(ConfigError(error)); }
        finally { openingGameConfig=false; }
    }

    private sealed record PlatformChoice(GameConfig.Fh4Platform Platform,string Label);
    private sealed record ConfigChoice(string Path,GameConfig.Fh4Platform? Platform,string Label,string Status)
    {
        public bool Eligible=>Status==null;
        internal static ConfigChoice From(GameProfile game,string file,GameConfig.Fh4Platform? platform,bool manual=false)
        {
            string path=System.IO.Path.GetFullPath(file);
            string status=GameConfig.TargetStatus(game,path);
            string origin=platform is GameConfig.Fh4Platform p ? GameConfig.Fh4PlatformName(p) : "本地配置";
            if(manual && platform!=null && GameConfig.KnownFh4Platform(path)==null)origin+="（手动路径，平台未确认）";
            return new(path,platform,$"{origin} · {(status==null?"可预览":"不可写入")} · {File.GetLastWriteTime(path):yyyy-MM-dd HH:mm}  {path}",status);
        }
    }

    private static string ConfigError(Exception error) => error switch
    {
        InvalidOperationException => error.Message,
        UnauthorizedAccessException => "Windows 拒绝访问这个文件，请检查文件权限。",
        IOException => "文件正在被占用或无法保存。请确认游戏和相关设置窗口已关闭。",
        System.Xml.XmlException or System.Text.DecoderFallbackException => "配置文件格式不受支持，原文件已保留。",
        _ => Engine.Friendly(error)
    };

    private void FitWorkingArea()
    {
        if (hook is null || WindowState != WindowState.Normal) return;
        if (!TryMonitor(hook.Handle, out var info)) return;
        var dpi = VisualTreeHelper.GetDpi(this);
        double width = (info.Work.Right - info.Work.Left) / dpi.DpiScaleX;
        double height = (info.Work.Bottom - info.Work.Top) / dpi.DpiScaleY;
        MinWidth = Math.Min(900, width);
        MinHeight = Math.Min(570, height);
        Width = Math.Clamp(Width, MinWidth, width);
        Height = Math.Clamp(Height, MinHeight, height);
    }

    // WindowChrome clips drawing to the monitor work area when maximized.
    // Give WPF that same area for layout so controls above the taskbar remain reachable.
    private bool SetMaximizedBounds(IntPtr window, IntPtr layout)
    {
        if (layout == IntPtr.Zero || !TryMonitor(window, out var info)) return false;
        var sizes = Marshal.PtrToStructure<MinMaxInfo>(layout);
        var dpi = VisualTreeHelper.GetDpi(this);
        sizes.MaxPosition = new PixelPoint(info.Work.Left - info.Monitor.Left, info.Work.Top - info.Monitor.Top);
        sizes.MaxSize = new PixelPoint(info.Work.Right - info.Work.Left, info.Work.Bottom - info.Work.Top);
        sizes.MinTrack = new PixelPoint(
            (int)Math.Ceiling(MinWidth * dpi.DpiScaleX), (int)Math.Ceiling(MinHeight * dpi.DpiScaleY));
        Marshal.StructureToPtr(sizes, layout, false);
        return true;
    }

    private static bool TryMonitor(IntPtr window, out MonitorInfo info)
    {
        IntPtr monitor = MonitorFromWindow(window, 2);
        info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        return monitor != IntPtr.Zero && GetMonitorInfo(monitor, ref info);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PixelPoint(int x, int y) { internal int X = x, Y = y; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo { internal PixelPoint Reserved, MaxSize, MaxPosition, MinTrack, MaxTrack; }
    [StructLayout(LayoutKind.Sequential)]
    private struct PixelRect { internal int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo { internal int Size; internal PixelRect Monitor, Work; internal uint Flags; }
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
}

