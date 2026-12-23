using G7Pro;
using System.IO.Compression;
using System.Text.Json;
using System.Security.Cryptography;
using static G7Pro.ForzaMappingInspector;

if(args.Length==3)
{
    // Dev-only, explicit local installation executable selected by operator.
    Console.WriteLine(JsonSerializer.Serialize(Inspect(Enum.Parse<Game>(args[0],true),
        Enum.Parse<Platform>(args[1],true),args[2]),new JsonSerializerOptions{WriteIndented=true}));
    return;
}
if(args.Length!=0)throw new ArgumentException("Usage: [game platform executablePath]; no args runs synthetic tests.");
string temp=Path.Combine(Path.GetTempPath(),"p2w-inspector-fixture-"+Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(temp);
int tests=0;
void Check(bool ok,string name){if(!ok)throw new Exception("FAIL "+name); tests++;}
void Reject(Action a,string name){try{a();}catch(Exception e)when(e is InvalidDataException or System.Xml.XmlException){tests++;return;}throw new Exception("FAIL accepted "+name);}
try
{
    string SteamPath(string game)=>Path.Combine(temp,"Steam","steamapps","common",game);
    string XboxPath(string game)=>Path.Combine(temp,"XboxGames",game,"Content");
    string Prep(string root,string exe){Directory.CreateDirectory(Path.Combine(root,"media"));string p=Path.Combine(root,exe);File.WriteAllText(p,"synthetic fixture only");return p;}
    string MakeZip(string exe,params (string,string)[] entries)
    {
        string p=Path.Combine(Path.GetDirectoryName(exe)!,"media","inputmappingprofiles.zip");
        File.Delete(p);using var z=ZipFile.Open(p,ZipArchiveMode.Create);
        foreach(var (name,xml) in entries){using var w=new StreamWriter(z.CreateEntry(name).Open());w.Write(xml);}
        return p;
    }
    const string sample="<Profiles><RawGameControllerInputMappingProfile IsDefaultProfile='1' UserFacingName='private-account' PrimaryDeviceVidPid='123' Id='private-guid'><Context Context='INPUTCONTEXT_RACING'><Value Key='INPUTCMD_STEERING' InputType='Axis' Index='0'/><Value Key='INPUTCMD_GAS'><InputCmdLow InputType='Axis' Index='1'/></Value><Value Key='secret@example.com' InputType='Button' Index='2'/></Context></RawGameControllerInputMappingProfile><GamepadInputMappingProfile IsDefaultProfile='true'><Context Context='INPUTCONTEXT_RACING'><Value Key='INPUTCMD_STEERING' InputType='Axis' Index='0'/></Context></GamepadInputMappingProfile></Profiles>";
    string fh=Prep(SteamPath("ForzaHorizon5"),"ForzaHorizon5.exe");
    string zpath=MakeZip(fh,("profile.xml",sample));
    byte[] before=SHA256.HashData(File.ReadAllBytes(zpath));
    var result=Inspect(Game.Horizon5,Platform.Steam,fh);
    Check(result.Profiles.Count==2&&result.DefaultGamepadEvidence=="candidate-only","wheel and gamepad separate");
    Check(result.Profiles[0].Bindings.Count==2&&result.Profiles[0].Bindings[1].Semantic=="gas","direct and nested, private key rejected");
    Check(result.Profiles[0].MissingDrivingActions.Contains("brake"),"missing required action");
    Check(SHA256.HashData(File.ReadAllBytes(zpath)).SequenceEqual(before),"no mutation");
    var json=JsonSerializer.Serialize(result);
    Check(!json.Contains("private")&&!json.Contains("secret@example.com")&&!json.Contains(temp),"privacy");
    Reject(()=>Inspect(Game.Horizon5,Platform.XboxPc,fh),"wrong platform");
    Reject(()=>Inspect(Game.Horizon6,Platform.Steam,fh),"wrong game");
    Reject(()=>Inspect(Game.Horizon5,Platform.Steam,@"\\no-such-host.invalid\shared\ForzaHorizon5.exe"),"no UNC access");
    Reject(()=>Inspect(Game.Horizon5,Platform.Steam,@"\\?\C:\ForzaHorizon5.exe"),"no device namespace access");
    string xbox=Prep(XboxPath("Forza Horizon 5"),"ForzaHorizon5.exe");
    MakeZip(xbox,("profile.xml",sample));
    Check(Inspect(Game.Horizon5,Platform.XboxPc,xbox).Profiles.Count==2,"Xbox installation separate");
    MakeZip(fh,("../evil.xml",sample));Reject(()=>Inspect(Game.Horizon5,Platform.Steam,fh),"traversal");
    MakeZip(fh,("same.xml",sample),("SAME.xml",sample));Reject(()=>Inspect(Game.Horizon5,Platform.Steam,fh),"duplicate");
    MakeZip(fh,("bad.xml","<!DOCTYPE foo [<!ENTITY a SYSTEM 'file:///private'>]><foo>&a;</foo>"));Reject(()=>Inspect(Game.Horizon5,Platform.Steam,fh),"DTD");
    MakeZip(fh,("huge.xml",new string('x',2*1024*1024+1)));Reject(()=>Inspect(Game.Horizon5,Platform.Steam,fh),"oversize");
    MakeZip(fh,("nest.xml","<GamepadInputMappingProfile IsDefaultProfile='true'><RawGameControllerInputMappingProfile><Context Context='INPUTCONTEXT_RACING'><Value Key='INPUTCMD_STEERING' InputType='Axis' Index='0'/></Context></RawGameControllerInputMappingProfile></GamepadInputMappingProfile>"));
    Reject(()=>Inspect(Game.Horizon5,Platform.Steam,fh),"nested profile");
    MakeZip(fh,("deep.xml",string.Concat(Enumerable.Repeat("<x>",80))+string.Concat(Enumerable.Repeat("</x>",80))));
    Reject(()=>Inspect(Game.Horizon5,Platform.Steam,fh),"excessive nesting");
    string many="<RawGameControllerInputMappingProfile><Context Context='0'>"+string.Concat(Enumerable.Repeat("<Value Key='0' InputType='Axis' Index='0'/>",3500))+"</Context></RawGameControllerInputMappingProfile>";
    MakeZip(fh,Enumerable.Range(0,5).Select(i=>("many"+i+".xml",many)).ToArray());
    Reject(()=>Inspect(Game.Horizon5,Platform.Steam,fh),"global binding budget");
    string fm=Prep(SteamPath("Forza Motorsport"),"forza_steamworks_release_final.exe");
    string loose=Path.Combine(Path.GetDirectoryName(fm)!,"media","base","inputmappingprofiles");Directory.CreateDirectory(loose);
    const string fmSample="<RawGameControllerInputMappingProfile><Context Context='0'><Value Key='0' InputType='Axis' Index='1'/><Value Key='2' InputType='Axis' Index='0'/><Value Key='4' InputType='Button' Index='1'/></Context></RawGameControllerInputMappingProfile>";
    File.WriteAllText(Path.Combine(loose,"synthetic.xml"),fmSample);
    Check(Inspect(Game.Motorsport2023,Platform.Steam,fm).Profiles.Single().Bindings.Select(b=>b.Semantic).SequenceEqual(new[]{"gas","steering","shift-up"}),"FM numeric schema evidence");
    MakeZip(fh,("numeric.xml",fmSample));
    Check(Inspect(Game.Horizon5,Platform.Steam,fh).Profiles.Single().Bindings.All(b=>b.Semantic==""),"do not infer numeric Horizon actions from FM");
    Console.WriteLine($"{tests} synthetic checks passed");
}
finally{Directory.Delete(temp,true);}
