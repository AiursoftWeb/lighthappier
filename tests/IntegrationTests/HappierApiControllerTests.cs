using System.Net;
using System.Text;
using Aiursoft.LightHappier.Services.Happier;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Aiursoft.LightHappier.Tests.IntegrationTests;

[TestClass]
public class HappierApiControllerTests : TestBase
{
    private FakeHappierRelayServer? _fakeRelay;

    protected override string[] ServerArguments =>
        _fakeRelay is null
            ? []
            :
            [
                $"Happier:ServerUrl={_fakeRelay.BaseUrl}",
                $"Happier:AccessKeyJson={_fakeRelay.AccessKeyJson}",
                "Happier:DefaultDirectory=/home/anduin/Source/Repos",
                "Happier:DefaultBackend=agy",
                "Happier:DefaultPermissionMode=yolo"
            ];

    [TestInitialize]
    public override async Task CreateServer()
    {
        _fakeRelay = new FakeHappierRelayServer();
        await _fakeRelay.StartAsync();
        await base.CreateServer();
    }

    [TestCleanup]
    public override async Task CleanServer()
    {
        await base.CleanServer();
        if (_fakeRelay is not null)
        {
            await _fakeRelay.DisposeAsync();
            _fakeRelay = null;
        }
    }

    [TestMethod]
    public async Task EnforcesAuthenticationAndTalkWithHappierPermission()
    {
        // 1. Anonymous caller gets redirected to Login on API GET
        var anonResp = await Http.GetAsync("/api/happier/sessions");
        Assert.AreEqual(HttpStatusCode.Found, anonResp.StatusCode);
        AssertRedirect(anonResp, "/Account/Login", exact: false);

        // 2. Newly registered normal user (DefaultRole is empty -> no TalkWithHappier permission)
        await RegisterAndLoginAsync();

        var homeResp = await Http.GetAsync("/");
        homeResp.EnsureSuccessStatusCode();
        var homeHtml = await homeResp.Content.ReadAsStringAsync();
        Assert.Contains("TalkWithHappier", homeHtml);
        Assert.DoesNotContain("id=\"lh-app\"", homeHtml);

        var forbiddenResp = await Http.GetAsync("/api/happier/sessions");
        Assert.AreEqual(HttpStatusCode.Found, forbiddenResp.StatusCode);
        AssertRedirect(forbiddenResp, "/Error/Code403", exact: false);
    }

    [TestMethod]
    public async Task EndToEndEncryptedSessionListMessagesSendAndSpawnWorkflow()
    {
        await LoginAsAdmin();

        // Home renders the zero-framework LightHappier console with zero UiStack references
        var homeResp = await Http.GetAsync("/");
        homeResp.EnsureSuccessStatusCode();
        var homeHtml = await homeResp.Content.ReadAsStringAsync();
        Assert.Contains("id=\"lh-app\"", homeHtml);
        Assert.DoesNotContain("/node_modules/@aiursoft/uistack/", homeHtml);

        // Feature 1: List sessions (strips 512 KB agentState, hides systemSessionV1 and archived)
        var listResp = await Http.GetAsync("/api/happier/sessions?limit=40");
        listResp.EnsureSuccessStatusCode();
        var listRaw = await listResp.Content.ReadAsStringAsync();
        Assert.IsLessThan(4096, Encoding.UTF8.GetByteCount(listRaw), "Session list payload must remain tiny (< 4 KB).");

        var listDto = JsonConvert.DeserializeObject<HappierSessionListResponse>(listRaw)!;
        Assert.IsTrue(listDto.Configured);
        Assert.HasCount(2, listDto.Sessions);
        Assert.AreEqual("sess-active", listDto.Sessions[0].Id);
        Assert.AreEqual("Build Aiursoft.LightHappier", listDto.Sessions[0].Title);
        Assert.AreEqual("agy", listDto.Sessions[0].Backend);

        // Feature 2: View last N messages (collapses consecutive tool calls, strips CLI caveats, extracts <options>)
        var msgResp = await Http.GetAsync("/api/happier/sessions/sess-active/messages?limit=12");
        msgResp.EnsureSuccessStatusCode();
        var msgDto = JsonConvert.DeserializeObject<HappierMessagesResponse>(await msgResp.Content.ReadAsStringAsync())!;
        Assert.HasCount(3, msgDto.Messages);

        Assert.AreEqual("user", msgDto.Messages[0].Role);
        Assert.Contains("29 MB", msgDto.Messages[0].Text);

        Assert.AreEqual("tools", msgDto.Messages[1].Kind);
        CollectionAssert.AreEqual(new[] { "run_command ×2", "client_view_file" }, msgDto.Messages[1].Tools);

        Assert.AreEqual("agent", msgDto.Messages[2].Role);
        Assert.DoesNotContain("<options>", msgDto.Messages[2].Text);
        CollectionAssert.AreEqual(new[] { "Ship LightHappier", "Run tests" }, msgDto.Messages[2].Options);

        // Fast-path delta poll when seq has not changed makes ZERO upstream /messages hits
        var hitsBeforeIdlePoll = _fakeRelay!.MessagesEndpointHitCount;
        var idleDeltaResp = await Http.GetAsync($"/api/happier/sessions/sess-active/messages?afterSeq={msgDto.LatestSeq}");
        idleDeltaResp.EnsureSuccessStatusCode();
        var idleDeltaDto = JsonConvert.DeserializeObject<HappierMessagesResponse>(await idleDeltaResp.Content.ReadAsStringAsync())!;
        Assert.IsEmpty(idleDeltaDto.Messages);
        Assert.AreEqual(hitsBeforeIdlePoll, _fakeRelay.MessagesEndpointHitCount);

        // Feature 3: Send message (CSRF required + wakes active session + resumes inactive session)
        using var noCsrfReq = new HttpRequestMessage(HttpMethod.Post, "/api/happier/sessions/sess-active/messages");
        noCsrfReq.Content = new StringContent("""{"text":"Blocked without CSRF"}""", Encoding.UTF8, "application/json");
        var noCsrfResp = await Http.SendAsync(noCsrfReq);
        Assert.AreEqual(HttpStatusCode.BadRequest, noCsrfResp.StatusCode);

        var csrf = await GetAntiCsrfToken("/");
        using var sendReq = new HttpRequestMessage(HttpMethod.Post, "/api/happier/sessions/sess-active/messages");
        sendReq.Content = new StringContent("""{"text":"Ship LightHappier","localId":"loc-123"}""", Encoding.UTF8, "application/json");
        sendReq.Headers.Add("RequestVerificationToken", csrf);
        var sendResp = await Http.SendAsync(sendReq);
        sendResp.EnsureSuccessStatusCode();
        var sendDto = JsonConvert.DeserializeObject<HappierSendMessageResponse>(await sendResp.Content.ReadAsStringAsync())!;
        Assert.IsTrue(sendDto.Ok);
        Assert.AreEqual("woken", sendDto.DeliveryStatus);

        Assert.IsTrue(_fakeRelay.ReceivedPendingRecords.TryDequeue(out var pendingPlain));
        Assert.IsNotNull(pendingPlain);
        Assert.AreEqual("Ship LightHappier", pendingPlain["content"]?["text"]?.Value<string>());
        Assert.AreEqual("ui", pendingPlain["meta"]?["source"]?.Value<string>());

        Assert.IsTrue(_fakeRelay.RpcCalls.TryDequeue(out var wakeRpc));
        Assert.IsNotNull(wakeRpc);
        Assert.AreEqual("sess-active:session.pendingQueue.wake.v1", wakeRpc.Method);
        Assert.AreEqual("sess-active", wakeRpc.SessionId);
        Assert.AreEqual(1, wakeRpc.DecryptedParams?["protocolVersion"]?.Value<int>());

        // Delta poll now returns the newly sent message
        var newDeltaResp = await Http.GetAsync($"/api/happier/sessions/sess-active/messages?afterSeq={msgDto.LatestSeq}");
        newDeltaResp.EnsureSuccessStatusCode();
        var newDeltaDto = JsonConvert.DeserializeObject<HappierMessagesResponse>(await newDeltaResp.Content.ReadAsStringAsync())!;
        Assert.HasCount(1, newDeltaDto.Messages);
        Assert.AreEqual("loc-123", newDeltaDto.Messages[0].LocalId);
        Assert.AreEqual("Ship LightHappier", newDeltaDto.Messages[0].Text);

        // Sending to an inactive session triggers resume-session RPC
        using var resumeSendReq = new HttpRequestMessage(HttpMethod.Post, "/api/happier/sessions/sess-idle/messages");
        resumeSendReq.Content = new StringContent("""{"text":"Wake up idle session"}""", Encoding.UTF8, "application/json");
        resumeSendReq.Headers.Add("RequestVerificationToken", csrf);
        var resumeSendResp = await Http.SendAsync(resumeSendReq);
        resumeSendResp.EnsureSuccessStatusCode();
        var resumeSendDto = JsonConvert.DeserializeObject<HappierSendMessageResponse>(await resumeSendResp.Content.ReadAsStringAsync())!;
        Assert.AreEqual("resumed", resumeSendDto.DeliveryStatus);

        Assert.IsTrue(_fakeRelay.RpcCalls.TryDequeue(out var resumeRpc));
        Assert.IsNotNull(resumeRpc);
        Assert.AreEqual("machine-proart:spawn-happy-session.provider-safe.v1", resumeRpc.Method);
        Assert.IsNull(resumeRpc.SessionId);
        Assert.AreEqual("resume-session", resumeRpc.DecryptedParams?["type"]?.Value<string>());

        // Feature 4: List spawn targets & spawn new session (including fallback when provider-safe RPC is unavailable)
        _fakeRelay.SimulateProviderSafeUnsupported = true;
        var targetsResp = await Http.GetAsync("/api/happier/spawn-targets");
        targetsResp.EnsureSuccessStatusCode();
        var targetsDto = JsonConvert.DeserializeObject<HappierSpawnTargetsResponse>(await targetsResp.Content.ReadAsStringAsync())!;
        Assert.HasCount(1, targetsDto.Machines);
        Assert.AreEqual("proart-worker", targetsDto.Machines[0].Host);

        using var spawnReq = new HttpRequestMessage(HttpMethod.Post, "/api/happier/sessions/spawn");
        spawnReq.Content = new StringContent(
            """{"machineId":"machine-proart","directory":"/home/anduin/CICI","backend":"agy","permissionMode":"yolo","initialMessage":"Hello new session!"}""",
            Encoding.UTF8,
            "application/json");
        spawnReq.Headers.Add("RequestVerificationToken", csrf);
        var spawnResp = await Http.SendAsync(spawnReq);
        spawnResp.EnsureSuccessStatusCode();
        var spawnDto = JsonConvert.DeserializeObject<HappierSpawnSessionResponse>(await spawnResp.Content.ReadAsStringAsync())!;
        Assert.IsTrue(spawnDto.Ok);
        Assert.IsFalse(string.IsNullOrWhiteSpace(spawnDto.SessionId));
        Assert.IsNotNull(spawnDto.Session);
        Assert.AreEqual("/home/anduin/CICI", spawnDto.Session.Path);

        Assert.IsTrue(_fakeRelay.RpcCalls.TryDequeue(out var spawnRpc));
        Assert.IsNotNull(spawnRpc);
        Assert.AreEqual("machine-proart:spawn-happy-session", spawnRpc.Method);
        Assert.AreEqual("/home/anduin/CICI", spawnRpc.DecryptedParams?["directory"]?.Value<string>());
    }
}
