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
        static Func<HttpResponseMessage> Tagged(string tag,bool draft=false,bool preview=false) =>
            () => Simulate(HttpStatusCode.OK,System.Text.Json.JsonSerializer.Serialize(
                new { tag_name=tag, draft, prerelease=preview, html_url="https://untrusted.invalid/asset", assets=new [] {"asset"} }));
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
        Console.WriteLine("PASS: public-only manual update request, stable semantic comparison, no-release/offline/rate-limit distinction, strict official links.");
    }
}
