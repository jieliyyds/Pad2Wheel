using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace G7Pro;

// Local export only. This code has no game-write or network access.
internal static class GameProfileShare
{
    internal const int MaxBytes = 4 * 1024 * 1024;
    private const string EvoName = "input_devices.inputdeviceconfiguration";
    private const string ForzaName = "InputTranslationManager_Profiles.Profiles";
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly Regex Sensitive = new(@"(?im)\b(?:password|passwd|secret|authorization|credentials?|access[_ -]?token|refresh[_ -]?token|session[_ -]?(?:token|id)|api[_ -]?key|client[_ -]?secret|email)\b\s*[""']?\s*[:=]", RegexOptions.CultureInvariant);
    private static readonly Regex InputName = new(@"^(?:input(?:[_ .-](?:bindings?|controls?|mappings?|devices?|settings?))?|controls?|controller(?:[_ .-](?:bindings?|mappings?|settings?))?|bindings?|wheel(?:[_ .-](?:bindings?|mappings?|controls?))?)\.(?:ini|cfg|json|xml|txt|sii)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex InputTerms = new(@"\b(?:steer(?:ing)?|throttle|brake|axis|axes|button|gamepad|controller|joystick|keybind(?:ing)?|binding|inputcmdlow)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    internal sealed record Candidate(string Path, string Platform)
    {
        public string Label => Platform + "  ·  " + Path; // WPF DisplayMemberPath requires a public property.
    }
    internal sealed class Snapshot
    {
        private readonly byte[] bytes;
        internal string Game { get; }
        internal string GameId { get; }
        internal string Name { get; }
        internal string Platform { get; }
        internal string Digest { get; }
        internal string Preview { get; }
        internal bool Binary { get; }
        internal int Size => bytes.Length;
        internal Snapshot(GameProfile game, Candidate file, byte[] data, string preview, bool binary)
        {
            Game = GameCatalog.Find(game.Id)?.Profile.Name ?? (game.Id == "fh4" ? "Forza Horizon 4" : game.Id == "ets2" ? "Euro Truck Simulator 2" : game.Name.ReplaceLineEndings(" "));
            GameId = GameCatalog.IsBuiltIn(game.Id) ? game.Id : "custom";
            Name = Path.GetFileName(file.Path);
            Platform = file.Platform;
            bytes = data;
            Digest = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            Preview = preview;
            Binary = binary;
        }
        internal void Save(string destination)
        {
            destination = LocalPath(destination);
            if (!destination.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("请保存为 ZIP 压缩包。");
            // Never overwrite; preserve the source and any preexisting export.
            using var file = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            try
            {
                using var zip = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen:true);
                using (var manifest = new StreamWriter(zip.CreateEntry("说明.txt").Open(), new UTF8Encoding(false)))
                {
                    manifest.WriteLine("Pad2Wheel · 游戏输入配置分享（仅用户主动分享）");
                    manifest.WriteLine($"游戏：{Game} ({GameId})");
                    manifest.WriteLine($"来源：{Platform}；游戏版本未读取");
                    manifest.WriteLine($"文件：{Name}；{Size} 字节；SHA256: {Digest}");
                    manifest.WriteLine("这是用户选中的原始输入配置，不是通用模板。请勿直接覆盖另一位用户的配置。原文件内容按原样导出，可能包含设备名称或硬件标识；工具不另外收集源路径、账号目录或存档。");
                }
                using var output = zip.CreateEntry("input/" + Name).Open();
                output.Write(bytes);
            }
            catch
            {
                file.Dispose();
                try { File.Delete(destination); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                throw;
            }
        }
    }

    internal static string Guidance(GameProfile game) => game.Id switch
    {
        "fh4" => "自动检查 Steam 用户配置与 Xbox 商店版已知目录。仅接受方向盘输入 XML，不读取 WGS 或 LastUsedProfile。",
        "ets2" or "ats" => "自动检查文档下的普通、Steam 游戏档案，仅接受 controls.sii。",
        "ac" => @"自动检查 文档\Assetto Corsa\cfg\controls.ini。",
        "acevo" => @"自动检查 Saved Games\ACE 与旧版 文档\ACE，仅接受 input_devices.inputdeviceconfiguration（二进制输入配置）。",
        _ => "该游戏暂未收录自动路径。请在游戏内保存按键配置，再手动选择单独的可读输入配置文件（controls、input、bindings 等）；不接受整目录、存档或未知二进制。"
    };

    internal static Candidate[] Discover(GameProfile game)
    {
        string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var found = new List<Candidate>();
        if (game.Id is "fh4" or "ets2")
            found.AddRange(GameConfig.Discover(game).Select(p => new Candidate(p, game.Id == "fh4"
                ? GameConfig.IsStoreProfile(p) ? "Xbox 商店版（已知配置目录）" : "Steam"
                : "ETS2 本地配置")));
        found.AddRange(DiscoverUserFiles(game,home,docs));
        return found.Where(c => Available(c.Path)).DistinctBy(c=>c.Path,StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(c=>File.GetLastWriteTime(c.Path)).Take(50).ToArray();
    }

    internal static Candidate[] DiscoverUserFiles(GameProfile game,string home,string docs)
    {
        var documents = new[] { docs, string.IsNullOrWhiteSpace(home) ? "" : Path.Combine(home,"Documents") }
            .Where(Path.IsPathFullyQualified).Distinct(StringComparer.OrdinalIgnoreCase);
        var candidates = new List<Candidate>();
        if (game.Id == "ac")
            foreach (string doc in documents) candidates.Add(new(Path.Combine(doc,"Assetto Corsa","cfg","controls.ini"),"PC 文档目录"));
        if (game.Id == "acevo")
        {
            if (Path.IsPathFullyQualified(home))
            {
                candidates.Add(new(Path.Combine(home,"Saved Games","ACE",EvoName),"PC Saved Games"));
                candidates.Add(new(Path.Combine(home,"Saved Games","ACE","input",EvoName),"PC Saved Games"));
            }
            foreach (string doc in documents)
            {
                candidates.Add(new(Path.Combine(doc,"ACE",EvoName),"PC 旧版文档目录"));
                candidates.Add(new(Path.Combine(doc,"ACE","input",EvoName),"PC 旧版文档目录"));
            }
        }
        if (game.Id == "ats")
            foreach (string doc in documents)
                foreach (string kind in new[]{"profiles","steam_profiles"})
                {
                    string dir=Path.Combine(doc,"American Truck Simulator",kind);
                    try
                    {
                        LocalPath(dir);
                        if (!Directory.Exists(dir)) continue;
                        foreach (string sub in Directory.EnumerateDirectories(dir).Take(100))
                            candidates.Add(new(Path.Combine(sub,"controls.sii"),"ATS 本地配置"));
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) { }
                }
        return candidates.Where(c=>Available(c.Path)).DistinctBy(c=>c.Path,StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static bool Available(string path)
    {
        try { var info = new FileInfo(LocalPath(path)); return info.Exists && info.Length is >0 and <=MaxBytes; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException) { return false; }
    }
    private static string LocalPath(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\",StringComparison.Ordinal))
            throw new InvalidOperationException("请选择本机文件。");
        string full = Path.GetFullPath(path);
        string relative = full[Path.GetPathRoot(full).Length..];
        if (relative.Contains(':') || relative.Split([Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar],StringSplitOptions.RemoveEmptyEntries)
            .Any(p=>p.Equals("wgs",StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("不读取 WGS 存档或特殊文件路径。");
        for (string next = full; next != null; next = Path.GetDirectoryName(next))
        {
            if ((File.Exists(next) || Directory.Exists(next)) && File.GetAttributes(next).HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidOperationException("不读取链接文件或链接目录。");
            if (Path.GetPathRoot(next) == next) break;
        }
        return full;
    }
    internal static Candidate Manual(GameProfile game,string path) => new(path,game.Id=="fh4" && GameConfig.IsStoreProfile(path)
        ? "Xbox 商店版（已知配置目录）" : "手动选择（平台未确认）");

    internal static Snapshot Read(GameProfile game,Candidate candidate)
    {
        string path=LocalPath(candidate.Path), name=Path.GetFileName(path);
        bool Is(string n)=>name.Equals(n,StringComparison.OrdinalIgnoreCase);
        bool forza=game.Id=="fh4", truck=game.Id is "ets2" or "ats", ac=game.Id=="ac", evo=game.Id=="acevo";
        if (forza ? !(Is(ForzaName) || Is("Profiles") && GameConfig.IsStoreProfile(path))
            : truck ? !Is("controls.sii") : ac ? !Is("controls.ini") : evo ? !Is(EvoName) : !InputName.IsMatch(name))
            throw new InvalidOperationException("不是该游戏已知的输入配置文件名，不导出存档或其他数据。");
        using var stream = new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        if (stream.Length is <=0 or >MaxBytes) throw new InvalidOperationException("只接受 1 字节至 4 MiB 的单个输入配置。");
        byte[] bytes=new byte[stream.Length];
        stream.ReadExactly(bytes);
        if (evo)
        {
            if (!ProtobufEnvelope(bytes)) throw new InvalidOperationException("AC EVO 输入配置不是已知的二进制结构。");
            return new(game,candidate,bytes,"AC EVO 二进制输入配置。无法显示完整可读键位，可用于后续格式分析；可能包含原始设备 GUID，不会自动匿名化。",true);
        }
        string content=Utf8.GetString(bytes).TrimStart('\uFEFF');
        if (content.Contains('\0') || Sensitive.IsMatch(content))
            throw new InvalidOperationException("检测到非文本内容或敏感字段，未导出。");
        if (forza)
        {
            using var reader = XmlReader.Create(new StringReader(content.TrimStart('\uFEFF')),new XmlReaderSettings { DtdProcessing=DtdProcessing.Prohibit, XmlResolver=null,MaxCharactersInDocument=MaxBytes });
            if (!XDocument.Load(reader).Descendants("RawGameControllerInputMappingProfile").Any())
                throw new InvalidOperationException("这份 XML 没有已知的方向盘输入映射。");
        }
        else if (truck && (!content.TrimStart('\uFEFF',' ','\r','\n','\t').StartsWith("SiiNunit",StringComparison.Ordinal) ||
            !content.Contains("config_lines[",StringComparison.Ordinal)))
            throw new InvalidOperationException("不是可识别的卡车模拟输入配置。");
        else if (ac && !Regex.IsMatch(content,@"(?im)^\s*\[(?:STEER|THROTTLE|BRAKES?|JOY|X360)\]"))
            throw new InvalidOperationException("未找到神力科莎控制配置的已知段。");
        else if (!forza && !truck && !ac && !InputTerms.IsMatch(content))
            throw new InvalidOperationException("没找到可识别的输入映射内容。");
        return new(game,candidate,bytes,content,false);
    }

    // Structural guard only: never claims to decode or standardize action IDs.
    private static bool ProtobufEnvelope(byte[] bytes)
    {
        int pos=0, fields=0; bool hasLength=false;
        while (pos<bytes.Length)
        {
            if (++fields>65536 || !Varint(bytes,ref pos,out ulong tag) || tag<8 || tag>>3>536870911) return false;
            switch (tag&7)
            {
                case 0: if(!Varint(bytes,ref pos,out _))return false; break;
                case 1: if(bytes.Length-pos<8)return false; pos+=8; break;
                case 2:
                    if(!Varint(bytes,ref pos,out ulong len) || len>(ulong)(bytes.Length-pos)) return false;
                    hasLength |= len>0; pos+=(int)len; break;
                case 5: if(bytes.Length-pos<4)return false; pos+=4; break;
                default:return false;
            }
        }
        return hasLength;
    }
    private static bool Varint(byte[] bytes,ref int pos,out ulong value)
    {
        value=0;
        for(int shift=0;shift<=63 && pos<bytes.Length;shift+=7)
        {
            byte b=bytes[pos++];
            if(shift==63 && b>1)return false;
            value|=(ulong)(b&127)<<shift;
            if((b&128)==0)return true;
        }
        return false;
    }
}
