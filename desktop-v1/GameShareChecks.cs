using System.IO;
using System.IO.Compression;
using System.Text;

namespace G7Pro;

internal static class GameShareChecks
{
    internal static void Run(string root,Action<bool,string> require)
    {
        Directory.CreateDirectory(root);
        var ac=GameCatalog.Find("ac").Profile;
        var evo=GameCatalog.Find("acevo").Profile;
        var fh4=Profiles.Forza;
        var acc=GameCatalog.Find("acc").Profile;
        var beam=GameCatalog.Find("beamng").Profile;
        var unknown=GameCatalog.Find("f125").Profile;
        string Put(string relative,string value)
        {
            string path=Path.GetFullPath(Path.Combine(root,relative));
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path,value);
            return path;
        }
        void Reject(GameProfile game,string path,string label)
        {
            bool refused=false;
            try { GameProfileShare.Read(game,GameProfileShare.Manual(game,path)); }
            catch(Exception e) when(e is InvalidOperationException or IOException or System.Xml.XmlException or DecoderFallbackException) { refused=true; }
            require(refused,label);
        }
        Reject(ac,@"\\invalid.invalid\share\controls.ini","raw UNC rejected before file access");
        Reject(ac,"//invalid.invalid/share/controls.ini","normalized UNC rejected before file access");
        string docs=Path.Combine(root,"Documents");
        string control=Put("Documents/Assetto Corsa/cfg/controls.ini","[STEER]\nAXIS=0\n[THROTTLE]\nAXIS=1");
        string account=Put("Documents/Assetto Corsa/cfg/account.ini","password=not-an-input-profile");
        require(GameProfileShare.DiscoverUserFiles(ac,root,docs).Single().Path==control,"AC discovery exact input file only");
        Reject(ac,account,"AC unrelated account file rejected");
        byte[] original=File.ReadAllBytes(control);
        var snapshot=GameProfileShare.Read(ac,GameProfileShare.Manual(ac,control));
        require(snapshot.Preview.Contains("AXIS=0") && !snapshot.Binary,"AC preview reads content");
        File.WriteAllText(control,"[STEER]\nAXIS=3");
        string zip=Path.Combine(root,"output.zip");
        snapshot.Save(zip);
        using(var archive=ZipFile.OpenRead(zip))
        {
            require(archive.Entries.Count==2,"ZIP contains only manifest and selected input config");
            using(var data=archive.GetEntry("input/controls.ini").Open())
            using(var output=new MemoryStream())
            {
                data.CopyTo(output);require(output.ToArray().SequenceEqual(original),"ZIP frozen bytes equal preview despite source changes");
            }
            using var note=new StreamReader(archive.GetEntry("说明.txt").Open());
            string text=note.ReadToEnd();
            require(text.Contains(snapshot.Digest) && !text.Contains(root) && text.Contains("未读取"),"manifest digest, no source directory and honest version");
        }
        require(File.ReadAllText(control).Contains("AXIS=3"),"no changes to source");
        var validSubmission=new GameProfileShare.Submission(snapshot,new("Steam","unknown",true),true,true,true);
        bool BatchRejected(params GameProfileShare.Submission[] entries)
        {
            try{GameProfileShare.CheckBatch(entries);return false;}catch(InvalidOperationException){return true;}
        }
        require(BatchRejected(validSubmission with { Configured=false }) && BatchRejected(validSubmission with { Found=false }) &&
            BatchRejected(validSubmission with { Previewed=false }) && BatchRejected(validSubmission with { Metadata=new("Steam","unknown",false) }),"batch requires each independent gate");
        require(BatchRejected(validSubmission,validSubmission),"batch rejects conflicting duplicate game");
        require(BatchRejected(validSubmission with { Metadata=new("Steam","",true) }),"batch requires explicit version");
        bool rejected=false;
        try{snapshot.Save(Path.Combine(root,"unplayed.zip"),new("Steam","1.0",false));}catch(InvalidOperationException){rejected=true;}
        require(rejected && !File.Exists(Path.Combine(root,"unplayed.zip")),"unplayed community submission is rejected");
        rejected=false;
        try{snapshot.CheckCommunity(new("Steam","",true));}catch(InvalidOperationException){rejected=true;}
        require(rejected,"version must be explicit");
        string community=Path.Combine(root,"community.zip");
        snapshot.Save(community,new("Steam","unknown",true));
        using(var archive=ZipFile.OpenRead(community))
        using(var note=new StreamReader(archive.GetEntry("说明.txt").Open()))
        {
            string manifest=note.ReadToEnd();
            require(manifest.Contains("玩家申报") && manifest.Contains("unknown") && manifest.Contains("待维护者审核") && !manifest.Contains(root),"community manifest identifies self-reported platform version and play status without path");
        }
        var personal=GameProfileShare.Read(ac,GameProfileShare.Manual(ac,Put("private/controls.ini","[STEER]\nAXIS=0\nPATH=C:\\Users\\Private")));
        require(personal.CommunityBlock!=null,"personal path prevents public export");
        foreach(string nonLocal in new[]{@"\\invalid.invalid\share\share.zip","//invalid.invalid/share/share.zip"})
        {
            bool refused=false;
            try{snapshot.Save(nonLocal);}catch(InvalidOperationException){refused=true;}
            require(refused,"network archive destination rejected");
        }
        byte[] exported=File.ReadAllBytes(zip);
        bool exists=false;
        try{snapshot.Save(zip);}catch(IOException){exists=true;}
        require(exists && File.ReadAllBytes(zip).SequenceEqual(exported),"existing ZIP not overwritten");
        string evoFile=Put("Saved Games/ACE/input_devices.inputdeviceconfiguration","x");
        File.WriteAllBytes(evoFile,[10,3,8,1,16]); // valid bounded top-level length-delimited protobuf envelope
        require(GameProfileShare.DiscoverUserFiles(evo,root,docs).Single().Path==evoFile &&
            GameProfileShare.Read(evo,GameProfileShare.Manual(evo,evoFile)).Binary,"known EVO binary accepted as undecoded envelope");
        require(GameProfileShare.Read(evo,GameProfileShare.Manual(evo,evoFile)).CommunityBlock!=null,"opaque binary cannot be publicly submitted");
        File.WriteAllBytes(evoFile,[10,255]);Reject(evo,evoFile,"truncated protobuf rejected");
        string f=Put("steam/InputTranslationManager_Profiles.Profiles","<Root><RawGameControllerInputMappingProfile><Context/></RawGameControllerInputMappingProfile></Root>");
        require(!GameProfileShare.Read(fh4,GameProfileShare.Manual(fh4,f)).Binary,"Steam FH4 wheel XML accepted independently of wheel template");
        string store=Put("Packages/Microsoft.SunriseBaseGame_8wekyb3d8bbwe/TempState/scratch/User_PCLocalStorageDirectory/ConnectedStorage/InputTranslationManager/Profiles",File.ReadAllText(f));
        require(GameProfileShare.Read(fh4,GameProfileShare.Manual(fh4,store)).Platform.Contains("Xbox"),"exact Store path allowed for Profiles");
        string steam=Put("Steam/userdata/1234/1293830/remote/InputTranslationManager_Profiles.Profiles",File.ReadAllText(f));
        var knownSteam=GameProfileShare.Read(fh4,GameProfileShare.Manual(fh4,steam));
        var knownXbox=GameProfileShare.Read(fh4,GameProfileShare.Manual(fh4,store));
        require(knownSteam.Platform=="Steam" && knownXbox.Platform.StartsWith("Xbox"),"manual path identifies both known platforms");
        foreach(var pair in new[]{(knownSteam,"Xbox App"),(knownXbox,"Steam")})
        {
            bool wrong=false;
            try{pair.Item1.CheckCommunity(new(pair.Item2,"unknown",true));}catch(InvalidOperationException){wrong=true;}
            require(wrong,"known manual path contradicting reported platform rejected");
        }
        require(GameProfileShare.Manual(fh4,f).Platform.Contains("未确认"),"unknown manual path remains self-reported");
        Reject(fh4,Put("other/Profiles",File.ReadAllText(f)),"foreign Profiles rejected");
        Reject(fh4,Put("wgs/InputTranslationManager_Profiles.Profiles",File.ReadAllText(f)),"WGS rejected");
        Reject(fh4,Put("steam/LastUsedProfile",File.ReadAllText(f)),"selector file rejected");
        Reject(fh4,Put("steam/InputTranslationManager_Profiles.Profiles","<!DOCTYPE Root [<!ENTITY x SYSTEM 'file:///secret'>]><Root><RawGameControllerInputMappingProfile>&x;</RawGameControllerInputMappingProfile></Root>"),"DTD rejected");
        string accFile=Put("Documents/Assetto Corsa Competizione/Config/controls.json","{\"steering\":0,\"brake\":2}");
        require(GameProfileShare.DiscoverUserFiles(acc,root,docs).Single().Path==accFile &&
            GameProfileShare.Read(acc,GameProfileShare.Manual(acc,accFile)).Size>0,"ACC exact controls.json detected and parsed");
        require(GameProfileShare.Read(acc,GameProfileShare.Manual(acc,accFile)).CommunityBlock!=null,"ACC unreviewed format can only be shared locally");
        Reject(acc,Put("Documents/Assetto Corsa Competizione/Config/input.json",File.ReadAllText(accFile)),"ACC unrelated input.json rejected");
        Reject(acc,Put("Documents/Assetto Corsa Competizione/Config/controls.json","steering but malformed"),"ACC malformed JSON rejected");
        string local=Path.Combine(root,"LocalAppData");
        const string beamJson="{\"bindings\":[{\"action\":\"steering\",\"control\":\"xaxis\"}]}";
        string modern=Put("LocalAppData/BeamNG/BeamNG.drive/current/settings/inputmaps/00070eb7.diff",beamJson);
        Put("LocalAppData/BeamNG/BeamNG.drive/current/settings/inputmaps/account.diff",beamJson);
        Put("LocalAppData/BeamNG/BeamNG.drive/current/settings/inputmaps/default.json",beamJson);
        string legacy=Put("LocalAppData/BeamNG.drive/0.36/settings/inputmaps/xidevice.diff",beamJson);
        require(GameProfileShare.DiscoverUserFiles(beam,root,docs,local).Single().Path==modern,"BeamNG current folder wins; unknown files and legacy omitted");
        require(!GameProfileShare.Read(beam,GameProfileShare.Manual(beam,modern)).Binary,"BeamNG known diff parsed and previewed");
        require(GameProfileShare.Read(beam,GameProfileShare.Manual(beam,modern)).CommunityBlock!=null,"BeamNG unreviewed format can only be shared locally");
        string custom=Put("LocalAppData/BeamNG/custom/settings/inputmaps/xidevice.diff",beamJson);
        string ini=Put("LocalAppData/BeamNG/BeamNG.drive.ini","version=0.38\r\nuserFolder = custom\r\n");
        require(GameProfileShare.DiscoverUserFiles(beam,root,docs,local).Single().Path==custom,"BeamNG relative folder read from CRLF launcher INI");
        File.WriteAllText(ini,"userFolder = "+Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(custom))));
        require(GameProfileShare.DiscoverUserFiles(beam,root,docs,local).Single().Path==custom,"BeamNG absolute launcher path");
        File.WriteAllText(ini,"userFolder = custom\nuserFolder = other");
        require(GameProfileShare.DiscoverUserFiles(beam,root,docs,local).Length==0,"BeamNG ambiguous launcher path not guessed");
        File.Delete(ini);Directory.Delete(Path.Combine(local,"BeamNG","BeamNG.drive"),true);
        require(GameProfileShare.DiscoverUserFiles(beam,root,docs,local).Single().Path==legacy,"BeamNG historical fallback path labelled not current");
        Reject(beam,Put("manual/00070eb7.diff","{\"bindings\":[{\"action\":\"steering\"}] }"),"BeamNG invalid diff entry rejected");
        Reject(beam,Put("manual/account.diff",beamJson),"BeamNG arbitrary diff name rejected");
        Reject(beam,Put("manual/xidevice.diff","{\"bindings\":[],\"removed\":[] }"),"BeamNG empty diff rejected");
        Reject(beam,Put("manual/xidevice.diff","{\"bindings\":[{\"action\":\"steering\",\"control\":\"xaxis\"}],\"access_token\":\"secret\"}"),"BeamNG sensitive fields rejected");
        string generic=Put("unknown/controls.json","{\"steering\":0,\"brake\":2}");
        require(GameProfileShare.Read(unknown,GameProfileShare.Manual(unknown,generic)).Size>0,"manual readable input config for other games");
        Reject(unknown,Put("unknown/controls.json","{\"steering\":0,\"access_token\":\"private\"}"),"sensitive fields rejected");
        Reject(unknown,Put("unknown/savedgame.json","{\"steering\":0}"),"unrelated name rejected");
        Reject(unknown,Put("unknown/controls.json","not a mapping"),"non-mapping text rejected");
        var redirected=Path.Combine(root,"RedirectedDocuments");
        string ir1=Put("RedirectedDocuments/iRacing/controls.cfg","opaque");
        string ir2=Put("RedirectedDocuments/iRacing/joyCalib.yaml","calibration");
        Put("RedirectedDocuments/iRacing/account.cfg","private");
        var ir=GameConfigLocations.DiscoverAdditional(GameCatalog.Find("iracing").Profile,redirected,root,[],[]);
        require(ir.Length==2&&ir.Select(x=>x.Path).ToHashSet().SetEquals([ir1,ir2]),"iRacing redirected Documents and exact pair");
        string am=Put("RedirectedDocuments/Automobilista 2/savegame/123/automobilista 2/profiles/default.controllersettings.v1.03.sav","opaque");
        Put("RedirectedDocuments/Automobilista 2/savegame/abc/automobilista 2/profiles/default.controllersettings.v1.03.sav","not numeric");
        require(GameConfigLocations.DiscoverAdditional(GameCatalog.Find("ams2").Profile,redirected,root,[],[]).Single().Path==am,"AMS2 exact numeric profile");
        const string rrFixture="Control - Steer Left=\"(1, 2, 7, 0)\"\nControl - Steer Right=\"(1, 1, 7, 0)\"\nControl - Accelerate=\"(1, 4, 8, 1)\"\nControl - Brake=\"(1, 12, 8, 5)\"";
        string rr=Put("RedirectedDocuments/My Games/SimBin/RaceRoom Racing Experience/UserData/ControlSet/Test.rcs",rrFixture);
        require(GameConfigLocations.DiscoverAdditional(GameCatalog.Find("raceroom").Profile,redirected,root,[],[]).Single().Path==rr,"RaceRoom control set");
        var rrGame=GameCatalog.Find("raceroom").Profile;
        require(GameProfileShare.DiscoverUserFiles(rrGame,root,redirected).Single().Path==rr,"RaceRoom private share finds exact player ControlSet");
        var rrSnap=GameProfileShare.Read(rrGame,GameProfileShare.Manual(rrGame,rr));
        require(rrSnap.CommunityBlock!=null&&rrSnap.Name=="controller.rcs"&&rrSnap.Preview==rrFixture,"RaceRoom validated RCS private only and user filename omitted");
        Reject(rrGame,Put("manual/bad.rcs","Control - Steer Left=(1,2,3,4)"),"RaceRoom incomplete invalid RCS refused");
        Reject(rrGame,Put("manual/controls.json",rrFixture),"RaceRoom wrong extension refused");
        Reject(GameCatalog.Find("iracing").Profile,ir1,"iRacing opaque pair cannot be shared as a single file");
        Reject(GameCatalog.Find("ams2").Profile,am,"AMS2 opaque saved profile not exported");
        var rfGame=GameCatalog.Find("rfactor2").Profile;
        var rf=Put("rf2/private/Controller.JSON","{\"General Controls\":{\"Steering Sensitivity\":1,\"Brake Sensitivity\":1,\"Throttle Sensitivity\":1}}");
        require(GameProfileShare.Read(rfGame,GameProfileShare.Manual(rfGame,rf)).CommunityBlock!=null,"rFactor2 known controller JSON private share only");
        string rfExe=Put("rf2/game/Bin64/rFactor2.exe","fixture");
        string rfCurrent=Put("rf2/game/UserData/player/Controller.JSON",File.ReadAllText(rf));
        Put("rf2/game/UserData/Controller/Other.JSON",File.ReadAllText(rf));
        require(GameProfileShare.Discover(rfGame with {Executable=rfExe,Platform=GamePlatform.Unknown}).Single().Path==rfCurrent,
            "rFactor2 sharing discovers matched install active player file only");
        Reject(rfGame,Put("rf2/private/player.JSON",File.ReadAllText(rf)),"rFactor2 player metadata not exported");
        Reject(rfGame,Put("rf2/private/Controller.JSON","{\"steering\":0}"),"rFactor2 unrelated valid JSON refused");
        foreach(var (id,exe,relative) in new[]{
          ("fh5","ForzaHorizon5.exe","media/inputmappingprofiles.zip"),
          ("fh6","ForzaHorizon6.exe","media/inputmappingprofiles.zip"),
          ("rfactor2","rFactor2.exe","UserData/player/Controller.JSON"),
          ("dirt2","dirtrally2.exe","input/devices/device_defines.xml"),
          ("dirtrally","drt.exe","input/devices/device_defines.xml"),
          ("dirt4","dirt4.exe","input/devices/device_defines.xml"),
          ("eawrc","WRC.exe","WRC/Content/input/Windows/devices/device_defines.xml")})
        {
            string bin=Put("Installs/"+id+"/Bin64/"+exe,"synthetic executable name only");
            string resource=Put("Installs/"+id+"/"+relative,"synthetic");
            var game=GameCatalog.Find(id).Profile;
            var locations=GameConfigLocations.DiscoverAdditional(game,redirected,root,[(bin,"测试")],[]);
            require(locations.Length==1&&locations[0].Path==resource&&File.ReadAllText(resource)=="synthetic",id+" exact relative read-only location");
            require(GameConfigLocations.DiscoverAdditional(game,redirected,root,[(ir1,"wrong exe")],[]).Length==0,id+" wrong executable refused");
        }
        var pc2=GameCatalog.Find("pcars2").Profile;
        string pc2File=Put("RedirectedDocuments/Project CARS 2/savegame/123/project cars 2/profiles/default.controllersettings.v1.03.sav","opaque control settings");
        Put("RedirectedDocuments/Project CARS 2/savegame/123/project cars 2/profiles/default.sav","unrelated save");
        Put("RedirectedDocuments/Project CARS 2/savegame/abc/project cars 2/profiles/default.controllersettings.v1.03.sav","not numeric");
        require(GameConfigLocations.DiscoverAdditional(pc2,redirected,root,[],[]).Single().Path==pc2File,"PCARS2 exact controller SAV only, no unrelated saves");
        Reject(pc2,pc2File,"PCARS2 opaque SAV cannot be exported");
        var lmu=GameCatalog.Find("lmu").Profile;
        string lmuExe=Put("Installs/lmu/Bin64/Le Mans Ultimate.exe","fixture");
        string[] lmuExpected=new[]{"current controls.json","direct input.json","keyboard.json","gamepad.json"}
            .Select(name=>Put("Installs/lmu/UserData/player/"+name,"{}")).ToArray();
        Put("Installs/lmu/UserData/player/Settings.JSON","private unrelated");
        var lmLocations=GameConfigLocations.DiscoverAdditional(lmu,redirected,root,[(lmuExe,"测试")],[]);
        require(lmLocations.Length==4&&lmLocations.All(x=>x.Player)&&lmLocations.Select(x=>x.Path).ToHashSet().SetEquals(lmuExpected),"LMU four official input files only");
        require(GameConfigLocations.DiscoverAdditional(lmu,redirected,root,[(ir1,"wrong exe")],[]).Length==0,"LMU wrong executable refused");
        Reject(lmu,lmuExpected[0],"LMU unvalidated multi-file configuration not blindly shared");
        string fm=Put("XboxGames/Forza Motorsport/Content/media/base/inputmappingprofiles/custom.xml","synthetic");
        string content=Path.Combine(root,"XboxGames","Forza Motorsport","Content");
        var fmGame=GameCatalog.Find("fm2023").Profile with {Platform=GamePlatform.Xbox};
        require(GameConfigLocations.DiscoverAdditional(fmGame,redirected,root,[],[content]).Single().Path==Path.GetDirectoryName(fm),"FM Xbox install resource directory not player file");
        require(GameConfigLocations.DiscoverAdditional(fmGame with {Platform=GamePlatform.Steam},redirected,root,[],[content]).Length==0,"FM rejects wrong platform resource");
        require(!GameConfigLocations.Safe(@"\\invalid.invalid\share\controls.cfg"),"locator rejects UNC");
        require(GameConfigLocations.Status(fmGame).Contains("经典模板未验证"),"location does not assert classic compatibility");
        string redirectedEvo=Put("RedirectedSavedGames/ACE/input_devices.inputdeviceconfiguration","opaque");
        require(GameProfileShare.DiscoverUserFiles(evo,root,docs,local,Path.Combine(root,"RedirectedSavedGames")).Any(x=>x.Path==redirectedEvo),"EVO redirected known folder");
        require(GameConfigLocations.ExistingFolder(ir1)==Path.GetDirectoryName(ir1),"open existing input file directory");
        require(GameConfigLocations.ExistingFolder(Path.Combine(root,"missing-folder","not-here.xml"))==root,"missing file opens nearest existing local folder");
        require(GameConfigLocations.ExistingFolder(@"\\invalid.invalid\share\file")==null,"UNC folders not opened");
        string missingExe=Put("Steam/steamapps/common/ForzaHorizon5/ForzaHorizon5.exe","synthetic");
        var missingGame=GameCatalog.Find("fh5").Profile with {Executable=missingExe,Platform=GamePlatform.Steam};
        var hints=GameConfigLocations.Hints(missingGame);
        var hint=hints.Single(x=>x.Path.EndsWith("inputmappingprofiles.zip",StringComparison.OrdinalIgnoreCase));
        require(hints.Any(x=>x.Platform=="Steam"&&x.Path.EndsWith("InputTranslationManager.Profiles",StringComparison.OrdinalIgnoreCase)||x.Platform=="Steam"&&x.Format.Contains("玩家报告路径")),"FH5 player path hint is separate from read-only install resource");
        require(hint.Path==Path.Combine(Path.GetDirectoryName(missingExe),"media","inputmappingprofiles.zip")&&
            GameConfigLocations.ExistingFolder(hint.Path)==Path.GetDirectoryName(missingExe),"missing install resource shows actual path and nearest folder");
        string weak=Put("Steam/userdata/123/1551360/remote/InputTranslationManager_Profiles.Profiles","opaque community candidate");
        Put("Steam/userdata/abc/1551360/remote/InputTranslationManager_Profiles.Profiles","unnamed");
        Put("Steam/userdata/123/1293830/remote/InputTranslationManager_Profiles.Profiles","FH4 only");
        string dot=Put("Steam/userdata/123/1551360/remote/456/InputTranslationManager.Profiles","opaque public-sample path");
        var clues=GameConfigLocations.DiscoverForzaCommunity(missingGame,[Path.Combine(root,"Steam")],local);
        require(clues.Length==2&&clues.Any(x=>x.Path==weak)&&clues.Any(x=>x.Path==dot)&&clues.All(x=>!x.Player&&!x.Hint)&&File.ReadAllText(weak)=="opaque community candidate"&&File.ReadAllText(dot)=="opaque public-sample path","FH5 inferred and public sample dot-name paths remain community clues; no reading or writing opaque content");
        require(GameConfigLocations.DiscoverForzaCommunity(missingGame with {Platform=GamePlatform.Xbox},[Path.Combine(root,"Steam")],local).Length==0,"FH5 community Steam only");
        string fmLast=Put("LocalAppData/Microsoft.ForzaMotorsport/User_SteamLocalStorageDirectory/ConnectedStorage/InputTranslationManager/LastUsedProfile","selector");
        var fmClue=GameConfigLocations.DiscoverForzaCommunity(fmGame with {Platform=GamePlatform.Steam},[],local).Single();
        require(fmClue.Path==Path.GetDirectoryName(fmLast)&&!fmClue.Player&&!fmClue.Hint,"FM directory only; not selector");




    }
}
