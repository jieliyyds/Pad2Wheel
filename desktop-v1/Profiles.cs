using System.IO;
using System.Text.Json;

namespace G7Pro;

internal enum GamePlatform { Unknown, Steam, Xbox, Epic, Other }

internal sealed record GameProfile(string Id, string Name, string Process, bool Allowed, int Range,
    double Deadzone, string Curve, bool OwnRate, int Done, bool SteamInputOff, string Executable = null, bool? GripFeedback = null, string[] CheckedActions = null, string Guide = null, GamePlatform Platform = GamePlatform.Unknown)
{
    internal static GameProfile ForOutput(GameProfile previous, GameProfile next, double angle, G7Probe.Pad pad, bool fresh)
    {
        if (next == null || previous == null || previous.Id != next.Id) return next;
        return fresh && Math.Abs(angle) <= 1 && pad.Throttle <= 3 && pad.Brake <= 3 && pad.Buttons == 0 ? next : previous;
    }

    internal double OutputMapped(double ratio)
    {
        if(!double.IsFinite(ratio)||Math.Abs(ratio)>1)throw new ArgumentOutOfRangeException(nameof(ratio));
        double magnitude=Math.Abs(ratio);
        double value=Curve switch {"soft"=>Math.Pow(magnitude,1.35),"quick"=>Math.Pow(magnitude,.75),_=>magnitude};
        return Math.CopySign(value,ratio);
    }

    // Pure handheld mode uses an independent physical travel; the persisted
    // game/physical-wheel range is unchanged and the same deadzone/curve apply.
    internal const int PhoneHandheldRange = 180;
    internal double Output(double angle, bool phoneHandheld = false)
    {
        double limit = (phoneHandheld ? PhoneHandheldRange : Range) / 2.0;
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

// Published Windows game process names from configuration/depot evidence.
// See docs/GAME-PRESETS.md. These are routing presets, not game compatibility claims.
internal static class GameCatalog
{
    internal sealed record Entry(GameProfile Profile, string[] Processes);
    private static Entry Create(string id,string name,int range,string guide,params string[] processes) =>
        new(new GameProfile(id,name,processes[0],true,range,1.5,"linear",false,0,false,Guide:guide),processes);
    private static readonly Entry[] entries =
    [
        Create("ac","神力科莎 · Assetto Corsa",900,null,"acs.exe","acs_x86.exe","AssettoCorsa.exe"),
        Create("acc","神力科莎竞技版 · ACC",900,null,"AC2-Win64-Shipping.exe","acc.exe"),
        Create("acevo","神力科莎 EVO",900,null,"AssettoCorsaEVO.exe"),
        Create("fh5","地平线 5 · Forza Horizon 5",540,"fh5","ForzaHorizon5.exe"),
        Create("fh6","地平线 6 · Forza Horizon 6",540,null,"forzahorizon6.exe"),
        Create("fm2023","极限竞速 · Forza Motorsport 2023",540,null,"forza_steamworks_release_final.exe","forza_gaming.desktop.x64_release_final.exe"),
        Create("ats","美国卡车模拟 · ATS",900,null,"amtrucks.exe"),
        Create("f125","F1 25",360,null,"F1_25.exe"),
        Create("f124","F1 24",360,null,"F1_24.exe"),
        Create("f123","F1 23",360,null,"F1_23.exe"),
        Create("f122","F1 22",360,null,"F1_22.exe"),
        Create("f12021","F1 2021",360,null,"F1_2021_dx12.exe"),
        Create("f12020","F1 2020",360,null,"F1_2020_dx12.exe","F1_2020.exe"),
        Create("dirt2","DiRT Rally 2.0",540,null,"dirtrally2.exe"),
        Create("dirtrally","DiRT Rally",540,null,"drt.exe"),
        Create("dirt4","DiRT 4",540,null,"dirt4.exe"),
        Create("dirt5","DIRT 5",540,null,"DIRT5.exe"),
        Create("eawrc","EA SPORTS WRC",540,null,"WRC.exe"),
        Create("wrc9","WRC 9",540,null,"WRC9.exe"),
        Create("wrc10","WRC 10",540,null,"WRC10.exe"),
        Create("wrcg","WRC Generations",540,null,"WRCG.exe"),
        Create("beamng","BeamNG.drive",900,"beam","BeamNG.drive.x64.exe"),
        Create("iracing","iRacing",900,null,"iRacingSim64DX11.exe"),
        Create("rfactor2","rFactor 2",900,null,"rFactor2.exe"),
        Create("ams2","Automobilista 2",900,null,"AMS2AVX.exe","AMS2.exe"),
        Create("raceroom","RaceRoom Racing Experience",900,null,"RRRE64.exe"),
        Create("carxdrift","CarX Drift Racing Online",900,null,"Drift Racing Online.exe"),
        Create("carxdrift2","CarX Drift Racing Online 2",900,null,"CarX Drift Racing Online 2.exe"),
        Create("carxstreet","CarX Street",900,null,"CarX Street.exe"),
        Create("gridlegends","GRID Legends",540,null,"GridLegends.exe"),
        Create("pcars2","Project CARS 2",900,null,"pCARS2.exe"),
        Create("lmu","Le Mans Ultimate",900,null,"Le Mans Ultimate.exe"),
        Create("nfsunbound","极品飞车 · Unbound (22)",540,null,"NeedForSpeedUnbound.exe"),
        Create("nfsheat","极品飞车 · Heat (21)",540,null,"NeedForSpeedHeat.exe"),
        Create("nfspayback","极品飞车 · Payback (20)",540,null,"NeedForSpeedPayback.exe"),
        Create("nfs2015","极品飞车 · Need for Speed (2015)",540,null,"NFS16.exe"),
        Create("nfsmw2012","极品飞车 · Most Wanted (2012)",540,null,"NFS13.exe"),
        Create("nfsrivals","极品飞车 · Rivals (18)",540,null,"NFS14.exe","NFS14_x86.exe"),
        Create("nfshotpursuitr","极品飞车 · Hot Pursuit Remastered",540,null,"NFS11Remastered.exe"),
        Create("nfshotpursuit","极品飞车 · Hot Pursuit (2010)",540,null,"NFS11.exe"),
        Create("nfsshift","极品飞车 · SHIFT",540,null,"Shift.exe"),
        Create("nfsshift2","极品飞车 · SHIFT 2",540,null,"SHIFT2U.exe")
    ];
    private static readonly Dictionary<string,Entry> byId = entries.ToDictionary(e=>e.Profile.Id,StringComparer.Ordinal);
    internal static IReadOnlyList<Entry> Entries => entries;
    internal static Entry Find(string id) => id!=null && byId.TryGetValue(id,out var entry)?entry:null;
    internal static bool IsExpanded(string id)=>Find(id)!=null;
    internal static bool IsBuiltIn(string id)=>id is "fh4" or "ets2" || IsExpanded(id);
    internal static bool ValidIdentity(GameProfile game) =>
        IsExpanded(game.Id) && Same(Find(game.Id).Profile.Process,game.Process) && Find(game.Id).Profile.Guide==game.Guide;
    internal static string[] ProcessNames(GameProfile game) =>
        game?.Process is not { Length:>0 } ? [] : ValidIdentity(game)?Find(game.Id).Processes:[game.Process];
    internal static bool Same(string a,string b)=>string.Equals(a,b,StringComparison.OrdinalIgnoreCase);
    internal static bool Matches(GameProfile game,string name)
    {
        if (string.IsNullOrEmpty(name) || game?.Process is not {Length:>0}) return false;
        var entry=Find(game.Id);
        if(entry==null)return Same(game.Process,name);
        // A malformed expanded preset never falls back to arbitrary user data.
        if(!ValidIdentity(game))return false;
        foreach(string process in entry.Processes)if(Same(process,name))return true;
        return false;
    }
    // Target selection is stricter than the complete alias set used for duplicate ownership.
    // Existing AC menu aliases remain readable; a newly selected target must be the race engine.
    internal static bool IsGameMenu(GameProfile game,string name)=>game?.Id=="ac" && Same(name,"AssettoCorsa.exe");
    internal static bool EditionMatches(GameProfile game,string name,GamePlatform platform)
    {
        if(!Matches(game,name))return false;
        if(game.Id!="fm2023")return true;
        // The Store executable is community-confirmed only for the Xbox App PC edition.
        // Existing Steam/Unknown presets must not acquire a new output permission.
        return platform==GamePlatform.Xbox?Same(name,"forza_gaming.desktop.x64_release_final.exe"):
            Same(name,"forza_steamworks_release_final.exe");
    }
    internal static bool TargetMatches(GameProfile game,string name,GamePlatform platform)=>
        EditionMatches(game,name,platform)&&!IsGameMenu(game,name);
    internal static bool Conflicts(GameProfile a,GameProfile b) =>
        ProcessNames(a).Any(name=>Matches(b,name));
    internal static string Names(GameProfile game)=>string.Join(" / ",ProcessNames(game));
    internal static string Status(GameProfile game)=>game.Id switch
    {
        "fh4"=>"内置 · Steam 版曾实测",
        "ets2"=>"内置 · 待实测",
        _=>IsExpanded(game.Id)?"内置识别 · 未实测":"自定义 · 由你验证"
    };
    // Native telemetry availability is not a Pad2Wheel integration or
    // evidence that a game accepts our virtual wheel. Keep these independent.
    internal enum DashboardRoute { Integrated, NativeUdp, NativeMemory, NativeUdpCommunity, NativeMemoryCommunity, Plugin, ExternalOnly, Investigate }
    internal static DashboardRoute TelemetryRoute(string id) => id switch
    {
        "fh4" => DashboardRoute.Integrated,
        "fh5" or "fh6" or "fm2023" or "beamng" or "f125" or "f124" or "f123" or "f122" or "f12021" or "f12020" or "eawrc" or "wrcg" => DashboardRoute.NativeUdp,
        "ac" or "acc" or "acevo" or "iracing" or "raceroom" or "ams2" or "lmu" => DashboardRoute.NativeMemory,
        "pcars2" => DashboardRoute.NativeMemoryCommunity,
        "dirtrally" or "dirt2" or "dirt4" or "gridlegends" => DashboardRoute.NativeUdpCommunity,
        "ets2" or "ats" or "rfactor2" => DashboardRoute.Plugin,
        "nfsshift" or "nfsshift2" => DashboardRoute.ExternalOnly,
        _ => DashboardRoute.Investigate
    };
    internal static string DashboardLabel(GameProfile game) => TelemetryRoute(game?.Id) switch
    {
        DashboardRoute.Integrated => "已接入",
        DashboardRoute.NativeUdp or DashboardRoute.NativeMemory or DashboardRoute.NativeUdpCommunity or DashboardRoute.NativeMemoryCommunity => "有接口 · 未接入",
        DashboardRoute.Plugin => "需插件 · 未接入",
        DashboardRoute.ExternalOnly => "第三方案例 · 未接入",
        _ => "待调查 · 未接入"
    };
    internal static string DashboardExplanation(GameProfile game) => TelemetryRoute(game?.Id) switch
    {
        DashboardRoute.Integrated => "目前仅地平线 4 已接入实时速度、挡位和转速。此项与手机转向、油门、刹车的控制功能分开。",
        DashboardRoute.NativeUdp => "该游戏有原生 UDP 数据接口，但本软件尚未接入。",
        DashboardRoute.NativeMemory => "该游戏有原生共享内存数据接口，但本软件尚未接入；具体游戏版本仍需验证。",
        DashboardRoute.NativeUdpCommunity => "已有可复核的第三方原生 UDP 数据接口资料，本软件尚未接入。",
        DashboardRoute.NativeMemoryCommunity => "已有可复核的第三方共享内存资料，本软件尚未接入。",
        DashboardRoute.Plugin => "可研究通过游戏 SDK 或插件读取数据，本软件尚未接入。",
        DashboardRoute.ExternalOnly => "已有第三方仪表案例，公开原生接口尚未确认，本软件尚未接入。",
        _ => game?.Id == "nfsrivals" ? "原版游戏未提供原生方向盘支持，其他控制方式及仪表数据尚需研究。" :
            "尚未确认可用的通用数据接口，不代表永远无法适配。"
    };
    internal static string PlatformName(GamePlatform platform) => platform switch
    {
        GamePlatform.Steam => "Steam", GamePlatform.Xbox => "Xbox App / 微软商店",
        GamePlatform.Epic => "Epic Games", GamePlatform.Other => "其他 / 独立版", _ => "未确认平台"
    };
    private static readonly Dictionary<string,string> SearchAliases = new(StringComparer.Ordinal)
    {
        ["fh4"]="Forza Horizon 4 FH4 极限竞速 地平线4 dpx4",
        ["fh5"]="Forza Horizon 5 FH5 极限竞速 dpx5",
        ["fh6"]="Forza Horizon 6 FH6 极限竞速 dpx6",
        ["fm2023"]="Forza Motorsport 8 FM8 FM2023 废渣8 fjjs",
        ["ets2"]="Euro Truck Simulator 2 ETS2 欧卡2 ozkcmn",
        ["ats"]="American Truck Simulator 美卡 mgkcmn",
        ["ac"]="AC Assetto Corsa slks",
        ["acc"]="ACC Assetto Corsa Competizione slksjjb",
        ["acevo"]="ACE ACEVO Assetto Corsa EVO slksevo",
        ["beamng"]="BeamNG BNG 车祸模拟器",
        ["ams2"]="AMS2 Automobilista 2",
        ["pcars2"]="PCARS2 Project CARS 2 赛车计划2",
        ["eawrc"]="EAWRC 世界拉力锦标赛",
        ["dirtrally"]="DiRT Rally 尘埃拉力赛",
        ["dirt2"]="DiRT Rally 2.0 尘埃拉力赛2",
        ["dirt4"]="DiRT 4 尘埃4", ["dirt5"]="DiRT 5 尘埃5",
        ["lmu"]="Le Mans Ultimate 勒芒终极赛 lmzjs",
        ["gridlegends"]="GRID Legends 超级房车赛传奇 cjfcs cq",
        ["wrc9"]="世界拉力锦标赛9 WRC9", ["wrc10"]="世界拉力锦标赛10 WRC10",
        ["wrcg"]="世界拉力锦标赛世代 WRC Generations",
        ["nfsunbound"]="极品飞车22 不羁 NFS22 jpfc22 bj",
        ["nfsheat"]="极品飞车21 热度 NFS21 jpfc21 rd",
        ["nfspayback"]="极品飞车20 复仇 NFS20 jpfc20 fc",
        ["nfs2015"]="极品飞车19 NFS19 jpfc19",
        ["nfsmw2012"]="极品飞车17 最高通缉 NFS17 jpfc17",
        ["nfsrivals"]="极品飞车18 宿敌 NFS18 jpfc18",
        ["nfshotpursuitr"]="极品飞车14 热力追踪 重制版 NFS14 jpfc14",
        ["nfshotpursuit"]="极品飞车14 热力追踪 NFS14 jpfc14",
        ["nfsshift"]="极品飞车13 变速 NFS13 jpfc13",
        ["nfsshift2"]="极品飞车15 变速2 NFS15 jpfc15"
    };
    internal static bool Search(GameProfile game,string query)
    {
        if(string.IsNullOrWhiteSpace(query))return true;
        string[] haystack=[game.Id,game.Name,..ProcessNames(game), SearchAliases.GetValueOrDefault(game.Id,"")];
        string[] terms=query.Trim().Split(' ',StringSplitOptions.RemoveEmptyEntries);
        return terms.All(q=>haystack.Any(h=>h.Contains(q,StringComparison.OrdinalIgnoreCase))) ||
            haystack.Any(h=>h.Replace(" ","").Contains(query.Replace(" ",""),StringComparison.OrdinalIgnoreCase)) ||
            haystack.Any(h=>string.Concat(h.Split(' ',StringSplitOptions.RemoveEmptyEntries)
                .Where(word=>char.IsAsciiLetterOrDigit(word[0])).Select(word=>word[0])).Equals(query,StringComparison.OrdinalIgnoreCase)) ||
            query.Length>=5 && query.All(char.IsAsciiLetter) && haystack.SelectMany(h=>h.Split(' ',StringSplitOptions.RemoveEmptyEntries))
                .Any(word=>word.Length>=5 && word.All(char.IsAsciiLetter) && OneEdit(word,query));
    }
    private static bool OneEdit(string word,string query)
    {
        if(Math.Abs(word.Length-query.Length)>1)return false;
        if(word.Length<query.Length)(word,query)=(query,word);
        word=word.ToUpperInvariant();query=query.ToUpperInvariant();
        int differing=0;
        for(int x=0,y=0;x<word.Length&&y<query.Length;x++)
        {
            if(word[x]==query[y]){y++;continue;}
            if(++differing>1)return false;
            if(word.Length==query.Length)y++;
        }
        return true;
    }
}

internal sealed record Preferences(bool Light = false, bool Freeze = true, bool AutoSwitch = true,
    string Hotkey = "C", string Selected = "fh4", bool GripFeedback = true, string Livery = PitPalette.Red, string Effect = EffectLook.Classic,
    bool SkipGameWelcome = false, string LastViewedGame = null, string Motion = MotionLook.Full);

internal sealed class Profiles
{
    internal static readonly GameProfile Forza = new("fh4", "地平线 4", "forzahorizon4.exe", true, 900, 1.5, "linear", false, 0, false);
    internal static readonly GameProfile Truck = new("ets2", "欧洲卡车模拟 2", "eurotrucks2.exe", true, 900, 1.5, "linear", false, 0, false);
    private static readonly JsonSerializerOptions Format = new() { WriteIndented = true };
    private const int Schema = 1;
    private readonly string root;
    private readonly List<GameProfile> games = [];
    private readonly HashSet<string> savedGameIds = new(StringComparer.Ordinal);
    internal bool HasSavedGame(string id) => savedGameIds.Contains(id);
    internal GameProfile RememberedGame => games.FirstOrDefault(g=>g.Id==Settings.LastViewedGame&&HasSavedGame(g.Id));
    internal void RememberGameView(string id)
    {
        if(!HasSavedGame(id)||Settings.LastViewedGame==id||!games.Any(g=>g.Id==id))return;
        Save(Settings with {LastViewedGame=id});
    }
    internal string Root => root;
    internal IReadOnlyList<GameProfile> Games => games;
    internal Preferences Settings { get; private set; }
    internal DeviceMap Devices { get; private set; } = DeviceMap.Default;
    internal bool InvalidDevices { get; private set; }
    private string deviceWriteBaseline;
    private static string DeviceJson(DeviceMap value) => JsonSerializer.Serialize(value, Format);
    internal static bool SameDevices(DeviceMap first, DeviceMap second) =>
        ReferenceEquals(first, second) || first != null && second != null && DeviceJson(first) == DeviceJson(second);

    private (DeviceMap Saved, string Token, bool Invalid, bool Present) DeviceSnapshot()
    {
        string text = null;
        try
        {
            if (Directory.Exists(root)) RequireSafeDirectory();
            text = Read(Path.Combine(root, "devices.json"));
            var saved = JsonSerializer.Deserialize<DeviceMap>(text);
            if (saved is not { Valid: true } || saved.ContainsKp40Trial) throw new JsonException();
            return (saved, "valid:" + DeviceJson(saved), false, true);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        { return (DeviceMap.Default, "valid:" + DeviceJson(DeviceMap.Default), false, false); }
        catch (JsonException) when (text != null)
        { return (DeviceMap.Empty, "invalid:" + text, true, true); }
    }

    internal bool HasExplicitIsolationMap(DeviceMap expected)
    {
        try
        {
            var snapshot = DeviceSnapshot();
            return snapshot.Present && !snapshot.Invalid && expected is { Valid: true } &&
                SameDevices(expected, snapshot.Saved);
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException or System.Security.SecurityException)
        { return false; }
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
        if (value is not { Valid: true } || value.ContainsKp40Trial) throw new InvalidOperationException("设备或通道分配无效；实验方案仅本次使用，不写入已保存分配。");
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

    private bool HasLegacyConfiguration()
    {
        // Only valid previously persisted app state preserves legacy implicit
        // defaults. Corrupt/unrelated files never authorize all game outputs.
        bool Known(Func<bool> read)
        {
            try { return read(); }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException or System.Security.SecurityException) { return false; }
        }
        if(Known(()=>File.Exists(Path.Combine(root,GuideMarker)) && Read(Path.Combine(root,GuideMarker)).Trim()=="1"))
            return true;
        if(Known(()=>File.Exists(Path.Combine(root,"settings.json")) &&
            JsonSerializer.Deserialize<StoredSettings>(Read(Path.Combine(root,"settings.json"))) is {Preferences:{ } prefs} settings && settings.Schema==Schema && ValidKey(prefs.Hotkey)))
            return true;
        if(Known(()=>File.Exists(Path.Combine(root,"devices.json")) && !DeviceSnapshot().Invalid))
            return true;
        if(Known(()=>ReadInputAttempt()!=null))return true;
        if(Known(()=>Directory.EnumerateFiles(root,"game-*.json").Any(path=>Known(()=>
            JsonSerializer.Deserialize<StoredProfile>(Read(path)) is {Profile:{ } profile} entry && entry.Schema==Schema && Valid(profile) && path==GamePath(profile.Id)))))
            return true;
        return Known(()=>Directory.EnumerateFiles(root,"removed-*.json").Any(path=>Known(()=>
            JsonSerializer.Deserialize<StoredProfile>(Read(path)) is {Profile:{ } profile} entry && entry.Schema==Schema && Valid(profile) && IsCustom(profile.Id) &&
            Path.GetFileName(path).StartsWith("removed-"+profile.Id+"-",StringComparison.Ordinal))));
    }

    internal Profiles(string root)
    {
        this.root = root;
        const string defaultsMarker = "game-defaults-v2";
        string marker = Path.Combine(root, defaultsMarker);
        bool optIn = true;
        try
        {
            if(Directory.Exists(root))
            {
                RequireSafeDirectory();
                // Normal startup writes g7pro-trace.txt before constructing Profiles.
                // Trace files (and unrelated files) are NOT evidence of legacy consent.
                optIn = File.Exists(marker) || !HasLegacyConfiguration();
            }
            if(optIn && !File.Exists(marker)) Write(marker,"1");
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        { optIn=true; }
        games.AddRange([Forza with{Allowed=!optIn}, Truck with{Allowed=!optIn}]);
        if (Directory.Exists(root))
        {
            // Old persisted custom entries take priority over new built-in defaults,
            // including disabled ones; never broaden their chosen path or aliases.
            foreach (string path in Directory.EnumerateFiles(root, "game-*.json")
                .OrderBy(path=>GameCatalog.IsExpanded(Path.GetFileNameWithoutExtension(path)[5..])?1:0)
                .ThenBy(path=>path,StringComparer.Ordinal))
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
        // Do not resurrect a custom game the user deliberately removed in a
        // previous version. Its archived record supplies the former process.
        // A deliberately saved current profile takes precedence over history.
        var removed=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if(Directory.Exists(root))
        {
            try
            {
                RequireSafeDirectory();
                foreach(string path in Directory.EnumerateFiles(root,"removed-*.json"))
                {
                    try
                    {
                        var entry=JsonSerializer.Deserialize<StoredProfile>(Read(path));
                        if(entry?.Schema==Schema && Valid(entry.Profile) && IsCustom(entry.Profile.Id) &&
                           Path.GetFileName(path).StartsWith("removed-"+entry.Profile.Id+"-",StringComparison.Ordinal) &&
                           entry.Profile.Process.Length>0) removed.Add(entry.Profile.Process);
                    }
                    catch(Exception error) when(error is IOException or JsonException or UnauthorizedAccessException) { }
                }
            }
            catch(Exception error) when(error is IOException or UnauthorizedAccessException)
            {
                // Cannot verify prior deletions: fail closed for newly introduced defaults.
                foreach(var entry in GameCatalog.Entries)foreach(var name in entry.Processes)removed.Add(name);
            }
        }
        foreach(var entry in GameCatalog.Entries)
        {
            var profile=entry.Profile;
            // An invalid/conflicting existing record must not be replaced by
            // an automatically enabled default on this upgrade.
            if(File.Exists(GamePath(profile.Id)) || games.Any(g=>g.Id==profile.Id || SameProcess(g,profile)) ||
               entry.Processes.Any(removed.Contains))continue;
            games.Add(profile with{Allowed=false});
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
                    Settings = prefs with { Livery = PitPalette.Normalize(prefs.Livery), Effect = EffectLook.Key(prefs.Effect), Motion = MotionLook.Key(prefs.Motion) };
                else Skipped++;
            }
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException) { Skipped++; }
        if (games.All(game => game.Id != Settings.Selected)) Settings = Settings with { Selected = Forza.Id };
        if(RememberedGame==null&&Settings.LastViewedGame!=null)Settings=Settings with{LastViewedGame=null};
    }

    private string ConfigReceiptPath => Path.Combine(root,"last-support-config-result.json");
    internal ConfigReceipt ReadConfigReceipt()
    {
        try
        {
            if(!File.Exists(ConfigReceiptPath))return null;
            RequireSafeDirectory();
            var r=JsonSerializer.Deserialize<ConfigReceipt>(Read(ConfigReceiptPath));
            return InputReport.ValidConfig(r)?r:null;
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException or System.Security.SecurityException)
        {return null;}
    }
    internal void WriteConfigReceipt(ConfigReceipt r)
    {
        if(!InputReport.ValidConfig(r))return;
        try {Write(ConfigReceiptPath,JsonSerializer.Serialize(r));}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        { /* Diagnostic history cannot change the result of a game configuration operation. */ }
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
        GameCatalog.Conflicts(a,b);

    internal static bool IsCustom(string id) => Guid.TryParseExact(id, "N", out _);

    internal static bool ValidKey(string key) => key?.Length == 1 && key[0] is >= 'A' and <= 'Z';

    private static bool Valid(GameProfile game) =>
        game is not null && Enum.IsDefined(game.Platform) && (GameCatalog.IsBuiltIn(game.Id) || IsCustom(game.Id)) &&
        (!GameCatalog.IsExpanded(game.Id) || GameCatalog.ValidIdentity(game)) &&
        (game.Guide == null || GameCatalog.IsExpanded(game.Id) && GameCatalog.ValidIdentity(game) ||
         IsCustom(game.Id) && (game.Guide is "fh5" or "beam") && (!game.Allowed || game.Executable != null)) &&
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
        // A binding checklist confirms a specific game edition and executable, not every
        // installment of this entry. Changing that identity invalidates only the checkmarks.
        var previous=games.FirstOrDefault(g=>g.Id==profile.Id);
        if(previous!=null && (previous.Platform!=profile.Platform ||
           !GameCatalog.Same(previous.Executable,profile.Executable) ||
           !GameCatalog.Same(previous.Process,profile.Process) || previous.Guide!=profile.Guide))
            profile=profile with{Done=0,CheckedActions=null,SteamInputOff=false};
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
        savedGameIds.Remove(game.Id);
        if (Settings.Selected == game.Id) Settings = Settings with { Selected = Forza.Id };
        if(Settings.LastViewedGame==game.Id) Settings=Settings with{LastViewedGame=null};
    }

    internal void Save(Preferences settings)
    {
        settings = settings with { Livery = PitPalette.Normalize(settings.Livery), Effect = EffectLook.Key(settings.Effect), Motion = MotionLook.Key(settings.Motion) };
        if (!ValidKey(settings.Hotkey)) throw new InvalidOperationException("回中快捷键请填写 A 至 Z 中的一个字母。");
        Write(Path.Combine(root, "settings.json"), JsonSerializer.Serialize(new StoredSettings(Schema, settings), Format));
        Settings = settings;
    }

    private void Upsert(GameProfile game)
    {
        savedGameIds.Add(game.Id);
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
    internal static bool TargetChanged(string activeId,string activeProcess,string nextId,string nextProcess) =>
        !string.Equals(activeId,nextId,StringComparison.Ordinal) ||
        !string.IsNullOrEmpty(nextId) && !GameCatalog.Same(activeProcess,nextProcess);
    internal bool WantsGrip(GameProfile game) => game is { Allowed: true } && (game.GripFeedback ?? GripFeedback);
    internal GameProfile Match(string name, Func<string> executable = null)
    {
        if (string.IsNullOrEmpty(name) || GameExecutable.IsManagedLaunch(name)) return null;
        // Unique exact filename ownership even if a malformed caller supplies
        // duplicate profiles. Never fall through from a disabled owner to another.
        GameProfile match=null;
        foreach(var game in Games)
        {
            if(!GameCatalog.Matches(game,name))continue;
            if(match!=null)return null;
            match=game;
        }
        if(match is not {Allowed:true} || !Auto && match.Id!=Selected || !GameCatalog.EditionMatches(match,name,match.Platform))return null;
        if(GameExecutable.NeedsExplicitPath(name) &&
            (!Profiles.IsCustom(match.Id) || string.IsNullOrEmpty(match.Executable) || !Path.IsPathFullyQualified(match.Executable)))return null;
        // Keep established FH4/ETS2 semantics; custom and expanded presets with
        // an explicitly selected path continue to require that exact foreground file.
        return match.Executable is null || match.Platform==GamePlatform.Unknown && (match.Id is "fh4" or "ets2") ||
            GameCatalog.Same(Path.GetFileName(match.Executable),name) && GameCatalog.Same(match.Executable,executable?.Invoke()) ? match:null;
    }
}
