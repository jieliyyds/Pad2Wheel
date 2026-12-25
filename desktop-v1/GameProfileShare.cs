using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Text.Json;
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
    private static readonly Regex BeamMapName = new(@"^(?:[0-9a-f]{8}|xidevice[0-9]*|keyboard|mouse)\.diff$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex InputTerms = new(@"\b(?:steer(?:ing)?|throttle|brake|axis|axes|button|gamepad|controller|joystick|keybind(?:ing)?|binding|inputcmdlow)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    // Community submissions are self-reported, never labeled official/verified.
    internal sealed record CommunityMetadata(string Platform, string Version, bool Played);
    private static readonly string[] CommunityPlatforms = ["Steam", "Xbox App", "Epic", "Other"];
    private static readonly Regex VersionPattern = new(@"^[a-zA-Z0-9][a-zA-Z0-9.+_-]{0,63}$", RegexOptions.CultureInvariant);
    private static readonly Regex PersonalData = new(@"(?im)(?:[a-z]:[\/]|\\[^\s]+|/Users/|/home/|[a-z0-9._%+-]+@[a-z0-9.-]+\.[a-z]{2,}|\b(?:username|user[_-]?id|account[_-]?id|steam[_-]?id|xuid|serial[_-]?number|machine[_-]?id|ip[_-]?address)\b\s*[""']?\s*[:=])", RegexOptions.CultureInvariant);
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
            // RaceRoom supports arbitrary user-entered profile filenames; omit the original name in private ZIP metadata.
            Name = game.Id == "raceroom" ? "controller.rcs" : Path.GetFileName(file.Path);
            Platform = file.Platform;
            bytes = data;
            Digest = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            Preview = preview;
            Binary = binary;
        }
        internal string CommunityBlock => Binary || GameId is not ("fh4" or "ets2" or "ats" or "ac")
            ? "尚未有经过审查的公开投稿格式；可导出私下分享包。"
            : PersonalData.IsMatch(Preview) || Sensitive.IsMatch(Preview) ? "配置疑似包含个人信息；不生成公开投稿包。" : null;
        internal void CheckCommunity(CommunityMetadata metadata, bool publicSubmission=true)
        {
            if (publicSubmission && CommunityBlock is string block) throw new InvalidOperationException(block);
            if (metadata == null || !metadata.Played || !CommunityPlatforms.Contains(metadata.Platform))
                throw new InvalidOperationException("请明确选择发行平台，并确认已经在真实游戏中成功游玩。");
            if (string.IsNullOrEmpty(metadata.Version) || !VersionPattern.IsMatch(metadata.Version))
                throw new InvalidOperationException("填写游戏版本号；不知道请明确填写 unknown。");
            if (Platform.StartsWith("Xbox",StringComparison.Ordinal) && metadata.Platform!="Xbox App" ||
                Platform=="Steam" && metadata.Platform!="Steam")
                throw new InvalidOperationException("所选配置目录与申报的平台不符，请核对。");
        }
        internal void WriteEntry(ZipArchive zip, string entry)
        {
            using var output=zip.CreateEntry(entry).Open();
            output.Write(bytes);
        }
        internal void Save(string destination, CommunityMetadata community=null)
        {
            if (community!=null) CheckCommunity(community);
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
                    manifest.WriteLine(community==null ? $"来源：{Platform}；游戏版本未读取" :
                        $"发行平台（玩家申报）：{community.Platform}；游戏版本：{community.Version}；玩家自报已在实际游戏中成功游玩（待维护者审核）");
                    if (community!=null) manifest.WriteLine("社区投稿格式 v1；未经维护者验证，不是官方模板。Pad2Wheel 仅生成本地 ZIP，是否提交及公开由玩家决定。");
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

    internal sealed record Submission(Snapshot Snapshot, CommunityMetadata Metadata, bool Found, bool Configured, bool Previewed);
    internal const int MaxBatchGames=10;
    internal const long MaxBatchBytes=10L*1024*1024;
    internal static void CheckBatch(IReadOnlyList<Submission> entries,bool publicSubmission=true)
    {
        if(entries.Count is <1 or >MaxBatchGames || entries.Any(e=>e?.Snapshot==null) || entries.Sum(e=>(long)e.Snapshot.Size)>MaxBatchBytes)
            throw new InvalidOperationException("每批最多 10 款、10 MiB；请分批投稿。");
        if(entries.GroupBy(e=>e.Snapshot.GameId=="custom"?e.Snapshot.Game:e.Snapshot.GameId,StringComparer.Ordinal).Any(g=>g.Count()!=1))
            throw new InvalidOperationException("同款游戏只保留一份本次确认的配置。");
        foreach(var entry in entries)
        {
            if(!entry.Found || !entry.Configured || !entry.Previewed)
                throw new InvalidOperationException("请逐款确认游戏找到、基础配置完成、实际游玩并核对文件。");
            entry.Snapshot.CheckCommunity(entry.Metadata,publicSubmission);
        }
    }
    internal static string SaveBatch(string destination,IReadOnlyList<Submission> entries,bool publicSubmission=true)
    {
        CheckBatch(entries,publicSubmission);
        destination=LocalPath(destination);
        if(!destination.EndsWith(".zip",StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("请选择 ZIP 压缩包。");
        var batchId=Guid.NewGuid().ToString("N");
        using var file=new FileStream(destination,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        try
        {
            using var zip=new ZipArchive(file,ZipArchiveMode.Create,leaveOpen:true);
            using(var manifest=new StreamWriter(zip.CreateEntry("说明.txt").Open(),new UTF8Encoding(false)))
            {
                manifest.WriteLine(publicSubmission?"Pad2Wheel 社区投稿 v2 · 玩家自报可玩，待维护者审核，非官方模板":"Pad2Wheel 私下配置分享 · 不可公开上传；玩家自报可玩，待维护者审核。可能包含设备及个人标识。");
                manifest.WriteLine("投稿编号："+batchId);
                manifest.WriteLine("已确认找到游戏、基础配置完成、真实游戏可玩且已核对各输入文件。");
                int customNumber=0;
                foreach(var e in entries)
                {
                    string target=e.Snapshot.GameId=="custom"?"custom-"+(++customNumber):e.Snapshot.GameId;
                    manifest.WriteLine($"{e.Snapshot.Game} ({e.Snapshot.GameId}) | {e.Metadata.Platform} | 版本 {e.Metadata.Version} | input/{target}/{e.Snapshot.Name} | {e.Snapshot.Size} 字节 | SHA256 {e.Snapshot.Digest}");
                }
            }
            int customIndex=0;
            foreach(var e in entries)e.Snapshot.WriteEntry(zip,"input/"+(e.Snapshot.GameId=="custom"?"custom-"+(++customIndex):e.Snapshot.GameId)+"/"+e.Snapshot.Name);
        }
        catch{file.Dispose();try{File.Delete(destination);}catch(IOException){}catch(UnauthorizedAccessException){}throw;}
        return batchId;
    }

    internal static string Guidance(GameProfile game) => game.Id switch
    {
        "fh4" => "自动检查 Steam 用户配置与 Xbox 商店版已知目录。仅接受方向盘输入 XML，不读取 WGS 或 LastUsedProfile。",
        "ets2" or "ats" => "自动检查文档下的普通、Steam 游戏档案，仅接受 controls.sii。",
        "ac" => @"自动检查 文档\Assetto Corsa\cfg\controls.ini。",
        "acc" => @"自动检查 文档\Assetto Corsa Competizione\Config\controls.json；只读分享，不覆盖。",
        "beamng" => @"按本机 BeamNG.drive.ini 查找 User Folder 的 settings\inputmaps\*.diff；旧版目录也可查找。只读分享。",
        "acevo" => @"自动检查 Saved Games\ACE 与旧版 文档\ACE，仅接受 input_devices.inputdeviceconfiguration（二进制输入配置）。",
        "raceroom" => @"自动检查 文档\My Games\SimBin\RaceRoom Racing Experience\UserData\ControlSet\*.rcs。选择已在游戏中使用的控制方案，仅可私下分享。",
        "rfactor2" => @"自动检查已识别安装目录\UserData\player\Controller.JSON。仅分享当前玩家文件，不读取默认配置目录。",
        "iracing" => "可定位 controls.cfg 和 joyCalib.yaml；两者应配套。格式未验证，暂不支持分享原文件。",
        "ams2" or "pcars2" => "可定位控制器 SAV；格式未验证，暂不支持分享原文件。",
        "lmu" => "可定位四种官方确认的玩家控制文件；格式及多个文件关系未验证，暂不支持分享原文件。",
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
        found.AddRange(DiscoverUserFiles(game,home,docs,Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),GameConfigLocations.SavedGamesPath()));
        // rFactor2 uses only the exact active player file from a matched executable, not bundled presets.
        if(game.Id=="rfactor2") found.AddRange(GameConfigLocations.Discover(game).Where(x=>x.Player&&!x.Hint).Select(x=>new Candidate(x.Path,x.Platform)));
        return found.Where(c => Available(c.Path)).DistinctBy(c=>c.Path,StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(c=>File.GetLastWriteTime(c.Path)).Take(50).ToArray();
    }

    internal static Candidate[] DiscoverUserFiles(GameProfile game,string home,string docs,string localData=null,string savedGames=null)
    {
        var documents = new[] { docs, string.IsNullOrWhiteSpace(home) ? "" : Path.Combine(home,"Documents") }
            .Where(Path.IsPathFullyQualified).Distinct(StringComparer.OrdinalIgnoreCase);
        var candidates = new List<Candidate>();
        if (game.Id == "ac")
            foreach (string doc in documents) candidates.Add(new(Path.Combine(doc,"Assetto Corsa","cfg","controls.ini"),"PC 文档目录"));
        if (game.Id == "acc")
            foreach (string doc in documents) candidates.Add(new(Path.Combine(doc,"Assetto Corsa Competizione","Config","controls.json"),"PC 文档目录"));
        if (game.Id == "beamng") candidates.AddRange(DiscoverBeamMaps(localData));
        if (game.Id == "raceroom")
            foreach (string doc in documents)
                try
                {
                    var folder=LocalPath(Path.Combine(doc,"My Games","SimBin","RaceRoom Racing Experience","UserData","ControlSet"));
                    if(Directory.Exists(folder))
                        foreach(string profile in Directory.EnumerateFiles(folder,"*.rcs",SearchOption.TopDirectoryOnly).Take(100))
                            candidates.Add(new(profile,"PC 文档目录"));
                }
                catch(Exception e) when(e is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException) { }
        if (game.Id == "acevo")
        {
            if (Path.IsPathFullyQualified(home))
            {
                candidates.Add(new(Path.Combine(home,"Saved Games","ACE",EvoName),"PC Saved Games"));
                candidates.Add(new(Path.Combine(home,"Saved Games","ACE","input",EvoName),"PC Saved Games"));
            }
            if(Path.IsPathFullyQualified(savedGames??""))
            {
                candidates.Add(new(Path.Combine(savedGames,"ACE",EvoName),"PC 重定向 Saved Games"));
                candidates.Add(new(Path.Combine(savedGames,"ACE","input",EvoName),"PC 重定向 Saved Games"));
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

    // BeamNG 0.37+ documents the location explicitly in a tiny launcher INI.
    // Never scan the disk, walk mods or backups, open game data, or follow links.
    private static Candidate[] DiscoverBeamMaps(string localData)
    {
        if (string.IsNullOrWhiteSpace(localData) || !Path.IsPathFullyQualified(localData)) return [];
        try
        {
            string anchor=LocalPath(Path.Combine(localData,"BeamNG"));
            string config=LocalPath(Path.Combine(anchor,"BeamNG.drive.ini"));
            if (File.Exists(config))
            {
                using var stream=new FileStream(config,FileMode.Open,FileAccess.Read,FileShare.Read);
                if (stream.Length>65536) return [];
                using var reader=new StreamReader(stream,Utf8,detectEncodingFromByteOrderMarks:true);
                var matches=Regex.Matches(reader.ReadToEnd(),@"(?im)^[ \t]*userFolder[ \t]*=[ \t]*(?<path>[^\r\n]*)\r?$");
                if(matches.Count>1) return []; // ambiguous configuration, let player select file
                string choice=matches.Count==1?matches[0].Groups["path"].Value.Trim():"";
                if (choice.Length>0)
                {
                    if (Path.IsPathRooted(choice) && !Path.IsPathFullyQualified(choice)) return [];
                    string user=LocalPath(Path.IsPathFullyQualified(choice)?choice:Path.Combine(anchor,choice));
                    return BeamFiles(user,"BeamNG 用户目录（启动器设置）");
                }
            }
            string current=LocalPath(Path.Combine(anchor,"BeamNG.drive","current"));
            if (Directory.Exists(current)) return BeamFiles(current,"BeamNG 当前用户目录");
            // Before 0.37, each version had its own folder; label historical
            // candidates and never infer that the newest file is the active one.
            string legacy=LocalPath(Path.Combine(localData,"BeamNG.drive"));
            if(!Directory.Exists(legacy)) return [];
            return Directory.EnumerateDirectories(legacy).Take(100)
                .Where(p=>Regex.IsMatch(Path.GetFileName(p),@"^\d+\.\d+$"))
                .SelectMany(p=>BeamFiles(p,"BeamNG 旧版用户目录（版本待确认）")).Take(50).ToArray();
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException) { return []; }
    }
    private static Candidate[] BeamFiles(string userFolder,string label)
    {
        try
        {
            string dir=LocalPath(Path.Combine(userFolder,"settings","inputmaps"));
            if(!Directory.Exists(dir)) return [];
            return Directory.EnumerateFiles(dir,"*.diff",SearchOption.TopDirectoryOnly).Take(200)
                .Where(p=>BeamMapName.IsMatch(Path.GetFileName(p)) && Available(p))
                .Select(p=>new Candidate(p,label)).Take(50).ToArray();
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException) { return []; }
    }

    private static void CheckBeamMap(string content)
    {
        try
        {
            using var doc=JsonDocument.Parse(content,new JsonDocumentOptions { MaxDepth=32 });
            JsonElement root=doc.RootElement;
            if(root.ValueKind!=JsonValueKind.Object) throw new InvalidOperationException("不是 BeamNG 输入映射 JSON。");
            int count=0;
            foreach(string key in new[]{"bindings","removed"})
                if(root.TryGetProperty(key,out var entries))
                {
                    if(entries.ValueKind!=JsonValueKind.Array) throw new InvalidOperationException("BeamNG 输入映射格式不兼容。");
                    foreach(var entry in entries.EnumerateArray())
                    {
                        if(entry.ValueKind!=JsonValueKind.Object || !entry.TryGetProperty("action",out var action) || action.ValueKind!=JsonValueKind.String || string.IsNullOrWhiteSpace(action.GetString()) ||
                            !entry.TryGetProperty("control",out var control) || control.ValueKind!=JsonValueKind.String || string.IsNullOrWhiteSpace(control.GetString()))
                            throw new InvalidOperationException("BeamNG 输入映射条目格式不兼容。");
                        ++count;
                    }
                }
            if(count==0) throw new InvalidOperationException("没有可分享的 BeamNG 输入映射变更。");
        }
        catch(JsonException) { throw new InvalidOperationException("不是 BeamNG 输入映射 JSON。"); }
    }
    // Verified from RaceRoom player configuration examples. Do not interpret device
    // indices or copy any sample values; collect only a user's selected profile privately.
    private static void CheckRaceRoom(string content)
    {
        foreach(string key in new[]{"Steer Left","Steer Right","Accelerate","Brake"})
        {
            string pattern=@"(?im)^[ \t]*Control - "+Regex.Escape(key)+@"[ \t]*=[ \t]*""\([ \t]*-?\d{1,10}[ \t]*,[ \t]*-?\d{1,10}[ \t]*,[ \t]*-?\d{1,10}[ \t]*,[ \t]*-?\d{1,10}[ \t]*\)""[ \t]*(?://[^\r\n]*)?\r?$";
            if(Regex.Matches(content,pattern).Count!=1)
                throw new InvalidOperationException("未找到 RaceRoom 控制方案的四项已知输入绑定（左右转向、油门、刹车）。");
        }
    }
    private static void CheckRfactor(string content)
    {
        try
        {
            using var doc=JsonDocument.Parse(content,new JsonDocumentOptions { MaxDepth=32 });
            if(doc.RootElement.ValueKind!=JsonValueKind.Object ||
                !doc.RootElement.TryGetProperty("General Controls",out var controls) || controls.ValueKind!=JsonValueKind.Object)
                throw new InvalidOperationException("不是 rFactor 2 玩家控制器 JSON。");
            foreach(string key in new[]{"Steering Sensitivity","Brake Sensitivity","Throttle Sensitivity"})
                if(!controls.TryGetProperty(key,out var value)||value.ValueKind!=JsonValueKind.Number)
                    throw new InvalidOperationException("没有 rFactor 2 已知控制器设置字段。");
        }
        catch(JsonException) { throw new InvalidOperationException("不是 rFactor 2 玩家控制器 JSON。"); }
    }
    private static void CheckAcc(string content)
    {
        try
        {
            using var doc=JsonDocument.Parse(content,new JsonDocumentOptions { MaxDepth=32 });
            if(doc.RootElement.ValueKind!=JsonValueKind.Object || !InputTerms.IsMatch(content))
                throw new InvalidOperationException("不是可识别的 ACC 输入配置 JSON。");
        }
        catch(JsonException) { throw new InvalidOperationException("不是可识别的 ACC 输入配置 JSON。"); }
    }

    private static bool Available(string path)
    {
        try { var info = new FileInfo(LocalPath(path)); return info.Exists && info.Length is >0 and <=MaxBytes; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException) { return false; }
    }
    private static string LocalPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Any(char.IsControl) ||
            path.StartsWith("\\",StringComparison.Ordinal) || path.StartsWith("//",StringComparison.Ordinal) ||
            !Path.IsPathFullyQualified(path))
            throw new InvalidOperationException("请选择本机文件。");
        if(OperatingSystem.IsWindows() && (path.Length<3 || !char.IsAsciiLetter(path[0]) ||
            path[1]!=':' || (path[2]!='\\' && path[2]!='/') || path.AsSpan(2).Contains(':')))
            throw new InvalidOperationException("请选择本机磁盘上的普通文件。");
        string full = Path.GetFullPath(path);
        string root = Path.GetPathRoot(full);
        if(string.IsNullOrEmpty(root) || OperatingSystem.IsWindows() &&
            new DriveInfo(root).DriveType is not (DriveType.Fixed or DriveType.Removable))
            throw new InvalidOperationException("不读取或导出到网络盘。");
        string relative = full[root.Length..];
        if (relative.Contains(':') || relative.Split([Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar],StringSplitOptions.RemoveEmptyEntries)
            .Any(p=>p.Equals("wgs",StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("不读取 WGS 存档或特殊文件路径。");
        // Check each parent before touching any descendant; a missing output leaf is permitted.
        var ancestors=new Stack<string>();
        for(string next=full;next!=null;next=Path.GetDirectoryName(next)) ancestors.Push(next);
        while(ancestors.TryPop(out string next))
        {
            try
            {
                if(File.GetAttributes(next).HasFlag(FileAttributes.ReparsePoint))
                    throw new InvalidOperationException("不读取链接文件或链接目录。");
            }
            catch(FileNotFoundException){break;}
            catch(DirectoryNotFoundException){break;}
        }
        return full;
    }
    internal static Candidate Manual(GameProfile game,string path) => new(path,
        (game.Id=="fh4" ? GameConfig.KnownFh4Platform(path) : null) switch
        {
            GameConfig.Fh4Platform.Xbox => "Xbox 商店版（已知配置目录）",
            GameConfig.Fh4Platform.Steam => "Steam",
            _ => "手动选择（平台未确认）"
        });

    internal static Snapshot Read(GameProfile game,Candidate candidate)
    {
        string path=LocalPath(candidate.Path), name=Path.GetFileName(path);
        bool Is(string n)=>name.Equals(n,StringComparison.OrdinalIgnoreCase);
        bool forza=game.Id=="fh4", truck=game.Id is "ets2" or "ats", ac=game.Id=="ac", evo=game.Id=="acevo", acc=game.Id=="acc", beam=game.Id=="beamng";
        bool rr=game.Id=="raceroom", rf=game.Id=="rfactor2";
        if(game.Id is "iracing" or "ams2" or "pcars2" or "lmu") throw new InvalidOperationException("已定位输入文件，但格式尚未验证；不要分享二进制、存档或单独的校准文件。");
        if (rr ? !Path.GetExtension(name).Equals(".rcs",StringComparison.OrdinalIgnoreCase)
            : rf ? !Is("Controller.JSON")
            : forza ? !(Is(ForzaName) || Is("Profiles") && GameConfig.IsStoreProfile(path))
            : truck ? !Is("controls.sii") : ac ? !Is("controls.ini") : evo ? !Is(EvoName) : acc ? !Is("controls.json") : beam ? !BeamMapName.IsMatch(name) : !InputName.IsMatch(name))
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
        else if (acc) CheckAcc(content);
        else if (rr) CheckRaceRoom(content);
        else if (rf) CheckRfactor(content);
        else if (beam) CheckBeamMap(content);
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
