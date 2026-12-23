using System.IO;
using System.Text;
using System.Xml.Linq;

namespace G7Pro;

// Fixtures are synthetic. No game paths, installed drivers, or real profiles.
internal static class GameWriteChecks
{
    internal static void Run(string root, Action<bool,string> require)
    {
        Directory.CreateDirectory(root);
        string history = Path.Combine(root,"application");
        string fh4 = Path.Combine(root,GameConfig.FileName(Profiles.Forza));
        string ets2 = Path.Combine(root,GameConfig.FileName(Profiles.Truck));
        string template = GameConfig.Asset("ForzaWheel.xml");
        var stock = XElement.Parse(template).Elements("Context")
            .Single(c=>(string)c.Attribute("Context")=="0").Elements("Value")
            .Single(v=>(string)v.Attribute("Key")=="2" && v.HasElements);
        string unbound = """<Value Key="2" />""";
        string steering = stock.ToString(SaveOptions.DisableFormatting).Replace("Index=\"0\"","Index=\"6\"");
        const string keyboard = """<RawGameControllerInputMappingProfile UserFacingName="Custom Keyboard"><Context Context='0'><Value Key="73" kept="k"/></Context></RawGameControllerInputMappingProfile>""";
        const string pad = """<RawGameControllerInputMappingProfile UserFacingName="Gamepad"><Context Context="0"><Value Key='2' kept='raw-pad'/></Context></RawGameControllerInputMappingProfile>""";
        string source = $"""
            <?xml version="1.0" encoding="utf-8"?>
            <Root>
            {pad}
            <RawGameControllerInputMappingProfile Id="00000000-0000-0000-0000-000000000001" UserFacingName="IDS_CustomWheelProfile_1" PrimaryDeviceVidPid="305446573">
            <Context Context="0">
                {steering}
                <Value Key="0"><InputCmdLow VidPid="305446573" InputType="Axis" Index="8" /></Value>
                <!-- сохранить настройки -->
                <Value Key='4'><InputCmdLow VidPid='305446573' InputType='Button' Index='13'/></Value>
                <Value Key="1"><InputCmdLow VidPid="305446573" InputType="Axis" Index="7" /></Value>
            </Context>
            <Context Context='3'><Value Key="2" keep="menus" /></Context>
            </RawGameControllerInputMappingProfile>
            {keyboard}
            </Root>
            """.ReplaceLineEndings("\r\n");
        var utf8 = new UTF8Encoding(true);
        void Write(string path,string value) => File.WriteAllText(path,value,utf8);
        void Reject(GameProfile game,string path,string invalid,int mask,string label)
        {
            Write(path,invalid); byte[] old=File.ReadAllBytes(path);
            int historyCount=GameConfig.Backups(path,history).Length;
            bool rejected=false;
            try { GameConfig.Prepare(game,path,history,mask); }
            catch(InvalidOperationException) { rejected=true; }
            require(rejected && File.ReadAllBytes(path).SequenceEqual(old) && GameConfig.Backups(path,history).Length==historyCount,
                label+" preserves original and creates no backup");
        }
        Write(fh4,source);
        byte[] before=File.ReadAllBytes(fh4);
        var edit=GameConfig.Prepare(Profiles.Forza,fh4,history,1);
        require(File.ReadAllBytes(fh4).SequenceEqual(before) && GameConfig.Backups(fh4,history).Length==0,
            "FH4 prepare is read-only");
        var changed=Utf8WithBom(edit.After,out bool hasBom);
        var selected = XDocument.Parse(changed).Descendants("RawGameControllerInputMappingProfile")
            .Single(e=>(string)e.Attribute("UserFacingName")=="IDS_CustomWheelProfile_1")
            .Elements("Context").Single(c=>(string)c.Attribute("Context")=="0")
            .Elements("Value").Single(v=>(string)v.Attribute("Key")=="2");
        require(hasBom && XNode.DeepEquals(selected,stock) && changed == source.Replace(steering,selected.ToString(SaveOptions.DisableFormatting)),
            "FH4 one selected Value only: bytes outside it, including all gamepad, keyboard and wheel bindings, remain unchanged");
        require(GameConfig.Commit(edit,_=>false) && File.ReadAllBytes(fh4).SequenceEqual(edit.After) &&
            File.ReadAllBytes(GameConfig.Backups(fh4,history).Single().File).SequenceEqual(before),
            "explicit FH4 commit writes reviewed bytes and preserves the exact original in backup");
        require(!GameConfig.Commit(GameConfig.Prepare(Profiles.Forza,fh4,history,1),_=>false),"axis import is idempotent");
        var oldBackup=GameConfig.Backups(fh4,history).Single();
        bool rejectedRestore=false, rejectedForged=false, rejectedUnexpectedBytes=false;
        try { GameConfig.Prepare(Profiles.Forza,fh4,history,0,oldBackup); }
        catch(InvalidOperationException){rejectedRestore=true;}
        try { GameConfig.Commit(edit with { After=before, Restore=oldBackup },_=>false); }
        catch(InvalidOperationException){rejectedForged=true;}
        try { GameConfig.Commit(edit with { After = Encoding.UTF8.GetBytes("<overwrite/>") },_=>false); }
        catch(InvalidOperationException){rejectedUnexpectedBytes=true;}
        require(rejectedRestore && rejectedForged && rejectedUnexpectedBytes && File.ReadAllBytes(fh4).SequenceEqual(edit.After) &&
            File.ReadAllBytes(oldBackup.File).SequenceEqual(before),"legacy restore refused; current file and existing backup preserved");
        Write(fh4,source.Replace(steering,unbound));
        var filled=GameConfig.Prepare(Profiles.Forza,fh4,history,1);
        require(filled.Changed && Utf8WithBom(filled.After,out _).Contains(selected.ToString(SaveOptions.DisableFormatting)),
            "FH4 only the selected, self-closing Value is populated");
        Reject(Profiles.Forza,fh4,source,0,"zero-axis legacy import");
        Reject(Profiles.Forza,fh4,source.Replace("IDS_CustomWheelProfile_1","UnknownWheel"),1,"FH4 without the supported slot");
        Reject(Profiles.Forza,fh4,source.Replace("305446573","123"),1,"FH4 wheel is not vJoy");
        Reject(Profiles.Forza,fh4,source.Replace(steering,steering.Replace("305446573","123")),1,"FH4 selected binding belongs to another device");
        Reject(Profiles.Forza,fh4,source.Replace(steering,string.Empty),1,"FH4 selected Value missing");

        // Store path and XML fixtures only; no installed Xbox or Steam game is touched.
        string localData = Path.Combine(root,"local-data");
        string storeDir = Path.Combine(localData,"Packages","Microsoft.SunriseBaseGame_8wekyb3d8bbwe",
            "TempState","scratch","User_PCLocalStorageDirectory","ConnectedStorage","InputTranslationManager");
        Directory.CreateDirectory(storeDir);
        string storeFile = Path.Combine(storeDir,"Profiles");
        string selector = Path.Combine(storeDir,"LastUsedProfile");
        string storeNamed = Path.Combine(storeDir,GameConfig.FileName(Profiles.Forza));
        Write(storeFile,source);
        Write(storeNamed,source);
        Write(selector,"opaque profile selector");
        var found = GameConfig.DiscoverStoreProfiles(localData);
        require(found.Length == 2 && found.Contains(storeFile) && found.Contains(storeNamed) && !found.Contains(selector),
            "Xbox discovery is shallow, exact, and ignores LastUsedProfile");
        string steamRoot=Path.Combine(root,"steam-install");
        string steamRemote=Path.Combine(steamRoot,"userdata","123","1293830","remote");
        Directory.CreateDirectory(steamRemote);
        string steamFile=Path.Combine(steamRemote,GameConfig.FileName(Profiles.Forza));
        Write(steamFile,source);
        var wgsDir=Path.Combine(localData,"Packages","Microsoft.SunriseBaseGame_8wekyb3d8bbwe","SystemAppData","wgs");
        Directory.CreateDirectory(wgsDir);
        Write(Path.Combine(wgsDir,"not-a-profile"),"untouched WGS");
        var platformFiles=GameConfig.DiscoverFh4([steamRoot],localData);
        require(platformFiles.Targets.Length==3 && platformFiles.Targets.Count(t=>t.Platform==GameConfig.Fh4Platform.Steam)==1 &&
            platformFiles.Targets.Count(t=>t.Platform==GameConfig.Fh4Platform.Xbox)==2 && platformFiles.SelectorPresent&&platformFiles.WgsPresent,
            "Steam and Xbox discoveries are independent, exact same-name target paths preserved, selector/WGS presence only");
        require(GameConfig.KnownFh4Platform(steamFile)==GameConfig.Fh4Platform.Steam && GameConfig.KnownFh4Platform(storeNamed)==GameConfig.Fh4Platform.Xbox &&
            GameConfig.KnownFh4Platform(fh4)==null,"known platform classifier distinguishes exact paths from unknown manual paths");
        require(GameConfig.DiscoverFh4([],localData).Targets.All(t=>t.Platform==GameConfig.Fh4Platform.Xbox) &&
            GameConfig.TargetStatus(Profiles.Forza,steamFile)==null && GameConfig.TargetStatus(Profiles.Forza,storeNamed)==null &&
            GameConfig.TargetStatus(Profiles.Forza,selector)!=null,"Store can be discovered without Steam and only XML profiles are eligible");
        byte[] namedBefore=File.ReadAllBytes(storeNamed), steamBefore=File.ReadAllBytes(steamFile);
        var steamEdit=GameConfig.Prepare(Profiles.Forza,steamFile,history,1);
        require(GameConfig.Commit(steamEdit,_=>false) && namedBefore.SequenceEqual(File.ReadAllBytes(storeNamed)),
            "same-name Xbox file untouched by chosen Steam write");
        var storeNamedEdit=GameConfig.Prepare(Profiles.Forza,storeNamed,history,1);
        require(GameConfig.Commit(storeNamedEdit,_=>false) && File.ReadAllBytes(steamFile).SequenceEqual(steamEdit.After) &&
            GameConfig.Backups(steamFile,history).Single().File!=GameConfig.Backups(storeNamed,history).Single().File &&
            File.ReadAllBytes(GameConfig.Backups(steamFile,history).Single().File).SequenceEqual(steamBefore) &&
            File.ReadAllBytes(GameConfig.Backups(storeNamed,history).Single().File).SequenceEqual(namedBefore),
            "same-name target backup histories are independently keyed by chosen exact path");
                var storeEdit = GameConfig.Prepare(Profiles.Forza,storeFile,history,1);
        require(storeEdit.Before.SequenceEqual(File.ReadAllBytes(storeFile)) &&
            storeEdit.After.SequenceEqual(edit.After), "Xbox compatible XML preview is read-only and uses identical axle rewrite");
        require(GameConfig.Commit(storeEdit,_=>false) && File.ReadAllBytes(storeFile).SequenceEqual(storeEdit.After) &&
            File.ReadAllBytes(GameConfig.Backups(storeFile,history).Single().File).SequenceEqual(storeEdit.Before),
            "Xbox compatible XML commit only after preview with exact backup");
        Reject(Profiles.Forza,selector,source,1,"LastUsedProfile selector not writable even if XML");
        string foreign = Path.Combine(root,"Profiles");
        Reject(Profiles.Forza,foreign,source,1,"foreign Profiles basename not writable");
        string wgs = Path.Combine(root,"SystemAppData","wgs");
        Directory.CreateDirectory(wgs);
        Reject(Profiles.Forza,Path.Combine(wgs,GameConfig.FileName(Profiles.Forza)),source,1,"WGS not writable");
        Reject(Profiles.Forza,storeFile,source.Replace("305446573","123"),1,"Xbox unrelated wheel is not vJoy");
        Write(storeFile,"opaque binary or text");
        byte[] opaqueBefore=File.ReadAllBytes(storeFile);
        bool opaqueRejected=false;
        try { GameConfig.Prepare(Profiles.Forza,storeFile,history,1); }
        catch(System.Xml.XmlException){opaqueRejected=true;}
        require(opaqueRejected && opaqueBefore.SequenceEqual(File.ReadAllBytes(storeFile)) &&
            GameConfig.TargetStatus(Profiles.Forza,storeFile)!=null, "Xbox unknown format fails without write");
        string q = ((char)96).ToString();
        string truck = $$"""
            SiiNunit
            {
              config_lines[0]: "device joy joy{001}|{BEAD1234-1234-1234-1234-1234567890AB}"
              config_lines[1]: "input j_steer {{q}}joy.rz{{q}}"
              config_lines[2]: "input j_throttle {{q}}joy.ry{{q}}"
              config_lines[3]: "input j_brake {{q}}joy.rx{{q}}"
              config_lines[4]: "constant c_throt_dz 0.031111"
              config_lines[5]: "mix horn {{q}}keyboard.h?0 | joy.b16?0{{q}}"
              config_lines[6]: "mix cam1 {{q}}mouse.button2?0 | joy2.b7?0{{q}}"
            }
            """.ReplaceLineEndings("\r\n");
        Write(ets2,truck);
        var pedals=GameConfig.Prepare(Profiles.Truck,ets2,history,2);
        var truckResult = Utf8WithBom(pedals.After,out bool truckBom);
        require(truckBom && truckResult==truck.Replace("joy.ry","joy.y"),
            "ETS2 changes only throttle; steering, brake, dead zone, keyboard, mouse and extra gamepad unchanged");
        require(GameConfig.Commit(pedals,_=>false) && File.ReadAllBytes(ets2).SequenceEqual(pedals.After),
            "ETS2 commits reviewed bytes with backup");
        Reject(Profiles.Truck,ets2,truck.Replace("BEAD1234","ABCD1234"),2,"ETS2 without vJoy");
        Reject(Profiles.Truck,ets2,truck.Replace("joy.ry","joy2.ry"),2,"ETS2 selected axis bound to another device");
    }

    private static string Utf8WithBom(byte[] bytes,out bool present)
    {
        present = bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble);
        return Encoding.UTF8.GetString(bytes.AsSpan(present?3:0));
    }
}
