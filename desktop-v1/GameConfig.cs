using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.Win32;

namespace G7Pro;

internal static class GameConfig
{
    private const string ForzaFile = "InputTranslationManager_Profiles.Profiles";
    private const string TruckFile = "controls.sii";
    private const string BackupSuffix = ".g7pro.bak";
    private const int MaxBytes = 8 * 1024 * 1024;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly Regex WheelBlock = new(
        """<RawGameControllerInputMappingProfile\b(?=[^>]*\bUserFacingName="IDS_CustomWheelProfile_1")[^>]*>[\s\S]*?</RawGameControllerInputMappingProfile>""",
        RegexOptions.CultureInvariant);
    private static readonly Regex SlotId = new("""(?<=\sId=")[^"]+(?=")""", RegexOptions.CultureInvariant);
    private static readonly Regex SiiLine = new(
        """(?m)^(?<prefix>[ \t]*config_lines\[[0-9]+\]:[ \t]*")(?<key>(?:device|constant|input|mix) \w+) (?<value>[^"\r\n]*)"(?<suffix>[ \t]*)(?=\r?$)""");
    private static readonly Regex JoyTerm = new(@"\bjoy\.[a-zA-Z0-9_]+\b");
    private static readonly Regex PhysicalTerm = new(@"\b(?!joy\.)[a-zA-Z][a-zA-Z0-9_]*\.[a-zA-Z0-9_]+\b");
    private static readonly string[] TruckKeys = """
        input:j_steer input:j_throttle input:j_brake constant:c_steer_func constant:c_steer_dz
        constant:c_throt_dz constant:c_brake_dz constant:c_jzthrottle constant:c_jzbrake
        constant:c_jithrottle constant:c_jibrake constant:c_rsteersens constant:c_ff_enabled
        mix:activate mix:camreset mix:cruiectrl mix:light mix:hblight mix:advzoomout mix:cstm_mod_1
        mix:photo_mode mix:menu mix:advmouse mix:navmap mix:flasher4way mix:horn mix:camzoom
        mix:gear0 mix:camcycle mix:cam1 mix:wipers mix:parkingbrake mix:lblinker mix:attach
        mix:rblinker mix:engine mix:gear1 mix:gear2 mix:gear3 mix:gear4 mix:gear5 mix:gear6 mix:gear7
        """.Split((char[])null, StringSplitOptions.RemoveEmptyEntries).Select(k => k.Replace(':', ' ')).ToArray();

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

    internal static string[] Discover(GameProfile game)
    {
        string file = FileName(game);
        IEnumerable<string> candidates;
        if (game.Id == "fh4")
        {
            var roots = SteamRoots().Select(root => Path.Combine(root, "userdata"));
            var remote = roots.SelectMany(Directories).Select(dir => Path.Combine(dir, "1293830", "remote"));
            candidates = remote.SelectMany(dir => Directories(dir)
                .Where(path => Path.GetFileName(path).All(char.IsAsciiDigit)).Prepend(dir));
        }
        else
        {
            var documents = new[] { Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Documents") };
            candidates = documents.Where(dir => !string.IsNullOrEmpty(dir))
                .SelectMany(dir => new[] { "profiles", "steam_profiles" }
                    .Select(type => Path.Combine(dir, "Euro Truck Simulator 2", type))).SelectMany(Directories);
        }

        return candidates.Select(dir => Path.Combine(dir, file)).Where(File.Exists)
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(File.GetLastWriteTime).ToArray();
    }

    internal static IEnumerable<string> SteamRoots()
    {
        var roots = new[] { Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string,
            Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath", null) as string,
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

    internal static bool Change(GameProfile game, string path, bool restore, Func<string, bool> running = null)
    {
        if (!string.Equals(Path.GetFileName(path), FileName(game), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("请选择 " + FileName(game) + "。");
        running ??= Running;
        void RequireClosed()
        {
            if (running(game.Process)) throw new InvalidOperationException("请完全退出游戏，再导入或还原配置。");
        }

        RequireClosed();
        path = Path.GetFullPath(path);
        using var mutex = new Mutex(false, @"Local\OpenBot.G7Pro.GameConfiguration");
        if (!MainWindow.TryTake(mutex)) throw new InvalidOperationException("另一项游戏配置操作正在进行。");
        try
        {
            byte[] before = ReadFile(path);
            string backup = path + BackupSuffix;
            byte[] after = restore ? ReadFile(backup) : Rewrite(game, before);
            if (restore) _ = Rewrite(game, after);
            if (before.AsSpan().SequenceEqual(after)) return false;

            string pending = Path.Combine(Path.GetDirectoryName(path), ".g7pro-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                WriteNew(pending, after);
                RequireClosed();
                if (!before.AsSpan().SequenceEqual(ReadFile(path)))
                    throw new InvalidOperationException("文件刚刚被其他程序更新，请关闭游戏后重试。");
                if (!restore)
                {
                    if (!File.Exists(backup)) KeepBackup(backup, before);
                    else _ = Rewrite(game, ReadFile(backup));
                }
                RequireClosed();
                File.Replace(pending, path, null);
            }
            finally
            {
                if (File.Exists(pending)) File.Delete(pending);
            }
            return true;
        }
        finally { mutex.ReleaseMutex(); }
    }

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

    internal static byte[] Rewrite(GameProfile game, byte[] original)
    {
        var bom = Encoding.UTF8.Preamble;
        bool hasBom = original.AsSpan().StartsWith(bom);
        string source = Utf8.GetString(original.AsSpan(hasBom ? bom.Length : 0));
        string result = game.Id == "fh4" ? ReplaceForza(source) : ReplaceTruck(source);
        byte[] encoded = Utf8.GetBytes(result);
        return hasBom ? [.. bom, .. encoded] : encoded;
    }

    private static string ReplaceForza(string source)
    {
        const string name = "IDS_CustomWheelProfile_1";
        var xml = XDocument.Parse(source);
        var slots = xml.Descendants("RawGameControllerInputMappingProfile")
            .Where(e => (string)e.Attribute("UserFacingName") == name).ToArray();
        var match = WheelBlock.Matches(source);
        if (slots.Length != 1 || match.Count != 1 ||
            !Guid.TryParse((string)slots[0].Attribute("Id"), out _) ||
            !XNode.DeepEquals(slots[0], XElement.Parse(match[0].Value)))
            throw new InvalidOperationException("没找到唯一的「自定义方向盘配置文件 1」。");
        string template = Asset("ForzaWheel.xml").TrimEnd();
        string endOfLine = source.Contains("\r\n") ? "\r\n" : "\n";
        string originalId = (string)slots[0].Attribute("Id");
        template = SlotId.Replace(template, _ => originalId, 1).ReplaceLineEndings(endOfLine);
        string result = source[..match[0].Index] + template + source[(match[0].Index + match[0].Length)..];
        _ = XDocument.Parse(result);
        return result;
    }

    private static string ReplaceTruck(string source)
    {
        if (!source.StartsWith("SiiNunit", StringComparison.Ordinal))
            throw new InvalidOperationException("请选择游戏生成的明文 controls.sii。");
        var rows = SiiLine.Matches(source).ToLookup(m => m.Groups["key"].Value);
        string device = rows["device joy"].SingleOrDefault()?.Groups["value"].Value ?? "";
        if (!Regex.IsMatch(device, @"\|\{BEAD1234-[0-9A-F-]+\}", RegexOptions.IgnoreCase))
            throw new InvalidOperationException("请先进《欧卡 2》选择「键盘 + vJoy Device」，退出游戏后再导入。");

        var rules = SiiLine.Matches(Asset("TruckBindings.sii")).ToDictionary(m => m.Groups["key"].Value, m => m.Groups["value"].Value);
        if (TruckKeys.Any(key => rows[key].Count() != 1 || !rules.ContainsKey(key)))
            throw new InvalidOperationException("这份 controls.sii 缺少所需的控制项，或存在重复项。");

        return SiiLine.Replace(source, match =>
        {
            string key = match.Groups["key"].Value;
            if (!rules.TryGetValue(key, out string template)) return match.Value;
            string value = match.Groups["value"].Value;
            if (key.StartsWith("mix ", StringComparison.Ordinal))
                template = MergeBinding(value, template);
            else if (key.StartsWith("input ", StringComparison.Ordinal) && value.Length > 2 &&
                !Regex.IsMatch(value, @"^\x60joy\.[a-zA-Z0-9_]+\x60$"))
                throw new InvalidOperationException("转向或扳机轴已绑定其他设备，请先切换为 vJoy。");
            return match.Groups["prefix"].Value + key + " " + template + "\"" + match.Groups["suffix"].Value;
        });
    }

    private static List<(string Separator, string Term)> Terms(string expression)
    {
        var terms = new List<(string, string)>();
        int start = 0, depth = 0;
        string separator = "";
        for (int i = 0; i < expression.Length; i++)
        {
            if (expression[i] == '(') depth++;
            else if (expression[i] == ')') depth--;
            else if (expression[i] == '|' && depth == 0)
            {
                terms.Add((separator, expression[start..i].Trim()));
                int end = i + 1;
                if (end < expression.Length && expression[end] == '|') end++;
                separator = expression[i..end];
                start = end;
                i = end - 1;
            }
            if (depth < 0) throw new InvalidOperationException("欧卡按键公式的括号不完整。");
        }
        if (depth != 0) throw new InvalidOperationException("欧卡按键公式的括号不完整。");
        terms.Add((separator, expression[start..].Trim()));
        return terms;
    }

    private static string MergeBinding(string original, string template)
    {
        if (original.Length < 2 || original[0] != (char)96 || original[^1] != (char)96)
            throw new InvalidOperationException("欧卡按键表达式格式不受支持。");
        var desired = Terms(template[1..^1]).Where(item => JoyTerm.IsMatch(item.Term)).ToArray();
        var terms = Terms(original[1..^1]);
        if (terms.Any(t => JoyTerm.IsMatch(t.Term) && PhysicalTerm.IsMatch(t.Term)))
            throw new InvalidOperationException("发现游戏手柄和键鼠共用的组合键，请保留此文件并手动调整该组合键。");
        if (desired.Length == 0 && !terms.Any(item => JoyTerm.IsMatch(item.Term))) return original;
        int index = terms.FindIndex(item => JoyTerm.IsMatch(item.Term));
        if (index >= 0)
        {
            string separator = terms[index].Separator;
            terms.RemoveAll(item => JoyTerm.IsMatch(item.Term));
            if (desired.Length > 0) terms.Insert(index, (separator, desired.Single().Term));
        }
        else
        {
            index = terms.FindIndex(item => item.Term.StartsWith("semantical.", StringComparison.Ordinal));
            if (index < 0) index = terms.Count;
            var item = desired.Single();
            terms.Insert(index, (item.Separator.Length == 0 ? "|" : item.Separator, item.Term));
        }
        if (terms.Count == 0) throw new InvalidOperationException("无法保留原有欧卡按键组合。");
        return (char)96 + terms[0].Term + string.Concat(terms.Skip(1).Select(t => $" {t.Separator} {t.Term}")) + (char)96;
    }


}
