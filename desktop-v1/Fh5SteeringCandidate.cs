using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace G7Pro;

// FH5 player-saved, already recognized wheel layout only. Never builds stock
// defaults, changes a gamepad profile, edits the install ZIP, or touches WGS.
internal static class Fh5SteeringCandidate
{
    internal const string DotName="InputTranslationManager.Profiles";
    internal const string UnderscoreName="InputTranslationManager_Profiles.Profiles";
    private const uint VJoy=0x1234BEAD;
    private const int MaxBytes=8*1024*1024;
    private static string[] Names=[DotName,UnderscoreName];
    internal sealed record Plan(int Slot,uint OldIndex,byte[] Candidate);
    internal sealed record Preview(string Name,byte[] Original,Plan[] Plans,int AlreadyCorrect);
    private static bool LocalInput(string path, GamePlatform platform)
    {
        if(platform is not (GamePlatform.Steam or GamePlatform.Xbox)||!GameConfigLocations.Safe(path)||!File.Exists(path))return false;
        string name=Path.GetFileName(path);
        if(!Names.Contains(name,StringComparer.OrdinalIgnoreCase)&&!name.Equals("Profiles",StringComparison.OrdinalIgnoreCase))return false;
        string[] parts=Path.GetFullPath(path).Split([Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar],StringSplitOptions.RemoveEmptyEntries);
        if(parts.Any(p=>p.Equals("media",StringComparison.OrdinalIgnoreCase)||p.Equals("wgs",StringComparison.OrdinalIgnoreCase)))return false;
        // Known Steam account folders must match appid and chosen platform;
        // a manually copied file outside them is still only structural evidence.
        for(int i=0;i+3<parts.Length;i++)
            if(parts[i].Equals("userdata",StringComparison.OrdinalIgnoreCase)&&parts[i+1].All(char.IsAsciiDigit)&&
                parts[i+3].Equals("remote",StringComparison.OrdinalIgnoreCase))
                return platform==GamePlatform.Steam&&parts[i+2]=="1551360";
        return true;
    }
    internal static string[] DiscoverSteam(IEnumerable<string> roots)
    {
        var result=new List<string>();
        foreach(string root in roots.Where(GameConfigLocations.Safe).Distinct(StringComparer.OrdinalIgnoreCase).Take(16))
        {
            string userdata=Path.Combine(root,"userdata");
            if(!GameConfigLocations.Safe(userdata))continue;
            try
            {
                foreach(string account in Directory.EnumerateDirectories(userdata).Take(100).Where(p=>Path.GetFileName(p).All(char.IsAsciiDigit)&&GameConfigLocations.Safe(p)))
                {
                    string remote=Path.Combine(account,"1551360","remote");
                    if(!GameConfigLocations.Safe(remote)||!Directory.Exists(remote))continue;
                    foreach(string folder in Directory.EnumerateDirectories(remote).Take(100).Where(p=>Path.GetFileName(p).All(char.IsAsciiDigit)&&GameConfigLocations.Safe(p)).Prepend(remote))
                        foreach(string name in Names)
                        {
                            string path=Path.Combine(folder,name);
                            if(LocalInput(path,GamePlatform.Steam))result.Add(path);
                            if(result.Count>=100)return result.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                        }
                }
            }
            catch(Exception error) when(error is IOException or UnauthorizedAccessException){}
        }
        return result.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }
    internal static Preview Read(string path,GamePlatform platform)
    {
        if(!LocalInput(path,platform))throw new InvalidOperationException("仅支持本地 FH5 玩家输入 Profiles 文件；拒绝 WGS、安装资源、链接和其他 Steam 应用目录。");
        using var f=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(f.Length is <=0 or >MaxBytes)throw new InvalidOperationException("输入配置文件大小异常。");
        byte[] bytes=new byte[f.Length];f.ReadExactly(bytes);
        return Prepare(Path.GetFileName(path),bytes);
    }
    private static uint? Device(string value)
    {
        if(string.IsNullOrEmpty(value)||value.Length>12)return null;
        bool hex=value.StartsWith("0x",StringComparison.OrdinalIgnoreCase);
        return uint.TryParse(hex?value[2..]:value,hex?NumberStyles.AllowHexSpecifier:NumberStyles.None,CultureInfo.InvariantCulture,out uint id)&&id!=0?id:null;
    }
    private static uint? Index(XElement e)=>uint.TryParse((string)e.Attribute("Index"),NumberStyles.None,CultureInfo.InvariantCulture,out uint idx)&&idx<256?idx:null;
    private static bool Axis(XElement el)=>Device((string)el.Attribute("VidPid"))==VJoy&&(string)el.Attribute("InputType")=="Axis";
    private static XDocument ReadXml(byte[] bytes)
    {
        if(bytes.Length is <=0 or >MaxBytes)throw new InvalidOperationException("输入配置大小异常。");
        using var stream=new MemoryStream(bytes,false);
        var settings=new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=MaxBytes,MaxCharactersFromEntities=0};
        using(var depthReader=XmlReader.Create(stream,settings))
            while(depthReader.Read())if(depthReader.Depth>24)throw new XmlException("玩家布局层级超限。");
        stream.Position=0;
        using var reader=XmlReader.Create(stream,settings);
        return XDocument.Load(reader,LoadOptions.PreserveWhitespace);
    }
    internal static Preview Prepare(string name,byte[] bytes)
    {
        if(!Names.Contains(name,StringComparer.OrdinalIgnoreCase)&&!name.Equals("Profiles",StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("不是已知的玩家 Profiles 文件名。");
        var doc=ReadXml(bytes);
        if(doc.Root?.Name!="Profiles")throw new InvalidOperationException("未识别玩家 Profiles 根结构。");
        var profiles=doc.Root.Elements("RawGameControllerInputMappingProfile").ToArray();
        if(profiles.Length>100)throw new InvalidOperationException("布局数量超限。");
        var plans=new List<Plan>();int correct=0;
        for(int slot=1;slot<=5;slot++)
        {
            var matches=profiles.Where(x=>(string)x.Attribute("UserFacingName")=="IDS_CustomWheelProfile_"+slot).ToArray();
            if(matches.Length!=1)continue;
            var profile=matches[0];
            if((string)profile.Attribute("Version")!="3"||(string)profile.Attribute("IsDefaultProfile")!="0"||Device((string)profile.Attribute("PrimaryDeviceVidPid"))!=VJoy)continue;
            var contexts=profile.Elements("Context").Where(x=>(string)x.Attribute("Context")=="INPUTCONTEXT_RACING").ToArray();
            if(contexts.Length!=1||(string)contexts[0].Attribute("Version")!="3")continue;
            var racing=contexts[0];
            // Only the independently observed player schema, never stock direct Value,
            // FH4 numeric keys, unbound values or duplicated/compound steering rows.
            var values=racing.Elements("Value").Where(x=>(string)x.Attribute("Key")=="INPUTCMD_STEERING").ToArray();
            if(values.Length!=1)continue;
            var row=values[0];
            var children=row.Elements().ToArray();
            if(children.Length!=1||children[0].Name!="InputCmdLow")continue;
            var steering=children[0];
            if(!Axis(steering)||steering.HasElements||(string)steering.Attribute("IsPrimary")!="1"||Index(steering) is not uint old)continue;
            if(old==0){correct++;continue;}
            // If another racing action is already bound to vJoy X, changing
            // steering would alias two actions. Do not silently modify it.
            if(racing.Elements("Value").Where(x=>x!=row).SelectMany(x=>x.DescendantsAndSelf()).Any(x=>Axis(x)&&Index(x)==0))continue;
            var attribute=steering.Attribute("Index");
            string originalIndex=attribute.Value;
            attribute.Value="0";
            try
            {
                using var candidate=new MemoryStream();
                using(var writer=XmlWriter.Create(candidate,new XmlWriterSettings{Encoding=new UTF8Encoding(false),Indent=false,OmitXmlDeclaration=doc.Declaration==null,NewLineHandling=NewLineHandling.None}))
                    doc.WriteTo(writer);
                byte[] changed=candidate.ToArray();
                // Reparse and compare complete XML to expected DOM to guard
                // serialization drift (all other existing bindings remain).
                if(!XNode.DeepEquals(doc.Root,ReadXml(changed).Root))throw new InvalidOperationException("候选复核失败。");
                plans.Add(new(slot,old,changed));
            }
            finally{attribute.Value=originalIndex;}
        }
        return new(name,bytes,plans.ToArray(),correct);
    }
    // Explicit output only, fixed filenames within ZIP and byte-exact original
    // backup. Never overwrites an existing file; user owns the entire packet.
    internal static void Export(string zipPath,Preview preview,Plan plan)
    {
        if(!preview.Plans.Contains(plan)||!zipPath.EndsWith(".zip",StringComparison.OrdinalIgnoreCase)||
            !GameConfigLocations.Safe(Path.GetDirectoryName(zipPath))||
            !Path.IsPathFullyQualified(zipPath)||Path.GetFileName(zipPath).Contains(':'))
            throw new InvalidOperationException("请选择本地新建 ZIP 的保存位置。");
        bool created=false;
        try
        {
            using var output=new FileStream(zipPath,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None);
            created=true;
            using(var zip=new ZipArchive(output,ZipArchiveMode.Create,true))
            {
                void Add(string name,byte[] bytes){using var entry=zip.CreateEntry(name).Open();entry.Write(bytes);}
                Add("original/"+preview.Name,preview.Original);
                Add("candidate/"+preview.Name,plan.Candidate);
                Add("说明.txt",Encoding.UTF8.GetBytes("FH5 玩家轮盘布局实验候选（尚未验证游戏）。\r\n候选只修改自定义方向盘 "+plan.Slot+" 的 vJoy 转向轴 Index："+plan.OldIndex+" → 0（X）。\r\n其余现有操作保留，不代表恢复 Xbox 原生按键；Gamepad 与方向盘是不同布局。\r\n没有自动写入原配置。请仅在确认这是本人的同版本玩家配置并且退出游戏之后测试，勿覆盖 WGS、安装目录、LastUsedProfile。\r\nSteam 云同步可能回滚，先保留本地原件。失败时从 original 文件夹还原本人原配置。Xbox App 玩家配置位置与加载行为尚未确认，不要把 Steam 存档套到 Xbox App。\r\n"));
            }
            output.Flush(true);output.Position=0;
            using var verify=new ZipArchive(output,ZipArchiveMode.Read,true);
            foreach(var pair in new[]{("original/"+preview.Name,preview.Original),("candidate/"+preview.Name,plan.Candidate)})
            {
                using var entry=verify.GetEntry(pair.Item1).Open();using var mem=new MemoryStream();entry.CopyTo(mem);
                if(!mem.ToArray().AsSpan().SequenceEqual(pair.Item2))throw new IOException("导出 ZIP 内容复核失败。");
            }
        }
        catch{if(created)try{File.Delete(zipPath);}catch(IOException){}throw;}
    }
}
