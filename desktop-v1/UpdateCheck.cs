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
internal sealed record UpdateResult(UpdateState State, string Version = null, Uri ReleasePage = null, string Summary = null)
{
    internal string Text => State switch
    {
        UpdateState.Idle => "启动时检查正式版，也可手动检查；不会自动下载或安装。",
        UpdateState.Checking => "正在检查正式版…",
        UpdateState.Latest => "已是最新版本。",
        UpdateState.Upgrade => "发现新版 " + Version,
        UpdateState.NoStableRelease => "目前还没有正式发布。",
        _ => "暂时无法检查。请检查网络后重试。"
    };
}

internal static class UpdateCheck
{
    internal const string Project = "https://github.com/jieliyyds/Pad2Wheel";
    internal const string Feedback = Project + "/issues";
    private const string ReleaseApi = "https://api.github.com/repos/jieliyyds/Pad2Wheel/releases";
    private const int MaxResponseBytes = 512 * 1024;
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
        using var client = new HttpClient(handler);
        return await Run(client, InstalledVersion,cancellation).ConfigureAwait(false);
    }

    internal static async Task<UpdateResult> Run(HttpClient client, string installed, CancellationToken cancellation=default)
    {
        if (cancellation.IsCancellationRequested || !TryVersion(installed,out var current,out bool currentIsPreview))
            return new(UpdateState.Unavailable);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(TimeSpan.FromSeconds(9));
        try
        {
            using var release = await Request(client,ReleaseApi+"/latest",deadline.Token).ConfigureAwait(false);
            if (release.StatusCode == HttpStatusCode.NotFound)
            {
                // /latest also returns 404 for inaccessible repos; distinguish a real empty stable channel.
                using var visible = await Request(client,ReleaseApi+"?per_page=1",deadline.Token).ConfigureAwait(false);
                return new(visible.StatusCode == HttpStatusCode.OK ? UpdateState.NoStableRelease : UpdateState.Unavailable);
            }
            if (release.StatusCode != HttpStatusCode.OK || release.Content.Headers.ContentLength > MaxResponseBytes)
                return new(UpdateState.Unavailable);
            await using var stream = await release.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false);
            var payload = new byte[MaxResponseBytes + 1];
            int read = await stream.ReadAtLeastAsync(payload, payload.Length, false, deadline.Token).ConfigureAwait(false);
            if (read == payload.Length) return new(UpdateState.Unavailable);
            return Parse(payload.AsMemory(0,read),current,currentIsPreview);
        }
        catch (Exception error) when (error is HttpRequestException or IOException or OperationCanceledException or JsonException)
        {
            return new(UpdateState.Unavailable);
        }
    }

    private static async Task<HttpResponseMessage> Request(HttpClient client,string address,CancellationToken cancellation)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get,address);
        request.Headers.UserAgent.ParseAdd("Pad2Wheel-UpdateCheck/1");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        request.Headers.Add("X-GitHub-Api-Version","2026-03-10");
        return await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,cancellation).ConfigureAwait(false);
    }

    private static UpdateResult Parse(ReadOnlyMemory<byte> json,Version current,bool currentIsPreview)
    {
        using var response = JsonDocument.Parse(json,new JsonDocumentOptions { MaxDepth=32 });
        var data = response.RootElement;
        if (data.ValueKind != JsonValueKind.Object ||
            !data.TryGetProperty("prerelease",out var prerelease) ||
            !data.TryGetProperty("draft",out var draft) ||
            prerelease.ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
            draft.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            return new(UpdateState.Unavailable);
        if (prerelease.GetBoolean() || draft.GetBoolean()) return new(UpdateState.NoStableRelease);
        if (!data.TryGetProperty("tag_name",out var field) || field.ValueKind != JsonValueKind.String ||
            !TryVersion(field.GetString(), out var released, out bool prereleaseTag))
            return new(UpdateState.Unavailable);
        if (prereleaseTag) return new(UpdateState.NoStableRelease);
        int order = released.CompareTo(current);
        if (order < 0 || (order == 0 && !currentIsPreview)) return new(UpdateState.Latest);
        var tag = field.GetString();
        // Never use an arbitrary html_url or an asset URL returned by the service.
        return new(UpdateState.Upgrade,tag,new Uri(Project+"/releases/tag/"+Uri.EscapeDataString(tag)),ReleaseSummary(data));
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
