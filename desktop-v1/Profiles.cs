using System.IO;
using System.Text.Json;

namespace G7Pro;

internal sealed record GameProfile(string Id, string Name, string Process, bool Allowed, int Range,
    double Deadzone, string Curve, bool OwnRate, int Done, bool SteamInputOff, string Executable = null, bool? GripFeedback = null, string[] CheckedActions = null, string Guide = null)
{
    internal static GameProfile ForOutput(GameProfile previous, GameProfile next, double angle, G7Probe.Pad pad, bool fresh)
    {
        if (next == null || previous == null || previous.Id != next.Id) return next;
        return fresh && Math.Abs(angle) <= 1 && pad.Throttle <= 3 && pad.Brake <= 3 && pad.Buttons == 0 ? next : previous;
    }

    internal double Output(double angle)
    {
        double limit = Range / 2.0;
        double magnitude = Math.Clamp((Math.Abs(angle) - Deadzone) / (limit - Deadzone), 0, 1);
        double value = Curve switch
        {
            "soft" => Math.Pow(magnitude, 1.35),
            "quick" => Math.Pow(magnitude, 0.75),
            _ => magnitude
        };
        return Math.CopySign(value, angle);
    }
}

internal sealed record Preferences(bool Light = false, bool Freeze = true, bool AutoSwitch = true,
    string Hotkey = "C", string Selected = "fh4", bool GripFeedback = true, string Livery = PitPalette.Red, string Effect = EffectLook.Classic);

internal sealed class Profiles
{
    internal static readonly GameProfile Forza = new("fh4", "地平线 4", "forzahorizon4.exe", true, 900, 1.5, "linear", false, 0, false);
    internal static readonly GameProfile Truck = new("ets2", "欧洲卡车模拟 2", "eurotrucks2.exe", true, 900, 1.5, "linear", false, 0, false);
    private static readonly JsonSerializerOptions Format = new() { WriteIndented = true };
    private const int Schema = 1;
    private readonly string root;
    private readonly List<GameProfile> games = [];
    internal string Root => root;
    internal IReadOnlyList<GameProfile> Games => games;
    internal Preferences Settings { get; private set; }
    internal DeviceMap Devices { get; private set; } = DeviceMap.Default;
    internal bool InvalidDevices { get; private set; }
    private string deviceWriteBaseline;
    private static string DeviceJson(DeviceMap value) => JsonSerializer.Serialize(value, Format);
    internal static bool SameDevices(DeviceMap first, DeviceMap second) =>
        ReferenceEquals(first, second) || first != null && second != null && DeviceJson(first) == DeviceJson(second);

    private (DeviceMap Saved, string Token, bool Invalid) DeviceSnapshot()
    {
        string text = null;
        try
        {
            if (Directory.Exists(root)) RequireSafeDirectory();
            text = Read(Path.Combine(root, "devices.json"));
            var saved = JsonSerializer.Deserialize<DeviceMap>(text);
            if (saved is not { Valid: true }) throw new JsonException();
            return (saved, "valid:" + DeviceJson(saved), false);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        { return (DeviceMap.Default, "valid:" + DeviceJson(DeviceMap.Default), false); }
        catch (JsonException) when (text != null)
        { return (DeviceMap.Empty, "invalid:" + text, true); }
    }

    internal void VerifyDevicesUnchanged(DeviceMap expected)
    {
        string persisted;
        try { persisted = DeviceSnapshot().Token; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        { throw new InvalidOperationException("无法核对当前已保存配置，本次没有写入，草稿已保留。"); }
        if (!SameDevices(Devices, expected) || deviceWriteBaseline == null || persisted != deviceWriteBaseline)
            throw new InvalidOperationException("已保存的设备配置被其他窗口或程序修改，本次没有覆盖，草稿已保留。");
    }

    internal void SaveDevices(DeviceMap value, DeviceMap expected = null)
    {
        if (value is not { Valid: true }) throw new InvalidOperationException("设备或通道分配无效。");
        using var guard = new Mutex(false, @"Local\OpenBot.Pad2Wheel.DeviceMappingWrite");
        bool held;
        try { held = guard.WaitOne(500); }
        catch (AbandonedMutexException) { held = true; }
        if (!held) throw new InvalidOperationException("另一个窗口正在写入设备配置，草稿已保留，请稍后再试。");
        try
        {
            var json = DeviceJson(value);
            Action beforeReplace = expected == null ? null : () => VerifyDevicesUnchanged(expected);
            Write(Path.Combine(root, "devices.json"), json, beforeReplace);
            Devices = value;
            InvalidDevices = false;
            deviceWriteBaseline = "valid:" + json;
        }
        finally { guard.ReleaseMutex(); }
    }
    internal int Skipped { get; private set; }

    private const string GuideMarker = "welcome-guide.seen";
    internal bool NeedsSetupGuide()
    {
        if (!Directory.Exists(root)) return true;
        try
        {
            RequireSafeDirectory();
            return Skipped == 0 && !InvalidDevices && !File.Exists(Path.Combine(root, GuideMarker)) &&
                !File.Exists(Path.Combine(root, "settings.json")) && !File.Exists(Path.Combine(root, "devices.json")) &&
                !Directory.EnumerateFiles(root,"game-*.json").Any();
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }
    internal void DismissSetupGuide()
    {
        try { Write(Path.Combine(root, GuideMarker), "1"); }
        catch (IOException) { /* A read-only profile must not block the application. */ }
        catch (UnauthorizedAccessException) { }
    }

    private sealed record StoredProfile(int Schema, GameProfile Profile);
    private sealed record StoredSettings(int Schema, Preferences Preferences);

    internal Profiles(string root)
    {
        this.root = root;
        games.AddRange([Forza, Truck]);
        if (Directory.Exists(root))
        {
            foreach (string path in Directory.EnumerateFiles(root, "game-*.json").Order())
            {
                try
                {
                    var entry = JsonSerializer.Deserialize<StoredProfile>(Read(path));
                    if (entry?.Schema != Schema || !Valid(entry.Profile) || path != GamePath(entry.Profile.Id) ||
                        games.Any(p => p.Id != entry.Profile.Id && SameProcess(p, entry.Profile)))
                    {
                        Skipped++;
                        continue;
                    }
                    Upsert(entry.Profile);
                }
                catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException) { Skipped++; }
            }
        }
        try
        {
            var saved = DeviceSnapshot();
            Devices = saved.Saved;
            InvalidDevices = saved.Invalid;
            deviceWriteBaseline = saved.Token;
            if (InvalidDevices) Skipped++;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            InvalidDevices = true;
            Devices = DeviceMap.Empty;
            Skipped++;
        }
        Settings = new Preferences();
        try
        {
            string path = Path.Combine(root, "settings.json");
            if (File.Exists(path))
            {
                var entry = JsonSerializer.Deserialize<StoredSettings>(Read(path));
                if (entry?.Schema == Schema && entry.Preferences is { } prefs && ValidKey(prefs.Hotkey))
                    Settings = prefs with { Livery = PitPalette.Normalize(prefs.Livery), Effect = EffectLook.Key(prefs.Effect) };
                else Skipped++;
            }
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException) { Skipped++; }
        if (games.All(game => game.Id != Settings.Selected)) Settings = Settings with { Selected = Forza.Id };
    }

    private string InputAttemptPath => Path.Combine(root, "last-input-attempt.json");

    internal InputAttempt ReadInputAttempt()
    {
        try
        {
            if (!File.Exists(InputAttemptPath)) return null;
            RequireSafeDirectory();
            var value = InputReport.Read(Read(InputAttemptPath));
            return InputReport.Valid(value) ? value : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or System.Security.SecurityException)
        { return null; }
    }

    internal void WriteInputAttempt(InputAttempt attempt)
    {
        if (!InputReport.Valid(attempt)) return;
        try { Write(InputAttemptPath, InputReport.Store(attempt)); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        { /* The on-screen diagnosis still works. Do not interfere with the control loop. */ }
    }

    private static string Read(string path)
    {
        var file = new FileInfo(path);
        if (file.Length > 128 * 1024 || (file.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException("配置不是可读的小文本文件。");
        return File.ReadAllText(path);
    }

    private string GamePath(string id) => Path.Combine(root, $"game-{id}.json");
    private static bool SameProcess(GameProfile a, GameProfile b) =>
        a.Process.Length > 0 && string.Equals(a.Process, b.Process, StringComparison.OrdinalIgnoreCase);

    internal static bool IsCustom(string id) => Guid.TryParseExact(id, "N", out _);

    internal static bool ValidKey(string key) => key?.Length == 1 && key[0] is >= 'A' and <= 'Z';

    private static bool Valid(GameProfile game) =>
        game is not null && (game.Id is "fh4" or "ets2" || IsCustom(game.Id)) &&
        (game.Guide == null || IsCustom(game.Id) && (game.Guide is "fh5" or "beam") && (!game.Allowed || game.Executable != null)) &&
        game.Name?.Trim().Length is >= 1 and <= 48 && game.Process is not null &&
        (game.Id != "fh4" || game.Process.Equals(Forza.Process, StringComparison.OrdinalIgnoreCase)) &&
        (game.Id != "ets2" || game.Process.Equals(Truck.Process, StringComparison.OrdinalIgnoreCase)) &&
        (game.Process.Length == 0 ? !game.Allowed : GameExecutable.ValidFileName(game.Process)) &&
        (game.Executable is null || GameExecutable.IsMatch(game, game.Executable)) &&
        game.Range is 360 or 540 or 720 or 900 && double.IsFinite(game.Deadzone) &&
        game.Deadzone is >= 0 and <= 8 && game.Curve is "linear" or "soft" or "quick" && game.Done is >= 0 and < 1024 &&
        (game.CheckedActions is null || game.CheckedActions.Length <= 128 &&
            game.CheckedActions.All(k => k is {Length: >0 and <=64} && k.All(c => char.IsAsciiLetterOrDigit(c) || c == ':')));

    internal void Save(GameProfile profile)
    {
        if (!Valid(profile)) throw new InvalidOperationException("请检查名称、进程文件名和转向设定。白名单需要填写 .exe 文件名。");
        if (games.Any(p => p.Id != profile.Id && SameProcess(p, profile)))
            throw new InvalidOperationException("这个程序已经有游戏配置。");
        Write(GamePath(profile.Id), Json(profile));
        Upsert(profile);
    }

    internal static string Json(GameProfile profile) => JsonSerializer.Serialize(new StoredProfile(Schema, profile), Format);

    internal void RemoveCustom(GameProfile game, Action clearIsolation)
    {
        if (!IsCustom(game.Id)) throw new InvalidOperationException("内置游戏配置不能删除。");
        string path = GamePath(game.Id);
        RequireSafeDirectory();
        var saved = JsonSerializer.Deserialize<StoredProfile>(Read(path));
        if (saved?.Schema != Schema || saved.Profile == null || Json(saved.Profile) != Json(game))
            throw new InvalidOperationException("配置已被其他程序修改，请重新打开 Pad2Wheel 后再删除。");

        clearIsolation();
        File.Move(path, Path.Combine(root, $"removed-{game.Id}-{Guid.NewGuid():N}.json"));
        games.Remove(game);
        if (Settings.Selected == game.Id) Settings = Settings with { Selected = Forza.Id };
    }

    internal void Save(Preferences settings)
    {
        settings = settings with { Livery = PitPalette.Normalize(settings.Livery), Effect = EffectLook.Key(settings.Effect) };
        if (!ValidKey(settings.Hotkey)) throw new InvalidOperationException("回中快捷键请填写 A 至 Z 中的一个字母。");
        Write(Path.Combine(root, "settings.json"), JsonSerializer.Serialize(new StoredSettings(Schema, settings), Format));
        Settings = settings;
    }

    private void Upsert(GameProfile game)
    {
        int index = games.FindIndex(p => p.Id == game.Id);
        if (index < 0) games.Add(game);
        else games[index] = game;
    }

    private void Write(string path, string content, Action beforeReplace = null)
    {
        Directory.CreateDirectory(root);
        RequireSafeDirectory();
        string temporary = Path.Combine(root, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.WriteAllText(temporary, content);
            beforeReplace?.Invoke();
            File.Move(temporary, path, true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    private void RequireSafeDirectory()
    {
        for (var directory = new DirectoryInfo(root); directory is not null; directory = directory.Parent)
            if ((directory.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("配置目录经过重定向链接，操作已停止。");
    }
}

internal sealed record Routing(GameProfile[] Games, bool Auto, string Selected, bool GripFeedback = true)
{
    internal bool WantsGrip(GameProfile game) => game is { Allowed: true } && (game.GripFeedback ?? GripFeedback);
    internal GameProfile Match(string name, Func<string> executable = null)
    {
        if (string.IsNullOrEmpty(name) || GameExecutable.IsManagedLaunch(name)) return null;
        return Array.Find(Games, game => game.Allowed && (Auto || game.Id == Selected) &&
            string.Equals(name, game.Process, StringComparison.OrdinalIgnoreCase) &&
            (game.Executable is null || !Profiles.IsCustom(game.Id) ||
                string.Equals(game.Executable, executable?.Invoke(), StringComparison.OrdinalIgnoreCase)));
    }
}
