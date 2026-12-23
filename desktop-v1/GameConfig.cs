using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.Win32;

namespace G7Pro;

internal static partial class GameConfig
{
    private const string ForzaFile = "InputTranslationManager_Profiles.Profiles";
    private const string StoreProfilesFile = "Profiles";
    private static readonly string[] StoreProfileFolder = ["Packages", "Microsoft.SunriseBaseGame_8wekyb3d8bbwe",
        "TempState", "scratch", "User_PCLocalStorageDirectory", "ConnectedStorage", "InputTranslationManager"];
    private const string TruckFile = "controls.sii";
    private const string BackupSuffix = ".g7pro.bak";
    private const int MaxBytes = 8 * 1024 * 1024;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly Regex WheelBlock = new(
        """<RawGameControllerInputMappingProfile\b(?=[^>]*\bUserFacingName="IDS_CustomWheelProfile_1")[^>]*>[\s\S]*?</RawGameControllerInputMappingProfile>""",
        RegexOptions.CultureInvariant);
    private static readonly Regex SiiLine = new(
        """(?m)^(?<prefix>[ \t]*config_lines\[[0-9]+\]:[ \t]*")(?<key>(?:device|constant|input|mix) \w+) (?<value>[^"\r\n]*)"(?<suffix>[ \t]*)(?=\r?$)""");
    internal static string FileName(GameProfile game) => game.Id switch
    {
        "fh4" => ForzaFile,
        "ets2" => TruckFile,
        _ => throw new InvalidOperationException("这款游戏还没有可导入的配置。")
    };

    internal static string Asset(string name)
    {
        using var resource = Assembly.GetExecutingAssembly().GetManifestResourceStream("G7Pro." + name)
            ?? throw new InvalidOperationException("软件缺少配置模板，请核对补丁文件。");
        using var reader = new StreamReader(resource, Utf8);
        return reader.ReadToEnd();
    }

    internal enum Fh4Platform { Steam, Xbox }
    internal sealed record Fh4Target(string Path, Fh4Platform Platform);
    internal sealed record Fh4Discovery(Fh4Target[] Targets, string XboxFolder, bool SelectorPresent, bool WgsPresent);
    internal static string Fh4PlatformName(Fh4Platform platform) => platform == Fh4Platform.Steam ? "Steam" : "Xbox App / 微软商店";

    internal static string[] Discover(GameProfile game)
    {
        if (game.Id == "fh4") return DiscoverFh4().Targets.Select(t => t.Path).ToArray();
        string file = FileName(game);
        var documents = new[] { Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Documents") };
        return documents.Where(dir => !string.IsNullOrEmpty(dir))
            .SelectMany(dir => new[] { "profiles", "steam_profiles" }
                .Select(type => Path.Combine(dir, "Euro Truck Simulator 2", type))).SelectMany(Directories)
            .Select(dir => Path.Combine(dir, file)).Where(File.Exists)
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(File.GetLastWriteTime).ToArray();
    }

    internal static Fh4Discovery DiscoverFh4() => DiscoverFh4(SteamRoots(),
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

    // Paths are discovered independently; Steam registry availability must never
    // prevent the Store directory and selector from being reported.
    internal static Fh4Discovery DiscoverFh4(IEnumerable<string> steamRoots, string localData)
    {
        var steam = steamRoots.Where(Path.IsPathFullyQualified).Select(root => Path.Combine(root, "userdata"))
            .SelectMany(Directories).Select(dir => Path.Combine(dir, "1293830", "remote"))
            .SelectMany(dir => Directories(dir).Where(path => Path.GetFileName(path).All(char.IsAsciiDigit)).Prepend(dir))
            .Select(dir => Path.Combine(dir, ForzaFile)).Where(File.Exists)
            .Select(path => new Fh4Target(path, Fh4Platform.Steam));
        var xbox = DiscoverStoreProfiles(localData).Select(path => new Fh4Target(path, Fh4Platform.Xbox));
        var targets = steam.Concat(xbox).DistinctBy(t => t.Path, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(t => File.GetLastWriteTime(t.Path)).ToArray();
        string folder = !string.IsNullOrWhiteSpace(localData) && Path.IsPathFullyQualified(localData)
            ? Path.Combine([localData, .. StoreProfileFolder]) : "";
        bool selector = false, wgs = false;
        if (folder.Length != 0)
        {
            try
            {
                SafePath(folder);
                selector = File.Exists(Path.Combine(folder, "LastUsedProfile"));
                // Presence only. Never open, enumerate or modify WGS.
                wgs = Directory.Exists(Path.Combine(localData,"Packages",StoreProfileFolder[1],"SystemAppData","wgs"));
            }
            catch (Exception err) when (err is IOException or UnauthorizedAccessException or InvalidOperationException) { }
        }
        return new(targets, folder, selector, wgs);
    }

    internal static Fh4Platform? KnownFh4Platform(string path)
    {
        if (IsStoreProfile(path)) return Fh4Platform.Xbox;
        string[] parts = Path.GetFullPath(path).Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries);
        for (int i=0;i+4<parts.Length;i++)
        {
            if (!parts[i].Equals("userdata",StringComparison.OrdinalIgnoreCase) ||
                !parts[i+1].All(char.IsAsciiDigit) || parts[i+2] != "1293830" ||
                !parts[i+3].Equals("remote",StringComparison.OrdinalIgnoreCase)) continue;
            if (i+4 == parts.Length-1 || i+5 == parts.Length-1 && parts[i+4].All(char.IsAsciiDigit))
                return Fh4Platform.Steam;
        }
        return null;
    }

    internal static string TargetStatus(GameProfile game,string path)
    {
        try
        {
            if (!IsConfigurationFile(game,path)) throw new InvalidOperationException("不是已知的输入配置文件。");
            SafePath(Path.GetDirectoryName(Path.GetFullPath(path)));
            var bytes = ReadFile(path);
            if (game.Id == "fh4")
            {
                var span = bytes.AsSpan();
                if (span.StartsWith(Encoding.UTF8.Preamble)) span = span[Encoding.UTF8.Preamble.Length..];
                var slot = Slot(Utf8.GetString(span));
                var template = XElement.Parse(Asset("ForzaWheel.xml"));
                if ((string)slot.Attribute("PrimaryDeviceVidPid") != (string)template.Attribute("PrimaryDeviceVidPid"))
                    throw new InvalidOperationException("未选择 vJoy 自定义方向盘 1。");
            }
            return null;
        }
        catch (Exception e) when (e is IOException or System.Xml.XmlException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        { return e is System.Xml.XmlException or DecoderFallbackException ? "不是兼容 XML，无法写入。" : e is InvalidOperationException ? e.Message : "无法读取或格式不受支持。"; }
    }

    // Only the documented Store FH4 controller-profile folder; never enumerate WGS or saves.
    internal static string[] DiscoverStoreProfiles(string localData)
    {
        if (string.IsNullOrWhiteSpace(localData) || !Path.IsPathFullyQualified(localData)) return [];
        string dir = Path.Combine([localData, .. StoreProfileFolder]);
        try
        {
            SafePath(dir);
            return new[] { ForzaFile, StoreProfilesFile }.Select(name => Path.Combine(dir, name))
                .Where(path => File.Exists(path) && !File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)).ToArray();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        { return []; }
    }

    // The alternate name Profiles is eligible only in the documented FH4 Store directory.
    // LastUsedProfile is a separate selection file and must not be treated as wheel XML.
    internal static bool IsStoreProfile(string path)
    {
        string parent = Path.GetDirectoryName(Path.GetFullPath(path)) ?? "";
        string[] parts = parent.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= StoreProfileFolder.Length &&
            parts.TakeLast(StoreProfileFolder.Length).SequenceEqual(StoreProfileFolder, StringComparer.OrdinalIgnoreCase);
    }

    internal static bool IsConfigurationFile(GameProfile game, string path)
    {
        string name = Path.GetFileName(path);
        if (game.Id != "fh4") return name.Equals(FileName(game), StringComparison.OrdinalIgnoreCase);
        string[] parts = Path.GetFullPath(path).Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries);
        if (parts.Any(part => part.Equals("wgs", StringComparison.OrdinalIgnoreCase))) return false;
        return name.Equals(ForzaFile, StringComparison.OrdinalIgnoreCase) ||
            (name.Equals(StoreProfilesFile, StringComparison.OrdinalIgnoreCase) && IsStoreProfile(path));
    }

    internal static string FilePickerFilter(GameProfile game) => game.Id == "fh4"
        ? $"FH4 方向盘配置|{ForzaFile};{StoreProfilesFile}" : $"游戏配置|{FileName(game)}";

    internal static IEnumerable<string> SteamRoots()
    {
        static string Read(string key,string value)
        {
            try { return Registry.GetValue(key,value,null) as string; }
            catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or IOException or PlatformNotSupportedException) { return null; }
        }
        var roots = new[] { Read(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath"),
            Read(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam") };
        return roots.Where(path => !string.IsNullOrEmpty(path) && Path.IsPathFullyQualified(path))
            .Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase);
    }

    private static IEnumerable<string> Directories(string root)
    {
        try { return Directory.Exists(root) ? Directory.GetDirectories(root) : []; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return []; }
    }

    internal static bool Running(string executable)
    {
        var found = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(executable));
        foreach (var process in found) process.Dispose();
        return found.Length != 0;
    }

    internal static bool HasBackup(string path) => File.Exists(path + BackupSuffix);

    private static byte[] ReadFile(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists) throw new InvalidOperationException("找不到配置文件或它的原始备份。");
        if (info.Length is <= 0 or > MaxBytes || info.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidOperationException("配置文件大小异常，或文件是链接。");
        using var file = info.Open(FileMode.Open, FileAccess.Read, FileShare.Read);
        if (file.Length is <= 0 or > MaxBytes) throw new InvalidOperationException("配置文件大小异常。");
        byte[] bytes = new byte[file.Length];
        file.ReadExactly(bytes);
        return bytes;
    }

    private static void KeepBackup(string backup, byte[] original)
    {
        string pending = backup + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            WriteNew(pending, original);
            File.Move(pending, backup);
        }
        finally { if (File.Exists(pending)) File.Delete(pending); }
    }

    private static void WriteNew(string path, byte[] bytes)
    {
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        file.Write(bytes);
        file.Flush(true);
    }

    internal static byte[] Rewrite(GameProfile game, byte[] original, int axes)
    {
        _ = FileName(game);
        if (axes is <1 or >7) throw new InvalidOperationException("请勾选要修改的方向盘轴。");
        var bom = Encoding.UTF8.Preamble;
        bool hasBom = original.AsSpan().StartsWith(bom);
        string source = Utf8.GetString(original.AsSpan(hasBom ? bom.Length : 0));
        string result = game.Id == "fh4" ? PatchForza(source,axes) : PatchTruck(source,axes);
        byte[] encoded = Utf8.GetBytes(result);
        return hasBom ? [.. bom, .. encoded] : encoded;
    }

    private static string PatchTruck(string source, int axes)
    {
        ValidateTruck(source);
        var rows = SiiLine.Matches(source).ToLookup(m => m.Groups["key"].Value);
        var template = SiiLine.Matches(Asset("TruckBindings.sii")).ToDictionary(m => m.Groups["key"].Value, m => m.Groups["value"].Value);
        string[] keys = ["input j_steer","input j_throttle","input j_brake"];
        var wanted = keys.Where((key,i) => (axes & (1 << i)) != 0).ToDictionary(key=>key,key=>template[key]);
        if (wanted.Keys.Any(key => rows[key].Count() != 1))
            throw new InvalidOperationException("这份 controls.sii 缺少所选轴，或存在重复轴。");

        return SiiLine.Replace(source, match =>
        {
            string key = match.Groups["key"].Value;
            if (!wanted.TryGetValue(key, out string value)) return match.Value;
            string previous = match.Groups["value"].Value;
            if (previous.Length != 0 && previous != "``" && !Regex.IsMatch(previous, @"^\x60joy\.[a-zA-Z0-9_]+\x60$"))
                throw new InvalidOperationException("所选轴已绑定其他设备或无法识别，请在游戏里核对。");
            return match.Groups["prefix"].Value + key + " " + value + "\"" + match.Groups["suffix"].Value;
        });
    }
}
