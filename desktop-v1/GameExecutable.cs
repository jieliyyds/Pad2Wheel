using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace G7Pro;

internal static partial class GameExecutable
{
    [GeneratedRegex("""(?m)^\s*"(?:path|[0-9]+)"\s+"([^"\r\n]+)"\s*$""", RegexOptions.IgnoreCase)]
    private static partial Regex LibraryEntries();

    internal static bool IsMatch(GameProfile game, string path) => !string.IsNullOrEmpty(path) &&
        LocalPath(path) && string.Equals(Path.GetFileName(path), game.Process, StringComparison.OrdinalIgnoreCase);

    internal static bool ValidFileName(string file) => file.Length is > 4 and <= 255 &&
        file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && file.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;

    internal static bool IsManagedLaunch(string name) =>
        string.Equals(name, "Pad2Wheel.exe", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(name, "G7Pro.exe", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(name, "G7Pro.Motion.exe", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(name, "Pad2Wheel.Matrix.exe", StringComparison.OrdinalIgnoreCase);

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
        object shortcut = null;
        try
        {
            // Read Unicode target data, not a WScript automation path localized to the system ANSI codepage.
            // Never resolve a network target, run a shortcut, or pass its command-line arguments anywhere.
            var clsid = new Guid("00021401-0000-0000-C000-000000000046");
            shortcut = Activator.CreateInstance(Type.GetTypeFromCLSID(clsid, throwOnError: true));
            ((System.Runtime.InteropServices.ComTypes.IPersistFile)shortcut).Load(Path.GetFullPath(file), 0); // STGM_READ
            var path = new StringBuilder(32768);
            ((ILocalLinkPathW)shortcut).GetPath(path, path.Capacity, IntPtr.Zero, 4); // SLGP_RAWPATH (no resolution)
            string target = path.ToString();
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
        }
    }

    // Only the first IShellLinkW vtable slot after IUnknown is needed for a read-only target.
    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ILocalLinkPathW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int capacity, IntPtr data, uint flags);
    }

    private const string ShortcutHelp = "这个快捷方式没有直接指向游戏程序。请先打开游戏，再从正在运行的窗口选择，或浏览游戏安装目录选 .exe。";

    internal sealed record RunningProgram(string Name, string File)
    {
        public string Label => Name + "  ·  " + Path.GetFileName(File);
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

    internal static string Discover(GameProfile game, IEnumerable<string> steamRoots = null)
    {
        if (string.IsNullOrEmpty(game.Process)) return null;
        string[] roots = (steamRoots ?? DefaultRoots()).ToArray();
        var candidates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string library in roots.Concat(roots.SelectMany(ReadLibraries)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!LocalPath(library)) continue;
            string common = Path.Combine(library, "steamapps", "common");
            foreach (string folder in Folders(common))
            {
                foreach (string location in new[] { "", @"bin\win_x64", @"bin\win64", "bin", @"Binaries\Win64" })
                    Add(Path.Combine(folder, location, game.Process));
                foreach (string project in Folders(folder))
                    Add(Path.Combine(project, "Binaries", "Win64", game.Process));
                if (candidates.Count > 1) return null;
            }
        }
        return candidates.SingleOrDefault();

        void Add(string file)
        {
            if (File.Exists(file)) candidates.Add(Path.GetFullPath(file));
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
            var info = new FileInfo(file);
            if (!info.Exists || info.Length > 1024 * 1024) return [];
            return LibraryEntries().Matches(File.ReadAllText(file)).Select(match => match.Groups[1].Value.Replace(@"\\", @"\"))
                .Where(LocalPath).Select(Path.GetFullPath).ToArray();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { return []; }
    }

    private static bool LocalPath(string value) => value.Length >= 3 && char.IsAsciiLetter(value[0]) &&
        value[1] == ':' && value[2] is '\\' or '/' && Path.IsPathFullyQualified(value);

    private static IEnumerable<string> Folders(string path)
    {
        try { return Directory.GetDirectories(path); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return []; }
    }
}
