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
        CollectionAssert.AreEqual(new[] { "run_command \u00d72", "client_view_file" }, msgDto.Messages[1].Tools);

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

    [TestMethod]
    public async Task SidebarParityOrderingAttentionDotsReadStatePinAndE2eeRenameWorkflow()
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        // Seed pinned sessions (including explicit orderEntries + dot-first promotion inside PINNED)
        _fakeRelay!.UpsertCustomSession(
            id: "sess-pin-quiet-a",
            title: "Pinned Quiet First",
            path: "/home/anduin/pin-a",
            backend: "agy",
            active: false,
            thinking: false,
            latestTurnStatus: "completed",
            seq: 4,
            lastViewedSessionSeq: 4,
            meaningfulActivityAt: now - 100_000);
        _fakeRelay.UpsertCustomSession(
            id: "sess-pin-quiet-b",
            title: "Pinned Quiet Second",
            path: "/home/anduin/pin-b",
            backend: "codex",
            active: true,
            thinking: false,
            latestTurnStatus: "completed",
            seq: 5,
            lastViewedSessionSeq: 5,
            meaningfulActivityAt: now - 10_000);
        _fakeRelay.UpsertCustomSession(
            id: "sess-pin-ready",
            title: "Pinned Ready Turn",
            path: "/home/anduin/pin-ready",
            backend: "claude",
            active: true,
            thinking: false,
            latestTurnStatus: "completed",
            seq: 8,
            lastViewedSessionSeq: 3,
            meaningfulActivityAt: now - 50_000);

        _fakeRelay.SetPinned("sess-pin-quiet-a", true, sortKey: "002", pinnedAt: now - 200_000);
        _fakeRelay.SetPinned("sess-pin-quiet-b", true, sortKey: "001", pinnedAt: now - 150_000);
        _fakeRelay.SetPinned("sess-pin-ready", true, sortKey: "003", pinnedAt: now - 100_000);
        // Explicit orderEntries puts sess-pin-quiet-a ahead of sess-pin-quiet-b despite sortKey
        _fakeRelay.ExplicitPinnedOrder.AddRange(["sess-pin-quiet-a", "sess-pin-quiet-b", "sess-pin-ready"]);

        // Seed ACTIVE attention rows (permission > working > ready > quiet)
        _fakeRelay.UpsertCustomSession(
            id: "sess-working",
            title: "Active Working Agent",
            path: "/home/anduin/working",
            backend: "gemini",
            active: true,
            thinking: true,
            latestTurnStatus: "running",
            seq: 6,
            lastViewedSessionSeq: 6,
            meaningfulActivityAt: now - 30_000);
        _fakeRelay.UpsertCustomSession(
            id: "sess-perm",
            title: "Active Needs Permission",
            path: "/home/anduin/perm",
            backend: "agy",
            active: true,
            thinking: false,
            latestTurnStatus: "running",
            seq: 5,
            lastViewedSessionSeq: 5,
            meaningfulActivityAt: now - 40_000,
            pendingPermissionRequestCount: 2);
        _fakeRelay.UpsertCustomSession(
            id: "sess-active-quiet",
            title: "Active Already Read",
            path: "/home/anduin/active-quiet",
            backend: "agy",
            active: true,
            thinking: false,
            latestTurnStatus: "completed",
            seq: 7,
            lastViewedSessionSeq: 7,
            meaningfulActivityAt: now + 5_000);

        // Seed INACTIVE failed row (must float above quiet sess-idle inside INACTIVE)
        _fakeRelay.UpsertCustomSession(
            id: "sess-failed",
            title: "Inactive Runtime Failure",
            path: "/home/anduin/failed",
            backend: "codex",
            active: false,
            thinking: false,
            latestTurnStatus: "completed",
            seq: 4,
            lastViewedSessionSeq: 4,
            meaningfulActivityAt: now - 500_000,
            hasRuntimeIssue: true);

        await LoginAsAdmin();
        var csrf = await GetAntiCsrfToken("/");

        // 1. Verify grouping (PINNED -> ACTIVE -> INACTIVE) and dot-first ordering within each section
        var listResp = await Http.GetAsync("/api/happier/sessions?limit=60");
        listResp.EnsureSuccessStatusCode();
        var listRaw = await listResp.Content.ReadAsStringAsync();
        Assert.IsLessThan(5120, Encoding.UTF8.GetByteCount(listRaw), "9-session list JSON must stay under 5 KB.");

        var listDto = JsonConvert.DeserializeObject<HappierSessionListResponse>(listRaw)!;
        var ids = listDto.Sessions.Select(s => s.Id).ToArray();
        CollectionAssert.AreEqual(
            new[]
            {
                "sess-pin-ready",
                "sess-pin-quiet-a",
                "sess-pin-quiet-b",
                "sess-perm",
                "sess-working",
                "sess-active",
                "sess-active-quiet",
                "sess-failed",
                "sess-idle"
            },
            ids);

        var byId = listDto.Sessions.ToDictionary(s => s.Id, StringComparer.Ordinal);
        Assert.AreEqual("pinned", byId["sess-pin-ready"].Section);
        Assert.AreEqual("ready", byId["sess-pin-ready"].AttentionState);
        Assert.IsTrue(byId["sess-pin-ready"].HasUnread);

        Assert.AreEqual("pinned", byId["sess-pin-quiet-a"].Section);
        Assert.AreEqual("quiet", byId["sess-pin-quiet-a"].AttentionState);
        Assert.IsFalse(byId["sess-pin-quiet-a"].HasUnread);

        Assert.AreEqual("active", byId["sess-perm"].Section);
        Assert.AreEqual("permission", byId["sess-perm"].AttentionState);

        Assert.AreEqual("active", byId["sess-working"].Section);
        Assert.AreEqual("working", byId["sess-working"].AttentionState);

        Assert.AreEqual("active", byId["sess-active"].Section);
        Assert.AreEqual("ready", byId["sess-active"].AttentionState);
        Assert.IsTrue(byId["sess-active"].HasUnread);

        Assert.AreEqual("active", byId["sess-active-quiet"].Section);
        Assert.AreEqual("quiet", byId["sess-active-quiet"].AttentionState);

        Assert.AreEqual("inactive", byId["sess-failed"].Section);
        Assert.AreEqual("failed", byId["sess-failed"].AttentionState);

        Assert.AreEqual("inactive", byId["sess-idle"].Section);
        Assert.AreEqual("quiet", byId["sess-idle"].AttentionState);

        // 2. Two-way Read-State Sync (mark read -> quiet, mark unread -> ready)
        using (var markReadReq = new HttpRequestMessage(HttpMethod.Post, "/api/happier/sessions/sess-active/read-state"))
        {
            markReadReq.Content = new StringContent("""{"state":"read"}""", Encoding.UTF8, "application/json");
            markReadReq.Headers.Add("RequestVerificationToken", csrf);
            var markReadResp = await Http.SendAsync(markReadReq);
            markReadResp.EnsureSuccessStatusCode();
            var markReadDto = JsonConvert.DeserializeObject<HappierSetReadStateResponse>(await markReadResp.Content.ReadAsStringAsync())!;
            Assert.IsTrue(markReadDto.Ok);
            Assert.AreEqual("read", markReadDto.State);
            Assert.AreEqual(6, markReadDto.LastViewedSessionSeq);
        }

        Assert.IsTrue(_fakeRelay.ReadStateCalls.TryDequeue(out var recordedRead));
        Assert.AreEqual("sess-active", recordedRead!.SessionId);
        Assert.AreEqual("read", recordedRead.State);
        Assert.AreEqual(6, recordedRead.ResultingLastViewedSeq);

        var afterReadList = JsonConvert.DeserializeObject<HappierSessionListResponse>(
            await (await Http.GetAsync("/api/happier/sessions?limit=60")).Content.ReadAsStringAsync())!;
        var sessActiveAfterRead = afterReadList.Sessions.Single(s => s.Id == "sess-active");
        Assert.AreEqual("quiet", sessActiveAfterRead.AttentionState);
        Assert.IsFalse(sessActiveAfterRead.HasUnread);

        using (var markUnreadReq = new HttpRequestMessage(HttpMethod.Post, "/api/happier/sessions/sess-active/read-state"))
        {
            markUnreadReq.Content = new StringContent("""{"state":"unread"}""", Encoding.UTF8, "application/json");
            markUnreadReq.Headers.Add("RequestVerificationToken", csrf);
            var markUnreadResp = await Http.SendAsync(markUnreadReq);
            markUnreadResp.EnsureSuccessStatusCode();
        }

        var afterUnreadList = JsonConvert.DeserializeObject<HappierSessionListResponse>(
            await (await Http.GetAsync("/api/happier/sessions?limit=60")).Content.ReadAsStringAsync())!;
        var sessActiveAfterUnread = afterUnreadList.Sessions.Single(s => s.Id == "sess-active");
        Assert.AreEqual("ready", sessActiveAfterUnread.AttentionState);
        Assert.IsTrue(sessActiveAfterUnread.HasUnread);

        // 3. Two-way Pin & Unpin Sync (no duplicate rows across PINNED and INACTIVE)
        using (var pinReq = new HttpRequestMessage(HttpMethod.Post, "/api/happier/sessions/sess-idle/pin"))
        {
            pinReq.Content = new StringContent("""{"pinned":true}""", Encoding.UTF8, "application/json");
            pinReq.Headers.Add("RequestVerificationToken", csrf);
            var pinResp = await Http.SendAsync(pinReq);
            pinResp.EnsureSuccessStatusCode();
            var pinDto = JsonConvert.DeserializeObject<HappierSetPinResponse>(await pinResp.Content.ReadAsStringAsync())!;
            Assert.IsTrue(pinDto.Ok);
            Assert.IsTrue(pinDto.Pinned);
        }

        Assert.IsTrue(_fakeRelay.IsPinned("sess-idle"));
        Assert.IsTrue(_fakeRelay.PinCalls.TryDequeue(out var recordedPin));
        Assert.AreEqual("sess-idle", recordedPin!.SessionId);
        Assert.IsTrue(recordedPin.Pinned);
        var afterPinList = JsonConvert.DeserializeObject<HappierSessionListResponse>(
            await (await Http.GetAsync("/api/happier/sessions?limit=60")).Content.ReadAsStringAsync())!;
        Assert.AreEqual(1, afterPinList.Sessions.Count(s => s.Id == "sess-idle"));
        Assert.AreEqual("pinned", afterPinList.Sessions.Single(s => s.Id == "sess-idle").Section);

        using (var unpinReq = new HttpRequestMessage(HttpMethod.Post, "/api/happier/sessions/sess-idle/pin"))
        {
            unpinReq.Content = new StringContent("""{"pinned":false}""", Encoding.UTF8, "application/json");
            unpinReq.Headers.Add("RequestVerificationToken", csrf);
            var unpinResp = await Http.SendAsync(unpinReq);
            unpinResp.EnsureSuccessStatusCode();
        }

        Assert.IsFalse(_fakeRelay.IsPinned("sess-idle"));
        var afterUnpinList = JsonConvert.DeserializeObject<HappierSessionListResponse>(
            await (await Http.GetAsync("/api/happier/sessions?limit=60")).Content.ReadAsStringAsync())!;
        Assert.AreEqual("inactive", afterUnpinList.Sessions.Single(s => s.Id == "sess-idle").Section);

        // 4. E2EE Session Rename with Optimistic Concurrency version-mismatch Retry
        _fakeRelay.SimulateNextPatchVersionMismatch = true;
        using (var renameReq = new HttpRequestMessage(HttpMethod.Post, "/api/happier/sessions/sess-active/rename"))
        {
            renameReq.Content = new StringContent("""{"title":"  Renamed Over E2EE With Retry  "}""", Encoding.UTF8, "application/json");
            renameReq.Headers.Add("RequestVerificationToken", csrf);
            var renameResp = await Http.SendAsync(renameReq);
            renameResp.EnsureSuccessStatusCode();
            var renameDto = JsonConvert.DeserializeObject<HappierRenameSessionResponse>(await renameResp.Content.ReadAsStringAsync())!;
            Assert.IsTrue(renameDto.Ok);
            Assert.AreEqual("Renamed Over E2EE With Retry", renameDto.Title);
            Assert.AreEqual(3, renameDto.MetadataVersion);
        }

        var upstreamMeta = _fakeRelay.GetSession("sess-active").PlainMetadata;
        Assert.AreEqual("Renamed Over E2EE With Retry", upstreamMeta["summary"]?["text"]?.Value<string>());
        Assert.AreEqual("preserved-on-retry", upstreamMeta["concurrentDaemonFlag"]?.Value<string>());
        Assert.AreEqual("/home/anduin/Source/Repos/Aiursoft/aspnetcore-web/LightHappier", upstreamMeta["path"]?.Value<string>());

        var afterRenameList = JsonConvert.DeserializeObject<HappierSessionListResponse>(
            await (await Http.GetAsync("/api/happier/sessions?limit=60")).Content.ReadAsStringAsync())!;
        Assert.AreEqual(
            "Renamed Over E2EE With Retry",
            afterRenameList.Sessions.Single(s => s.Id == "sess-active").Title);
    }
}
