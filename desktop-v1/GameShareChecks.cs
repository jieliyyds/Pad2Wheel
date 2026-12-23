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
        var unknown=GameCatalog.Find("acc").Profile;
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
        byte[] exported=File.ReadAllBytes(zip);
        bool exists=false;
        try{snapshot.Save(zip);}catch(IOException){exists=true;}
        require(exists && File.ReadAllBytes(zip).SequenceEqual(exported),"existing ZIP not overwritten");
        string evoFile=Put("Saved Games/ACE/input_devices.inputdeviceconfiguration","x");
        File.WriteAllBytes(evoFile,[10,3,8,1,16]); // valid bounded top-level length-delimited protobuf envelope
        require(GameProfileShare.DiscoverUserFiles(evo,root,docs).Single().Path==evoFile &&
            GameProfileShare.Read(evo,GameProfileShare.Manual(evo,evoFile)).Binary,"known EVO binary accepted as undecoded envelope");
        File.WriteAllBytes(evoFile,[10,255]);Reject(evo,evoFile,"truncated protobuf rejected");
        string f=Put("steam/InputTranslationManager_Profiles.Profiles","<Root><RawGameControllerInputMappingProfile><Context/></RawGameControllerInputMappingProfile></Root>");
        require(!GameProfileShare.Read(fh4,GameProfileShare.Manual(fh4,f)).Binary,"Steam FH4 wheel XML accepted independently of wheel template");
        string store=Put("Packages/Microsoft.SunriseBaseGame_8wekyb3d8bbwe/TempState/scratch/User_PCLocalStorageDirectory/ConnectedStorage/InputTranslationManager/Profiles",File.ReadAllText(f));
        require(GameProfileShare.Read(fh4,GameProfileShare.Manual(fh4,store)).Platform.Contains("Xbox"),"exact Store path allowed for Profiles");
        Reject(fh4,Put("other/Profiles",File.ReadAllText(f)),"foreign Profiles rejected");
        Reject(fh4,Put("wgs/InputTranslationManager_Profiles.Profiles",File.ReadAllText(f)),"WGS rejected");
        Reject(fh4,Put("steam/LastUsedProfile",File.ReadAllText(f)),"selector file rejected");
        Reject(fh4,Put("steam/InputTranslationManager_Profiles.Profiles","<!DOCTYPE Root [<!ENTITY x SYSTEM 'file:///secret'>]><Root><RawGameControllerInputMappingProfile>&x;</RawGameControllerInputMappingProfile></Root>"),"DTD rejected");
        string generic=Put("unknown/controls.json","{\"steering\":0,\"brake\":2}");
        require(GameProfileShare.Read(unknown,GameProfileShare.Manual(unknown,generic)).Size>0,"manual readable input config for other games");
        Reject(unknown,Put("unknown/controls.json","{\"steering\":0,\"access_token\":\"private\"}"),"sensitive fields rejected");
        Reject(unknown,Put("unknown/savedgame.json","{\"steering\":0}"),"unrelated name rejected");
        Reject(unknown,Put("unknown/controls.json","not a mapping"),"non-mapping text rejected");
    }
}
