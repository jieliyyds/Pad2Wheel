using System.IO;
using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace G7Pro;

internal static partial class Verification
{
    private static void VerifyFh5Steering(string folder)
    {
        // Synthetic fixture modeled on independently published FH5 Version 3
        // player XML. Not a game default, not proof of real game acceptance.
        const string fixture="""
<Profiles>
 <RawGameControllerInputMappingProfile Version="3" UserFacingName="IDS_CustomWheelProfile_1" IsDefaultProfile="0" PrimaryDeviceVidPid="305446573">
  <Layout/>
  <Context Version="3" Context="INPUTCONTEXT_RACING">
   <Value Key="INPUTCMD_GAS"><InputCmdLow VidPid="305446573" InputType="Axis" Index="1" IsPrimary="1"/></Value>
   <Value Key="INPUTCMD_BRAKE"><InputCmdLow VidPid="305446573" InputType="Axis" Index="2" IsPrimary="1"/></Value>
   <Value Key="INPUTCMD_STEERING"><InputCmdLow VidPid="305446573" InputType="Axis" Index="3" InvertAxis="0" InnerDeadzone="0.1" OuterDeadzone="1.0" IsPrimary="1"/></Value>
   <Value Key="INPUTCMD_SHIFTUP"><InputCmdLow VidPid="305446573" InputType="Button" Index="7" IsPrimary="1"/></Value>
  </Context>
  <Context Version="3" Context="INPUTCONTEXT_UI"><Value Key="INPUTCMD_UI_OK_PRESS"><InputCmdLow VidPid="305446573" InputType="Button" Index="1" IsPrimary="1"/></Value></Context>
 </RawGameControllerInputMappingProfile>
 <GamepadInputMappingProfile Name="other"><Untouched Index="42"/></GamepadInputMappingProfile>
</Profiles>
""";
        string root=Path.Combine(folder,"fh5-candidate-fixture-"+Guid.NewGuid().ToString("N"));
        string remote=Path.Combine(root,"userdata","12345","1551360","remote","6789");
        Directory.CreateDirectory(remote);
        string path=Path.Combine(remote,Fh5SteeringCandidate.DotName);
        byte[] source=Encoding.UTF8.GetBytes(fixture);File.WriteAllBytes(path,source);
        var found=Fh5SteeringCandidate.DiscoverSteam([root]);
        Require(found.SequenceEqual(new[]{path}),"FH5 Steam nested dot-name player layout found via actual discovery");
        var summary=string.Join("\n",ForzaSupportProfile.InspectPlayer(path));
        Require(summary.Contains("Value VidPid 匹配=5")&&summary.Contains("FH5 INPUTCMD_STEERING Axis Index=3")&&summary.Contains("FH5 INPUTCMD_GAS Axis Index=1")&&!summary.Contains(path),"actual nested player binding report and dot-name recognized, source path not exported");
        var preview=Fh5SteeringCandidate.Read(path,GamePlatform.Steam);
        Require(preview.Plans.Length==1&&preview.Plans[0].Slot==1&&preview.Plans[0].OldIndex==3,"real candidate entrypoint recognizes unique vJoy wheel slot");
        var expected=XDocument.Parse(fixture,LoadOptions.PreserveWhitespace);
        expected.Descendants("Value").Single(x=>(string)x.Attribute("Key")=="INPUTCMD_STEERING").Element("InputCmdLow").SetAttributeValue("Index","0");
        var actual=XDocument.Parse(Encoding.UTF8.GetString(preview.Plans[0].Candidate),LoadOptions.PreserveWhitespace);
        Require(XNode.DeepEquals(expected.Root,actual.Root),"entire remaining player layout including gamepad, pedal and other contexts unchanged");
        string zip=Path.Combine(root,"candidate.zip");
        Fh5SteeringCandidate.Export(zip,preview,preview.Plans[0]);
        using(var archive=ZipFile.OpenRead(zip))
        {
            using var backup=archive.GetEntry("original/"+Fh5SteeringCandidate.DotName).Open();
            using var stream=new MemoryStream();backup.CopyTo(stream);
            Require(stream.ToArray().SequenceEqual(source),"ZIP backup byte exact original");
            Require(archive.GetEntry("candidate/"+Fh5SteeringCandidate.DotName)!=null,"candidate is local separate export");
        }
        Require(File.ReadAllBytes(path).SequenceEqual(source),"source profile never overwritten");
        bool blocked=false;
        try{Fh5SteeringCandidate.Export(zip,preview,preview.Plans[0]);}catch(IOException){blocked=true;}
        Require(blocked&&File.Exists(zip),"existing ZIP never overwritten");
        blocked=false;
        try{Fh5SteeringCandidate.Read(path,GamePlatform.Xbox);}catch(InvalidOperationException){blocked=true;}
        Require(blocked,"Xbox selection rejects actual Steam profile path");
        string copied=Path.Combine(root,"Profiles");File.WriteAllBytes(copied,source);
        Require(Fh5SteeringCandidate.Read(copied,GamePlatform.Xbox).Plans.Length==1,"manual same-schema Xbox candidate only");
        string wgs=Path.Combine(root,"wgs");Directory.CreateDirectory(wgs);string wgsPath=Path.Combine(wgs,"Profiles");File.WriteAllBytes(wgsPath,source);
        blocked=false;try{Fh5SteeringCandidate.Read(wgsPath,GamePlatform.Xbox);}catch(InvalidOperationException){blocked=true;}
        Require(blocked,"WGS refused");
        string media=Path.Combine(root,"media");Directory.CreateDirectory(media);string mediaPath=Path.Combine(media,"Profiles");File.WriteAllBytes(mediaPath,source);
        blocked=false;try{Fh5SteeringCandidate.Read(mediaPath,GamePlatform.Steam);}catch(InvalidOperationException){blocked=true;}
        Require(blocked,"installation resource refused");
        Fh5SteeringCandidate.Preview Parse(string xml)=>Fh5SteeringCandidate.Prepare(Fh5SteeringCandidate.DotName,Encoding.UTF8.GetBytes(xml));
        Require(Parse(fixture.Replace("Index=\"3\"","Index=\"0\"")).AlreadyCorrect==1,"already correct vJoy X needs no replacement");
        Require(Parse(fixture.Replace("Index=\"1\" IsPrimary", "Index=\"0\" IsPrimary")).Plans.Length==0,"reject competing vJoy X action");
        Require(Parse(fixture.Replace("INPUTCMD_STEERING","2")).Plans.Length==0,"FH4 numeric action not assumed FH5");
        Require(Parse(fixture.Replace("PrimaryDeviceVidPid=\"305446573\"","PrimaryDeviceVidPid=\"0x046dc24f\"")).Plans.Length==0,"reject other device primary");
        Require(Parse(fixture.Replace("INPUTCMD_SHIFTUP","INPUTCMD_STEERING")).Plans.Length==0,"duplicate steering mapping rejected");
        blocked=false;try{Parse("<!DOCTYPE Profiles [<!ENTITY a 'bad'>]>"+fixture);}catch(XmlException){blocked=true;}
        Require(blocked,"DTD disabled");
        File.WriteAllText(Path.Combine(root,"fh5-candidate-result.txt"),"PASS: FH5 saved-layout candidate discovery, narrow mutation, preservation, original backup, refusal checks. No real game or driver test.");
    }
}
