using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using G7Probe;

namespace G7Pro;

// The exact generic endpoint declaration is validated on every acquisition.
// Store only local digests, profile revision, semantic button map and neutral
// switch state. No input samples or raw device identifiers are exported.
internal static class G7CaptureStorage
{
    private const string Name="g7-109c-button-map.json";
    private const string Prefix="v1|3537:109C|045E:02FF|0000000F|6:16:1|unlabelled|LT4:RT5|";
    private const string Name1004="g7-1004-input-map.json";
    private const string Prefix1004="v2|3537:1004|045E:02FF|0000000F|6:16:1|unlabelled|learned-triggers|";
    private static string FileName(string signature)=>signature?.StartsWith(Prefix1004,StringComparison.Ordinal)==true?Name1004:Name;
    private static readonly object Sync=new();
    private static readonly JsonSerializerOptions Json=new()
    {
        UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties=false
    };
    private sealed record Record(
        [property:JsonRequired] string Fingerprint,
        [property:JsonRequired] string Signature,
        [property:JsonRequired] int[] Codes,
        [property:JsonRequired] int Neutral);

    private sealed record Record1004(
        [property:JsonRequired] string Fingerprint,[property:JsonRequired] string Signature,
        [property:JsonRequired] int[] Codes,[property:JsonRequired] int Neutral,
        [property:JsonRequired] int Left,[property:JsonRequired] int Right,
        [property:JsonRequired] bool LeftInvert,[property:JsonRequired] bool RightInvert);
    internal static string MakeSignature(ushort revision,ushort usagePage,ushort usageId,string endpointHash,ushort product=0x109C)
        => TargetIdentity.ValidFingerprint(endpointHash) && (product==0x109C || product==0x1004&&usagePage==1&&usageId==5)
            ? $"{(product==0x1004?Prefix1004:Prefix)}{revision:X4}:{usagePage:X4}:{usageId:X4}|{endpointHash}" : null;
    private static bool ValidSignature(string signature)
    {
        if(signature==null)return false;
        string prefix=signature.StartsWith(Prefix1004,StringComparison.Ordinal)?Prefix1004:Prefix;
        if(!signature.StartsWith(prefix,StringComparison.Ordinal))return false;
        string[] parts=signature[prefix.Length..].Split('|');
        return parts.Length==2 && parts[0].Length==14 &&
            parts[0][4]==':' && parts[0][9]==':' &&
            parts[0].Where((c,i)=>i!=4 && i!=9).All(c=>Uri.IsHexDigit(c)) &&
            TargetIdentity.ValidFingerprint(parts[1]) && (prefix!=Prefix1004 || parts[0].EndsWith(":0001:0005",StringComparison.Ordinal));
    }
    private static Record Decode(string contents)
    {
        if(contents==null || contents.Length>4096)return null;
        try{return JsonSerializer.Deserialize<Record>(contents,Json);}
        catch(JsonException){return null;}
    }
    private static GameInputGenericLayout Validate(Record saved,string fingerprint,string signature)
    {
        if(saved==null || !TargetIdentity.ValidFingerprint(fingerprint)||!ValidSignature(signature)||
           saved.Fingerprint!=fingerprint||saved.Signature!=signature)return null;
        return GameInputGenericLayout.FromCapture(saved.Codes,saved.Neutral);
    }
    private static GameInputGenericLayout Validate1004(Record1004 saved,string fingerprint,string signature)
    {
        if(saved==null||!TargetIdentity.ValidFingerprint(fingerprint)||!ValidSignature(signature)||FileName(signature)!=Name1004||
            saved.Fingerprint!=fingerprint||saved.Signature!=signature)return null;
        return GameInputGenericLayout.FromCapture(saved.Codes,saved.Neutral,saved.Left,saved.Right,saved.LeftInvert,saved.RightInvert);
    }
    internal static GameInputGenericLayout Load(string root,string fingerprint,string signature)
    {
        lock(Sync)
        {
            try
            {
                if(!TargetIdentity.ValidFingerprint(fingerprint)||!ValidSignature(signature))return null;
                string path=Path.Combine(root,FileName(signature));
                using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
                if(file.Length>4096)return null;
                using var reader=new StreamReader(file);
                string content=reader.ReadToEnd();
                if(FileName(signature)==Name1004)
                {
                    if(content.Length>4096)return null;
                    try{return Validate1004(JsonSerializer.Deserialize<Record1004>(content,Json),fingerprint,signature);}
                    catch(JsonException){return null;}
                }
                return Validate(Decode(content),fingerprint,signature);
            }
            catch(IOException){return null;}
            catch(UnauthorizedAccessException){return null;}
        }
    }
    internal static void Save(string root,string fingerprint,string signature,int[] codes,int neutral,
        GameInputGenericLayout.TriggerAxis? left=null,GameInputGenericLayout.TriggerAxis? right=null)
    {
        byte[] bytes;
        if(FileName(signature)==Name1004)
        {
            if(left is not {} l||right is not {} r)throw new UserIssue("双扳机识别未完成，不能启动。");
            var saved=new Record1004(fingerprint,signature,codes,neutral,l.Index,r.Index,l.Invert,r.Invert);
            if(Validate1004(saved,fingerprint,signature)==null)throw new UserIssue("输入识别记录不完整，不能启动。");
            bytes=JsonSerializer.SerializeToUtf8Bytes(saved,Json);
        }
        else
        {
            if(left!=null||right!=null)throw new UserIssue("识别方式与设备不一致。");
            var saved=new Record(fingerprint,signature,codes,neutral);
            if(Validate(saved,fingerprint,signature)==null)throw new UserIssue("按键识别记录不完整，不能启动。");
            bytes=JsonSerializer.SerializeToUtf8Bytes(saved,Json);
        }
        lock(Sync)
        {
            Directory.CreateDirectory(root);
            string path=Path.Combine(root,FileName(signature)), tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try
            {
                using(var file=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                {file.Write(bytes);file.Flush(true);}
                if(File.Exists(path))File.Replace(tmp,path,null);
                else File.Move(tmp,path);
                if(Load(root,fingerprint,signature)==null)
                    throw new UserIssue("本机输入识别记录未能保存，未启动。");
            }
            finally{if(File.Exists(tmp))File.Delete(tmp);}
        }
    }
    internal static bool Exists(string root)=>File.Exists(Path.Combine(root,Name))||File.Exists(Path.Combine(root,Name1004));
    internal static void Clear(string root){lock(Sync){File.Delete(Path.Combine(root,Name));File.Delete(Path.Combine(root,Name1004));}}

    internal static bool Verify()
    {
        string fp=TargetIdentity.Fingerprint("fixture-a"),other=TargetIdentity.Fingerprint("fixture-b");
        string sig=MakeSignature(1,1,5,TargetIdentity.Fingerprint("endpoint-a"));
        string changed=MakeSignature(2,1,5,TargetIdentity.Fingerprint("endpoint-a"));
        int[] codes=[0,1,2,3,4,5,6,7,8,9,16,18,19,20];
        string root=Path.Combine(Path.GetTempPath(),"p2w-g7-capture-"+Guid.NewGuid().ToString("N"));
        try
        {
            Save(root,fp,sig,codes,1);
            if(Load(root,fp,sig)==null||Load(root,other,sig)!=null||Load(root,fp,changed)!=null||
                Load(root,fp,MakeSignature(1,1,5,TargetIdentity.Fingerprint("endpoint-b")))!=null)return false;
            var reloaded=Load(root,fp,sig);
            if(!reloaded.Read([.5f,.5f,.5f,.5f,1,1],new byte[16],[1],out var pad)||
                pad.Brake!=255||pad.Throttle!=255||pad.Buttons!=0)return false;
            Save(root,fp,sig,codes,1); // atomic replacement
            if(Load(root,fp,sig)==null)return false;
            var path=Path.Combine(root,Name);
            var bad=new Record(fp,sig,codes.Select((x,i)=>i==13?codes[12]:x).ToArray(),1);
            File.WriteAllText(path,JsonSerializer.Serialize(bad,Json));
            if(Load(root,fp,sig)!=null)return false;
            var valid=JsonSerializer.Serialize(new Record(fp,sig,codes,1),Json);
            File.WriteAllText(path,valid.Insert(valid.Length-1,",\"Neutral\":1"));
            if(Load(root,fp,sig)!=null)return false;
            File.WriteAllText(path,"{bad");
            if(Load(root,fp,sig)!=null)return false;
            Save(root,fp,sig,codes,1);
            string sig1004=MakeSignature(0,1,5,TargetIdentity.Fingerprint("endpoint-a"),0x1004);
            bool missingAxes=false;
            try{Save(root,fp,sig1004,codes,1);}catch(UserIssue){missingAxes=true;}
            if(!missingAxes || Load(root,fp,sig1004)!=null || Load(root,fp,sig)==null)return false;
            Save(root,fp,sig1004,codes,1,new(1,true),new(3,false));
            var separate=Load(root,fp,sig1004);
            if(separate==null||Load(root,fp,sig)==null||Load(root,other,sig1004)!=null||
                Load(root,fp,MakeSignature(0,1,5,TargetIdentity.Fingerprint("endpoint-b"),0x1004))!=null||
                Load(root,fp,MakeSignature(1,1,5,TargetIdentity.Fingerprint("endpoint-a"),0x1004))!=null||
                !separate.Read([.5f,0,.5f,1,.5f,.5f],new byte[16],[1],out var two)||two.Brake!=255||two.Throttle!=255||
                !separate.Read([.5f,1,.5f,1,.5f,.5f],new byte[16],[1],out var rt)||rt.Brake!=0||rt.Throttle!=255)return false;
            string path1004=Path.Combine(root,Name1004);
            string raw1004=File.ReadAllText(path1004);
            File.WriteAllText(path1004,raw1004.Replace("\"Right\":3","\"Right\":1"));
            if(Load(root,fp,sig1004)!=null||Load(root,fp,sig)==null)return false;
            Clear(root);return !Exists(root)&&Load(root,fp,sig)==null&&Load(root,fp,sig1004)==null;
        }
        finally{if(Directory.Exists(root))Directory.Delete(root,true);}
    }
}
