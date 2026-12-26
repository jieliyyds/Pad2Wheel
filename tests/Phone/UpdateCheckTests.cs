using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace G7Pro;

internal static partial class Verification
{
    private const string WebsiteApi="https://pad2wheel.jielidata.com/api/release";
    private const string GitHubApi="https://api.github.com/repos/jieliyyds/Pad2Wheel/releases";
    private const string KnownManifestHash="391e3320b8bdcd4a1dd26429b51a45416e17515a0f09d4bd927a75851f4961e7";

    private sealed class UpdateStub(params Func<CancellationToken,Task<HttpResponseMessage>>[] replies) : HttpMessageHandler
    {
        internal readonly List<string> Calls = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var address=request.RequestUri.AbsoluteUri;
            bool site=address==WebsiteApi;
            Require(request.Method==HttpMethod.Get && (site||address==GitHubApi+"/latest"||address==GitHubApi+"?per_page=1"),
                "requests only fixed official website or GitHub public metadata endpoints, never an asset or response supplied URL");
            Require(request.Headers.Authorization is null && !request.Headers.Contains("Cookie") &&
                request.Headers.UserAgent.ToString()=="Pad2Wheel-UpdateCheck/1" && request.Content is null,
                "no user auth, cookies, machine data or installed version in update request");
            Require(request.Headers.Accept.ToString()==(site?"application/json":"application/vnd.github+json")&&
                request.Headers.Contains("X-GitHub-Api-Version")==!site,"host-specific headers only");
            Calls.Add(address);
            Require(Calls.Count<=replies.Length,"unexpected request, duplicate, retry or fallback after valid website result");
            return replies[Calls.Count-1](token);
        }
    }

    private sealed class UncountedMemoryStream(byte[] bytes):MemoryStream(bytes,false)
    {
        public override bool CanSeek=>false;
    }
    private static HttpResponseMessage Simulate(HttpStatusCode code,string text="",string type="application/json")
        => new(code) { Content = new StringContent(text,Encoding.UTF8,type) };
    private static Func<CancellationToken,Task<HttpResponseMessage>> Reply(Func<HttpResponseMessage> value)=>
        _=>Task.FromResult(value());

    private static async Task TestUpdateCheck()
    {
        static Func<HttpResponseMessage> Tagged(string tag,bool draft=false,bool preview=false,string body=null) =>
            () => Simulate(HttpStatusCode.OK,JsonSerializer.Serialize(
                new { tag_name=tag, draft, prerelease=preview, body, html_url="https://untrusted.invalid/asset", assets=new [] {"asset"} }));
        static string Manifest(string tag="v1.3.4",long bytes=79171487,Action<Dictionary<string,object>> alter=null)
        {
            string zip="Pad2Wheel-"+tag+"-win-x64.zip";
            // Actual current production schema; future versions are synthetic.
            var data=new Dictionary<string,object>
            {
                ["version"]=tag,["zipName"]=zip,["githubUrl"]=UpdateCheck.Project+"/releases/download/"+tag+"/"+zip,
                ["sha256"]=KnownManifestHash,["bytes"]=bytes,["size"]="75.5 MiB",
                ["zipUrl"]="/download/"+KnownManifestHash+"/"+zip,["publishedAt"]="2026-12-23T08:53:04Z",
                ["partCount"]=(bytes+16777215L)/16777216L,["storage"]="workers-kv",["mirroredAt"]="2026-12-25T09:30:32.261Z"
            };
            alter?.Invoke(data);
            return JsonSerializer.Serialize(data);
        }
        static Func<HttpResponseMessage> Site(string tag="v1.3.4",long bytes=79171487,Action<Dictionary<string,object>> alter=null)=>
            ()=>Simulate(HttpStatusCode.OK,Manifest(tag,bytes,alter));
        static Func<HttpResponseMessage> SiteUnavailable()=>()=>Simulate(HttpStatusCode.ServiceUnavailable);

        async Task<UpdateResult> Probe(string installed, UpdateState expect,params Func<HttpResponseMessage>[] replies)
        {
            var stub=new UpdateStub(replies.Select(Reply).ToArray());
            using var client=new HttpClient(stub);
            var actual=await UpdateCheck.Run(client,installed);
            Require(actual.State==expect,"expected "+expect+", got "+actual.State+" for "+installed);
            string[] chain=[WebsiteApi,GitHubApi+"/latest",GitHubApi+"?per_page=1"];
            Require(stub.Calls.SequenceEqual(chain.Take(replies.Length)),
                "website first, exactly one public metadata result, only then optional bounded GitHub fallback");
            Require((actual.ReleasePage is null)==(expect!=UpdateState.Upgrade),"release link only when a newer stable version exists");
            if(expect==UpdateState.Upgrade)Require(UpdateCheck.IsTrustedReleaseLink(actual),"only official fixed or canonical source-specific link");
            return actual;
        }
        Task<UpdateResult> Backup(string installed,UpdateState expect,params Func<HttpResponseMessage>[] replies)=>
            Probe(installed,expect,[SiteUnavailable(),..replies]);

        var websiteSame=await Probe("1.3.4",UpdateState.Latest,Site());
        Require(websiteSame.Source==UpdateSource.Website&&websiteSame.Text.Contains("已是最新版本")&&!websiteSame.InstalledAhead,
            "production v1.3.4 same version succeeds without GitHub, even on rate-limited user networks");
        var olderMirror=await Probe("1.4.0",UpdateState.Latest,Site());
        Require(olderMirror.Source==UpdateSource.Website&&olderMirror.InstalledAhead&&olderMirror.ReleasePage is null&&olderMirror.Text.Contains("当前版本较新"),
            "valid older mirror never prompts downgrade or guesses a newer GitHub version");
        var websiteUpgrade=await Probe("1.3.4",UpdateState.Upgrade,Site("v1.4.0"));
        Require(websiteUpgrade.Source==UpdateSource.Website&&websiteUpgrade.Version=="v1.4.0"&&
            websiteUpgrade.ReleasePage.AbsoluteUri==UpdateCheck.Website&&websiteUpgrade.Summary.Contains("未提供更新摘要"),
            "website discovery yields fixed website home and honest missing notes, never JSON download URL");
        await Probe("1.9.9",UpdateState.Upgrade,Site("v1.10.0"));
        await Probe("1.3.4.0",UpdateState.Latest,Site());
        await Probe("1.3.4-preview.2+build",UpdateState.Upgrade,Site());

        // Reject questionable/partial manifest content rather than
        // accidentally offering an untrusted URL or a pre-release.
        var invalid=new Func<HttpResponseMessage>[]
        {
            Site("v1.4.0-rc.1"),Site("v1.04.0"),Site("v1.4.0+build"),Site("https://untrusted.invalid"),
            Site("v1.4.0",alter:d=>d["draft"]=true),Site("v1.4.0",alter:d=>d["prerelease"]=true),
            Site("v1.4.0",alter:d=>d["prerelease"]="false"),
            Site("v1.4.0",alter:d=>d.Remove("sha256")),
            Site("v1.4.0",alter:d=>d["sha256"]="not-a-hash"),
            Site("v1.4.0",alter:d=>d["zipName"]="other.zip"),
            Site("v1.4.0",alter:d=>d["zipUrl"]="https://untrusted.invalid/Pad2Wheel.zip"),
            Site("v1.4.0",alter:d=>d["zipUrl"]="//pad2wheel.jielidata.com/download/fake.zip"),
            Site("v1.4.0",alter:d=>d["zipUrl"]="/download/../malicious.zip"),
            Site("v1.4.0",alter:d=>d["githubUrl"]="https://github.com/untrusted/elsewhere"),
            Site("v1.4.0",alter:d=>d["partCount"]=6),Site("v1.4.0",alter:d=>d["bytes"]="79171487"),
            Site("v1.4.0",bytes:0),Site("v1.4.0",bytes:250L*1024*1024+1),
            Site("v1.4.0",alter:d=>d["storage"]="other"),
            Site("v1.4.0",alter:d=>d["mirroredAt"]="2026-12-22T09:30:32.261Z"),
            ()=>Simulate(HttpStatusCode.OK,Manifest("v1.4.0").Replace("{","{\"version\":\"v8.0.0\",")),
            ()=>Simulate(HttpStatusCode.OK,Manifest("v1.4.0"),"text/html"),
            ()=>Simulate(HttpStatusCode.OK,"not-json"),
            ()=>Simulate(HttpStatusCode.OK,new string('x',16*1024+1)),
            ()=>{
                var content=new StreamContent(new UncountedMemoryStream(Encoding.UTF8.GetBytes(new string('x',16*1024+1))));
                content.Headers.ContentType=new MediaTypeHeaderValue("application/json");
                return new(HttpStatusCode.OK){Content=content};
            }
        };
        foreach(var bad in invalid)
        {
            var fallback=await Probe("1.3.4",UpdateState.Upgrade,bad,Tagged("v1.5.0"));
            Require(fallback.Source==UpdateSource.GitHub&&fallback.ReleasePage.AbsoluteUri==UpdateCheck.Project+"/releases/tag/v1.5.0",
                "bad website manifest does not become a trusted update, valid backup links to its exact tag");
        }
        foreach(var status in new[]{HttpStatusCode.NotFound,HttpStatusCode.Forbidden,HttpStatusCode.ServiceUnavailable,
            HttpStatusCode.TooManyRequests,HttpStatusCode.MovedPermanently})
            await Probe("1.3.4",UpdateState.Upgrade,()=>Simulate(status),Tagged("v1.5.0"));
        await Probe("1.3.4",UpdateState.Upgrade,()=>throw new HttpRequestException("site offline"),Tagged("v1.5.0"));
        await Probe("1.3.4",UpdateState.Upgrade,()=>throw new OperationCanceledException("site timeout"),Tagged("v1.5.0"));

        var current = await Backup("1.3.1-onboarding.rc4+01234abcd",UpdateState.Upgrade,Tagged("v1.3.1"));
        Require(current.Source==UpdateSource.GitHub&&current.ReleasePage.AbsoluteUri==UpdateCheck.Project+"/releases/tag/v1.3.1",
            "canonical GitHub release URL independent of response-supplied HTML URL and the website mirror");
        Require((await Backup("1.9.9",UpdateState.Upgrade,Tagged("v1.10.0"))).Version=="v1.10.0","versions compare semantically");
        await Backup("1.3.1+this-build",UpdateState.Latest,Tagged("V1.3.1"));
        await Backup("1.3.1.0",UpdateState.Latest,Tagged("v1.3.1"));
        await Backup("1.4.0-rc.2",UpdateState.Latest,Tagged("v1.3.9"));
        await Backup("1.3.1",UpdateState.NoStableRelease,Tagged("v2.0.0",draft:true));
        await Backup("1.3.1",UpdateState.NoStableRelease,Tagged("v2.0.0",preview:true));
        await Backup("1.3.1",UpdateState.NoStableRelease,Tagged("v2.0.0-beta.1"));
        await Backup("1.3.1",UpdateState.NoStableRelease,()=>Simulate(HttpStatusCode.NotFound),()=>Simulate(HttpStatusCode.OK,"[]"));
        await Backup("1.3.1",UpdateState.NoStableRelease,()=>Simulate(HttpStatusCode.NotFound),
            ()=>Simulate(HttpStatusCode.OK,"""[{"tag_name":"v2.0.0-beta.1","draft":false,"prerelease":true}]"""));
        foreach(var list in new[]
        {
            "not-json","{}","[null]","""[{"tag_name":"v2.0.0"}]""",
            """[{"tag_name":"v2.0.0","draft":false,"prerelease":false}]""",
            """[{"tag_name":"v2.0.0-beta.1","draft":false,"prerelease":true,"draft":true}]""",
            """[{"tag_name":"v2.0.0-beta.1","draft":false,"prerelease":true},{}]"""
        })
            await Backup("1.3.1",UpdateState.Unavailable,()=>Simulate(HttpStatusCode.NotFound),()=>Simulate(HttpStatusCode.OK,list));
        await Backup("1.3.1",UpdateState.Unavailable,()=>Simulate(HttpStatusCode.NotFound),()=>Simulate(HttpStatusCode.OK,"[]","text/html"));
        await Backup("1.3.1",UpdateState.Unavailable,()=>Simulate(HttpStatusCode.NotFound),()=>Simulate(HttpStatusCode.NotFound));
        await Backup("1.3.1",UpdateState.Unavailable,()=>Simulate(HttpStatusCode.TooManyRequests));
        await Backup("1.3.1",UpdateState.Unavailable,()=>Simulate(HttpStatusCode.Forbidden));
        await Backup("1.3.1",UpdateState.Unavailable,()=>Simulate(HttpStatusCode.MovedPermanently));
        await Backup("1.3.1",UpdateState.Unavailable,()=>throw new HttpRequestException("offline"));
        await Backup("1.3.1",UpdateState.Unavailable,()=>throw new OperationCanceledException("timeout"));
        await Backup("1.3.1",UpdateState.Unavailable,()=>Simulate(HttpStatusCode.OK,"not JSON"));
        await Backup("1.3.1",UpdateState.Unavailable,()=>Simulate(HttpStatusCode.OK,"{\"tag_name\":\"v3.0.0\"}"));
        await Backup("1.3.1",UpdateState.Unavailable,Tagged("https://untrusted.invalid/download"));
        await Backup("1.3.1",UpdateState.Unavailable,()=>Simulate(HttpStatusCode.OK,new string('a',512*1024+1)));
        await Probe("unknown install",UpdateState.Unavailable);

        var notes=await Backup("1.3.4",UpdateState.Upgrade,Tagged("v1.4.0",body:
            "# 正式版\n\n![unsafe](https://bad.invalid/image)\n```\nignore code\n```\n**设备识别**：[详细说明](https://bad.invalid/redirect) https://bad.invalid/raw\u202E"));
        Require(notes.Summary=="设备识别：详细说明"&&notes.ReleasePage.AbsoluteUri==UpdateCheck.Project+"/releases/tag/v1.4.0",
            "remote notes are bounded plain text, not a link/image/script or bidi control");
        var longNotes=await Backup("1.3.4",UpdateState.Upgrade,Tagged("v1.4.0",body:new string('测',4000)));
        Require(longNotes.Summary.Length==145&&longNotes.Summary.EndsWith("…"),"large description has a bounded preview");
        var noNotes=await Backup("1.3.4",UpdateState.Upgrade,Tagged("v1.4.0",body:"# 标题\n\n![img](https://bad.invalid/image)"));
        Require(noNotes.Summary is null,"no invented release features when notes are absent");
        Require(!UpdateCheck.IsTrustedReleaseLink(websiteUpgrade with {ReleasePage=new Uri("https://bad.invalid/")})&&
            !UpdateCheck.IsTrustedReleaseLink(websiteUpgrade with {Source=UpdateSource.GitHub})&&
            !UpdateCheck.IsTrustedReleaseLink(websiteUpgrade with {Version="v1.4.0-rc.1"})&&
            !UpdateCheck.IsTrustedReleaseLink(current with {ReleasePage=new Uri(UpdateCheck.Website)}),
            "presentation revalidates trusted source-specific destination, never injected URL or mismatched source");

        // Real async cancellation behavior, but still synthetic HTTP handlers.
        // The timeout of the first request must not cancel the fallback.
        static async Task<HttpResponseMessage> WaitForCancellation(CancellationToken token)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan,token);
            throw new InvalidOperationException("Cancellation fixture did not stop.");
        }
        {
            var stub=new UpdateStub(WaitForCancellation,async token=>
            {
                Require(!token.IsCancellationRequested,"GitHub fallback has an independent deadline");
                await Task.Delay(25,token);
                return Tagged("v1.5.0")();
            });
            using var client=new HttpClient(stub);
            var outcome=await UpdateCheck.Run(client,"1.3.4",websiteTimeout:TimeSpan.FromMilliseconds(100),githubTimeout:TimeSpan.FromSeconds(2));
            Require(outcome.State==UpdateState.Upgrade&&outcome.Source==UpdateSource.GitHub&&stub.Calls.SequenceEqual([WebsiteApi,GitHubApi+"/latest"]),
                "actual website timeout leaves independent GitHub time budget");
        }
        {
            using var canceled=new CancellationTokenSource();
            var stub=new UpdateStub(token=>{canceled.Cancel();return WaitForCancellation(token);});
            using var client=new HttpClient(stub);
            var outcome=await UpdateCheck.Run(client,"1.3.4",canceled.Token);
            Require(outcome.State==UpdateState.Unavailable&&stub.Calls.SequenceEqual([WebsiteApi]),
                "closing during website request cancels entire chain, no fallback");
        }
        {
            using var canceled=new CancellationTokenSource();
            var stub=new UpdateStub(Reply(SiteUnavailable()),token=>{canceled.Cancel();return WaitForCancellation(token);});
            using var client=new HttpClient(stub);
            var outcome=await UpdateCheck.Run(client,"1.3.4",canceled.Token);
            Require(outcome.State==UpdateState.Unavailable&&stub.Calls.SequenceEqual([WebsiteApi,GitHubApi+"/latest"]),
                "closing during GitHub fallback stops it without another query");
        }
        {
            using var canceled=new CancellationTokenSource();
            canceled.Cancel();
            var stub=new UpdateStub();
            using var client=new HttpClient(stub);
            var outcome=await UpdateCheck.Run(client,"1.3.4",canceled.Token);
            Require(outcome.State==UpdateState.Unavailable&&stub.Calls.Count==0,"closed startup sends no request");
        }

        Console.WriteLine("PASS: website-first exact production manifest, no duplicate or GitHub on valid same/newer/older website; malformed/unsafe/oversized/timeout fallback, strict stable versions, fixed official and canonical fallback links, no download, notes, independent cancellation and deadline.");
    }
}
