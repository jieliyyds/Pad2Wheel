using System.Diagnostics;
using System.IO;

namespace G7Pro;

// Everything returned by this class is from the shipped catalog, an enum, or numeric OS metadata.
// Display names, paths, exe names, window titles and user-controlled version strings are not exported.
internal static class SupportDiagnostics
{
    internal static GameProfile Canonical(string id) => id switch
    {
        "fh4" => Profiles.Forza, "ets2" => Profiles.Truck, _ => GameCatalog.Find(id)?.Profile
    };

    internal static string Label(string id) => Canonical(id) is { } game ? $"{game.Name} [{game.Id}]" :
        id == null ? "未知／尚未选择" : "自定义游戏（不导出名称或标识）";

    internal static string VersionText(GameProfile game)
    {
        const string unknown = "未知（没有可核实的本地程序版本）";
        var canon = Canonical(game?.Id);
        string path = game?.Executable;
        // Never look up the network, open settings/saves, execute a file or follow links.
        if (!OperatingSystem.IsWindows() || canon == null || game.Platform == GamePlatform.Unknown ||
            path is not { Length: >= 4 and <= 1024 } || !char.IsAsciiLetter(path[0]) || path[1] != ':' ||
            path[2] != '\\' || path.AsSpan(2).Contains(':')) return unknown;
        try
        {
            if (!string.Equals(path,Path.GetFullPath(path),StringComparison.OrdinalIgnoreCase) ||
                !GameExecutable.IsMatch(canon,path) || new DriveInfo(path[..3]).DriveType != DriveType.Fixed) return unknown;
            var dirs=new Stack<DirectoryInfo>();
            for (var dir=new FileInfo(path).Directory; dir!=null; dir=dir.Parent) dirs.Push(dir);
            foreach(var dir in dirs) if((dir.Attributes & FileAttributes.ReparsePoint)!=0)return unknown;
            var file=new FileInfo(path);
            if(!file.Exists || (file.Attributes & FileAttributes.ReparsePoint)!=0) return unknown;
            var v=FileVersionInfo.GetVersionInfo(path);
            if(v.FileMajorPart==0 && v.FileMinorPart==0 && v.FileBuildPart==0 && v.FilePrivatePart==0) return unknown;
            return $"{v.FileMajorPart}.{v.FileMinorPart}.{v.FileBuildPart}.{v.FilePrivatePart}（所选 EXE 的文件版本，非商店版本号）";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or
            NotSupportedException or System.Security.SecurityException or System.ComponentModel.Win32Exception) { return unknown; }
    }

    internal static string[] Context(GameProfile target,bool saved,bool auto,string source,string exeVersion) =>
    [
        "游戏与配置（明确选择与实际运行分别记录）：",
        $"目标游戏：{Label(target?.Id)}；来源：{source}",
        "发行平台（已保存选择）：" + (saved && target!=null ? GameCatalog.PlatformName(target.Platform) : "未确认平台"),
        "游戏版本：" + (exeVersion ?? "未知（未读取或超时）"),
        "Pad2Wheel 前台白名单：" + (target==null?"未选择目标":target.Allowed?"启用":"关闭") +
            "；目标规则：" + (target == null ? "未知" : target.Executable == null ? "按进程名" : "已指定主程序") +
            "；切换：" + (auto?"自动":"手动") + "（非 HidHide 允许名单，不等于游戏接受输入）"
    ];
}
