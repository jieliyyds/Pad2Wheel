using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace G7Pro;

internal sealed record HideRules(bool Active, bool Inverse, string[] Apps, string[] Devices)
{
    internal bool Same(HideRules next) => Active == next.Active && Inverse == next.Inverse &&
        SetEquals(Apps, next.Apps) && SetEquals(Devices, next.Devices);

    internal static bool SetEquals(string[] left, string[] right) =>
        new HashSet<string>(left, StringComparer.OrdinalIgnoreCase).SetEquals(right);
    // Exact vJoy service/HID identity used by our supported vJoy 2.2.2.0.
    // A listed device is not proof the selected game is denied. Unknown IDs
    // remain unknown; do not use a broad name or arbitrary substring match.
    internal bool KnownVJoyListed => HasKnownVJoyDevice(RegisteredService);
    internal bool HasKnownVJoyDevice(Func<string,string> service = null) => Devices.Any(id =>
    {
        string[] parts = id.Split('\\');
        if (parts.Length < 3) return false;
        bool root = parts[0].Equals("ROOT", StringComparison.OrdinalIgnoreCase) &&
            parts[1].Equals("VJOY", StringComparison.OrdinalIgnoreCase);
        bool hid = parts[0].Equals("HID", StringComparison.OrdinalIgnoreCase) &&
            parts[1].Split('&').Contains("VID_1234", StringComparer.OrdinalIgnoreCase) &&
            parts[1].Split('&').Contains("PID_BEAD", StringComparer.OrdinalIgnoreCase);
        if (root || hid) return true;
        // A ROOT\HIDCLASS instance number is not sufficient by itself: verify
        // the installed Enum service for that exact instance without changing it.
        return string.Equals(service?.Invoke(id), "vjoy", StringComparison.OrdinalIgnoreCase);
    });
    private static string RegisteredService(string id)
    {
        if (!OperatingSystem.IsWindows() || id.Length > 512 || id.Split('\\').Length != 3 ||
            id.Any(c => c < 32 || c == '/') || id.Split('\\').Any(p => p.Length == 0 || p is "." or "..")) return null;
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\" + id, false);
            return key?.GetValue("Service") as string;
        }
        catch { return null; }
    }
}

internal interface IHideRules : IDisposable
{
    HideRules Read();
    void Active(bool active);
    void Inverse(bool inverse);
    void Apps(string[] apps);
    void Devices(string[] devices);
}

internal sealed class HidHide : IHideRules
{
    // HidHide v1.5.230 control device contract. The handle is exclusive, and does not auto-register the caller.
    private readonly SafeFileHandle handle;

    private HidHide(SafeFileHandle handle) => this.handle = handle;

    internal static HidHide Open()
    {
        var handle = FileOpen(@"\\.\HidHide", 0x80000000, 7, IntPtr.Zero, 3, 0x80, IntPtr.Zero);
        if (!handle.IsInvalid) return new(handle);
        int error = Marshal.GetLastWin32Error();
        handle.Dispose();
        throw new InvalidOperationException(error switch
        {
            2 or 3 => "未检测到已运行的 HidHide。若已安装，请按安装提示重启。",
            5 => "Windows 未授权访问 HidHide。未改动规则；请用原配置工具核对，无需将游戏加入普通放行名单。",
            32 or 33 => "HidHide 正被占用，请先关闭它的设置窗口。",
            _ => "暂时无法读取 HidHide，请关闭它的设置窗口后重试（Windows " + error + "）。"
        }, new Win32Exception(error));
    }

    internal static string NativePath(string path)
    {
        using var file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var buffer = new StringBuilder(32768);
        uint count = FinalPath(file, buffer, (uint)buffer.Capacity, 2);
        if (count == 0 || count >= buffer.Capacity || !buffer.ToString().StartsWith(@"\Device\", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("请选择本机磁盘上的游戏主程序。");
        return buffer.ToString();
    }

    public HideRules Read() => new(ReadFlag(2052), ReadFlag(2054), ReadList(2048), ReadList(2050));
    public void Active(bool value) => Transfer(2053, [(byte)(value ? 1 : 0)], null);
    public void Inverse(bool value) => Transfer(2055, [(byte)(value ? 1 : 0)], null);
    public void Apps(string[] values) => Transfer(2049, MultiString(values), null);
    public void Devices(string[] values) => Transfer(2051, MultiString(values), null);
    public void Dispose() => handle.Dispose();

    private static byte[] MultiString(string[] values) => Encoding.Unicode.GetBytes(values.Length == 0 ? "\0" : string.Join('\0', values) + "\0\0");

    private bool ReadFlag(uint function)
    {
        byte[] buffer = new byte[1];
        if (Transfer(function, null, buffer) != 1 || buffer[0] > 1)
            throw new InvalidOperationException("HidHide 返回了无法识别的开关状态。");
        return buffer[0] == 1;
    }

    private string[] ReadList(uint function)
    {
        uint size = Transfer(function, null, null);
        if (size is < 2 or > 1024 * 1024 || size % 2 != 0)
            throw new InvalidOperationException("HidHide 返回了无法识别的名单大小。");
        byte[] buffer = new byte[size];
        uint read = Transfer(function, null, buffer);
        if (read != size || (read == 2 ? buffer[0] != 0 || buffer[1] != 0 : !buffer.AsSpan()[^4..].SequenceEqual(new byte[4])))
            throw new InvalidOperationException("HidHide 名单格式不完整。");
        return Encoding.Unicode.GetString(buffer).Split('\0', StringSplitOptions.RemoveEmptyEntries);
    }

    private uint Transfer(uint function, byte[] input, byte[] output)
    {
        uint code = (32769u << 16) | (1u << 14) | (function << 2);
        if (!DeviceIoControl(handle, code, input, (uint)(input?.Length ?? 0), output,
            (uint)(output?.Length ?? 0), out uint used, IntPtr.Zero))
            throw new InvalidOperationException("HidHide 操作未通过（Windows " + Marshal.GetLastWin32Error() + "）。");
        return used;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle FileOpen(string path, uint access, uint sharing, IntPtr security,
        uint creation, uint attributes, IntPtr template);

    [DllImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint FinalPath(SafeFileHandle file, StringBuilder path, uint length, uint flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle file, uint code, byte[] input, uint inputLength,
        [Out] byte[] output, uint outputLength, out uint returned, IntPtr overlap);
}

internal sealed class InputIsolation(string root, Func<IHideRules> open = null)
{
    internal const string DownloadPage = "https://github.com/nefarius/HidHide/releases/tag/v1.5.230.0";
    private const string Reopen = "驱动规则已读回确认。请重开游戏验证；若仍同时响应，可退出游戏后将接收器插回原 USB 口。";
    private string Journal => Path.Combine(root, "input-isolation-v1.json");
    private sealed record GameRule(string Id, string File, string Native);
    private sealed record SavedRules(HideRules Original, HideRules Current, GameRule[] Games,
        HideRules Pending = null, bool Paused = false, string[] Receiver = null);

    internal record SwitchState(bool Configured, bool Paused, string File, bool HasGames, bool Interrupted = false);
    internal SwitchState Saved(string id)
    {
        var saved = Load();
        var game = saved?.Games.FirstOrDefault(g => g.Id == id);
        return new(game is not null, saved?.Paused == true, game?.File, saved?.Games.Length > 0, saved?.Pending is not null);
    }

    internal bool SavedFor(string id) => Saved(id).Configured;

    internal string RecoverInterrupted(Func<string, bool> running = null, Action requireStopped = null)
    {
        requireStopped?.Invoke();
        using var driver = (open ?? HidHide.Open)();
        if (Load()?.Pending is null) return "没有待恢复的防抢操作。";
        // Re-read under the exclusive driver handle, only accept states reachable
        // within our interrupted transition, and never overwrite external drift.
        var (saved, _) = Recover(driver, running ?? GameConfig.Running);
        if (saved is { Games.Length: 0 }) File.Delete(Journal);
        return "已读回确认恢复到中断前的规则。要不要开启防抢，可以稍后再选。";
    }

    internal bool HasExternalRules()
    {
        using var driver = (open ?? HidHide.Open)();
        var actual = driver.Read();
        var saved = Load();
        if (saved?.Pending is not null) throw new InvalidOperationException("上次切换未完成，请在游戏配置页点「恢复」。");
        if (saved is not null && !saved.Current.Same(actual))
            throw new InvalidOperationException("HidHide 规则已在外部改动。");
        return saved is null && External(actual);
    }

    private static bool External(HideRules actual) =>
        actual.Active || actual.Inverse || actual.Apps.Length != 0 || actual.Devices.Length != 0;

    internal string[] InspectReceiver()
    {
        var devices = GetReceiver();
        RequireReceiver(devices,null);
        return devices;
    }

    internal string Change(GameProfile game, string gameExe, bool enable, string[] devices = null,
        Func<string, string> native = null, Func<string, bool> running = null, Action requireStopped = null, string requiredRoot = null)
    {
        if (string.IsNullOrEmpty(game.Process)) throw new InvalidOperationException("请先给游戏配置填写主程序文件名。");
        running ??= GameConfig.Running;
        requireStopped?.Invoke();
        RequireClosed(GameCatalog.ProcessNames(game), running);
        using var driver = (open ?? HidHide.Open)();
        var (saved, actual) = Recover(driver, running, game.Process);
        if (saved is null)
        {
            if (!enable) return "这款游戏的防抢输入已关闭。";
            if (External(actual))
                throw new InvalidOperationException("HidHide 已有外部名单或模式（包括未启用名单），请用原工具管理。");
            saved = new(actual, actual, []);
        }

        var games = saved.Games.Where(g => g.Id != game.Id).ToList();
        string[] receiver = saved.Receiver ?? saved.Current.Devices;
        if (enable)
        {
            if (!GameExecutable.IsMatch(game, gameExe))
                throw new InvalidOperationException("请选择这一款游戏的主程序 " + GameCatalog.Names(game) + "。");
            if (!saved.Paused)
            {
                devices ??= GetReceiver();
                RequireReceiver(devices, saved.Games.Length == 0 ? null : receiver);
                receiver = devices;
            }
            RequireSelectedRoot(receiver, requiredRoot);
            var rule = Resolve(game.Id, gameExe, native);
            if (games.Any(g => g.Native.Equals(rule.Native, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("这个主程序已用于另一款游戏的防抢输入。");
            games.Add(rule);
        }
        else if (games.Count == saved.Games.Length) return "这款游戏的防抢输入已关闭。";

        bool paused = saved.Paused && games.Count > 0;
        var next = paused || games.Count == 0 ? saved.Original : ActiveRules(games, receiver);
        requireStopped?.Invoke();
        RequireClosed(saved.Games.SelectMany(RuleProcesses).Concat(games.SelectMany(RuleProcesses)).Concat(GameCatalog.ProcessNames(game)), running);
        Commit(driver, saved, saved with { Current = next, Games = games.ToArray(), Paused = paused, Receiver = receiver });
        if (paused) return (enable ? "已加入防抢名单。" : "已从防抢名单移除。") + "恢复防抢总闸后，新设置会生效。";
        return (enable ? "已为这款游戏开启防抢输入。" : "已关闭这款游戏的防抢输入。") + Reopen;
    }

    internal string Pause(bool pause, string[] devices = null, Func<string, string> native = null,
        Func<string, bool> running = null, Action requireStopped = null, string requiredRoot = null)
    {
        running ??= GameConfig.Running;
        requireStopped?.Invoke();
        using var driver = (open ?? HidHide.Open)();
        var (saved, _) = Recover(driver, running);
        if (saved is null || saved.Games.Length == 0) return "未配置游戏防抢。";
        if (saved.Paused == pause) return pause ? "防抢总闸已暂停。" : "防抢总闸已恢复。";

        RequireClosed(saved.Games.SelectMany(RuleProcesses), running);
        string[] receiver = saved.Receiver ?? saved.Current.Devices;
        var games = saved.Games;
        if (!pause)
        {
            devices ??= GetReceiver();
            RequireReceiver(devices, receiver);
            RequireSelectedRoot(devices, requiredRoot);
            games = games.Select(g => Resolve(g.Id, g.File, native)).ToArray();
            if (games.Select(g => g.Native).Distinct(StringComparer.OrdinalIgnoreCase).Count() != games.Length)
                throw new InvalidOperationException("防抢名单中有重复的主程序，请在相应游戏页重新选择。");
        }
        requireStopped?.Invoke();
        RequireClosed(games.SelectMany(RuleProcesses), running);
        Commit(driver, saved, saved with { Current = pause ? saved.Original : ActiveRules(games, receiver),
            Games = games, Paused = pause, Receiver = receiver });
        return (pause ? "防抢总闸已暂停，已保留游戏名单。" : "已恢复防抢总闸。") + Reopen;
    }

    private static bool NativeGame(string path)
    {
        if (path == null || !path.StartsWith(@"\Device\", StringComparison.OrdinalIgnoreCase) ||
            path.Any(c => c < 32 || c == '/')) return false;
        string name = path.Split('\\')[^1];
        return GameExecutable.ValidFileName(name) && !GameExecutable.IsManagedLaunch(name);
    }

    private static GameRule Resolve(string id, string executable, Func<string, string> native)
    {
        if (!File.Exists(executable))
            throw new InvalidOperationException("找不到 " + Path.GetFileName(executable) + "，请到游戏页重新选择程序。");
        string path = Path.GetFullPath(executable);
        string resolved = (native ?? HidHide.NativePath)(path);
        if (!NativeGame(resolved) || !Path.GetFileName(path).Equals(Path.GetFileName(resolved), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("该文件指向其他程序，请选择游戏主程序本身。");
        return new(id, path, resolved);
    }

    private static HideRules ActiveRules(IEnumerable<GameRule> games, string[] devices) =>
        new(true, true, games.Select(g => g.Native).ToArray(), devices);

    internal static void RequireSelectedRoot(string[] devices, string requiredRoot)
    {
        if (requiredRoot is null) return;
        var rootId = devices?.FirstOrDefault(id => G7Probe.TargetIdentity.OwnPhysicalDevice(id, 0x1004));
        if (!G7Probe.TargetIdentity.ValidFingerprint(requiredRoot) || rootId is null ||
            G7Probe.TargetIdentity.Fingerprint(rootId) != requiredRoot)
            throw new InvalidOperationException("接收器与首页选择的不是同一只，本次不改规则。请重新连接并确认。");
    }

    private static void RequireReceiver(string[] devices, string[] expected)
    {
        if (!ValidReceiver(devices))
            throw new InvalidOperationException("未确认单只受支持的 G7 Pro 2.4G 接收器（3537:1004），本次不改防抢规则。其他型号不用反复插拔，可在首页导出诊断。");
        if (expected is not null && !HideRules.SetEquals(devices, expected))
            throw new InvalidOperationException("接收器与已保存规则不一致。请使用原 USB 口，或先关闭已有的游戏开关。");
    }

    private (SavedRules Saved, HideRules Actual) Recover(IHideRules driver, Func<string, bool> running, string process = "")
    {
        var actual = driver.Read();
        var saved = Load();
        if (saved?.Pending is { } pending)
        {
            var affected = saved.Games.SelectMany(RuleProcesses).Append(process);
            if (pending.Active) affected = affected.Concat(pending.Apps);
            RequireClosed(affected, running);
            if (!Steps(saved.Current, pending).SelectMany(state => Steps(state, saved.Current)).Any(rule => rule.Same(actual)))
                throw new InvalidOperationException("上次操作未完成，且规则已经在外部改动。请检查 HidHide 设置。");
            Apply(driver, actual, saved.Current);
            saved = saved with { Pending = null };
            Save(saved);
            actual = saved.Current;
        }
        if (saved is not null && !saved.Current.Same(actual))
            throw new InvalidOperationException("HidHide 规则已在外部改动。请核对原有设置，再切换开关。");
        return (saved, actual);
    }

    private void Commit(IHideRules driver, SavedRules saved, SavedRules next)
    {
        if (!driver.Read().Same(saved.Current))
            throw new InvalidOperationException("HidHide 规则已在外部改动，切换已停止。");
        Save(saved with { Pending = next.Current });
        try
        {
            Apply(driver, saved.Current, next.Current);
            if (next.Games.Length == 0) File.Delete(Journal);
            else Save(next with { Pending = null });
        }
        catch
        {
            try
            {
                var partial = driver.Read();
                if (!Steps(saved.Current, next.Current).Any(state => state.Same(partial))) throw new InvalidOperationException();
                Apply(driver, partial, saved.Current);
                Save(saved with { Pending = null });
            }
            catch (Exception)
            {
                throw new InvalidOperationException("切换与自动恢复均未确认。请保留设置备份，关闭 HidHide 设置窗口后，再试一次该开关恢复。");
            }
            throw new InvalidOperationException("切换未完成，已读回确认恢复到切换前的规则。");
        }
    }

    private static IEnumerable<HideRules> Steps(HideRules before, HideRules after)
    {
        yield return before;
        if (before.Active && (!after.Active || before.Inverse != after.Inverse ||
            !HideRules.SetEquals(before.Devices, after.Devices)))
            yield return before = before with { Active = false };
        if (before.Inverse != after.Inverse) yield return before = before with { Inverse = after.Inverse };
        if (!HideRules.SetEquals(before.Apps, after.Apps)) yield return before = before with { Apps = after.Apps };
        if (!HideRules.SetEquals(before.Devices, after.Devices)) yield return before = before with { Devices = after.Devices };
        if (before.Active != after.Active) yield return after;
    }

    private static void Apply(IHideRules driver, HideRules before, HideRules after)
    {
        foreach (var step in Steps(before, after).Skip(1))
        {
            if (before.Active != step.Active) driver.Active(step.Active);
            else if (before.Inverse != step.Inverse) driver.Inverse(step.Inverse);
            else if (!HideRules.SetEquals(before.Apps, step.Apps)) driver.Apps(step.Apps);
            else driver.Devices(step.Devices);
            before = step;
        }
        if (!driver.Read().Same(after))
            throw new InvalidOperationException("HidHide 没有确认写入的规则。");
    }

    private SavedRules Load()
    {
        var file = new FileInfo(Journal);
        if (!file.Exists) return null;
        if (file.Length is <= 0 or > 256 * 1024 || file.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidOperationException("输入隔离备份无法读取。");
        var saved = JsonSerializer.Deserialize<SavedRules>(File.ReadAllBytes(Journal));
        // Accept only states our writer could have created: unused original, or
        // an active inverse list of actual game executables on the precise 1004
        // trio. Refuse unrelated/malformed journals before issuing any write.
        static bool Clean(HideRules h) => h is {Active:false, Inverse:false, Apps.Length:0, Devices.Length:0};
        static bool Managed(HideRules h) => h is {Active:true, Inverse:true, Apps.Length:>0} &&
            ValidReceiver(h.Devices) && h.Apps.All(NativeGame) && h.Apps.Distinct(StringComparer.OrdinalIgnoreCase).Count()==h.Apps.Length;
        bool IsGame(GameRule g) => g is not null && !string.IsNullOrWhiteSpace(g.Id) && !string.IsNullOrWhiteSpace(g.File) &&
            NativeGame(g.Native) && Path.GetFileName(g.File).Equals(g.Native.Split('\\')[^1], StringComparison.OrdinalIgnoreCase);
        if (saved is null || !Clean(saved.Original) || saved.Games is null || !saved.Games.All(IsGame) ||
            saved.Games.Select(g => g.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count() != saved.Games.Length ||
            saved.Games.Select(g => g.Native).Distinct(StringComparer.OrdinalIgnoreCase).Count() != saved.Games.Length ||
            (saved.Receiver is not null && !ValidReceiver(saved.Receiver)) ||
            (saved.Paused ? saved.Games.Length==0 || !Clean(saved.Current) || !ValidReceiver(saved.Receiver) :
                saved.Games.Length == 0 ? !Clean(saved.Current) :
                !Managed(saved.Current) || !HideRules.SetEquals(saved.Current.Apps, saved.Games.Select(g=>g.Native).ToArray()) ||
                saved.Receiver != null && !HideRules.SetEquals(saved.Current.Devices, saved.Receiver)) ||
            (saved.Pending is not null && !Clean(saved.Pending) && (!Managed(saved.Pending) || saved.Games.Length==0 && saved.Pending.Apps.Length!=1 ||
                saved.Games.Length>0 && !HideRules.SetEquals(saved.Pending.Devices, saved.Receiver ?? saved.Current.Devices))))
            throw new InvalidOperationException("防抢记录不完整或不属于本软件支持的规则。未改动驱动，请保留记录并检查原设置。");
        return saved;
    }

    private void Save(SavedRules saved)
    {
        Directory.CreateDirectory(root);
        string temp = Path.Combine(root, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, saved);
                stream.Flush(true);
            }
            File.Move(temp, Journal, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    private static IEnumerable<string> RuleProcesses(GameRule rule) =>
        GameCatalog.Find(rule.Id) is { } entry ? entry.Processes.Append(rule.File) : [rule.File];

    private static void RequireClosed(IEnumerable<string> games, Func<string, bool> running)
    {
        if (games.Select(Path.GetFileName).Where(name => !string.IsNullOrEmpty(name))
            .Distinct(StringComparer.OrdinalIgnoreCase).Any(running))
            throw new InvalidOperationException("请先退出要切换规则的游戏，再操作。");
    }

    internal static bool ValidReceiver(string[] ids) => ids?.Length == 3 && ids.All(id => !string.IsNullOrEmpty(id) && !id.Any(c => c < 32) &&
            !id.Contains('!') && !id.EndsWith('\\')) &&
        ids.Count(id => id.StartsWith(@"USB\VID_3537&PID_1004\", StringComparison.OrdinalIgnoreCase)) == 1 &&
        ids.Count(id => id.StartsWith(@"USB\VID_045E&PID_02FF&IG_00\", StringComparison.OrdinalIgnoreCase)) == 1 &&
        ids.Count(id => id.StartsWith(@"HID\VID_045E&PID_02FF&IG_00\", StringComparison.OrdinalIgnoreCase)) == 1;

    private static string[] GetReceiver()
    {
        const string command = """
            $ErrorActionPreference = 'Stop'
            [Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
            $ProgressPreference = 'SilentlyContinue'
            $nodes = @(Get-PnpDevice -PresentOnly)
            # A parked 1004 beside another GameSir receiver is not evidence that the player uses the 1004.
            $roots = @($nodes | Where-Object { $_.InstanceId -match '^USB\\VID_3537&PID_[0-9A-F]{4}\\' })
            if ($roots.Count -ne 1 -or $roots[0].Status -ne 'OK' -or $roots[0].Class -ne 'XboxComposite' -or
                $roots[0].InstanceId -notlike 'USB\VID_3537&PID_1004\*') { '[]'; exit }
            $root = $roots
            $wanted = (Get-PnpDeviceProperty -InstanceId $root[0].InstanceId -KeyName DEVPKEY_Device_ContainerId).Data
            if ([guid]$wanted -eq [guid]::Empty) { '[]'; exit }
            $siblings = @($nodes | Where-Object {
              $_.Status -eq 'OK' -and $_.Class -eq 'HIDClass' -and
              ($_.InstanceId -like 'USB\VID_045E&PID_02FF&IG_00\*' -or $_.InstanceId -like 'HID\VID_045E&PID_02FF&IG_00\*') -and
              (Get-PnpDeviceProperty -InstanceId $_.InstanceId -KeyName DEVPKEY_Device_ContainerId).Data -eq $wanted
            })
            ConvertTo-Json -Compress -InputObject @($root[0].InstanceId; $siblings | Select-Object -ExpandProperty InstanceId)
            """;
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
            RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8
        };
        foreach (string arg in new[] { "-NoProfile", "-NonInteractive", "-EncodedCommand",
            Convert.ToBase64String(Encoding.Unicode.GetBytes(command)) }) start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("无法读取接收器。");
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(12000))
        {
            process.Kill();
            throw new InvalidOperationException("读取接收器超时，请确认手柄已打开。");
        }
        if (process.ExitCode != 0 || errors.GetAwaiter().GetResult().Length != 0)
            throw new InvalidOperationException("Windows 暂时无法确认接收器，请检查连接。");
        return JsonSerializer.Deserialize<string[]>(output.GetAwaiter().GetResult()) ?? [];
    }
}

