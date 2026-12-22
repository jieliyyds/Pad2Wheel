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

    internal static string MakeSignature(ushort revision,ushort usagePage,ushort usageId,string endpointHash)
        => TargetIdentity.ValidFingerprint(endpointHash)
            ? $"{Prefix}{revision:X4}:{usagePage:X4}:{usageId:X4}|{endpointHash}" : null;
    private static bool ValidSignature(string signature)
    {
        if(signature==null || !signature.StartsWith(Prefix,StringComparison.Ordinal))return false;
        string[] parts=signature[Prefix.Length..].Split('|');
        return parts.Length==2 && parts[0].Length==14 &&
            parts[0][4]==':' && parts[0][9]==':' &&
            parts[0].Where((c,i)=>i!=4 && i!=9).All(c=>Uri.IsHexDigit(c)) &&
            TargetIdentity.ValidFingerprint(parts[1]);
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
    internal static GameInputGenericLayout Load(string root,string fingerprint,string signature)
    {
        lock(Sync)
        {
            try
            {
                if(!TargetIdentity.ValidFingerprint(fingerprint)||!ValidSignature(signature))return null;
                string path=Path.Combine(root,Name);
                using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
                if(file.Length>4096)return null;
                using var reader=new StreamReader(file);
                return Validate(Decode(reader.ReadToEnd()),fingerprint,signature);
            }
            catch(IOException){return null;}
            catch(UnauthorizedAccessException){return null;}
        }
    }
    internal static void Save(string root,string fingerprint,string signature,int[] codes,int neutral)
    {
        var saved=new Record(fingerprint,signature,codes,neutral);
        if(Validate(saved,fingerprint,signature)==null)throw new UserIssue("按键识别记录不完整，不能启动。");
        lock(Sync)
        {
            Directory.CreateDirectory(root);
            string path=Path.Combine(root,Name), tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try
            {
                byte[] bytes=JsonSerializer.SerializeToUtf8Bytes(saved,Json);
                using(var file=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                {file.Write(bytes);file.Flush(true);}
                if(File.Exists(path))File.Replace(tmp,path,null);
                else File.Move(tmp,path);
                // If persistent save/validation fails do not silently proceed.
                if(Load(root,fingerprint,signature)==null)
                    throw new UserIssue("本机按键识别记录未能保存，未启动。");
            }
            finally{if(File.Exists(tmp))File.Delete(tmp);}
        }
    }
    internal static bool Exists(string root)=>File.Exists(Path.Combine(root,Name));
    internal static void Clear(string root){lock(Sync)File.Delete(Path.Combine(root,Name));}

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
            Clear(root);return !Exists(root)&&Load(root,fp,sig)==null;
        }
        finally{if(Directory.Exists(root))Directory.Delete(root,true);}
    }
}
