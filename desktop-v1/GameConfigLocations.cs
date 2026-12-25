using System.IO;
using System.Runtime.InteropServices;
namespace G7Pro;

// Read-only locations. Never pass installation resources or unknown formats to a writer or exporter.
internal static class GameConfigLocations
{
    internal sealed record Location(string Path,string Kind,string Format,string Platform,bool Hint=false)
    {
        internal bool Player=>Kind.StartsWith("玩家输入配置",StringComparison.Ordinal);
        public string Label => $"{Kind} · {Format} · {Platform}  {Path}";
    }
    private static readonly HashSet<string> Known=new(StringComparer.Ordinal)
    { "fh4","ac","acc","acevo","ets2","ats","beamng","fh5","fh6","fm2023","iracing","ams2","rfactor2","raceroom","dirt2","dirtrally","dirt4","eawrc","lmu","pcars2" };
    internal static bool Supported(GameProfile game)=>Known.Contains(game.Id);
    internal static string Status(GameProfile game)=>game.Id switch
    {
        "fh4"=>"返回游戏配置页，点“写入游戏配置…”预览及备份；Steam 曾真机验证，Xbox 尚未验证。完整原生 Xbox 经典预设未独立确认。",
        "ets2"=>"返回游戏配置页，点“写入游戏配置…”预览及备份。完整原生 Xbox 经典预设与新增路径未真机确认。",
        "raceroom"=>"在游戏保存已使用的控制方案；可定位玩家 RCS 并私下分享。原生 Xbox 经典模板未验证。",
        "rfactor2"=>"游戏保存退出后定位当前 Controller.JSON；可私下分享。预设目录不是玩家配置；原生 Xbox 经典模板未验证。",
        "beamng"=>"设置 → 控制中先保留原手柄键位、尝试单独绑定转向；定位玩家差异文件（非默认映射），只读分享。",
        "iracing"=>"已知控制器输入和校准是两份配套文件；在游戏设置中完成校准。当前仅定位，不解析或写入原文件。",
        "ams2" or "pcars2"=>"游戏保存控制器设置后退出，再定位 SAV；仅定位，不解析或写入原文件。",
        "lmu"=>"官方确认玩家控制文件的位置；游戏保存后重新查找。目前仅定位，不读取多文件中的原始内容。",
        "fh5"=>"Steam 有玩家保存文件路径实证；可从明确 vJoy 自定义方向盘布局导出转向候选及备份，不自动写入。Xbox App 玩家路径未确认，不读取 WGS；不代表原生 Xbox 经典或实机兼容。",
        _=>"仅定位文件；原生 Xbox 经典模板未验证，尚无本版本游戏实测。"
    };
    [DllImport("shell32.dll", ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int SHGetKnownFolderPath(in Guid id,uint flags,IntPtr token,out IntPtr path);
    internal static string SavedGamesPath()
    {
        if(!OperatingSystem.IsWindows())return null;
        Guid id=new("4C5C32FF-BB9D-43B0-B5B4-2D72E54EAAA4");
        IntPtr p=IntPtr.Zero;
        try { return SHGetKnownFolderPath(in id,0x4000,IntPtr.Zero,out p)==0?Marshal.PtrToStringUni(p):null; }
        finally { if(p!=IntPtr.Zero)Marshal.FreeCoTaskMem(p); }
    }
    internal static Location[] Hints(GameProfile game)
    {
        var doc=Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        var local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var saved=SavedGamesPath()??Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"Saved Games");
        var known=new List<Location>();
        void Hint(string path,string format,string label="PC 常见目录")
        {
            bool exists=Safe(path)&&(File.Exists(path)||Directory.Exists(path));
            known.Add(new(path,exists?"目录或文件存在（未确认玩家配置）":"常见位置（未找到/待确认）",format,label,true));
        }
        string Install(string suffix)
        {
            string root=ConfirmedInstallRoot(game);
            return root==null?"<已选游戏安装目录>/"+suffix:Path.Combine(root,suffix.Replace('/',Path.DirectorySeparatorChar));
        }
        switch(game.Id)
        {
            case "fh4":
                if(game.Platform is GamePlatform.Steam or GamePlatform.Unknown)
                    foreach(var path in SteamFallbackPaths("1293830",GameConfig.SteamRoots()))
                        Hint(path,"输入 XML 或实际用户目录（若未保存配置先在游戏内保存）","Steam");
                if(game.Platform is GamePlatform.Xbox or GamePlatform.Unknown)Hint(Path.Combine(local,"Packages","Microsoft.SunriseBaseGame_8wekyb3d8bbwe","TempState","scratch","User_PCLocalStorageDirectory","ConnectedStorage","InputTranslationManager"),"输入目录，勿选 WGS/LastUsedProfile","Xbox App");
                break;
            case "ac":Hint(Path.Combine(doc,"Assetto Corsa","cfg","controls.ini"),"INI");break;
            case "acc":Hint(Path.Combine(doc,"Assetto Corsa Competizione","Config","controls.json"),"JSON");break;
            case "acevo":Hint(Path.Combine(saved,"ACE"),"input_devices.inputdeviceconfiguration（只读）");Hint(Path.Combine(doc,"ACE"),"旧版");break;
            case "ets2":case "ats":
                var folder=game.Id=="ets2"?"Euro Truck Simulator 2":"American Truck Simulator";
                foreach(var name in new[]{"profiles","steam_profiles"})Hint(Path.Combine(doc,folder,name),"档案内 controls.sii");break;
            case "beamng":Hint(Path.Combine(local,"BeamNG","BeamNG.drive.ini"),"启动器 userFolder 设置");Hint(Path.Combine(local,"BeamNG","BeamNG.drive","current","settings","inputmaps"),"*.diff JSON");Hint(Path.Combine(local,"BeamNG.drive"),"旧版目录");break;
            case "iracing":Hint(Path.Combine(doc,"iRacing"),"controls.cfg + joyCalib.yaml");break;
            case "ams2":Hint(Path.Combine(doc,"Automobilista 2","savegame"),"<数字档案>/automobilista 2/profiles/default.controllersettings.v1.03.sav（只读）");break;
            case "pcars2":Hint(Path.Combine(doc,"Project CARS 2","savegame"),"<数字档案>/project cars 2/profiles/default.controllersettings.v1.03.sav（只读）");break;
            case "lmu":Hint(Install("UserData/player"),"current controls.json / direct input.json / keyboard.json / gamepad.json（只读定位，非通用模板）");break;
            case "raceroom":Hint(Path.Combine(doc,"My Games","SimBin","RaceRoom Racing Experience","UserData","ControlSet"),"*.rcs");break;
            case "rfactor2":Hint(Install("UserData/player/Controller.JSON"),"玩家 JSON");break;
            case "fh5":case "fh6":
                if(game.Id=="fh5" && game.Platform==GamePlatform.Steam)
                    foreach(var path in SteamFallbackPaths("1551360",GameConfig.SteamRoots()))
                        Hint(path.Replace("InputTranslationManager_Profiles.Profiles","InputTranslationManager.Profiles"),"玩家报告路径，可含数字子目录；先在游戏里保存自定义轮盘布局","Steam");
                Hint(Install("media/inputmappingprofiles.zip"),"安装资源 ZIP，非玩家文件",GameCatalog.PlatformName(game.Platform));
                if(game.Id=="fh6")Hint(Install("media/inputmappingprofiles"),"安装资源 XML",GameCatalog.PlatformName(game.Platform));break;
            case "fm2023":Hint(Install("media/base/inputmappingprofiles"),"安装资源 XML，非玩家文件",GameCatalog.PlatformName(game.Platform));break;
            case "dirt2":case "dirtrally":case "dirt4":Hint(Install("input/devices/device_defines.xml"),"安装设备定义 XML，非玩家文件");break;
            case "eawrc":Hint(Install("WRC/Content/input/Windows/devices/device_defines.xml"),"安装资源 XML，非玩家文件");Hint(Install("WRC/Content/input/Windows/actionmaps"),"安装资源 XML");break;
        }
        if(game.Platform==GamePlatform.Xbox && (game.Id is "fh5" or "fh6" or "fm2023"))
        {
            string name=game.Id=="fh5"?"Forza Horizon 5":game.Id=="fh6"?"Forza Horizon 6":"Forza Motorsport";
            foreach(var drive in DriveInfo.GetDrives().Where(x=>x.DriveType==DriveType.Fixed))
                Hint(Path.Combine(drive.Name,"XboxGames",name,"Content","media"),"安装资源目录，非玩家文件","Xbox App");
        }
        return known.ToArray();
    }
    // Real bounded Steam account directories are more useful than a non-openable
    // placeholder. Never guess an account or mark a candidate as a verified profile.
    internal static string[] SteamFallbackPaths(string appId,IEnumerable<string> roots)
    {
        var paths=new List<string>();
        foreach(string root in roots.Where(Safe).Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase).Take(16))
        {
            var wd=Path.Combine(root,"userdata");
            var accounts=Array.Empty<string>();
            if(Safe(wd))
                try{accounts=Directory.EnumerateDirectories(wd).Take(100).Where(d=>Path.GetFileName(d).All(char.IsAsciiDigit)&&Safe(d)).ToArray();}
                catch(Exception e)when(e is IOException or UnauthorizedAccessException){}
            if(accounts.Length==0)paths.Add(wd);
            foreach(var account in accounts)
                paths.Add(Path.Combine(account,appId,"remote","InputTranslationManager_Profiles.Profiles"));
        }
        return paths.Count>0?paths.Distinct(StringComparer.OrdinalIgnoreCase).Take(100).ToArray():
            ["<Steam>/userdata/<账号>/"+appId+"/remote/InputTranslationManager_Profiles.Profiles"];
    }
    internal static Location[] MissingPlayerHints(Location[] found,Func<Location[]> hints)=>
        found.Any(x=>x.Player&&!x.Hint)?[]:hints();

    internal static string ExistingFolder(string path)
    {
        if(string.IsNullOrWhiteSpace(path)||!Path.IsPathFullyQualified(path)||path.StartsWith(@"\")||path.StartsWith("//"))return null;
        if(Safe(path)&&Directory.Exists(path))return path;
        for(string parent=Path.GetDirectoryName(path);parent!=null;parent=Path.GetDirectoryName(parent))
            if(Safe(parent)&&Directory.Exists(parent))return parent;
        return null;
    }

    private static string ConfirmedInstallRoot(GameProfile game)
    {
        string exe=game.Executable;
        if(!Safe(exe)||!File.Exists(exe)||!GameCatalog.Matches(game,Path.GetFileName(exe)))return null;
        string start=Path.GetDirectoryName(exe);
        for(string p=start;p!=null;p=Path.GetDirectoryName(p))
        {
            if(Path.GetFileName(Path.GetDirectoryName(p))?.Equals("common",StringComparison.OrdinalIgnoreCase)==true||
               Path.GetFileName(p).Equals("Content",StringComparison.OrdinalIgnoreCase))return p;
        }
        // Manual/Epic install: only strip conventional bin directory segments,
        // and WRC project/Binaries/Win64 where its official resource path starts.
        string root=start;
        for(int i=0;i<3&&root!=null;i++)
        {
            string name=Path.GetFileName(root);
            if(name.Equals("bin",StringComparison.OrdinalIgnoreCase)||name.Equals("Bin64",StringComparison.OrdinalIgnoreCase)||
               name.Equals("Win64",StringComparison.OrdinalIgnoreCase)||name.Equals("Binaries",StringComparison.OrdinalIgnoreCase)||
               game.Id=="eawrc"&&name.Equals("WRC",StringComparison.OrdinalIgnoreCase))
                root=Path.GetDirectoryName(root);
            else break;
        }
        return Safe(root)?root:null;
    }

    internal static Location[] Discover(GameProfile game)
    {
        var docs=Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        var home=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var result=new List<Location>();
        if(game.Id is "fh4" or "ac" or "acc" or "acevo" or "ets2" or "ats" or "beamng")
            result.AddRange(GameProfileShare.Discover(game).Where(x=>game.Id!="fh4" ||
                game.Platform is not (GamePlatform.Steam or GamePlatform.Xbox) ||
                (game.Platform==GamePlatform.Steam ? x.Platform=="Steam":x.Platform.StartsWith("Xbox",StringComparison.Ordinal)))
                .Select(x=>new Location(x.Path,"玩家输入配置","既有识别格式",x.Platform)));
        var installs=new List<(string Path,string Label)>();
        if(!string.IsNullOrEmpty(game.Executable)&&Safe(game.Executable)&&GameCatalog.Matches(game,Path.GetFileName(game.Executable)))
            installs.Add((game.Executable,"已选主程序（平台待核对）"));
        if((game.Id is "fh5" or "fh6" or "fm2023" or "rfactor2" or "lmu" or "dirt2" or "dirtrally" or "dirt4" or "eawrc") &&
           (game.Platform is GamePlatform.Steam or GamePlatform.Xbox or GamePlatform.Epic))
            installs.AddRange(GameExecutable.DiscoverTargets(game,game.Platform,visiblePrograms:[]).Select(x=>(x.File,x.Origin??"平台待核对")));
        var xboxRoots=new List<string>();
        if(game.Platform==GamePlatform.Xbox && (game.Id is "fh5" or "fh6" or "fm2023"))
        {
            string name=game.Id=="fh5"?"Forza Horizon 5":game.Id=="fh6"?"Forza Horizon 6":"Forza Motorsport";
            foreach(var drive in DriveInfo.GetDrives().Where(d=>d.DriveType==DriveType.Fixed))
                xboxRoots.Add(Path.Combine(drive.Name,"XboxGames",name,"Content"));
        }
        result.AddRange(DiscoverAdditional(game,docs,home,installs,xboxRoots));
        if(game.Platform==GamePlatform.Steam && (game.Id is "fh5" or "fm2023"))
            result.AddRange(DiscoverForzaCommunity(game,GameConfig.SteamRoots(),Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)));
        return result.DistinctBy(x=>x.Path,StringComparer.OrdinalIgnoreCase).OrderByDescending(x=>x.Player).Take(100).ToArray();
    }
    // Weak evidence is never promoted into Player=true and never passed to the
    // existing FH4 writer or sharing parser. Check only exact known local paths.
    internal static Location[] DiscoverForzaCommunity(GameProfile game,IEnumerable<string> steamRoots,string localData)
    {
        if(game.Platform!=GamePlatform.Steam)return [];
        var result=new List<Location>();
        void Clue(string path,string format,string label,bool directory=false)
        {
            bool exists=Safe(path)&&(directory?Directory.Exists(path):File.Exists(path));
            result.Add(new(path,exists?"社区线索存在（格式及可写性未验证）":"社区线索（未找到，格式未验证）",format,label,!exists));
        }
        if(game.Id=="fh5")
        {
            foreach(string root in steamRoots.Where(Safe).Distinct(StringComparer.OrdinalIgnoreCase).Take(16))
            {
                string userdata=Path.Combine(root,"userdata");
                if(!Safe(userdata))continue;
                try
                {
                    foreach(string account in Directory.EnumerateDirectories(userdata).Take(100)
                        .Where(d=>Path.GetFileName(d).All(char.IsAsciiDigit)&&Safe(d)))
                    {
                        string app=Path.Combine(account,"1551360");
                        if(!Safe(app)||!Directory.Exists(app))continue;
                        string remote=Path.Combine(app,"remote");
                        Clue(Path.Combine(remote,"InputTranslationManager_Profiles.Profiles"),
                            "由 FH4 同名结构及 FH5 appid 推断，非玩家实测证据","Steam");
                        if(Safe(remote)&&Directory.Exists(remote))
                        {
                            // Granite Devices player posts 75/77 (Apr 2023) describe
                            // Steam appid=1551360 remote/<numeric>/InputTranslationManager.Profiles.
                            foreach(string candidate in Directory.EnumerateDirectories(remote).Take(100)
                                .Where(path=>Safe(path)&&Path.GetFileName(path).All(char.IsAsciiDigit)).Prepend(remote))
                            {
                                string dot=Path.Combine(candidate,"InputTranslationManager.Profiles");
                                string under=Path.Combine(candidate,"InputTranslationManager_Profiles.Profiles");
                                if(File.Exists(dot))Clue(dot,"FH5 玩家报告点号文件名，结构待本机核对","Steam");
                                if(candidate!=remote&&File.Exists(under))Clue(under,"下划线变体待本机核对","Steam");
                                if(result.Count>=100)break;
                            }
                        }
                    }
                }
                catch(Exception e)when(e is IOException or UnauthorizedAccessException){}
            }
            if(result.Count==0)foreach(var path in SteamFallbackPaths("1551360",steamRoots))
                Clue(path.Replace("InputTranslationManager_Profiles.Profiles","InputTranslationManager.Profiles"),"FH5 玩家报告的路径线索或实际 Steam 用户目录，可含数字子目录","Steam");
        }
        if(game.Id=="fm2023"&&Path.IsPathFullyQualified(localData??""))
            Clue(Path.Combine(localData,"Microsoft.ForzaMotorsport","User_SteamLocalStorageDirectory","ConnectedStorage","InputTranslationManager"),
                "玩家帖明确目录，未确认输入 XML；不读 LastUsedProfile","Steam",true);
        return result.Take(100).ToArray();
    }

    internal static Location[] DiscoverAdditional(GameProfile game,string docs,string home,
        IEnumerable<(string Path,string Label)> installs,IEnumerable<string> xboxRoots)
    {
        var result=new List<Location>();
        void Add(string path,string kind,string format,string label,bool directory=false)
        {
            if(result.Count>=100||!Safe(path))return;
            try { if(directory?Directory.Exists(path):File.Exists(path)) result.Add(new(path,kind,format,label)); }
            catch(IOException){} catch(UnauthorizedAccessException){}
        }
        IEnumerable<string> Dirs(string path)
        {
            if(!Safe(path))return [];
            try{return Directory.EnumerateDirectories(path).Take(100).Where(Safe).ToArray();}
            catch(IOException){return [];}catch(UnauthorizedAccessException){return [];}
        }
        IEnumerable<string> Files(string path,string pattern)
        {
            if(!Safe(path))return [];
            try{return Directory.EnumerateFiles(path,pattern,SearchOption.TopDirectoryOnly).Take(100).Where(Safe).ToArray();}
            catch(IOException){return [];}catch(UnauthorizedAccessException){return [];}
        }
        foreach(var d in new[]{docs,string.IsNullOrEmpty(home)?"":Path.Combine(home,"Documents")}.Where(Safe).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if(game.Id=="iracing")
                foreach(var name in new[]{"controls.cfg","joyCalib.yaml"})
                    Add(Path.Combine(d,"iRacing",name),"玩家输入配置（成对）",Path.GetExtension(name).TrimStart('.'),"PC 文档");
            if(game.Id=="ams2")
                foreach(var profile in Dirs(Path.Combine(d,"Automobilista 2","savegame")).Where(p=>Path.GetFileName(p).All(char.IsAsciiDigit)))
                    Add(Path.Combine(profile,"automobilista 2","profiles","default.controllersettings.v1.03.sav"),"玩家输入配置（禁止写入）","SAV 专有格式","PC 文档");
            if(game.Id=="pcars2")
                foreach(var profile in Dirs(Path.Combine(d,"Project CARS 2","savegame")).Where(p=>Path.GetFileName(p).All(char.IsAsciiDigit)))
                    Add(Path.Combine(profile,"project cars 2","profiles","default.controllersettings.v1.03.sav"),"玩家输入配置（禁止写入）","SAV 专有格式","PC 文档");
            if(game.Id=="raceroom")
                foreach(var path in Files(Path.Combine(d,"My Games","SimBin","RaceRoom Racing Experience","UserData","ControlSet"),"*.rcs"))
                    Add(path,"玩家输入配置","RCS 未验证格式","PC 文档");
        }
        // Only these games have source-backed install-relative paths. Walk at most
        // four ancestors of the identified game executable to support Bin64/Binaries.
        void Install(string root,string label)
        {
            if(!Safe(root))return;
            if(game.Id is "fh5" or "fh6")
            {
                Add(Path.Combine(root,"media","inputmappingprofiles.zip"),"安装原生资源（只读，非玩家配置）","ZIP",label);
                if(game.Id=="fh6")Add(Path.Combine(root,"media","inputmappingprofiles"),"安装原生资源目录（只读）","XML",label,true);
            }
            if(game.Id=="fm2023")Add(Path.Combine(root,"media","base","inputmappingprofiles"),"安装原生资源目录（只读）","XML",label,true);
            if(game.Id=="rfactor2")Add(Path.Combine(root,"UserData","player","Controller.JSON"),"玩家输入配置","JSON",label);
            if(game.Id=="lmu")
                foreach(string name in new[]{"current controls.json","direct input.json","keyboard.json","gamepad.json"})
                    Add(Path.Combine(root,"UserData","player",name),"玩家输入配置（仅定位）","控制器 JSON，结构待验证",label);
            if(game.Id is "dirt2" or "dirtrally" or "dirt4")
                Add(Path.Combine(root,"input","devices","device_defines.xml"),"安装设备定义（只读，非玩家配置）","XML",label);
            if(game.Id=="eawrc")
            {
                Add(Path.Combine(root,"WRC","Content","input","Windows","devices","device_defines.xml"),"安装设备定义（只读，非玩家配置）","XML",label);
                Add(Path.Combine(root,"WRC","Content","input","Windows","actionmaps"),"安装动作映射目录（只读）","XML",label,true);
            }
        }
        foreach(var (exe,label) in installs.Take(100))
        {
            if(!Safe(exe)||!File.Exists(exe)||!GameCatalog.Matches(game,Path.GetFileName(exe)))continue;
            string root=Path.GetDirectoryName(exe);
            for(int depth=0;depth<4&&root!=null;depth++,root=Path.GetDirectoryName(root))
            {
                int before=result.Count;
                Install(root,label);
                if(result.Count>before)break;
            }
        }
        if(game.Platform==GamePlatform.Xbox && (game.Id is "fh5" or "fh6" or "fm2023"))
            foreach(var root in xboxRoots.Take(32))Install(root,"Xbox App 已知安装布局");
        return result.DistinctBy(x=>x.Path,StringComparer.OrdinalIgnoreCase).OrderByDescending(x=>x.Player).Take(100).ToArray();
    }
    internal static bool Safe(string path)
    {
        if(string.IsNullOrWhiteSpace(path)||path.Any(char.IsControl)||path.StartsWith(@"\")||path.StartsWith("//")||!Path.IsPathFullyQualified(path))return false;
        if(OperatingSystem.IsWindows()&&(path.Length<3||!char.IsAsciiLetter(path[0])||path[1]!=':'||path.AsSpan(2).Contains(':')))return false;
        try
        {
            var full=Path.GetFullPath(path);var root=Path.GetPathRoot(full);
            if(string.IsNullOrEmpty(root)||OperatingSystem.IsWindows()&&new DriveInfo(root).DriveType!=DriveType.Fixed)return false;
            if(full[root.Length..].Split([Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar],StringSplitOptions.RemoveEmptyEntries).Any(p=>p.Equals("wgs",StringComparison.OrdinalIgnoreCase)))return false;
            var stack=new Stack<string>();for(string p=full;p!=null;p=Path.GetDirectoryName(p))stack.Push(p);
            while(stack.TryPop(out var p))if((File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0)return false;
            return true;
        }
        catch(Exception e)when(e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException){return false;}
    }
}
