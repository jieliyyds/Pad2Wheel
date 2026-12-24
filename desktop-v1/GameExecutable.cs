using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Text.Json;

namespace G7Pro;

internal static partial class GameExecutable
{
    [GeneratedRegex("""(?m)^\s*"(?:path|[0-9]+)"\s+"([^"\r\n]+)"\s*$""", RegexOptions.IgnoreCase)]
    private static partial Regex LibraryEntries();

    internal static bool IsMatch(GameProfile game, string path) => !string.IsNullOrEmpty(path) &&
        LocalPath(path) && GameCatalog.Matches(game,Path.GetFileName(path));

    internal static bool IsTargetMatch(GameProfile game,string path,GamePlatform platform)=>
        IsMatch(game,path)&&GameCatalog.TargetMatches(game,Path.GetFileName(path),platform);
    internal static string TargetHelp(GameProfile game)=>game.Id=="ac"?
        "选择实际比赛程序 acs.exe 或 acs_x86.exe（不是 AssettoCorsa.exe 菜单）。可启动赛道后自动查找。":
        game.Id=="fm2023"?"Steam 与 Xbox App 主程序不同；请选择对应版本。若商店目录不可访问，可用已知进程名模式。":
        "程序名与已知版本不符。请打开游戏再自动查找，或手动添加自定义游戏。";

    internal static bool ValidFileName(string file) => file.Length is > 4 and <= 255 &&
        file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && file.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 &&
        !file.Any(c=>c<32 || "\\/:*?\"<>|".Contains(c));

    private static readonly HashSet<string> NeverOutput = new(StringComparer.OrdinalIgnoreCase)
    {
        "Pad2Wheel.exe","G7Pro.exe","G7Pro.Motion.exe","Pad2Wheel.Matrix.exe",
        "steam.exe","steamwebhelper.exe","EpicGamesLauncher.exe","EADesktop.exe","Origin.exe",
        "UbisoftConnect.exe","upc.exe","EAAntiCheat.GameServiceLauncher.exe","EAAntiCheat.Installer.exe",
        "start_protected_game.exe","EasyAntiCheat.exe","EasyAntiCheat_EOS.exe"
    };
    internal static bool IsManagedLaunch(string name)=>name!=null && NeverOutput.Contains(name);
    internal static bool NeedsExplicitPath(string name)=>GameCatalog.Same(name,"game.exe") || GameCatalog.Same(name,"launcher.exe");

    internal static string SelectFile(string file)
    {
        if (string.IsNullOrEmpty(file) || !LocalPath(file) || !ValidFileName(Path.GetFileName(file)))
            throw new InvalidOperationException("请选择电脑里的游戏主程序（.exe）。");

        string fullPath = Path.GetFullPath(file);
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string name = Path.GetFileName(fullPath);
        if ((!string.IsNullOrEmpty(windows) && fullPath.StartsWith(windows + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) ||
            IsManagedLaunch(name) ||
            !File.Exists(fullPath))
            throw new InvalidOperationException("找不到可用的游戏主程序。请打开游戏后从运行列表选，或浏览游戏安装目录。");
        return fullPath;
    }

    internal static string SelectFileOrShortcut(string file)
    {
        if (string.Equals(Path.GetExtension(file), ".url", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(ShortcutHelp);
        if (!string.Equals(Path.GetExtension(file), ".lnk", StringComparison.OrdinalIgnoreCase))
            return SelectFile(file);
        if (!LocalPath(file) || !File.Exists(file)) throw new InvalidOperationException(ShortcutHelp);
        object shell = null, shortcut = null;
        try
        {
            shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", throwOnError: true));
            shortcut = ((dynamic)shell).CreateShortcut(file);
            string target = ((dynamic)shortcut).TargetPath;
            if (Path.GetFileName(target)?.Equals("steam.exe", StringComparison.OrdinalIgnoreCase) == true)
                throw new InvalidOperationException(ShortcutHelp);
            return SelectFile(target);
        }
        catch (Exception error) when (error is COMException or InvalidOperationException or ArgumentException)
        {
            throw new InvalidOperationException(ShortcutHelp, error);
        }
        finally
        {
            if (shortcut is not null) Marshal.FinalReleaseComObject(shortcut);
            if (shell is not null) Marshal.FinalReleaseComObject(shell);
        }
    }

    private const string ShortcutHelp = "这个快捷方式没有直接指向游戏程序。请先打开游戏，再从正在运行的窗口选择，或浏览游戏安装目录选 .exe。";

    internal sealed record RunningProgram(string Name, string File, string Origin=null)
    {
        public string Label => Origin==null ? Name + "  ·  " + Path.GetFileName(File) : Origin+"  ·  "+Name+"  ·  "+File;
    }

    internal static RunningProgram[] VisiblePrograms()
    {
        var candidates = new Dictionary<string, RunningProgram>(StringComparer.OrdinalIgnoreCase);
        foreach (Process process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    if (process.Id == Environment.ProcessId || process.MainWindowHandle == IntPtr.Zero) continue;
                    string file = SelectFile(process.MainModule?.FileName);
                    string title = process.MainWindowTitle.Trim();
                    if (title.Length == 0) title = Path.GetFileNameWithoutExtension(file);
                    candidates.TryAdd(file, new(title, file));
                }
                catch (Exception error) when (error is InvalidOperationException or Win32Exception or ArgumentException) { }
            }
        }
        return candidates.Values.OrderBy(program => program.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    // Search only bounded, platform-specific install locations and visible game windows.
    // Candidate discovery never enables any game or modifies a platform library.
    internal static RunningProgram[] DiscoverTargets(GameProfile game,GamePlatform platform,
        IEnumerable<string> steamRoots=null, IEnumerable<RunningProgram> visiblePrograms=null,
        IEnumerable<string> xboxRoots=null,string epicManifestDir=null)
    {
        var output = new Dictionary<string,RunningProgram>(StringComparer.OrdinalIgnoreCase);
        foreach(var item in (visiblePrograms??VisiblePrograms()).Where(p=>IsTargetMatch(game,p.File,platform)).Take(100))
            output.TryAdd(item.File,item with {Origin="运行中（平台待核对）"});
        if(platform==GamePlatform.Steam)
            foreach(var path in DiscoverSteamPaths(game,steamRoots))Add(path);
        else if(platform==GamePlatform.Xbox)
        {
            foreach(var library in (xboxRoots??DriveInfo.GetDrives().Where(d=>d.DriveType==DriveType.Fixed).Select(d=>Path.Combine(d.Name,"XboxGames"))).Take(32))
                foreach(var folder in Folders(library).Take(500))
                    Probe(Path.Combine(folder,"Content"));
        }
        else if(platform==GamePlatform.Epic)
        {
            var manifestDir=epicManifestDir??Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "Epic","EpicGamesLauncher","Data","Manifests");
            try
            {
                if(!GameConfigLocations.Safe(manifestDir))return output.Values.OrderBy(x=>x.Name,StringComparer.CurrentCultureIgnoreCase).ToArray();
                foreach(var file in Directory.EnumerateFiles(manifestDir,"*.item").Take(500))
                {
                    try
                    {
                        if(!GameConfigLocations.Safe(file))continue;
                        var info=new FileInfo(file);
                        if(info.Length>1024*1024 || (info.Attributes & FileAttributes.ReparsePoint)!=0)continue;
                        using var json=JsonDocument.Parse(File.ReadAllText(file));
                        if(json.RootElement.TryGetProperty("InstallLocation",out var location)&&location.ValueKind==JsonValueKind.String)
                            Probe(location.GetString());
                    }
                    catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException or ArgumentException){}
                }
            }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException){}
        }
        return output.Values.OrderBy(x=>x.Name,StringComparer.CurrentCultureIgnoreCase).ToArray();
        void Probe(string root)
        {
            if(!LocalPath(root)||!GameConfigLocations.Safe(root))return;
            foreach(var name in GameCatalog.ProcessNames(game).Where(n=>GameCatalog.TargetMatches(game,n,platform)))
            {
                foreach(var part in new[]{"","bin","Win64","Bin64",@"bin\win_x64",@"bin\win64",@"Binaries\Win64"})
                    Add(Path.Combine(root,part,name));
                foreach(var folder in Folders(root).Take(100))Add(Path.Combine(folder,"Binaries","Win64",name));
            }
        }
        void Add(string file)
        {
            if(file==null||!GameConfigLocations.Safe(file))return;
            try{var path=SelectFile(file);if(IsTargetMatch(game,path,platform))output[path]=new(game.Name,path,GameCatalog.PlatformName(platform)+" 安装库候选");}
            catch(Exception error) when(error is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException){}
        }
    }

    internal static string Discover(GameProfile game, IEnumerable<string> steamRoots = null)
    {
        var matches=DiscoverSteamPaths(game,steamRoots);
        return matches.Length==1 ? matches[0] : null;
    }
    internal static string[] DiscoverSteamPaths(GameProfile game,IEnumerable<string> steamRoots=null)
    {
        var names=GameCatalog.ProcessNames(game).Where(n=>GameCatalog.TargetMatches(game,n,GamePlatform.Steam)).ToArray();
        if(names.Length==0)return [];
        string[] roots = (steamRoots ?? DefaultRoots()).Distinct(StringComparer.OrdinalIgnoreCase).Take(32).ToArray();
        var candidates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string library in roots.Concat(roots.SelectMany(ReadLibraries)).Distinct(StringComparer.OrdinalIgnoreCase).Take(64))
        {
            if (!LocalPath(library)) continue;
            string common = Path.Combine(library, "steamapps", "common");
            foreach (string folder in Folders(common).Take(500))
            {
                foreach(string name in names)
                {
                    foreach (string location in new[] { "", @"bin\win_x64", @"bin\win64", "bin", "Bin64", "Win64",
                        @"Game\x64", @"Game\x64dxvk", @"Binaries\Win64" })
                        Add(Path.Combine(folder, location, name));
                    foreach (string project in Folders(folder).Take(100))
                        Add(Path.Combine(project, "Binaries", "Win64", name));
                }
                if (candidates.Count>=100) return candidates.Order(StringComparer.OrdinalIgnoreCase).Take(100).ToArray();
            }
        }
        return candidates.Order(StringComparer.OrdinalIgnoreCase).Take(100).ToArray();

        void Add(string file)
        {
            if (GameConfigLocations.Safe(file)&&File.Exists(file)) candidates.Add(Path.GetFullPath(file));
        }
    }

    private static IEnumerable<string> DefaultRoots() => GameConfig.SteamRoots().Concat(
        DriveInfo.GetDrives().Where(drive => drive.DriveType == DriveType.Fixed)
            .SelectMany(drive => new[] { Path.Combine(drive.Name, "SteamLibrary"), Path.Combine(drive.Name, "Steam") }));

    private static IEnumerable<string> ReadLibraries(string root)
    {
        if (!LocalPath(root)) return [];
        string file = Path.Combine(root, "steamapps", "libraryfolders.vdf");
        try
        {
            if(!GameConfigLocations.Safe(file))return [];
            var info = new FileInfo(file);
            if (!info.Exists || info.Length > 1024 * 1024) return [];
            return LibraryEntries().Matches(File.ReadAllText(file)).Select(match => match.Groups[1].Value.Replace(@"\\", @"\"))
                .Where(LocalPath).Select(Path.GetFullPath).ToArray();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { return []; }
    }

    private static bool LocalPath(string value) => value is {Length:>=3} && char.IsAsciiLetter(value[0]) &&
        value[1] == ':' && value[2] is '\\' or '/' && Path.IsPathFullyQualified(value);

    private static IEnumerable<string> Folders(string path)
    {
        try { return GameConfigLocations.Safe(path)?Directory.GetDirectories(path).Where(GameConfigLocations.Safe):[]; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return []; }
    }
}
