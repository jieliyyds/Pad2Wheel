using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace G7Pro;

internal sealed record HideRules(bool Active, bool Inverse, string[] Apps, string[] Devices)
{
    internal bool Same(HideRules next) => Active == next.Active && Inverse == next.Inverse &&
        SetEquals(Apps, next.Apps) && SetEquals(Devices, next.Devices);

    internal static bool SetEquals(string[] left, string[] right) =>
        new HashSet<string>(left, StringComparer.OrdinalIgnoreCase).SetEquals(right);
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
            32 or 33 => "HidHide 正被占用，请先关闭它的设置窗口。",
            _ => "暂时无法读取 HidHide，请关闭它的设置窗口后重试（Windows " + error + "）。"
        });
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
    private const string Replug = "把 2.4G 接收器拔下再插回原 USB 口，然后重新打开游戏。";
    private string Journal => Path.Combine(root, "input-isolation-v1.json");
    private sealed record GameRule(string Id, string File, string Native);
    private sealed record SavedRules(HideRules Original, HideRules Current, GameRule[] Games, HideRules Pending = null);

    internal bool SavedFor(string id)
    {
        try { return Load()?.Games.Any(g => g.Id == id) == true; }
        catch (Exception) { return false; }
    }

    internal string Status(string id)
    {
        using var driver = (open ?? HidHide.Open)();
        var actual = driver.Read();
        var saved = Load();
        if (saved?.Pending is not null) return "有未完成的操作";
        if (saved is not null && !saved.Current.Same(actual)) return "HidHide 规则已在外部改动";
        if (saved is null && actual.Active) return "HidHide 已有生效规则";
        return saved?.Games.Any(g => g.Id == id) == true ? "已开启" : "关闭";
    }

    internal string Change(GameProfile game, string gameExe, bool enable, string[] devices = null,
        Func<string, string> native = null, Func<string, bool> running = null)
    {
        if (string.IsNullOrEmpty(game.Process)) throw new InvalidOperationException("请先给游戏配置填写主程序文件名。");
        running ??= GameConfig.Running;
        RequireClosed([game.Process], running);
        if (enable)
        {
            if (string.IsNullOrEmpty(gameExe) || !Path.GetFileName(gameExe).Equals(game.Process, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("请选择这一款游戏的主程序 " + game.Process + "。");
            devices ??= GetReceiver();
            if (!ValidReceiver(devices))
                throw new InvalidOperationException("只支持当前连接的单只 G7 Pro 2.4G 接收器。请打开手柄并插回原 USB 口。");
        }

        using var driver = (open ?? HidHide.Open)();
        var actual = driver.Read();
        var saved = Load();
        if (saved?.Pending is { } pending)
        {
            RequireClosed(saved.Games.Select(g => g.File).Append(game.Process), running);
            if (!Steps(saved.Current, pending).SelectMany(state => Steps(state, saved.Current)).Any(rule => rule.Same(actual)))
                throw new InvalidOperationException("上次操作未完成，且规则已经在外部改动。请检查 HidHide 设置。");
            Apply(driver, actual, saved.Current);
            saved = saved with { Pending = null };
            Save(saved);
            actual = saved.Current;
        }
        if (saved is null)
        {
            if (!enable) return "此游戏的开关已经关闭。";
            if (actual.Active)
                throw new InvalidOperationException("HidHide 已有生效规则。若正用此前的《地平线 4》试验包，请先运行修订包的「撤回FH4隔离」，再回来开启。");
            saved = new(actual, actual, []);
        }
        if (!saved.Current.Same(actual))
            throw new InvalidOperationException("HidHide 规则已在外部改动。请核对原有设置，再切换开关。");

        var games = saved.Games.Where(g => g.Id != game.Id).ToList();
        if (enable)
        {
            if (saved.Games.Length > 0 && !HideRules.SetEquals(devices, actual.Devices))
                throw new InvalidOperationException("接收器与当前规则不一致。请使用原 USB 口，或先关闭已有的游戏开关。");
            gameExe = Path.GetFullPath(gameExe);
            string path = (native ?? HidHide.NativePath)(gameExe);
            if (games.Any(g => string.Equals(g.Native, path, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("这个主程序已用于另一款游戏的隔离。");
            games.Add(new(game.Id, gameExe, path));
        }
        if (!enable && games.Count == saved.Games.Length) return "此游戏的开关已经关闭。";
        var next = games.Count == 0 ? saved.Original : new HideRules(true, true,
            games.Select(g => g.Native).ToArray(), enable ? devices : actual.Devices);
        if (actual.Same(next)) return (enable ? "此游戏的开关已开启。" : "此游戏的开关已关闭。") + Replug;

        RequireClosed(saved.Games.Select(g => g.File).Concat(games.Select(g => g.File)), running);
        Save(saved with { Pending = next });
        try
        {
            Apply(driver, actual, next);
            if (games.Count == 0) File.Delete(Journal);
            else Save(saved with { Current = next, Games = games.ToArray(), Pending = null });
        }
        catch
        {
            try
            {
                var partial = driver.Read();
                if (!Steps(actual, next).Any(state => state.Same(partial))) throw new InvalidOperationException();
                Apply(driver, partial, actual);
                Save(saved with { Pending = null });
            }
            catch (Exception)
            {
                throw new InvalidOperationException("切换与自动恢复均未确认。请保留设置备份，关闭 HidHide 设置窗口后，再试一次该开关恢复。");
            }
            throw new InvalidOperationException("切换未完成，已读回确认恢复到切换前的规则。");
        }

        return (enable ? "已为这款游戏开启防抢输入。" : "已关闭这款游戏的防抢输入。") + Replug;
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
        if (saved?.Original is not { Active: false } || saved.Current is null || saved.Games is null)
            throw new InvalidOperationException("输入隔离备份格式不正确。");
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

    private static void RequireClosed(IEnumerable<string> games, Func<string, bool> running)
    {
        if (games.Select(Path.GetFileName).Distinct(StringComparer.OrdinalIgnoreCase).Any(running))
            throw new InvalidOperationException("请先退出要切换规则的游戏，再操作。");
    }

    internal static bool ValidReceiver(string[] ids) => ids?.Length == 3 &&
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
            $root = @($nodes | Where-Object { $_.Status -eq 'OK' -and $_.Class -eq 'XboxComposite' -and $_.InstanceId -like 'USB\VID_3537&PID_1004\*' })
            if ($root.Count -ne 1) { '[]'; exit }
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

