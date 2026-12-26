using System.IO;
using System.Globalization;
using System.Text;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace G7Pro;

internal enum UpdateState { Idle, Checking, Latest, Upgrade, NoStableRelease, Unavailable }
internal enum UpdateSource { None, Website, GitHub }
internal sealed record UpdateResult(UpdateState State, string Version = null, Uri ReleasePage = null, string Summary = null,
    UpdateSource Source=UpdateSource.None,bool InstalledAhead=false)
{
    internal string SourceLabel => Source switch
    {
        UpdateSource.Website=>"官网",
        UpdateSource.GitHub=>"GitHub 备用渠道",
        _=>""
    };
    private string Origin => Source==UpdateSource.None?"":" · "+SourceLabel;
    private string InChannel => Source==UpdateSource.None?"":"（"+SourceLabel+"）";
    internal string Text => State switch
    {
        UpdateState.Idle => "启动时优先检查官网正式版，也可手动检查；不会自动下载或安装。",
        UpdateState.Checking => "正在检查正式版…",
        UpdateState.Latest => (InstalledAhead?"当前版本较新，无需更新":"已是最新版本")+InChannel+"。",
        UpdateState.Upgrade => "发现新版 " + Version+Origin,
        UpdateState.NoStableRelease => "目前还没有正式发布。"+Origin,
        _ => "官网及备用渠道暂时无法确认版本，请稍后重试。"
    };
}

internal static class UpdateCheck
{
    internal const string Website="https://pad2wheel.jielidata.com/";
    internal const string Project = "https://github.com/jieliyyds/Pad2Wheel";
    internal const string Feedback = Project + "/issues";
    private const string WebsiteReleaseApi=Website+"api/release";
    private const string ReleaseApi = "https://api.github.com/repos/jieliyyds/Pad2Wheel/releases";
    private const int MaxWebsiteResponseBytes=16*1024;
    private const int MaxResponseBytes=512*1024;
    private const long ManifestPackageLimit=250L*1024*1024;
    private const long ManifestChunkBytes=16L*1024*1024;
    private const string WebsiteSummary="官网已确认正式 Windows 版本，但未提供更新摘要；请前往官网查看下载。";
    private static readonly Regex WebsiteVersionTag = new(
        """\Av(?:0|[1-9][0-9]{0,8})\.(?:0|[1-9][0-9]{0,8})\.(?:0|[1-9][0-9]{0,8})\z""",
        RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
    private static readonly Regex ManifestHash=new(
        """\A[a-f0-9]{64}\z""",RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
    private static readonly Regex VersionTag = new(
        """\A[vV]?(?<core>(?:0|[1-9][0-9]{0,8})(?:\.(?:0|[1-9][0-9]{0,8})){2,3})(?<pre>-[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?(?:\+[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?\z""",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    internal static string InstalledVersion
    {
        get
        {
            var assembly = typeof(UpdateCheck).Assembly;
            return (assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                ?? assembly.GetName().Version?.ToString() ?? "未知").Split('+')[0];
        }
    }

    internal static async Task<UpdateResult> Run(CancellationToken cancellation=default)
    {
        using var handler = new HttpClientHandler
        {
            AllowAutoRedirect = false, UseCookies = false, UseDefaultCredentials = false, MaxResponseHeadersLength = 16
        };
        using var client = new HttpClient(handler){Timeout=System.Threading.Timeout.InfiniteTimeSpan};
        return await Run(client, InstalledVersion,cancellation).ConfigureAwait(false);
    }

    internal static async Task<UpdateResult> Run(HttpClient client,string installed,CancellationToken cancellation=default,
        TimeSpan? websiteTimeout=null,TimeSpan? githubTimeout=null)
    {
        if (cancellation.IsCancellationRequested || !TryVersion(installed,out var current,out bool currentIsPreview))
            return new(UpdateState.Unavailable);
        // The production site's existing release manifest is the primary
        // channel. One successful check never also hits GitHub. Separate
        // linked deadlines keep a slow website from consuming the backup's
        // entire budget, without retries or background polling.
        var first=await WebsiteCheck(client,current,currentIsPreview,cancellation,
            websiteTimeout??TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        if(cancellation.IsCancellationRequested)return new(UpdateState.Unavailable);
        if(first.State!=UpdateState.Unavailable)return first;
        var backup=await GitHubCheck(client,current,currentIsPreview,cancellation,
            githubTimeout??TimeSpan.FromSeconds(9)).ConfigureAwait(false);
        return cancellation.IsCancellationRequested?new(UpdateState.Unavailable):backup;
    }

    private static async Task<UpdateResult> WebsiteCheck(HttpClient client,Version current,bool preview,CancellationToken lifetime,TimeSpan budget)
    {
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        deadline.CancelAfter(budget);
        try
        {
            using var response=await Request(client,WebsiteReleaseApi,false,deadline.Token).ConfigureAwait(false);
            if(response.StatusCode!=HttpStatusCode.OK||
                !string.Equals(response.Content.Headers.ContentType?.MediaType,"application/json",StringComparison.OrdinalIgnoreCase))
                return new(UpdateState.Unavailable);
            var json=await ReadPayload(response,MaxWebsiteResponseBytes,deadline.Token).ConfigureAwait(false);
            return !deadline.IsCancellationRequested&&json is { } payload?
                ParseWebsite(payload,current,preview):new(UpdateState.Unavailable);
        }
        catch(Exception error)when(error is HttpRequestException or IOException or OperationCanceledException or JsonException)
        {return new(UpdateState.Unavailable);}
    }

    private static async Task<UpdateResult> GitHubCheck(HttpClient client,Version current,bool preview,CancellationToken lifetime,TimeSpan budget)
    {
        if(lifetime.IsCancellationRequested)return new(UpdateState.Unavailable);
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        deadline.CancelAfter(budget);
        try
        {
            using var release = await Request(client,ReleaseApi+"/latest",true,deadline.Token).ConfigureAwait(false);
            if (release.StatusCode == HttpStatusCode.NotFound)
            {
                // /latest also returns 404 for inaccessible repos; distinguish a real empty stable channel.
                if(deadline.IsCancellationRequested)return new(UpdateState.Unavailable);
                using var visible = await Request(client,ReleaseApi+"?per_page=1",true,deadline.Token).ConfigureAwait(false);
                if(visible.StatusCode!=HttpStatusCode.OK)return new(UpdateState.Unavailable);
                var media=visible.Content.Headers.ContentType?.MediaType;
                if(!string.Equals(media,"application/json",StringComparison.OrdinalIgnoreCase)&&
                    !string.Equals(media,"application/vnd.github+json",StringComparison.OrdinalIgnoreCase))
                    return new(UpdateState.Unavailable);
                var list=await ReadPayload(visible,MaxResponseBytes,deadline.Token).ConfigureAwait(false);
                return !deadline.IsCancellationRequested&&list is { } listPayload?ParseNoStableList(listPayload):
                    new(UpdateState.Unavailable);
            }
            if(release.StatusCode!=HttpStatusCode.OK)return new(UpdateState.Unavailable);
            var json=await ReadPayload(release,MaxResponseBytes,deadline.Token).ConfigureAwait(false);
            return !deadline.IsCancellationRequested&&json is { } payload?
                ParseGitHub(payload,current,preview):new(UpdateState.Unavailable);
        }
        catch (Exception error) when (error is HttpRequestException or IOException or OperationCanceledException or JsonException)
        {
            return new(UpdateState.Unavailable);
        }
    }

    private static async Task<ReadOnlyMemory<byte>?> ReadPayload(HttpResponseMessage response,int limit,CancellationToken cancellation)
    {
        if(response.Content.Headers.ContentLength>limit)return null;
        await using var stream=await response.Content.ReadAsStreamAsync(cancellation).ConfigureAwait(false);
        var bytes=new byte[limit+1];
        int count=await stream.ReadAtLeastAsync(bytes,bytes.Length,false,cancellation).ConfigureAwait(false);
        if(count==bytes.Length)return null;
        return new ReadOnlyMemory<byte>(bytes,0,count);
    }

    private static async Task<HttpResponseMessage> Request(HttpClient client,string address,bool github,CancellationToken cancellation)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get,address);
        request.Headers.UserAgent.ParseAdd("Pad2Wheel-UpdateCheck/1");
        request.Headers.Accept.ParseAdd(github?"application/vnd.github+json":"application/json");
        if(github)request.Headers.Add("X-GitHub-Api-Version","2026-03-10");
        return await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,cancellation).ConfigureAwait(false);
    }

    private static string StringField(JsonElement data,string name)=>data.TryGetProperty(name,out var field)&&
        field.ValueKind==JsonValueKind.String?field.GetString():null;
    private static bool OptionalFalse(JsonElement data,string name)=>!data.TryGetProperty(name,out var field)||field.ValueKind==JsonValueKind.False;
    private static bool Timestamp(string value,out DateTimeOffset time)
    {
        time=default;
        return value is {Length:>0 and <=48}&&value.EndsWith('Z')&&
            DateTimeOffset.TryParse(value,CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal,out time);
    }

    private static UpdateResult ParseWebsite(ReadOnlyMemory<byte> json,Version current,bool currentIsPreview)
    {
        using var response=JsonDocument.Parse(json,new JsonDocumentOptions{MaxDepth=16});
        var data=response.RootElement;
        if(data.ValueKind!=JsonValueKind.Object)return new(UpdateState.Unavailable);
        var names=new HashSet<string>(StringComparer.Ordinal);
        if(data.EnumerateObject().Any(p=>!names.Add(p.Name)))return new(UpdateState.Unavailable);
        string tag=StringField(data,"version"),hash=StringField(data,"sha256");
        if(tag==null||!WebsiteVersionTag.IsMatch(tag)||!TryVersion(tag,out var released,out bool preview)||preview||
            !OptionalFalse(data,"draft")||!OptionalFalse(data,"prerelease")||
            hash==null||!ManifestHash.IsMatch(hash))return new(UpdateState.Unavailable);
        // Match the existing Worker manifest contract. Validate fields, but
        // never navigate or fetch the body-supplied download addresses.
        string expectedZip="Pad2Wheel-"+tag+"-win-x64.zip";
        if(StringField(data,"zipName")!=expectedZip||
            StringField(data,"zipUrl")!="/download/"+hash+"/"+expectedZip||
            StringField(data,"githubUrl")!=Project+"/releases/download/"+tag+"/"+expectedZip||
            StringField(data,"storage")!="workers-kv"||
            !data.TryGetProperty("bytes",out var size)||size.ValueKind!=JsonValueKind.Number||
            !size.TryGetInt64(out long bytes)||bytes<=0||bytes>ManifestPackageLimit||
            !data.TryGetProperty("partCount",out var parts)||parts.ValueKind!=JsonValueKind.Number||
            !parts.TryGetInt32(out int chunks)||chunks!=(bytes+ManifestChunkBytes-1)/ManifestChunkBytes||
            !Timestamp(StringField(data,"publishedAt"),out var published)||
            !Timestamp(StringField(data,"mirroredAt"),out var mirrored)||mirrored<published)
            return new(UpdateState.Unavailable);
        return Compare(released,current,currentIsPreview,tag,new Uri(Website),WebsiteSummary,UpdateSource.Website);
    }

    private static UpdateResult ParseNoStableList(ReadOnlyMemory<byte> json)
    {
        // A 404 /latest plus a 200 status alone proves nothing. Only a
        // well-formed public list (empty or the requested one non-stable
        // release) can corroborate that no latest stable release is visible.
        using var response=JsonDocument.Parse(json,new JsonDocumentOptions{MaxDepth=32});
        var list=response.RootElement;
        if(list.ValueKind!=JsonValueKind.Array||list.GetArrayLength()>1)return new(UpdateState.Unavailable);
        foreach(var data in list.EnumerateArray())
        {
            if(data.ValueKind!=JsonValueKind.Object)return new(UpdateState.Unavailable);
            var names=new HashSet<string>(StringComparer.Ordinal);
            if(data.EnumerateObject().Any(p=>!names.Add(p.Name))||
                !data.TryGetProperty("prerelease",out var prerelease)||
                !data.TryGetProperty("draft",out var draft)||
                prerelease.ValueKind is not (JsonValueKind.True or JsonValueKind.False)||
                draft.ValueKind is not (JsonValueKind.True or JsonValueKind.False)||
                !TryVersion(StringField(data,"tag_name"),out _,out bool preview))
                return new(UpdateState.Unavailable);
            if(!prerelease.GetBoolean()&&!draft.GetBoolean()&&!preview)
                return new(UpdateState.Unavailable); // contradicts /latest 404
        }
        return new(UpdateState.NoStableRelease,Source:UpdateSource.GitHub);
    }

    private static UpdateResult ParseGitHub(ReadOnlyMemory<byte> json,Version current,bool currentIsPreview)
    {
        using var response = JsonDocument.Parse(json,new JsonDocumentOptions { MaxDepth=32 });
        var data = response.RootElement;
        if (data.ValueKind != JsonValueKind.Object ||
            !data.TryGetProperty("prerelease",out var prerelease) ||
            !data.TryGetProperty("draft",out var draft) ||
            prerelease.ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
            draft.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            return new(UpdateState.Unavailable);
        var names=new HashSet<string>(StringComparer.Ordinal);
        if(data.EnumerateObject().Any(p=>!names.Add(p.Name)))return new(UpdateState.Unavailable);
        if (prerelease.GetBoolean() || draft.GetBoolean()) return new(UpdateState.NoStableRelease,Source:UpdateSource.GitHub);
        if (!data.TryGetProperty("tag_name",out var field) || field.ValueKind != JsonValueKind.String ||
            !TryVersion(field.GetString(), out var released, out bool prereleaseTag))
            return new(UpdateState.Unavailable);
        if (prereleaseTag) return new(UpdateState.NoStableRelease,Source:UpdateSource.GitHub);
        var tag = field.GetString();
        // GitHub fallback can legitimately be newer than the mirror. Link
        // directly to that exact validated official tag, not a stale website.
        return Compare(released,current,currentIsPreview,tag,GitHubReleasePage(tag),ReleaseSummary(data),UpdateSource.GitHub);
    }

    private static Uri GitHubReleasePage(string tag)=>new(Project+"/releases/tag/"+Uri.EscapeDataString(tag));
    private static UpdateResult Compare(Version released,Version current,bool preview,string tag,Uri page,string summary,UpdateSource source)
    {
        int order=released.CompareTo(current);
        if(order<0||(order==0&&!preview))
            return new(UpdateState.Latest,tag,Source:source,InstalledAhead:order<0);
        return new(UpdateState.Upgrade,tag,page,summary,source);
    }

    internal static bool IsTrustedReleaseLink(UpdateResult result)
    {
        if(result?.State!=UpdateState.Upgrade||result.ReleasePage?.IsAbsoluteUri!=true||
            !TryVersion(result.Version,out _,out bool preview)||preview)return false;
        return result.Source switch
        {
            UpdateSource.Website=>WebsiteVersionTag.IsMatch(result.Version)&&result.ReleasePage.AbsoluteUri==Website,
            UpdateSource.GitHub=>result.ReleasePage.AbsoluteUri==GitHubReleasePage(result.Version).AbsoluteUri,
            _=>false
        };
    }

    // Release notes are public, untrusted text. Never render remote markup,
    // activate a link, load an image or fetch any asset to show this summary.
    private static string ReleaseSummary(JsonElement data)
    {
        if(!data.TryGetProperty("body",out var field)||field.ValueKind!=JsonValueKind.String)return null;
        var body=field.GetString();
        if(string.IsNullOrWhiteSpace(body))return null;
        bool inCode=false;
        // A concise first description or bullet from the exact stable release.
        // Bound both the inspected input and the number of display characters.
        foreach(var raw in body.Split('\n').Take(100))
        {
            var line=raw.Trim();
            if(line.StartsWith("```",StringComparison.Ordinal)||line.StartsWith("~~~",StringComparison.Ordinal))
            {inCode=!inCode;continue;}
            if(inCode||line.Length==0||line.StartsWith('#')||line.StartsWith('<')||line.StartsWith('>')||
                line.StartsWith("![",StringComparison.Ordinal)||line.StartsWith("<!--",StringComparison.Ordinal))continue;
            line=Regex.Replace(line,@"!?\[([^\]]*)\]\([^)]*\)", "$1",RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
            line=Regex.Replace(line,@"https?://[^\s]+","",RegexOptions.CultureInvariant|RegexOptions.IgnoreCase|RegexOptions.NonBacktracking);
            line=line.TrimStart('-','*','+',' ').Replace("**","").Replace("__","").Replace("`","");
            var clean=new StringBuilder();
            foreach(var rune in line.EnumerateRunes())
            {
                var kind=Rune.GetUnicodeCategory(rune);
                if(Rune.IsWhiteSpace(rune))clean.Append(' ');
                else if(kind is not (UnicodeCategory.Control or UnicodeCategory.Format))clean.Append(rune.ToString());
            }
            string words=string.Join(" ",clean.ToString().Split(' ',StringSplitOptions.RemoveEmptyEntries));
            if(words.Length==0||!words.EnumerateRunes().Any(Rune.IsLetterOrDigit))continue;
            int limit=0,count=0;
            foreach(var rune in words.EnumerateRunes())
            {
                if(count==144)break;
                limit+=rune.Utf16SequenceLength;count++;
            }
            return limit<words.Length?words[..limit]+"…":words;
        }
        return null;
    }

    private static bool TryVersion(string candidate,out Version version,out bool preview)
    {
        version = null;
        preview = false;
        if (candidate is null || candidate.Length > 128) return false;
        var match = VersionTag.Match(candidate);
        if (!match.Success || !Version.TryParse(match.Groups["core"].Value,out var parts)) return false;
        version = new Version(parts.Major,parts.Minor,parts.Build,Math.Max(parts.Revision,0));
        preview = match.Groups["pre"].Success;
        return true;
    }
}
