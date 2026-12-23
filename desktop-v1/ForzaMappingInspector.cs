using System.IO;
using System.IO.Compression;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace G7Pro;

// Read-only prototype: explicitly selected installation executable, never a user's WGS,
// cloud save or profile. No FFB, registry, writes, extracted files or game launches.
internal static class ForzaMappingInspector
{
    internal enum Game { Horizon5, Horizon6, Motorsport2023 }
    internal enum Platform { Steam, XboxPc }
    internal sealed record Binding(string Context, string Key, string InputType, int? Index, string Semantic);
    internal sealed record Profile(string Kind, bool IsDefault, IReadOnlyList<Binding> Bindings,
        IReadOnlyList<string> MissingDrivingActions);
    internal sealed record Inventory(Game GameId, Platform Store, int ExaminedXml, IReadOnlyList<Profile> Profiles,
        string DefaultGamepadEvidence, string Evidence);
    private const long MaxContainer = 64L * 1024 * 1024, MaxXml = 2L * 1024 * 1024;
    private const int MaxEntries = 4096, MaxProfiles = 512, MaxBindings = 4096, MaxAllBindings=16384, MaxDepth=64, MaxNodes=100000;
    private static readonly string[] Core = ["steering","gas","brake","shift-up","shift-down","handbrake","pause"];
    private static readonly Dictionary<string,string> Named = new(StringComparer.OrdinalIgnoreCase)
    {
        ["INPUTCMD_STEERING"]="steering", ["INPUTCMD_GAS"]="gas", ["INPUTCMD_BRAKE"]="brake",
        ["INPUTCMD_SHIFTUP"]="shift-up", ["INPUTCMD_SHIFTDOWN"]="shift-down", ["INPUTCMD_HANDBRAKE"]="handbrake",
        ["INPUTCMD_PAUSE"]="pause", ["INPUTCMD_PAUSE_GAME"]="pause", ["INPUTCMD_CLUTCH"]="clutch",
        ["INPUTCMD_MULLIGAN"]="rewind", ["INPUTCMD_SWITCH_CAMERA"]="camera"
    };
    // Numeric action IDs seen in the community FM2023 wheel sample. Not an
    // official enum, not presumed true for Horizon, and not proof of Xbox defaults.
    private static readonly Dictionary<string,string> MotorsportRace = new()
    {
        ["0"]="gas", ["1"]="brake", ["2"]="steering", ["3"]="handbrake", ["4"]="shift-up",
        ["5"]="shift-down", ["6"]="clutch", ["18"]="camera", ["21"]="rewind", ["22"]="pause"
    };
    internal static Inventory Inspect(Game game, Platform platform, string selectedExecutable)
    {
        if (!Enum.IsDefined(game) || !Enum.IsDefined(platform)) throw new InvalidDataException("Unsupported game/platform.");
        string exe = LocalPath(selectedExecutable);
        string expected = game switch { Game.Horizon5 => "ForzaHorizon5.exe", Game.Horizon6 => "ForzaHorizon6.exe",
            Game.Motorsport2023 when platform == Platform.Steam => "forza_steamworks_release_final.exe",
            _ => throw new InvalidDataException("This game/platform installation has no verified executable rule.") };
        if (!Path.GetFileName(exe).Equals(expected,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Selected executable does not match game.");
        NoLinks(exe); // root first, before probing any descendant, so links cannot redirect to UNC.
        if(!File.Exists(exe))throw new InvalidDataException("Selected executable does not exist.");
        string root = Path.GetDirectoryName(exe)!;
        var parent = Directory.GetParent(root);
        bool steam = parent?.Name.Equals("common",StringComparison.OrdinalIgnoreCase) == true &&
                     parent.Parent?.Name.Equals("steamapps",StringComparison.OrdinalIgnoreCase) == true;
        bool xbox = Path.GetFileName(root).Equals("Content",StringComparison.OrdinalIgnoreCase) &&
                    (SafeFileExists(Path.Combine(root,"MicrosoftGame.config")) ||
                     parent?.Parent?.Name.Equals("XboxGames",StringComparison.OrdinalIgnoreCase) == true);
        if ((platform==Platform.Steam && (!steam || xbox)) || (platform==Platform.XboxPc && (!xbox || steam)))
            throw new InvalidDataException("Game installation layout does not match selected platform.");
        var profiles = new List<Profile>();
        long total=0; int examined=0, allBindings=0;
        void Read(Stream input,long length)
        {
            if(length<=0 || length>MaxXml || total>MaxContainer-length || ++examined>MaxEntries)
                throw new InvalidDataException("Profile XML limits exceeded.");
            total+=length;
            // Bound actual decompressed bytes as well as declared ZIP length. Validate
            // XML depth and token count before constructing the in-memory DOM.
            using var bounded=new MemoryStream((int)length);
            byte[] buf=new byte[8192]; int read;
            while((read=input.Read(buf,0,buf.Length))!=0)
            {
                if (bounded.Length+read>length || bounded.Length+read>MaxXml)
                    throw new InvalidDataException("Profile XML decompressed size exceeds limit.");
                bounded.Write(buf,0,read);
            }
            if(bounded.Length!=length)throw new InvalidDataException("Profile XML declared size mismatch.");
            var settings=new XmlReaderSettings
            {
                DtdProcessing=DtdProcessing.Prohibit, XmlResolver=null,
                MaxCharactersInDocument=MaxXml, MaxCharactersFromEntities=1
            };
            bounded.Position=0;
            using(var scan=XmlReader.Create(bounded,settings))
            {
                int nodes=0;
                while(scan.Read())
                    if(scan.Depth>MaxDepth || ++nodes>MaxNodes)
                        throw new InvalidDataException("Profile XML nesting or token limits exceeded.");
            }
            bounded.Position=0;
            using var reader=XmlReader.Create(bounded,settings);
            var doc=XDocument.Load(reader,LoadOptions.None);
            foreach(var element in doc.Descendants().Where(e=>Kind(e)!=null))
            {
                if (profiles.Count>=MaxProfiles) throw new InvalidDataException("Too many profile entries.");
                if(element.Ancestors().Any(e=>Kind(e)!=null))
                    throw new InvalidDataException("Nested input mapping profiles are ambiguous.");
                var bindings=new List<Binding>();
                foreach(var value in element.Descendants().Where(e=>e.Name.LocalName=="Value"))
                {
                    var context=value.Ancestors().FirstOrDefault(e=>e.Name.LocalName=="Context");
                    string c=Token(context?.Attribute("Context")?.Value), k=Token(value.Attribute("Key")?.Value);
                    if(c=="" || k=="") continue;
                    var inputValues=value.Attribute("InputType")!=null ? new[]{value} :
                        value.Elements().Where(e=>e.Name.LocalName is "InputCmdLow" or "InputCmdHigh" or "InputCmd");
                    foreach(var v in inputValues)
                    {
                        if(bindings.Count>=MaxBindings || ++allBindings>MaxAllBindings) throw new InvalidDataException("Too many input bindings.");
                        string t=v.Attribute("InputType")?.Value??"";
                        t=t.ToUpperInvariant() switch {"AXIS"=>"Axis","BUTTON"=>"Button","SWITCH"=>"Switch",
                            "KEY"=>"Key","KEYBOARD"=>"Keyboard","POV"=>"POV",_=>"Other"};
                        int? i=int.TryParse(v.Attribute("Index")?.Value,out int n)&&n is >=0 and <=65535?n:null;
                        string s=Named.GetValueOrDefault(k,"");
                        if(s==""&&game==Game.Motorsport2023&&c=="0") s=MotorsportRace.GetValueOrDefault(k,"");
                        bindings.Add(new(c,k,t,i,s));
                    }
                }
                bool isDefault=element.Attribute("IsDefaultProfile")?.Value is "1" or "true" or "True";
                var missing=Core.Where(s=>!bindings.Any(b=>b.Semantic==s&&b.Index.HasValue&&b.InputType!="Other"&&
                    (b.Context=="INPUTCONTEXT_RACING" || game==Game.Motorsport2023&&b.Context=="0"))).ToArray();
                profiles.Add(new(Kind(element)!,isDefault,bindings,missing));
            }
        }
        if (game==Game.Motorsport2023)
        {
            string folder=Path.Combine(root,"media","base","inputmappingprofiles");
            NoLinks(folder);
            // Enumerate only this exact installation directory, not arbitrary folders or subdirectories.
            foreach(string path in Directory.EnumerateFiles(folder,"*.xml",SearchOption.TopDirectoryOnly))
            {
                NoLinks(path);
                using var stream=File.OpenRead(path);
                Read(stream,stream.Length);
            }
        }
        else
        {
            string archivePath=Path.Combine(root,"media","inputmappingprofiles.zip");
            NoLinks(archivePath);
            using var stream=File.OpenRead(archivePath);
            if (stream.Length>MaxContainer) throw new InvalidDataException("Archive too large.");
            using var zip=new ZipArchive(stream,ZipArchiveMode.Read);
            if(zip.Entries.Count>MaxEntries) throw new InvalidDataException("Archive too many entries.");
            var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long declaredTotal=0;
            foreach(var entry in zip.Entries)
            {
                string name=entry.FullName;
                if(name.Length==0 || name.Length>256 || name.Contains('\\') || name.Contains(':') ||
                   name.StartsWith('/') || name.Contains("//") || name.Split('/').Any(x=>x is "." or "..") ||
                   ((entry.ExternalAttributes>>16)&0xF000)==0xA000 ||
                   name.Any(char.IsControl) || !names.Add(name))
                    throw new InvalidDataException("Unsafe or duplicate ZIP path.");
                // Reject oversized entries even if not XML. No extraction.
                if(entry.Length>MaxContainer || declaredTotal>MaxContainer-entry.Length)
                    throw new InvalidDataException("Oversized archive contents.");
                declaredTotal+=entry.Length;
                if(!name.EndsWith(".xml",StringComparison.OrdinalIgnoreCase)) continue;
                using var contents=entry.Open();
                Read(contents,entry.Length);
            }
        }
        return new(game,platform,examined,profiles,
            profiles.Any(p=>p.Kind=="GamepadCandidate"&&p.IsDefault)?"candidate-only":"missing",
            "Read-only schema inventory. Numeric Motorsport actions are community evidence. No native preset or gameplay verified.");
    }
    private static string? Kind(XElement e) => e.Name.LocalName.ToUpperInvariant() switch
    {
        "RAWGAMECONTROLLERINPUTMAPPINGPROFILE"=>"Wheel",
        "GAMEPADINPUTMAPPINGPROFILE" or "XINPUTGAMEPADINPUTMAPPINGPROFILE"=>"GamepadCandidate",
        _=>null
    };
    // Never export names, path, GUID, VID/PID, metadata, raw XML or arbitrary strings.
    private static string Token(string? text) => text!=null && text.Length<=100 &&
        Regex.IsMatch(text,@"\A(?:[0-9]+|INPUT(?:CMD|CONTEXT)_[A-Z0-9_]+)\z",RegexOptions.CultureInvariant)
        ?text:"";
    private static string LocalPath(string raw)
    {
        // Pure string checks MUST precede File.Exists/attributes/drive probing.
        if(string.IsNullOrWhiteSpace(raw) || raw.Any(char.IsControl) ||
           raw.StartsWith(@"\") || raw.StartsWith("//") || !Path.IsPathFullyQualified(raw))
            throw new InvalidDataException("Installation path must be local and absolute.");
        if(OperatingSystem.IsWindows() &&
           (raw.Length<3 || !char.IsAsciiLetter(raw[0]) || raw[1]!=':' ||
            (raw[2]!='\\' && raw[2]!='/') || raw.AsSpan(2).Contains(':')))
            throw new InvalidDataException("Installation must be on a drive-letter local path.");
        string full=Path.GetFullPath(raw);
        string? root=Path.GetPathRoot(full);
        if(string.IsNullOrEmpty(root) || new DriveInfo(root).DriveType!=DriveType.Fixed)
            throw new InvalidDataException("Installation drive must be local fixed storage.");
        return full;
    }
    private static bool SafeFileExists(string path)
    {
        // Parent has already been verified by NoLinks(executable).
        try { return (File.GetAttributes(path)&(FileAttributes.ReparsePoint|FileAttributes.Directory))==0; }
        catch(FileNotFoundException){ return false; }
        catch(DirectoryNotFoundException){ return false; }
    }
    private static void NoLinks(string path)
    {
        var ancestors=new Stack<string>();
        for(string? p=path;p!=null;p=Path.GetDirectoryName(p))ancestors.Push(p);
        while(ancestors.TryPop(out string? p))
        {
            try
            {
                if((File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0)
                    throw new InvalidDataException("Installation path contains a link/reparse point.");
            }
            catch(FileNotFoundException){throw new InvalidDataException("Installation path not found.");}
            catch(DirectoryNotFoundException){throw new InvalidDataException("Installation path not found.");}
        }
    }
}
