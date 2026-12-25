using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Xml;

namespace G7Pro;

// Read-only, opt-in, narrowly scoped structural summary of installation resources.
// Never export arbitrary strings, filenames, user profile IDs, config bytes or paths.
internal static class ForzaSupportProfile
{
    const uint VJoy = 0x1234BEAD;
    const int MaxFiles=256, MaxXml=512*1024, MaxTotal=16*1024*1024;
    internal static bool Available(SupportCategory c,string id,GamePlatform platform) => SupportSurvey.ForzaAvailable(c,id,platform);
    private static string Relative(string game)=>game=="fh5"?"media/inputmappingprofiles.zip":"media/base/inputmappingprofiles";
    internal static string[] Capture(SupportAnswer answer,GameProfile selected)
    {
        if(answer==null||!Available(answer.Category,answer.GameId,answer.Platform))return [];
        var lines=new List<string>{"Forza 游戏端定位（安装默认配置，不代表本次实际选用的布局）：",
            answer.Observation switch {
                SupportObservation.WheelMissing=>"玩家报告：游戏没有方向盘入口。不能仅凭文件存在断定已识别。",
                SupportObservation.InvalidConfig=>"玩家报告：方向盘配置无效。若有方向盘页面，请选正确布局并检查所有必填绑定，缺一项也可能无效。",
                SupportObservation.NoGameOutput=>"玩家报告：游戏识别但无响应。核对本次实际前台匹配与 vJoy API 写入，不能据此断定游戏读取。",
                _=>"玩家尚未确认游戏端现象。"},
            "Steam Input："+(answer.Platform==GamePlatform.Steam?(selected==null?"未知（没有同平台已保存游戏）":selected.SteamInputOff?"P2W 已勾选说明步骤（Steam 实际状态未读取）":"P2W 未勾选说明步骤（Steam 实际状态未读取）"):"Xbox App 版不以 Steam Input 设置为依据。"),
            "vJoy FFB 能力见实时驱动段。FM2023 有社区用户报告未启用 FFB 时 vJoy 不列出；这不是本机验证，也不会自动改设置。",
            "不自动读取玩家档案，不扫描存档/WGS；安装资源不是当前玩家配置。手动选择的 XML 仅检查结构。"};
        if(!answer.ShareForzaStructure){lines.Add("配置结构：未勾选自愿检查。");return lines.ToArray();}
        if(answer.ForzaLocalFile!=null)lines.AddRange(InspectPlayer(answer.ForzaLocalFile));
        else lines.Add("实际玩家布局：未手动选择；不把安装资源视为当前布局。");
        try
        {
            if(selected==null||selected.Id!=answer.GameId||selected.Platform!=answer.Platform||
                !GameConfigLocations.Safe(selected.Executable)||!File.Exists(selected.Executable)||
                !GameExecutable.IsTargetMatch(selected,selected.Executable,answer.Platform))
            {lines.Add("安装资源结构：无已保存的同平台有效游戏主程序；请先在游戏配置选择平台与主程序。");return lines.ToArray();}
            var rel=Relative(answer.GameId).Replace('/',Path.DirectorySeparatorChar);
            var root=Path.GetDirectoryName(selected.Executable);
            string target=null;
            // Only nearby known install layout, no recursive disk/user folder discovery.
            for(int i=0;i<4&&root!=null;i++,root=Path.GetDirectoryName(root))
            {
                var candidate=Path.Combine(root,rel);
                bool exists=answer.GameId=="fh5"?File.Exists(candidate):Directory.Exists(candidate);
                if(!exists)continue;
                if(!GameConfigLocations.Safe(candidate)){lines.Add("安装资源结构：文件或祖先不是允许的本地路径。");return lines.ToArray();}
                target=candidate;break;
            }
            if(target==null){lines.Add("安装资源结构："+Relative(answer.GameId)+" 未在已选主程序附近找到。");return lines.ToArray();}
            lines.AddRange(Inspect(target,answer.GameId));
        }
        catch(Exception e)when(e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {lines.Add("安装资源结构：不可读，未导出异常路径。");}
        return lines.ToArray();
    }
    private sealed class Totals
    {
        internal int Files, Invalid, Profiles, Contexts, Bindings, VJoyPrimary, VJoyBindings, Named, Numeric;
        internal readonly HashSet<string> VJoyActions=new(StringComparer.Ordinal);
        internal readonly HashSet<uint> Devices=new();
        internal bool Limited;
        internal void Merge(Totals t){Profiles+=t.Profiles;Contexts+=t.Contexts;Bindings+=t.Bindings;VJoyPrimary+=t.VJoyPrimary;VJoyBindings+=t.VJoyBindings;Named+=t.Named;Numeric+=t.Numeric;
            foreach(var a in t.VJoyActions){if(VJoyActions.Contains(a))continue;if(VJoyActions.Count<32)VJoyActions.Add(a);else Limited=true;}
            foreach(var id in t.Devices)if(Devices.Count<64)Devices.Add(id); Limited|=t.Limited;}
    }
    private static bool XmlName(string name)=>name.Length is >4 and <=150 &&
        name.EndsWith(".xml",StringComparison.OrdinalIgnoreCase) && name.All(c=>char.IsAsciiLetterOrDigit(c)||c is '_' or '-' or '.');
    private static bool ZipName(string path)
    {
        if(path.Length>256||path.Contains('\\')||path.StartsWith('/')||path.Contains(':'))return false;
        var parts=path.Split('/');
        return parts.Length<=4&&parts.All(p=>p.Length>0&&p!="."&&p!="..")&&XmlName(parts[^1])&&
            parts[^1].StartsWith("DefaultRawGameControllerMappingProfile",StringComparison.OrdinalIgnoreCase);
    }
    private static uint? Device(string value)
    {
        if(string.IsNullOrEmpty(value)||value.Length>12)return null;
        bool hex=value.StartsWith("0x",StringComparison.OrdinalIgnoreCase);
        return uint.TryParse(hex?value[2..]:value,hex?NumberStyles.AllowHexSpecifier:NumberStyles.None,CultureInfo.InvariantCulture,out var id)&&id!=0?id:null;
    }
    private static string SafeAction(string context,string key)
    {
        // These are independently source-backed FH5 named tokens only and FM numeric racing tokens.
        if(context=="INPUTCONTEXT_RACING" && key is ("INPUTCMD_GAS" or "INPUTCMD_BRAKE" or "INPUTCMD_STEERING" or "INPUTCMD_HANDBRAKE" or "INPUTCMD_SHIFTUP" or "INPUTCMD_SHIFTDOWN" or "INPUTCMD_CLUTCH"))return "FH5 "+key;
        if(context=="0" && key is "0" or "1" or "2" or "3" or "4" or "5" or "6")return "Context 0 Key "+key+"（FM2023 样本："+
            (key switch{"0"=>"油门","1"=>"刹车","2"=>"转向","3"=>"手刹","4"=>"升挡","5"=>"降挡",_=>"离合"})+"；FH5 不套用此映射）";
        return null;
    }
    private static Totals Parse(Stream stream)
    {
        var t=new Totals();
        using var reader=XmlReader.Create(stream,new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=MaxXml,MaxCharactersFromEntities=0,IgnoreComments=true});
        int profile=-1,context=-1,valueDepth=-1;
        string contextName=null,valueKey=null;
        void Binding(string key)
        {
            if(Device(reader.GetAttribute("VidPid")) is not uint d)return;
            if(t.Devices.Count<64)t.Devices.Add(d);
            if(d!=VJoy)return;
            t.VJoyBindings++;
            if(SafeAction(contextName,key) is not string a)return;
            var inputKind=reader.GetAttribute("InputType");
            string kind=inputKind switch {"Axis"=>"Axis","Button"=>"Button","POV"=>"POV","Switch"=>"Switch",_=>uint.TryParse(inputKind,NumberStyles.None,CultureInfo.InvariantCulture,out var typeCode)&&typeCode<256?typeCode.ToString(CultureInfo.InvariantCulture):"未知"};
            string index=uint.TryParse(reader.GetAttribute("Index"),NumberStyles.None,CultureInfo.InvariantCulture,out var idx)&&idx<256?idx.ToString(CultureInfo.InvariantCulture):"未知";
            string axis=uint.TryParse(reader.GetAttribute("AxisIndex"),NumberStyles.None,CultureInfo.InvariantCulture,out var ax)&&ax<256?ax.ToString(CultureInfo.InvariantCulture):"未知";
            string tuple=a+" "+kind+" Index="+index+" AxisIndex="+axis;
            if(t.VJoyActions.Contains(tuple)||t.VJoyActions.Count<32)t.VJoyActions.Add(tuple);else t.Limited=true;
        }
        while(reader.Read())
        {
            if(reader.Depth>24)throw new XmlException("Depth cap");
            if(reader.NodeType==XmlNodeType.EndElement)
            {
                if(reader.Depth==profile){profile=-1;context=-1;contextName=null;valueDepth=-1;valueKey=null;}
                else if(reader.Depth==context){context=-1;contextName=null;valueDepth=-1;valueKey=null;}
                else if(reader.Depth==valueDepth){valueDepth=-1;valueKey=null;}
                continue;
            }
            if(reader.NodeType!=XmlNodeType.Element||reader.NamespaceURI.Length!=0)continue;
            if(reader.Name=="RawGameControllerInputMappingProfile"&&profile<0)
            {
                t.Profiles++;var id=Device(reader.GetAttribute("PrimaryDeviceVidPid"));
                if(id is uint p){if(t.Devices.Count<64)t.Devices.Add(p);if(p==VJoy)t.VJoyPrimary++;}
                if(!reader.IsEmptyElement)profile=reader.Depth;
            }
            else if(profile>=0&&reader.Depth==profile+1&&reader.Name=="Context")
            {t.Contexts++;if(!reader.IsEmptyElement){context=reader.Depth;contextName=reader.GetAttribute("Context");}}
            else if(context>=0&&reader.Depth==context+1&&reader.Name=="Value")
            {
                t.Bindings++;var key=reader.GetAttribute("Key");
                if(key?.StartsWith("INPUTCMD_",StringComparison.Ordinal)==true)t.Named++;
                else if(uint.TryParse(key,NumberStyles.None,CultureInfo.InvariantCulture,out _))t.Numeric++;
                Binding(key);
                if(!reader.IsEmptyElement){valueDepth=reader.Depth;valueKey=key;}
            }
            else if(valueDepth>=0&&reader.Depth==valueDepth+1&&reader.Name is ("InputCmdLow" or "InputCmdHigh"))
            {
                // Player-saved FH5 Version 3 wheel layouts use nested commands;
                // installed defaults use direct Value attributes. Do not infer a
                // semantic action from anything beyond the known key allowlist.
                Binding(valueKey);
            }
        }
        return t;
    }
    internal static string[] InspectPlayer(string path)
    {
        const string no="手动选定玩家布局：未读取（必须是本地非 WGS 输入 XML 或已知 Profiles 文件名，拒绝链接）。";
        if(!GameConfigLocations.Safe(path)||!File.Exists(path))return [no];
        string name=Path.GetFileName(path);
        string stem=Path.GetFileNameWithoutExtension(name);
        bool fm=name.EndsWith(".xml",StringComparison.OrdinalIgnoreCase)&&stem.StartsWith("userrawgamecontrollermappingprofile",StringComparison.OrdinalIgnoreCase)&&
            stem["userrawgamecontrollermappingprofile".Length..] is {Length:>0 and <=5} suffix && suffix.All(char.IsAsciiDigit);
        bool fh=name.Equals("InputTranslationManager_Profiles.Profiles",StringComparison.OrdinalIgnoreCase)||name.Equals("InputTranslationManager.Profiles",StringComparison.OrdinalIgnoreCase)||name.Equals("Profiles",StringComparison.OrdinalIgnoreCase);
        if(!fm&&!fh)return [no];
        try
        {
            using var input=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read);
            if(input.Length<1||input.Length>MaxXml)return ["手动选定玩家布局：大小超限，未解析。"];
            using var bounded=new MemoryStream();var b=new byte[8192];int n;
            while((n=input.Read(b,0,b.Length))>0){if(bounded.Length+n>MaxXml)throw new IOException();bounded.Write(b,0,n);}
            bounded.Position=0;var t=Parse(bounded);t.Files=1;
            return ["手动选定玩家布局（玩家自行指定本地文件，不能证明游戏当前加载）：",..Summary(t,"XML")];
        }
        catch(Exception e)when(e is IOException or UnauthorizedAccessException or XmlException or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {return ["手动选定玩家布局：无法解析为安全 XML；不读取专有存档，不导出原文件。"];}
    }
    internal static string[] Inspect(string path,string game)
    {
        var t=new Totals();
        long total=0;
        if(!GameConfigLocations.Safe(path)||game is not ("fh5" or "fm2023"))return ["安装资源结构：路径不符合本地只读限制。"];
        void InspectOne(Stream stream,long length)
        {
            if(length<1||length>MaxXml||total+length>MaxTotal||t.Files>=MaxFiles){t.Limited=true;return;}
            total+=length;t.Files++;
            try
            {
                // Hard cap actual input even when ZIP entry metadata lies. No extraction.
                using var bounded=new MemoryStream(); byte[] b=new byte[8192];int n;
                while((n=stream.Read(b,0,b.Length))>0)
                {if(bounded.Length+n>length||bounded.Length+n>MaxXml)throw new IOException();bounded.Write(b,0,n);}
                bounded.Position=0;
                if(bounded.Length!=length)throw new IOException();
                t.Merge(Parse(bounded));
            }
            catch(Exception e)when(e is XmlException or IOException or InvalidDataException){t.Invalid++;}
        }
        try
        {
            if(game=="fh5")
            {
                if(!File.Exists(path)||new FileInfo(path).Length>64L*1024*1024)return ["安装资源 ZIP 不存在或超出限制。"];
                using var f=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read);
                using var zip=new ZipArchive(f,ZipArchiveMode.Read);
                if(zip.Entries.Count>2048)return ["安装资源 ZIP 条目过多，未解析。"];
                foreach(var entry in zip.Entries.Where(e=>ZipName(e.FullName)))
                {
                    if(t.Files>=MaxFiles||total>=MaxTotal){t.Limited=true;break;}
                    if(entry.Length>MaxXml||entry.Length<1){t.Limited=true;continue;}
                    using var input=entry.Open();InspectOne(input,entry.Length);
                }
            }
            else
            {
                if(!Directory.Exists(path))return ["安装资源 XML 目录不存在。"];
                foreach(var file in Directory.EnumerateFiles(path,"*.xml",SearchOption.TopDirectoryOnly).Take(MaxFiles+1))
                {
                    if(t.Files>=MaxFiles||total>=MaxTotal){t.Limited=true;break;}
                    if(!XmlName(Path.GetFileName(file))||!GameConfigLocations.Safe(file)){t.Limited=true;continue;}
                    using var input=File.Open(file,FileMode.Open,FileAccess.Read,FileShare.Read);InspectOne(input,input.Length);
                }
            }
        }
        catch(Exception e)when(e is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {return ["安装资源结构：读取失败或不是有效 ZIP/XML。未导出异常路径。"];}
        return Summary(t,game=="fh5"?"ZIP":"XML 目录");
    }
    private static string[] Summary(Totals t,string format)=> [$"映射结构摘要：{format}；检查文件={t.Files}，解析失败={t.Invalid}，映射结构={t.Profiles}，Context={t.Contexts}，Value={t.Bindings}；"+(t.Limited?"达到限制/跳过项，结果不完整。":"仅检查允许的候选文件。"),
            $"绑定格式：命名键={t.Named}，数字键={t.Numeric}；识别出硬件 VIDPID 种类={t.Devices.Count}（不含实例/序列号）。",
            $"本软件已知 vJoy VIDPID 305446573：PrimaryDeviceVidPid 匹配={t.VJoyPrimary}，Value VidPid 匹配={t.VJoyBindings}（含直属 InputCmdLow/High）；不是当前游戏实际识别结果。",
            "已核对的 vJoy 动作：" +(t.VJoyActions.Count==0?"未在被检查结构中发现":" "+string.Join("；",t.VJoyActions.OrderBy(x=>x,StringComparer.Ordinal)))+"。动作仅为被检查结构里的键，不能证明当前布局有效。"];
}
