using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using System.Text.RegularExpressions;

namespace G7Pro;

internal static partial class GameConfig
{
    internal sealed record Backup(string File, string Label, string Digest);
    internal sealed record Preview(GameProfile Game, string Path, string Root, byte[] Before, byte[] After,
        int Axes, Backup Restore)
    {
        internal bool Changed => !Before.AsSpan().SequenceEqual(After);
        internal string Difference()
        {
            if (!Changed) return "文件已经是所选状态，无需写入。";
            var a = Utf8.GetString(Before).ReplaceLineEndings("\n").Split('\n');
            var b = Utf8.GetString(After).ReplaceLineEndings("\n").Split('\n');
            var text = new StringBuilder();
            int n = Math.Max(a.Length,b.Length);
            for (int i=0; i<n; ++i)
            {
                var old = a.ElementAtOrDefault(i);
                var next = b.ElementAtOrDefault(i);
                if (old == next) continue;
                text.AppendLine($"行 {i+1}");
                if (old != null) text.AppendLine("− " + old);
                if (next != null) text.AppendLine("+ " + next);
            }
            return text.Length == 0 ? "仅换行格式变化。" : text.ToString();
        }
    }

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    private static string History(string path, string root) =>
        Path.Combine(root, "game-history", Hash(Utf8.GetBytes(Path.GetFullPath(path).ToUpperInvariant())));

    private static void SafePath(string path)
    {
        if (OperatingSystem.IsWindows() && path.StartsWith(@"\\", StringComparison.Ordinal))
            throw new InvalidOperationException("请使用本机上的配置文件。");
        for (var dir = new DirectoryInfo(path); dir != null; dir = dir.Parent)
            if (dir.Exists && dir.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidOperationException("配置或备份目录经过链接，未写入。");
    }

    internal static Backup[] Backups(string path, string root)
    {
        var dir = History(path,root);
        SafePath(dir);
        var list = new List<Backup>();
        if (Directory.Exists(dir))
            foreach (var file in Directory.EnumerateFiles(dir,"*.bak").OrderDescending())
            {
                var parts = Path.GetFileNameWithoutExtension(file).Split('_');
                if (parts.Length != 3 || parts[2].Length != 64 ||
                    !DateTime.TryParseExact(parts[0],"yyyyMMddHHmmssfffffff",System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.AssumeUniversal, out var when)) continue;
                list.Add(new(file,$"{when:yyyy-MM-dd HH:mm:ss}  ·  操作前  {parts[2][..8]}",parts[2]));
            }
        if (HasBackup(path)) list.Add(new(path+BackupSuffix,"旧版首次备份 · 无历史摘要",null));
        return list.ToArray();
    }

    // Only 1 = X, 2 = Y, 4 = Z are allowed. Old snapshots remain on disk, but
    // applying a whole snapshot can overwrite edits unrelated to these axes.
    internal static Preview Prepare(GameProfile game, string path, string root, int axes, Backup restore = null)
    {
        path = Path.GetFullPath(path);
        SafePath(Path.GetDirectoryName(path));
        if (restore is not null)
            throw new InvalidOperationException("本版保留历史备份，不覆盖式还原游戏配置。");
        if (!IsConfigurationFile(game,path) || axes is <1 or >7)
            throw new InvalidOperationException("配置文件名无效，或未勾选方向盘轴。");
        var before = ReadFile(path);
        var after = Rewrite(game,before,axes);
        if (after.Length > MaxBytes) throw new InvalidOperationException("结果过大。");
        return new(game,path,root,before,after,axes,null);
    }

    // Require identical bytes to the preview even if Steam or another editor wrote after review.
    internal static bool Commit(Preview plan, Func<string,bool> running = null)
    {
        if (plan.Restore is not null || plan.Axes is <1 or >7 || !IsConfigurationFile(plan.Game,plan.Path) ||
            !Rewrite(plan.Game,plan.Before,plan.Axes).AsSpan().SequenceEqual(plan.After))
            throw new InvalidOperationException("只能写入已预览的方向盘轴，不能覆盖整份配置。");
        running ??= Running;
        using var mutex = new Mutex(false, @"Local\OpenBot.G7Pro.GameConfiguration");
        try { if (!mutex.WaitOne(0)) throw new InvalidOperationException("另一项游戏配置操作正在进行。"); }
        catch (AbandonedMutexException) { }
        try
        {
            void Check()
            {
                if (GameCatalog.ProcessNames(plan.Game).Any(running)) throw new InvalidOperationException("请完全退出游戏。");
                SafePath(Path.GetDirectoryName(plan.Path));
                if (!ReadFile(plan.Path).AsSpan().SequenceEqual(plan.Before))
                    throw new InvalidOperationException("配置在预览后发生变化，请重新核对。");
            }
            Check();
            if (!plan.Changed) return false;
            var dir = History(plan.Path,plan.Root);
            SafePath(dir);
            Directory.CreateDirectory(dir);
            SafePath(dir);
            var backup = Path.Combine(dir,$"{DateTime.UtcNow:yyyyMMddHHmmssfffffff}_{Guid.NewGuid():N}_{Hash(plan.Before)}.bak");
            KeepBackup(backup, plan.Before);
            if (!ReadFile(backup).AsSpan().SequenceEqual(plan.Before)) throw new IOException("备份复核失败。");
            var pending = Path.Combine(Path.GetDirectoryName(plan.Path),".p2w-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                WriteNew(pending, plan.After);
                Check();
                File.Replace(pending,plan.Path,null);
                if (!ReadFile(plan.Path).AsSpan().SequenceEqual(plan.After))
                    throw new InvalidOperationException("写入后文件变化，已保留操作前备份。请检查同步。");
            }
            finally { if (File.Exists(pending)) File.Delete(pending); }
            return true;
        }
        finally { mutex.ReleaseMutex(); }
    }

    private static XElement Slot(string source)
    {
        using var reader=XmlReader.Create(new StringReader(source),new XmlReaderSettings
            {DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=MaxBytes,IgnoreWhitespace=true});
        var matches = XDocument.Load(reader).Descendants("RawGameControllerInputMappingProfile")
            .Where(e => (string)e.Attribute("UserFacingName") == "IDS_CustomWheelProfile_1").ToArray();
        var match = WheelBlock.Matches(source);
        if (matches.Length != 1 || match.Count != 1 || !Guid.TryParse((string)matches[0].Attribute("Id"),out _) ||
            !XNode.DeepEquals(matches[0],XElement.Parse(match[0].Value)))
            throw new InvalidOperationException("未找到唯一可识别的自定义方向盘配置 1。");
        return matches[0];
    }
    private static void ValidateTruck(string source)
    {
        var devices = SiiLine.Matches(source).Where(m => m.Groups["key"].Value == "device joy").ToArray();
        if (!source.StartsWith("SiiNunit", StringComparison.Ordinal) || devices.Length != 1 ||
            !Regex.IsMatch(devices[0].Groups["value"].Value, @"\|\{BEAD1234-[0-9A-F-]+\}[ \t]*\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            throw new InvalidOperationException("请先在欧卡 2 选择键盘 + vJoy，并退出游戏。");
    }
    // Recover exactly the original span of a selected Value without serializing the wheel
    // profile (which would normalize all of its unrelated bindings and comments).
    private static (int Start, int Length) AxisSpan(string xml, XElement value)
    {
        var line = (IXmlLineInfo)value;
        int start = 0;
        for (int current = 1; current < line.LineNumber; ++current)
        {
            int lineBreak = xml.IndexOfAny(['\r','\n'],start);
            if (lineBreak < 0) throw new InvalidOperationException("无法定位要写入的方向盘轴。");
            start = lineBreak + 1;
            if (xml[lineBreak] == '\r' && start < xml.Length && xml[start] == '\n') ++start;
        }
        start += line.LinePosition - 1;
        if (start > 0 && xml[start - 1] == '<') --start;
        var raw = AxisValue.Match(xml,start);
        if (!raw.Success || raw.Index != start || !XNode.DeepEquals(value,XElement.Parse(raw.Value,LoadOptions.PreserveWhitespace)))
            throw new InvalidOperationException("无法安全确认要写入的方向盘轴。");
        return (start,raw.Length);
    }

    private static readonly Regex AxisValue = new(
        """\G<Value\b(?:[^<>"']|"[^"]*"|'[^']*')*?(?:/>|>[\s\S]*?</Value\s*>)""",
        RegexOptions.CultureInvariant,TimeSpan.FromSeconds(2));

    private static string PatchForza(string source, int axes)
    {
        var slot = Slot(source);
        var template = XElement.Parse(Asset("ForzaWheel.xml"));
        if ((string)slot.Attribute("PrimaryDeviceVidPid") != (string)template.Attribute("PrimaryDeviceVidPid"))
            throw new InvalidOperationException("请先在游戏内为 vJoy 建立自定义方向盘 1；不能覆盖其他实体方向盘。");
        var match = WheelBlock.Match(source);
        var target = XElement.Parse(match.Value, LoadOptions.PreserveWhitespace | LoadOptions.SetLineInfo);
        XElement Context(XElement item) => item.Elements("Context").Single(e => (string)e.Attribute("Context") == "0");
        var context = Context(target);
        var edits = new List<(int Start, int Length, string Replacement)>();
        foreach (var (bit,key) in new[] { (1,"2"),(2,"0"),(4,"1") })
        {
            if ((axes & bit) == 0) continue;
            var values = context.Elements("Value").Where(v => (string)v.Attribute("Key") == key).ToArray();
            var replacement = Context(template).Elements("Value").Single(v => (string)v.Attribute("Key") == key && v.HasElements);
            if (values.Length is <1 or >2 || values.Count(v => v.HasElements)>1 ||
                values.Any(v => v.Elements().Any(e => e.Name != "InputCmdLow" || (string)e.Attribute("InputType") != "Axis" ||
                    (string)e.Attribute("VidPid") != (string)template.Attribute("PrimaryDeviceVidPid")) || v.Elements().Count()>1))
                throw new InvalidOperationException("轴已有其他设备或复合绑定，请在游戏内核对。");
            var chosen = values.FirstOrDefault(v => v.HasElements) ?? values.Last();
            if (!XNode.DeepEquals(chosen.Elements().SingleOrDefault(),replacement.Elements().Single()))
            {
                var span = AxisSpan(match.Value,chosen);
                var revised = new XElement(chosen);
                if (revised.HasElements) revised.Elements().Single().ReplaceWith(new XElement(replacement.Elements().Single()));
                else revised.Add(new XElement(replacement.Elements().Single()));
                string value = revised.ToString(SaveOptions.DisableFormatting)
                    .ReplaceLineEndings(match.Value.Contains("\r\n") ? "\r\n" : "\n");
                edits.Add((match.Index + span.Start,span.Length,value));
            }
        }
        if (edits.Count == 0) return source;
        string result = source;
        foreach (var (start,length,value) in edits.OrderByDescending(e => e.Start))
            result = result[..start]+value+result[(start+length)..];
        _ = Slot(result);
        return result;
    }
}
