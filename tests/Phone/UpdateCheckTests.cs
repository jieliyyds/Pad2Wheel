using System.Net;
using System.Net.Http;
using System.Text;

namespace G7Pro;

internal static partial class Verification
{
    private sealed class UpdateStub(params Func<HttpResponseMessage>[] replies) : HttpMessageHandler
    {
        internal readonly List<string> Calls = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Require(request.Method == HttpMethod.Get && request.RequestUri.Scheme == "https" &&
                request.RequestUri.Host == "api.github.com" &&
                request.RequestUri.AbsolutePath.StartsWith("/repos/jieliyyds/Pad2Wheel/releases",StringComparison.Ordinal),
                "requests only the official public release metadata endpoint");
            Require(request.Headers.Authorization is null && !request.Headers.Contains("Cookie") &&
                request.Headers.UserAgent.ToString() == "Pad2Wheel-UpdateCheck/1" && request.Content is null,
                "no user auth, cookies, machine data or installed version in update request");
            Calls.Add(request.RequestUri.PathAndQuery);
            Require(Calls.Count <= replies.Length,"unexpected external request in update test");
            return Task.FromResult(replies[Calls.Count - 1]());
        }
    }

    private static HttpResponseMessage Simulate(HttpStatusCode code,string text = "")
        => new(code) { Content = new StringContent(text, Encoding.UTF8,"application/json") };

    private static async Task TestUpdateCheck()
    {
        static Func<HttpResponseMessage> Tagged(string tag,bool draft=false,bool preview=false,string body=null) =>
            () => Simulate(HttpStatusCode.OK,System.Text.Json.JsonSerializer.Serialize(
                new { tag_name=tag, draft, prerelease=preview, body, html_url="https://untrusted.invalid/asset", assets=new [] {"asset"} }));
        async Task<UpdateResult> Probe(string installed, UpdateState expect,params Func<HttpResponseMessage>[] replies)
        {
            var stub = new UpdateStub(replies);
            using var client = new HttpClient(stub);
            var actual = await UpdateCheck.Run(client,installed);
            Require(actual.State == expect,"expected "+expect+", got "+actual.State+" for "+installed);
            Require(stub.Calls.Count==replies.Length &&
                (stub.Calls.Count==0 || stub.Calls[0].EndsWith("/releases/latest",StringComparison.Ordinal)) &&
                (stub.Calls.Count<=1 || stub.Calls[1].EndsWith("/releases?per_page=1",StringComparison.Ordinal)),
                "only the explicit metadata request and optional 404 network disambiguation");
            Require((actual.ReleasePage is null) == (expect != UpdateState.Upgrade),"release link only when a newer stable version exists");
            return actual;
        }
        var current = await Probe("1.3.1-onboarding.rc4+01234abcd",UpdateState.Upgrade,Tagged("v1.3.1"));
        Require(current.ReleasePage.AbsoluteUri == UpdateCheck.Project+"/releases/tag/v1.3.1",
            "canonical release URL independent of response-supplied HTML URL");
        Require((await Probe("1.9.9",UpdateState.Upgrade,Tagged("v1.10.0"))).Version == "v1.10.0","versions compare semantically, not as text");
        await Probe("1.3.1+this-build",UpdateState.Latest,Tagged("V1.3.1"));
        await Probe("1.3.1.0",UpdateState.Latest,Tagged("v1.3.1"));
        await Probe("1.4.0-rc.2",UpdateState.Latest,Tagged("v1.3.9"));
        await Probe("1.3.1",UpdateState.NoStableRelease,Tagged("v2.0.0",draft:true));
        await Probe("1.3.1",UpdateState.NoStableRelease,Tagged("v2.0.0",preview:true));
        await Probe("1.3.1",UpdateState.NoStableRelease,Tagged("v2.0.0-beta.1"));
        await Probe("1.3.1",UpdateState.NoStableRelease,()=>Simulate(HttpStatusCode.NotFound),()=>Simulate(HttpStatusCode.OK,"[]"));
        await Probe("1.3.1",UpdateState.Unavailable,()=>Simulate(HttpStatusCode.NotFound),()=>Simulate(HttpStatusCode.NotFound));
        await Probe("1.3.1",UpdateState.Unavailable,()=>Simulate(HttpStatusCode.TooManyRequests));
        await Probe("1.3.1",UpdateState.Unavailable,()=>Simulate(HttpStatusCode.Forbidden));
        await Probe("1.3.1",UpdateState.Unavailable,()=>Simulate(HttpStatusCode.MovedPermanently));
        await Probe("1.3.1",UpdateState.Unavailable,()=>throw new HttpRequestException("offline"));
        await Probe("1.3.1",UpdateState.Unavailable,()=>throw new OperationCanceledException("timeout"));
        await Probe("1.3.1",UpdateState.Unavailable,()=>Simulate(HttpStatusCode.OK,"not JSON"));
        await Probe("1.3.1",UpdateState.Unavailable,()=>Simulate(HttpStatusCode.OK,"{\"tag_name\":\"v3.0.0\"}"));
        await Probe("1.3.1",UpdateState.Unavailable,Tagged("https://untrusted.invalid/download"));
        await Probe("1.3.1",UpdateState.Unavailable,()=>Simulate(HttpStatusCode.OK,new string('a',512*1024+1)));
        await Probe("unknown install",UpdateState.Unavailable);

        var notes=await Probe("1.3.4",UpdateState.Upgrade,Tagged("v1.4.0",body:
            "# 正式版\n\n![unsafe](https://bad.invalid/image)\n```\nignore code\n```\n**设备识别**：[详细说明](https://bad.invalid/redirect) https://bad.invalid/raw\u202E"));
        Require(notes.Summary=="设备识别：详细说明" && notes.ReleasePage.AbsoluteUri==UpdateCheck.Project+"/releases/tag/v1.4.0",
            "remote notes are bounded plain text, not a link/image/script or bidi control");
        var longNotes=await Probe("1.3.4",UpdateState.Upgrade,Tagged("v1.4.0",body:new string('测',4000)));
        Require(longNotes.Summary.Length==145&&longNotes.Summary.EndsWith("…"),"large description has a bounded preview");
        var noNotes=await Probe("1.3.4",UpdateState.Upgrade,Tagged("v1.4.0",body:"# 标题\n\n![img](https://bad.invalid/image)"));
        Require(noNotes.Summary is null,"no invented release features when notes are absent");
        using(var canceled=new CancellationTokenSource())
        {
            canceled.Cancel();
            var stub=new UpdateStub();
            using var client=new HttpClient(stub);
            var outcome=await UpdateCheck.Run(client,"1.3.4",canceled.Token);
            Require(outcome.State==UpdateState.Unavailable&&stub.Calls.Count==0,
                "closed startup can be canceled before a request starts");
        }

        Console.WriteLine("PASS: public-only stable update metadata, semantic version comparison, no-release/offline/rate-limit distinction, strict official links, bounded safe release-note preview and cancellation.");
    }
}
