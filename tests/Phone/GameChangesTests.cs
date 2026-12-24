using System.Text;
using System.Xml.Linq;
namespace G7Pro;

internal static partial class Verification
{
    private sealed class Rules(HideRules state) : IHideRules
    {
        public HideRules State = state;
        public HideRules Read() => State;
        public void Active(bool value) => throw new Exception("unexpected activation");
        public void Inverse(bool value) => throw new Exception("unexpected mode");
        public void Devices(string[] values) => throw new Exception("unexpected devices");
        public void Apps(string[] values) => throw new Exception("unexpected apps");
        public void Dispose() { }
    }
    private static void TestGameCatalog()
    {
        var root=Path.Combine(Path.GetTempPath(),"P2W-catalog-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var empty=new Profiles(root);
            Require(empty.Games.Count==2+GameCatalog.Entries.Count && empty.Games[0]==(Profiles.Forza with{Allowed=false}) &&
                empty.Games[1]==(Profiles.Truck with{Allowed=false}) && empty.Games.All(g=>!g.Allowed),"new installation has no enabled game defaults");
            Require(Directory.EnumerateFiles(root).Select(Path.GetFileName).SequenceEqual(["game-defaults-v2"]) && new Profiles(root).Games.All(g=>!g.Allowed),"fresh opt-in mode persists without game files");
            string startup=Path.Combine(root,"startup-trace-only");Directory.CreateDirectory(startup);
            File.WriteAllText(Path.Combine(startup,"g7pro-trace.txt"),"2026-12-24 01:00:00 PID=123 desktop started");
            File.WriteAllText(Path.Combine(startup,"unrelated.txt"),"not configuration");
            File.WriteAllText(Path.Combine(startup,"settings.json"),"{bad");
            var startupProfiles=new Profiles(startup);
            Require(startupProfiles.Games.All(g=>!g.Allowed) && File.Exists(Path.Combine(startup,"game-defaults-v2")) &&
                new Profiles(startup).Games.All(g=>!g.Allowed),"production startup trace, unrelated and corrupt settings are fresh opt-in, including restart");
            string oldSettings=Path.Combine(root,"old-valid-settings");Directory.CreateDirectory(oldSettings);
            File.WriteAllText(Path.Combine(oldSettings,"settings.json"),"""{"Schema":1,"Preferences":{"Hotkey":"H","Selected":"fh4","AutoSwitch":true}}""");
            var legacyDefaults=new Profiles(oldSettings);
            Require(legacyDefaults.Games.Single(g=>g.Id=="fh4").Allowed && legacyDefaults.Games.Single(g=>g.Id=="ets2").Allowed &&
                legacyDefaults.Games.Count(g=>g.Allowed)==2 && !File.Exists(Path.Combine(oldSettings,"game-defaults-v2")),
                "1.3.3 legacy settings retain only two implicit defaults; no new catalog permission");
            var all=GameCatalog.Entries.SelectMany(e=>e.Processes).ToArray();
            Require(all.Distinct(StringComparer.OrdinalIgnoreCase).Count()==all.Length &&
                all.All(p=>GameExecutable.ValidFileName(p)&&!GameExecutable.IsManagedLaunch(p)),"unique exact safe process names");
            Require(new Routing(empty.Games.ToArray(),true,"fh4").Match("ForzaHorizon4.exe")==null,"fresh defaults cannot route before user enables them");
            var route=new Routing(empty.Games.Select(g=>g with{Allowed=true}).ToArray(),true,"fh4");
            foreach(var entry in GameCatalog.Entries)
                foreach(var process in entry.Processes)
                    Require((GameCatalog.EditionMatches(entry.Profile,process,entry.Profile.Platform) ? route.Match(process.ToUpperInvariant())?.Id==entry.Profile.Id : route.Match(process.ToUpperInvariant())==null) &&
                        route.Match("x"+process)==null,"all exact known aliases match one preset only");
            foreach(var process in new[]{"steam.exe","EAAntiCheat.GameServiceLauncher.exe","start_protected_game.exe",
                "launcher.exe","game.exe","BeamNG.drive.exe","CarX Street Launcher.exe","iRacingUI.exe","Content Manager.exe",
                "rFactor2 Dedicated.exe","acShowroom.exe","unknown.exe","","acs.exe.bak"})
                Require(route.Match(process)==null,"non-game and unlisted foreground cannot output");
            // Generic names are never defaults, and an old user-confirmed exact path is not broken.
            foreach(string generic in new[]{"game.exe","launcher.exe"})
            {
                string exact=Path.Combine(root,generic);
                var oldGeneric=Profiles.Forza with{Id=Guid.NewGuid().ToString("N"),Name="Existing generic",Process=generic,Executable=exact};
                var genericRouting=new Routing([oldGeneric],true,oldGeneric.Id);
                Require(genericRouting.Match(generic,()=>exact)==oldGeneric && genericRouting.Match(generic,()=>exact+".wrong")==null && genericRouting.Match(generic)==null,
                    "explicit generic-name path retained; no same-name substitution");
                Require(new Routing([oldGeneric with{Executable=null}],true,oldGeneric.Id).Match(generic,()=>exact)==null,"unqualified generic filename cannot output");
                if(OperatingSystem.IsWindows())
                {
                    File.WriteAllText(Path.Combine(root,"game-"+oldGeneric.Id+".json"),Profiles.Json(oldGeneric));
                    var retained=new Profiles(root).Games.Single(g=>g.Id==oldGeneric.Id);
                    Require(retained==oldGeneric && new Routing([retained],true,retained.Id).Match(generic,()=>exact)==retained,"legacy generic exact path survives migration");
                }
            }
            var ac=empty.Games.Single(g=>g.Id=="ac") with{Allowed=true};
            var manual=route with{Auto=false,Selected=ac.Id};
            Require(manual.Match("acs.exe")?.Id==ac.Id && manual.Match("AssettoCorsa.exe")?.Id==ac.Id &&
                manual.Match("ForzaHorizon5.exe")==null,"one selected logical game accepts exact aliases only");
            Require(Routing.TargetChanged(ac.Id,"AssettoCorsa.exe",ac.Id,"acs.exe") &&
                !Routing.TargetChanged(ac.Id,"ACS.EXE",ac.Id,"acs.exe") &&
                Routing.TargetChanged(ac.Id,"acs.exe","",""),"alias handoff resets output gate");
            string pinned=OperatingSystem.IsWindows()?@"C:\Games\Assetto Corsa\acs.exe":"/games/Assetto Corsa/acs.exe";
            var bound=ac with{Executable=pinned};
            var pathRules=new Routing([bound],true,ac.Id);
            Require(pathRules.Match("acs.exe",()=>pinned)==bound &&
                pathRules.Match("acs.exe",()=>pinned+".other")==null && pathRules.Match("acs.exe")==null &&
                pathRules.Match("AssettoCorsa.exe",()=>pinned)==null,"saved path pin cannot route other aliases or folders");
            var collision=Profiles.Forza with{Id=Guid.NewGuid().ToString("N"),Process="acs_x86.exe"};
            Require(new Routing([ac,collision],true,ac.Id).Match("acs_x86.exe")==null &&
                    new Routing([ac,collision with{Allowed=false}],true,ac.Id).Match("acs_x86.exe")==null,"ambiguous process rejects output");
            bool duplicate=false;
            try{empty.Save(collision);}catch(InvalidOperationException){duplicate=true;}
            Require(duplicate,"duplicate alias cannot be saved");
            empty.Save(ac with{Allowed=false,Range=540,Deadzone=2.5});
            var reloaded=new Profiles(root);var tuned=reloaded.Games.Single(g=>g.Id==ac.Id);
            Require(!tuned.Allowed&&tuned.Range==540&&tuned.Deadzone==2.5&&
                new Routing(reloaded.Games.ToArray(),true,"fh4").Match("AssettoCorsa.exe")==null,
                "disable applies to all aliases and survives restart");
            // Simulate v1.3.3 custom user records and removed backups.
            string existing=Path.Combine(root,"existing");Directory.CreateDirectory(existing);
            var old=Profiles.Forza with{Id=Guid.NewGuid().ToString("N"),Name="我的FH5",Process="ForzaHorizon5.exe",
                Allowed=false,Range=720,Curve="soft",Guide="fh5"};
            if(OperatingSystem.IsWindows())old=old with{Executable=@"C:\Games\FH5\ForzaHorizon5.exe"};
            File.WriteAllText(Path.Combine(existing,"game-"+old.Id+".json"),Profiles.Json(old));
            var removed=Profiles.Forza with{Id=Guid.NewGuid().ToString("N"),Name="旧F1",Process="F1_2020.exe"};
            File.WriteAllText(Path.Combine(existing,"removed-"+removed.Id+"-"+Guid.NewGuid().ToString("N")+".json"),Profiles.Json(removed));
            var other=old with{Id=Guid.NewGuid().ToString("N"),Name="自定义AC",Process="acs_x86.exe",Guide=null,Executable=null,Allowed=true};
            File.WriteAllText(Path.Combine(existing,"game-"+other.Id+".json"),Profiles.Json(other));
            var migrated=new Profiles(existing);
            Require(migrated.Games.Single(g=>g.Id=="fh4").Allowed&&migrated.Games.Single(g=>g.Id=="ets2").Allowed,"migration retains existing implicit whitelist defaults");
            Require(migrated.Games.Contains(old)&&migrated.Games.Contains(other)&&
                !migrated.Games.Any(g=>g.Id is "fh5" or "f12020" or "ac")&&migrated.Skipped==0,
                "existing disabled/path/guide and custom alias win; removed alias suppresses preset");
            route=new Routing(migrated.Games.ToArray(),true,"fh4");
            Require(route.Match("ForzaHorizon5.exe")==null && route.Match("F1_2020_dx12.exe")==null &&
                route.Match("acs.exe")==null&&route.Match("acs_x86.exe")==other,"no broadened legacy custom or removed profile");
            migrated.RemoveCustom(other,()=>{});
            Require(!new Profiles(existing).Games.Any(g=>g.Id=="ac"),"deleting a preexisting custom suppresses the replacement catalog preset");
            string corrupt=Path.Combine(existing,"game-acc.json");File.WriteAllText(corrupt,"{bad");
            Require(!new Profiles(existing).Games.Any(g=>g.Id=="acc"),"invalid persisted preset is not auto-enabled");
            Require(GameCatalog.Search(ac,"ACS.X")==false && GameCatalog.Search(ac,"acs_x86")&&
                GameCatalog.Search(ac,"神力科莎")&&GameCatalog.Search(ac,"slks")&&GameCatalog.Search(Profiles.Forza,"Forza Horizon 4")&&GameCatalog.Search(Profiles.Truck,"欧卡2")&&!GameCatalog.Search(ac,"F1 25"),"search handles names and process aliases");
            Require(GameCatalog.Search(empty.Games.Single(g=>g.Id=="nfsunbound"),"极品飞车22") &&
                GameCatalog.Search(empty.Games.Single(g=>g.Id=="nfsheat"),"热度") &&
                GameCatalog.Search(empty.Games.Single(g=>g.Id=="lmu"),"勒芒终极赛") &&
                GameCatalog.Search(empty.Games.Single(g=>g.Id=="gridlegends"),"超级房车赛 传奇"),
                "common additional Chinese search aliases");
            var fm=empty.Games.Single(g=>g.Id=="fm2023");
            const string fmXbox="forza_gaming.desktop.x64_release_final.exe",fmSteam="forza_steamworks_release_final.exe";
            Require(GameCatalog.TargetMatches(fm,fmXbox,GamePlatform.Xbox)&&!GameCatalog.TargetMatches(fm,fmSteam,GamePlatform.Xbox)&&
                !GameCatalog.TargetMatches(fm,fmXbox,GamePlatform.Steam),"FM edition-specific process selection");
            var fmRoute=new Routing([fm with{Allowed=true,Platform=GamePlatform.Xbox}],true,fm.Id);
            Require(fmRoute.Match(fmXbox)?.Id==fm.Id&&fmRoute.Match(fmSteam)==null&&
                new Routing([fm with{Allowed=true}],true,fm.Id).Match(fmXbox)==null,"explicit Xbox FM route; no new alias permission to legacy");
            Require(GameCatalog.Search(ac,"assetto")&&GameCatalog.Search(ac,"asseto")&&!GameCatalog.Search(ac,"forzza"),"bounded alphabetic single-typo search");
            var checkedProfile=ac with{Platform=GamePlatform.Steam,CheckedActions=["steer:x"],Range=720,Deadzone=2.5,Done=7};
            empty.Save(checkedProfile);
            // Identity changed once, and thereafter an ordinary checklist update must persist.
            empty.Save(checkedProfile);
            empty.Save(checkedProfile with{Range=540});
            Require(empty.Games.Single(g=>g.Id==ac.Id).CheckedActions?.SequenceEqual(["steer:x"])==true,"tuning preserves binding checklist");
            empty.Save(checkedProfile with{Platform=GamePlatform.Xbox});
            var switched=new Profiles(root).Games.Single(g=>g.Id==ac.Id);
            Require(switched.CheckedActions==null&&switched.Done==0&&switched.Range==720&&switched.Deadzone==2.5,"edition switch clears binding evidence only");
            if(OperatingSystem.IsWindows())
            {
                string Put(string rel,string content="fixture")
                { string path=Path.GetFullPath(Path.Combine(root,rel));Directory.CreateDirectory(Path.GetDirectoryName(path)!);File.WriteAllText(path,content);return path; }
                string race=Put("Steam/steamapps/common/Assetto Corsa/acs.exe");
                string menu=Put("Steam/steamapps/common/Assetto Corsa/AssettoCorsa.exe");
                string xbox=Put("XboxGames/Forza Motorsport/Content/"+fmXbox);
                Put("XboxGames/Forza Motorsport/Content/"+fmSteam);
                var acScan=GameExecutable.DiscoverTargets(ac,GamePlatform.Steam,[Path.Combine(root,"Steam")],[new("menu",menu)]);
                Require(acScan.Length==1&&acScan[0].File==race&&!GameExecutable.IsTargetMatch(ac,menu,GamePlatform.Steam),"AC menu rejected, race selected");
                var xboxScan=GameExecutable.DiscoverTargets(fm,GamePlatform.Xbox,visiblePrograms:[],xboxRoots:[Path.Combine(root,"XboxGames")]);
                Require(xboxScan.Length==1&&xboxScan[0].File==xbox,"Xbox Game library manifest fixture selects exact Store process");
                string epicExe=Put("EpicGame/BeamNG.drive.x64.exe");
                string epManifest=Put("EpicManifests/game.item",System.Text.Json.JsonSerializer.Serialize(new{InstallLocation=Path.GetDirectoryName(epicExe)}));
                var epicScan=GameExecutable.DiscoverTargets(empty.Games.Single(g=>g.Id=="beamng"),GamePlatform.Epic,
                    visiblePrograms:[],epicManifestDir:Path.GetDirectoryName(epManifest));
                Require(epicScan.Length==1&&epicScan[0].File==epicExe,"Epic install manifest fixture");
                var account=Path.GetDirectoryName(Put("Steam/userdata/123/placeholder.txt"));
                var fallback=GameConfigLocations.SteamFallbackPaths("1293830",[Path.Combine(root,"Steam")]);
                Require(fallback.Length==1&&GameConfigLocations.ExistingFolder(fallback[0])==account&&!File.Exists(fallback[0]),"Steam missing profile opens real account folder");
                var resource=new GameConfigLocations.Location(root,"安装资源目录","XML","Steam");
                var hint=new GameConfigLocations.Location(account,"常见位置","XML","Steam",true);
                Require(GameConfigLocations.MissingPlayerHints([resource],()=>[hint]).SequenceEqual([hint])&&
                    GameConfigLocations.MissingPlayerHints([resource with{Kind="玩家输入配置"}],()=>[hint]).Length==0,"resource-only result retains fallback hints");
                empty.Save(switched with{Executable=race});
                var samePath=empty.Games.Single(g=>g.Id==ac.Id) with{CheckedActions=["steer:x"],Done=7};
                empty.Save(samePath);
                empty.Save(samePath with{Executable=null});
                Require(empty.Games.Single(g=>g.Id==ac.Id).CheckedActions==null&&empty.Games.Single(g=>g.Id==ac.Id).Done==0,"replacing exact target clears binding evidence");
            }
            // No HidHide call can reach the driver when a different alias is running.
            var block=new InputIsolation(Path.Combine(root,"isolation"),()=>throw new Exception("driver must not open"));
            bool stopped=false;
            try{block.Change(ac,null,true,running:name=>name=="AssettoCorsa.exe");}
            catch(InvalidOperationException){stopped=true;}
            Require(stopped,"running alias blocks isolation edits before driver access");
            Console.WriteLine($"PASS: {empty.Games.Count} built-in presets / {all.Length+2} exact game processes; manual/auto, duplicate, old custom and deletion migrations, disabled/path guards, alias transitions, launcher denial, and no real driver calls.");
        }
        finally{Directory.Delete(root,true);}
    }

    private static void TestChanges()
    {
        var dir = Path.Combine(Path.GetTempPath(),"P2W-game-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        static void Reject(Action action)
        {
            try { action(); } catch (InvalidOperationException) { return; }
            throw new Exception("unsafe game write accepted");
        }
        try
        {
            var old = Profiles.Forza;
            var updated = old with { Range=540 };
            Require(GameProfile.ForOutput(old,updated,60,default,true)==old &&
                GameProfile.ForOutput(old,updated,0,new() { Throttle=200 },true)==old &&
                GameProfile.ForOutput(old,updated,0,default,false)==old &&
                GameProfile.ForOutput(old,updated,0,default,true)==updated &&
                GameProfile.ForOutput(old,null,60,default,true)==null,"neutral tuning application");
            var fake = new Rules(new(false,false,[],[]));
            var controls = new InputIsolation(dir,()=>fake);
            Require(!controls.HasExternalRules(),"unused driver");
            foreach (var state in new HideRules[] { new(false,false,["foreign"],[]), new(false,false,[],["existing"]), new(true,false,[],[]), new(false,true,[],[]) })
            {
                fake.State = state;
                Require(controls.HasExternalRules(),"external rules including disabled");
                Reject(()=>controls.Change(Profiles.Forza,null,true,running:_=>false));
                Require(fake.State==state && !Directory.EnumerateFiles(dir).Any(),"no takeover");
            }
            Console.WriteLine("PASS: untouched inactive and active HidHide rules, inverse mode and foreign app/device lists");
            foreach (var guide in new[]{"fh5","beam"})
            {
                var reference = Profiles.Forza with { Id=Guid.NewGuid().ToString("N"), Guide=guide, Allowed=false, Process=guide+".exe" };
                new Profiles(dir).Save(reference);
                Require(new Profiles(dir).Games.Single(x=>x.Id==reference.Id).Guide==guide, "guide persistence");
                Reject(()=>GameConfig.FileName(reference));
                Reject(()=>new Profiles(dir).Save(reference with { Allowed=true }));
            }
            foreach (var g in new[]{Profiles.Forza,Profiles.Truck})
            {
                bool forza = g.Id == "fh4";
                string path = Path.Combine(dir, GameConfig.FileName(g));
                string initial = forza ? "<profiles><other name='test'/>" +
                    GameConfig.Asset("ForzaWheel.xml").Replace("Index=\"0\" InvertAxis=\"0\"","Index=\"0\" InvertAxis=\"1\"")
                        .Replace("Index=\"1\" InvertAxis=\"0\"","Index=\"1\" InvertAxis=\"1\"")
                        .Replace("Button\" Index=\"4\"", "Button\" Index=\"8\"") + "</profiles>" :
                    "SiiNunit\n config_lines[1]: \"device joy a|{BEAD1234-0000}\"\n" +
                    GameConfig.Asset("TruckBindings.sii").Replace("joy.x","joy.rx").Replace("joy.y","joy.ry").Replace("keyboard.h?0","keyboard.k?0");
                File.WriteAllText(path,initial,new UTF8Encoding(true));
                var bytes = File.ReadAllBytes(path);
                var plan = GameConfig.Prepare(g,path,dir,1);
                Require(plan.Changed && plan.Difference().Contains("− ") && !GameConfig.Backups(path,dir).Any(),"preview read-only");
                Reject(()=>GameConfig.Commit(plan,_=>true));
                File.AppendAllText(path," ");
                Reject(()=>GameConfig.Commit(plan,_=>false));
                File.WriteAllBytes(path,bytes);
                Require(GameConfig.Commit(plan,_=>false),"single axis patch");
                var first = File.ReadAllBytes(path);
                var text = File.ReadAllText(path);
                Require(first.AsSpan().StartsWith(Encoding.UTF8.Preamble) && !GameConfig.Prepare(g,path,dir,1).Changed &&
                    (forza ? text.Contains("Button\" Index=\"8\"") && text.Contains("Index=\"1\" InvertAxis=\"1\"") && text.Contains("<other name='test'/>") :
                    text.Contains("keyboard.k?0") && text.Contains("joy.ry")), "custom button, other axis, BOM preserved");
                var before = GameConfig.Backups(path,dir).Single();
                Require(GameConfig.Commit(GameConfig.Prepare(g,path,dir,2),_=>false),"second axis");
                var second = File.ReadAllBytes(path);
                Reject(()=>GameConfig.Prepare(g,path,dir,0,before));
                Reject(()=>GameConfig.Prepare(g,path,dir,0));
                var history = GameConfig.Backups(path,dir);
                Require(history.Length == 2 && File.ReadAllBytes(history[0].File).SequenceEqual(first) &&
                    File.ReadAllBytes(path).SequenceEqual(second),"blocked full imports/restores neither change current settings nor create a snapshot");
                File.WriteAllBytes(path+".g7pro.bak",first);
                Require(File.ReadAllBytes(GameConfig.Backups(path,dir).Last().File).SequenceEqual(first),"legacy backup still readable");
                Reject(()=>GameConfig.Prepare(g,path,dir,0,GameConfig.Backups(path,dir).Last()));
            }
            GameWriteChecks.Run(Path.Combine(dir,"selective-fixtures"),Require);
            Console.WriteLine("PASS: FH4/ETS2 selected-axis edits only, byte preservation, retained backups and no whole-file writes.");
        }
        finally { Directory.Delete(dir,true); }
    }
}
