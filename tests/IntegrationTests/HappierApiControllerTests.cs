using System.Net;
using System.Text;
using Aiursoft.LightHappier.Services.Happier;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

using Aiursoft.LightHappier.Tests.FakeRelay;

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

        // Seed ACTIVE rows with deterministic CreatedAt (upstream default: attentionPromotion=off, ordered by CreatedAt desc)
        _fakeRelay.GetSession("sess-active").CreatedAt = now - 100_000;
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
            meaningfulActivityAt: now - 30_000,
            createdAt: now - 200_000);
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
            pendingPermissionRequestCount: 2,
            createdAt: now - 300_000);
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
            meaningfulActivityAt: now + 5_000,
            createdAt: now - 400_000);

        // Seed INACTIVE failed row in an older 5-minute activity bucket than sess-idle (dots must NOT reorder rows)
        _fakeRelay.GetSession("sess-idle").CreatedAt = now - 600_000;
        _fakeRelay.GetSession("sess-idle").MeaningfulActivityAt = now - 30_000;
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
            meaningfulActivityAt: now - 900_000,
            hasRuntimeIssue: true,
            createdAt: now - 800_000);

        await LoginAsAdmin();
        var csrf = await GetAntiCsrfToken("/");

        // 1. Verify grouping (PINNED -> ACTIVE -> INACTIVE) and upstream-aligned stable ordering (no dot-driven jumping!)
        var listResp = await Http.GetAsync("/api/happier/sessions?limit=60");
        listResp.EnsureSuccessStatusCode();
        var listRaw = await listResp.Content.ReadAsStringAsync();
        Assert.IsLessThan(5120, Encoding.UTF8.GetByteCount(listRaw), "9-session list JSON must stay under 5 KB.");

        var listDto = JsonConvert.DeserializeObject<HappierSessionListResponse>(listRaw)!;
        var expectedStableOrder = new[]
        {
            "sess-pin-quiet-a",
            "sess-pin-quiet-b",
            "sess-pin-ready",
            "sess-active",
            "sess-working",
            "sess-perm",
            "sess-active-quiet",
            "sess-idle",
            "sess-failed"
        };
        var ids = listDto.Sessions.Select(s => s.Id).ToArray();
        CollectionAssert.AreEqual(expectedStableOrder, ids);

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
        CollectionAssert.AreEqual(
            expectedStableOrder,
            afterReadList.Sessions.Select(s => s.Id).ToArray(),
            "Marking a green ready session as read must NEVER change sidebar row order.");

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
        CollectionAssert.AreEqual(
            expectedStableOrder,
            afterUnreadList.Sessions.Select(s => s.Id).ToArray(),
            "Marking a session as unread must NEVER change sidebar row order.");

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

    [TestMethod]
    public async Task RuntimeModelSwitchingOverSocketIoFallbackPendingResumeAndSpawnWorkflow()
    {
        // Seed an active model-scoped config override on neon (reasoning_effort) to verify retirement on switch
        var activeRecord = _fakeRelay!.GetSession("sess-active");
        activeRecord.PlainMetadata["sessionConfigOptionOverridesV1"] = new JObject
        {
            ["v"] = 1,
            ["updatedAt"] = 1000,
            ["overrides"] = new JObject
            {
                ["reasoning_effort"] = new JObject { ["updatedAt"] = 1000, ["value"] = "high" },
                ["unrelated_option"] = new JObject { ["updatedAt"] = 1000, ["value"] = "keep-me" }
            }
        };

        await LoginAsAdmin();
        var csrf = await GetAntiCsrfToken("/");

        // 1. Session list carries compact currentModelId ("neon") while omitting availableModels to keep payload tiny
        var listRaw = await (await Http.GetAsync("/api/happier/sessions?limit=40")).Content.ReadAsStringAsync();
        var listDto = JsonConvert.DeserializeObject<HappierSessionListResponse>(listRaw)!;
        var activeListRow = listDto.Sessions.Single(s => s.Id == "sess-active");
        Assert.AreEqual("neon", activeListRow.CurrentModelId);
        Assert.IsFalse(activeListRow.ModelPendingSync);
        Assert.IsNull(activeListRow.AvailableModels);

        // Active session messages endpoint includes discovered availableModels (neon, carbon)
        var msgDto = JsonConvert.DeserializeObject<HappierMessagesResponse>(
            await (await Http.GetAsync("/api/happier/sessions/sess-active/messages?limit=8")).Content.ReadAsStringAsync())!;
        Assert.AreEqual("neon", msgDto.Session.CurrentModelId);
        Assert.IsNotNull(msgDto.Session.AvailableModels);
        CollectionAssert.AreEqual(
            new[] { "neon", "carbon" },
            msgDto.Session.AvailableModels.Select(m => m.Id).ToArray());

        // 2. Switch neon -> carbon via Socket.IO "update-metadata" (including optimistic concurrency version-mismatch retry
        //    and automatic retirement of neon's reasoning_effort config override)
        _fakeRelay.SimulateNextSocketMetadataVersionMismatch = true;
        using (var switchReq = new HttpRequestMessage(HttpMethod.Post, "/api/happier/sessions/sess-active/model"))
        {
            switchReq.Content = new StringContent("""{"modelId":"carbon"}""", Encoding.UTF8, "application/json");
            switchReq.Headers.Add("RequestVerificationToken", csrf);
            var switchResp = await Http.SendAsync(switchReq);
            switchResp.EnsureSuccessStatusCode();
            var switchDto = JsonConvert.DeserializeObject<HappierSetModelResponse>(await switchResp.Content.ReadAsStringAsync())!;
            Assert.IsTrue(switchDto.Ok);
            Assert.AreEqual("carbon", switchDto.CurrentModelId);
            Assert.AreEqual("socket", switchDto.Transport);
            Assert.AreEqual(3, switchDto.MetadataVersion);
            Assert.AreEqual("carbon", switchDto.Session?.CurrentModelId);
            Assert.IsFalse(switchDto.Session?.ModelPendingSync ?? true);
        }

        Assert.IsTrue(_fakeRelay.MetadataSocketCalls.TryDequeue(out var socketMetaCall));
        Assert.AreEqual("sess-active", socketMetaCall!.SessionId);
        Assert.AreEqual(2, socketMetaCall.ExpectedVersion);
        Assert.AreEqual(3, socketMetaCall.ResultingVersion);
        Assert.AreEqual("carbon", socketMetaCall.DecryptedMetadata["modelOverrideV1"]?["modelId"]?.Value<string>());

        var updatedPlain = _fakeRelay.GetSession("sess-active").PlainMetadata;
        Assert.AreEqual("carbon", updatedPlain["modelOverrideV1"]?["modelId"]?.Value<string>());
        Assert.AreEqual("preserved-across-socket-retry", updatedPlain["concurrentRunnerNote"]?.Value<string>());
        Assert.AreEqual(
            JTokenType.Null,
            updatedPlain["sessionConfigOptionOverridesV1"]?["overrides"]?["reasoning_effort"]?["value"]?.Type);
        Assert.AreEqual(
            "keep-me",
            updatedPlain["sessionConfigOptionOverridesV1"]?["overrides"]?["unrelated_option"]?["value"]?.Value<string>());

        // Next outgoing message forwards meta.model = "carbon"
        using (var sendReq = new HttpRequestMessage(HttpMethod.Post, "/api/happier/sessions/sess-active/messages"))
        {
            sendReq.Content = new StringContent("""{"text":"Verify carbon model meta"}""", Encoding.UTF8, "application/json");
            sendReq.Headers.Add("RequestVerificationToken", csrf);
            (await Http.SendAsync(sendReq)).EnsureSuccessStatusCode();
        }

        Assert.IsTrue(_fakeRelay.ReceivedPendingRecords.TryDequeue(out var pendingWithModel));
        Assert.AreEqual("carbon", pendingWithModel!["meta"]?["model"]?.Value<string>());
        _fakeRelay.RpcCalls.TryDequeue(out _); // drain wake RPC

        // 3. When runner has not yet acknowledged the override, modelPendingSync is reported as true
        _fakeRelay.SimulateRunnerImmediateModelApply = false;
        using (var pendingSwitchReq = new HttpRequestMessage(HttpMethod.Post, "/api/happier/sessions/sess-active/model"))
        {
            pendingSwitchReq.Content = new StringContent("""{"modelId":"custom-ultra-v2"}""", Encoding.UTF8, "application/json");
            pendingSwitchReq.Headers.Add("RequestVerificationToken", csrf);
            var pendingSwitchResp = await Http.SendAsync(pendingSwitchReq);
            pendingSwitchResp.EnsureSuccessStatusCode();
            var pendingSwitchDto = JsonConvert.DeserializeObject<HappierSetModelResponse>(await pendingSwitchResp.Content.ReadAsStringAsync())!;
            Assert.AreEqual("custom-ultra-v2", pendingSwitchDto.Session?.CurrentModelId);
            Assert.IsTrue(pendingSwitchDto.Session?.ModelPendingSync ?? false);
        }

        // 4. Automatic HTTP PATCH fallback when Socket.IO update-metadata is unavailable, plus resetting to Default (modelId: null)
        _fakeRelay.SimulateSocketMetadataUnavailable = true;
        using (var resetReq = new HttpRequestMessage(HttpMethod.Post, "/api/happier/sessions/sess-active/model"))
        {
            resetReq.Content = new StringContent("""{"modelId":""}""", Encoding.UTF8, "application/json");
            resetReq.Headers.Add("RequestVerificationToken", csrf);
            var resetResp = await Http.SendAsync(resetReq);
            resetResp.EnsureSuccessStatusCode();
            var resetDto = JsonConvert.DeserializeObject<HappierSetModelResponse>(await resetResp.Content.ReadAsStringAsync())!;
            Assert.IsTrue(resetDto.Ok);
            Assert.IsNull(resetDto.CurrentModelId);
            Assert.AreEqual("http-patch", resetDto.Transport);
        }

        Assert.AreEqual(JTokenType.Null, _fakeRelay.GetSession("sess-active").PlainMetadata["modelOverrideV1"]?["modelId"]?.Type);

        // 5. Switching model on an inactive session does not falsely pulse pending-sync while sleeping,
        //    and sending a message forwards modelId + modelUpdatedAt on resume-session RPC
        _fakeRelay.SimulateSocketMetadataUnavailable = false;
        _fakeRelay.SimulateRunnerImmediateModelApply = true;
        using (var idleModelReq = new HttpRequestMessage(HttpMethod.Post, "/api/happier/sessions/sess-idle/model"))
        {
            idleModelReq.Content = new StringContent("""{"modelId":"gpt-5.4"}""", Encoding.UTF8, "application/json");
            idleModelReq.Headers.Add("RequestVerificationToken", csrf);
            var idleModelResp = await Http.SendAsync(idleModelReq);
            idleModelResp.EnsureSuccessStatusCode();
            var idleModelDto = JsonConvert.DeserializeObject<HappierSetModelResponse>(await idleModelResp.Content.ReadAsStringAsync())!;
            Assert.AreEqual("gpt-5.4", idleModelDto.Session?.CurrentModelId);
            Assert.IsFalse(idleModelDto.Session?.ModelPendingSync ?? true);
        }

        using (var resumeMsgReq = new HttpRequestMessage(HttpMethod.Post, "/api/happier/sessions/sess-idle/messages"))
        {
            resumeMsgReq.Content = new StringContent("""{"text":"Resume with gpt-5.4"}""", Encoding.UTF8, "application/json");
            resumeMsgReq.Headers.Add("RequestVerificationToken", csrf);
            (await Http.SendAsync(resumeMsgReq)).EnsureSuccessStatusCode();
        }

        Assert.IsTrue(_fakeRelay.ReceivedPendingRecords.TryDequeue(out var idlePending));
        Assert.AreEqual("gpt-5.4", idlePending!["meta"]?["model"]?.Value<string>());
        Assert.IsTrue(_fakeRelay.RpcCalls.TryDequeue(out var resumeWithModelRpc));
        Assert.AreEqual("resume-session", resumeWithModelRpc!.DecryptedParams?["type"]?.Value<string>());
        Assert.AreEqual("gpt-5.4", resumeWithModelRpc.DecryptedParams?["modelId"]?.Value<string>());
        Assert.IsGreaterThan(0L, resumeWithModelRpc.DecryptedParams?["modelUpdatedAt"]?.Value<long>() ?? 0L);

        // 6. Spawn targets expose discovered backend models (agy -> neon, carbon) + spawning with modelId forwards modelId on RPC
        var targetsDto = JsonConvert.DeserializeObject<HappierSpawnTargetsResponse>(
            await (await Http.GetAsync("/api/happier/spawn-targets")).Content.ReadAsStringAsync())!;
        Assert.IsTrue(targetsDto.ModelsByBackend.ContainsKey("agy"));
        CollectionAssert.Contains(targetsDto.ModelsByBackend["agy"].Select(m => m.Id).ToList(), "carbon");
        Assert.IsTrue(targetsDto.ModelsByBackend.ContainsKey("claude"));

        using (var spawnReq = new HttpRequestMessage(HttpMethod.Post, "/api/happier/sessions/spawn"))
        {
            spawnReq.Content = new StringContent(
                """{"machineId":"machine-proart","directory":"/home/anduin/CICI","backend":"agy","permissionMode":"yolo","modelId":"carbon"}""",
                Encoding.UTF8,
                "application/json");
            spawnReq.Headers.Add("RequestVerificationToken", csrf);
            var spawnResp = await Http.SendAsync(spawnReq);
            spawnResp.EnsureSuccessStatusCode();
            var spawnDto = JsonConvert.DeserializeObject<HappierSpawnSessionResponse>(await spawnResp.Content.ReadAsStringAsync())!;
            Assert.AreEqual("carbon", spawnDto.Session?.CurrentModelId);
        }

        Assert.IsTrue(_fakeRelay.RpcCalls.TryDequeue(out var spawnWithModelRpc));
        Assert.AreEqual("carbon", spawnWithModelRpc!.DecryptedParams?["modelId"]?.Value<string>());
        Assert.IsGreaterThan(0L, spawnWithModelRpc.DecryptedParams?["modelUpdatedAt"]?.Value<long>() ?? 0L);
    }

    [TestMethod]
    public async Task SessionAbortAndArchiveWithActiveRunnerAutoStopWorkflow()
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        _fakeRelay!.UpsertCustomSession(
            id: "sess-runaway",
            title: "Runaway Refactor Loop",
            path: "/home/anduin/runaway",
            backend: "agy",
            active: true,
            thinking: true,
            latestTurnStatus: "running",
            seq: 5,
            lastViewedSessionSeq: 5,
            meaningfulActivityAt: now);

        _fakeRelay.UpsertCustomSession(
            id: "sess-kill-fallback",
            title: "Active Legacy Kill Fallback",
            path: "/home/anduin/legacy-kill",
            backend: "claude",
            active: true,
            thinking: false,
            latestTurnStatus: "completed",
            seq: 3,
            lastViewedSessionSeq: 3,
            meaningfulActivityAt: now - 5_000);

        await LoginAsAdmin();
        var csrf = await GetAntiCsrfToken("/");

        // 1. CSRF required on abort & archive endpoints
        using (var noCsrfAbort = new HttpRequestMessage(HttpMethod.Post, "/api/happier/sessions/sess-runaway/abort"))
        {
            noCsrfAbort.Content = new StringContent("{}", Encoding.UTF8, "application/json");
            Assert.AreEqual(HttpStatusCode.BadRequest, (await Http.SendAsync(noCsrfAbort)).StatusCode);
        }

        using (var noCsrfArchive = new HttpRequestMessage(HttpMethod.Post, "/api/happier/sessions/sess-idle/archive"))
        {
            noCsrfArchive.Content = new StringContent("""{"archived":true}""", Encoding.UTF8, "application/json");
            Assert.AreEqual(HttpStatusCode.BadRequest, (await Http.SendAsync(noCsrfArchive)).StatusCode);
        }

        // 2. Abort in-flight turn via session-scoped E2EE Socket.IO RPC (<sessionId>:abort)
        //    Session stays online (Active == true) while Thinking clears immediately.
        using (var abortReq = new HttpRequestMessage(HttpMethod.Post, "/api/happier/sessions/sess-runaway/abort"))
        {
            abortReq.Content = new StringContent("{}", Encoding.UTF8, "application/json");
            abortReq.Headers.Add("RequestVerificationToken", csrf);
            var abortResp = await Http.SendAsync(abortReq);
            abortResp.EnsureSuccessStatusCode();
            var abortDto = JsonConvert.DeserializeObject<HappierAbortSessionResponse>(await abortResp.Content.ReadAsStringAsync())!;
            Assert.IsTrue(abortDto.Ok);
            Assert.IsNotNull(abortDto.Session);
            Assert.IsTrue(abortDto.Session.Active);
            Assert.IsFalse(abortDto.Session.Thinking);
            Assert.AreEqual("quiet", abortDto.Session.AttentionState);
        }

        Assert.IsTrue(_fakeRelay.RpcCalls.TryDequeue(out var abortRpc));
        Assert.AreEqual("sess-runaway:abort", abortRpc!.Method);
        Assert.AreEqual("sess-runaway", abortRpc.SessionId);
        Assert.AreEqual(JTokenType.Object, abortRpc.DecryptedParams?.Type);

        // 3. Archive an inactive session directly -> disappears from default list, appears under includeArchived=true
        using (var archiveIdleReq = new HttpRequestMessage(HttpMethod.Post, "/api/happier/sessions/sess-idle/archive"))
        {
            archiveIdleReq.Content = new StringContent("""{"archived":true}""", Encoding.UTF8, "application/json");
            archiveIdleReq.Headers.Add("RequestVerificationToken", csrf);
            var archiveIdleResp = await Http.SendAsync(archiveIdleReq);
            archiveIdleResp.EnsureSuccessStatusCode();
            var archiveIdleDto = JsonConvert.DeserializeObject<HappierSetArchiveResponse>(await archiveIdleResp.Content.ReadAsStringAsync())!;
            Assert.IsTrue(archiveIdleDto.Ok);
            Assert.IsTrue(archiveIdleDto.Archived);
            Assert.IsFalse(archiveIdleDto.StoppedActiveRunner);
            Assert.IsGreaterThan(0L, archiveIdleDto.ArchivedAt ?? 0L);
            Assert.AreEqual("archived", archiveIdleDto.Session?.Section);
            Assert.IsTrue(archiveIdleDto.Session?.Archived ?? false);
        }

        var defaultList = JsonConvert.DeserializeObject<HappierSessionListResponse>(
            await (await Http.GetAsync("/api/happier/sessions?limit=40")).Content.ReadAsStringAsync())!;
        CollectionAssert.DoesNotContain(defaultList.Sessions.Select(s => s.Id).ToList(), "sess-idle");
        CollectionAssert.DoesNotContain(defaultList.Sessions.Select(s => s.Id).ToList(), "sess-archived");

        var withArchivedList = JsonConvert.DeserializeObject<HappierSessionListResponse>(
            await (await Http.GetAsync("/api/happier/sessions?limit=40&includeArchived=true")).Content.ReadAsStringAsync())!;
        var archivedRows = withArchivedList.Sessions.Where(s => s.Section == "archived").ToList();
        CollectionAssert.AreEqual(new[] { "sess-idle", "sess-archived" }, archivedRows.Select(s => s.Id).ToArray());
        Assert.IsTrue(archivedRows.All(s => s.Archived && s.AttentionState == "quiet" && !s.Thinking));

        // 4. Unarchive restores the session back into the non-archived list
        using (var unarchiveReq = new HttpRequestMessage(HttpMethod.Post, "/api/happier/sessions/sess-idle/archive"))
        {
            unarchiveReq.Content = new StringContent("""{"archived":false}""", Encoding.UTF8, "application/json");
            unarchiveReq.Headers.Add("RequestVerificationToken", csrf);
            var unarchiveResp = await Http.SendAsync(unarchiveReq);
            unarchiveResp.EnsureSuccessStatusCode();
            var unarchiveDto = JsonConvert.DeserializeObject<HappierSetArchiveResponse>(await unarchiveResp.Content.ReadAsStringAsync())!;
            Assert.IsTrue(unarchiveDto.Ok);
            Assert.IsFalse(unarchiveDto.Archived);
            Assert.IsNull(unarchiveDto.ArchivedAt);
            Assert.AreEqual("inactive", unarchiveDto.Session?.Section);
        }

        // 5. Archiving an ACTIVE session hits upstream 409 session_active, automatically invokes machine-scoped
        //    E2EE <machineId>:stop-session with top-level session.write authorization, and retries archive cleanly
        using (var archiveActiveReq = new HttpRequestMessage(HttpMethod.Post, "/api/happier/sessions/sess-runaway/archive"))
        {
            archiveActiveReq.Content = new StringContent("""{"archived":true}""", Encoding.UTF8, "application/json");
            archiveActiveReq.Headers.Add("RequestVerificationToken", csrf);
            var archiveActiveResp = await Http.SendAsync(archiveActiveReq);
            archiveActiveResp.EnsureSuccessStatusCode();
            var archiveActiveDto = JsonConvert.DeserializeObject<HappierSetArchiveResponse>(await archiveActiveResp.Content.ReadAsStringAsync())!;
            Assert.IsTrue(archiveActiveDto.Ok);
            Assert.IsTrue(archiveActiveDto.Archived);
            Assert.IsTrue(archiveActiveDto.StoppedActiveRunner);
            Assert.AreEqual("archived", archiveActiveDto.Session?.Section);
        }

        Assert.IsTrue(_fakeRelay.RpcCalls.TryDequeue(out var machineStopRpc));
        Assert.AreEqual("machine-proart:stop-session", machineStopRpc!.Method);
        Assert.IsNull(machineStopRpc.SessionId);
        Assert.AreEqual("sess-runaway", machineStopRpc.DecryptedParams?["sessionId"]?.Value<string>());
        Assert.AreEqual("session.write", machineStopRpc.Authorization?["kind"]?.Value<string>());
        Assert.AreEqual("sess-runaway", machineStopRpc.Authorization?["sessionId"]?.Value<string>());

        // 6. When machine stop-session is unavailable, active-session archive automatically falls back to <sessionId>:killSession
        _fakeRelay.SimulateMachineStopUnsupported = true;
        using (var archiveFallbackReq = new HttpRequestMessage(HttpMethod.Post, "/api/happier/sessions/sess-kill-fallback/archive"))
        {
            archiveFallbackReq.Content = new StringContent("""{"archived":true}""", Encoding.UTF8, "application/json");
            archiveFallbackReq.Headers.Add("RequestVerificationToken", csrf);
            var archiveFallbackResp = await Http.SendAsync(archiveFallbackReq);
            archiveFallbackResp.EnsureSuccessStatusCode();
            var archiveFallbackDto = JsonConvert.DeserializeObject<HappierSetArchiveResponse>(await archiveFallbackResp.Content.ReadAsStringAsync())!;
            Assert.IsTrue(archiveFallbackDto.Ok);
            Assert.IsTrue(archiveFallbackDto.Archived);
            Assert.IsTrue(archiveFallbackDto.StoppedActiveRunner);
        }

        Assert.IsTrue(_fakeRelay.RpcCalls.TryDequeue(out var killFallbackRpc));
        Assert.AreEqual("sess-kill-fallback:killSession", killFallbackRpc!.Method);
        Assert.AreEqual("sess-kill-fallback", killFallbackRpc.SessionId);
    }

    [TestMethod]
    public async Task AccountSettingsOrderingModeAndWorkingIndicatorStyleSyncWithUpstream()
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        const long bucketMs = 5 * 60_000L;
        var bucketRecent = (now / bucketMs) * bucketMs + 10_000;
        var bucketMid = bucketRecent - (3 * bucketMs);
        var bucketOld = bucketRecent - (10 * bucketMs);

        // 3 pinned sessions whose pinnedAt, createdAt, and 5-minute meaningfulActivityAt buckets all differ:
        // - pin-a: oldest pinnedAt (1000), oldest createdAt, OLDEST activity bucket
        // - pin-b: middle pinnedAt (2000), newest createdAt, MIDDLE activity bucket
        // - pin-c: newest pinnedAt (3000), middle createdAt, NEWEST activity bucket + green ready unread state
        _fakeRelay!.UpsertCustomSession(
            id: "pin-a",
            title: "Pinned Alpha",
            path: "/home/anduin/alpha",
            backend: "agy",
            active: true,
            thinking: false,
            seq: 4,
            lastViewedSessionSeq: 4,
            meaningfulActivityAt: bucketOld,
            createdAt: now - 900_000);
        _fakeRelay.UpsertCustomSession(
            id: "pin-b",
            title: "Pinned Beta",
            path: "/home/anduin/beta",
            backend: "agy",
            active: true,
            thinking: false,
            seq: 4,
            lastViewedSessionSeq: 4,
            meaningfulActivityAt: bucketMid,
            createdAt: now - 100_000);
        _fakeRelay.UpsertCustomSession(
            id: "pin-c",
            title: "Pinned Gamma Ready",
            path: "/home/anduin/gamma",
            backend: "agy",
            active: true,
            thinking: false,
            latestTurnStatus: "completed",
            seq: 5,
            lastViewedSessionSeq: 2,
            meaningfulActivityAt: bucketRecent,
            createdAt: now - 500_000);

        _fakeRelay.SetPinned("pin-a", true, pinnedAt: 1000);
        _fakeRelay.SetPinned("pin-b", true, pinnedAt: 2000);
        _fakeRelay.SetPinned("pin-c", true, pinnedAt: 3000);
        _fakeRelay.ExplicitPinnedOrder.AddRange(["pin-b", "pin-a"]);

        await LoginAsAdmin();
        var csrf = await GetAntiCsrfToken("/");

        // 1. Default account settings ("custom" + "spinner"): ExplicitPinnedOrder (sortKey) -> pinnedAt asc
        var defaultList = JsonConvert.DeserializeObject<HappierSessionListResponse>(
            await (await Http.GetAsync("/api/happier/sessions?limit=60")).Content.ReadAsStringAsync())!;
        Assert.AreEqual("custom", defaultList.OrderingMode);
        Assert.AreEqual("spinner", defaultList.WorkingIndicatorStyle);
        CollectionAssert.AreEqual(
            new[] { "pin-b", "pin-a", "pin-c" },
            defaultList.Sessions.Where(s => s.Section == "pinned").Select(s => s.Id).ToArray());

        // 2. Account settings updated to sessionListOrderingModeV1 = "updated" & sessionListNarrowWorkingIndicatorStyle = "pulse"
        _fakeRelay.SetAccountSettings(new JObject
        {
            ["sessionListOrderingModeV1"] = "updated",
            ["sessionListNarrowWorkingIndicatorStyle"] = "pulse"
        });

        var updatedModeList = JsonConvert.DeserializeObject<HappierSessionListResponse>(
            await (await Http.GetAsync("/api/happier/sessions?limit=60")).Content.ReadAsStringAsync())!;
        Assert.AreEqual("updated", updatedModeList.OrderingMode);
        Assert.AreEqual("pulse", updatedModeList.WorkingIndicatorStyle);
        var expectedUpdatedPinned = new[] { "pin-c", "pin-b", "pin-a" };
        CollectionAssert.AreEqual(
            expectedUpdatedPinned,
            updatedModeList.Sessions.Where(s => s.Section == "pinned").Select(s => s.Id).ToArray());

        // Marking green ready pin-c as read clears its green state while preserving exact "updated" bucket order
        using (var readReq = new HttpRequestMessage(HttpMethod.Post, "/api/happier/sessions/pin-c/read-state"))
        {
            readReq.Content = new StringContent("""{"state":"read"}""", Encoding.UTF8, "application/json");
            readReq.Headers.Add("RequestVerificationToken", csrf);
            (await Http.SendAsync(readReq)).EnsureSuccessStatusCode();
        }

        var afterReadUpdatedList = JsonConvert.DeserializeObject<HappierSessionListResponse>(
            await (await Http.GetAsync("/api/happier/sessions?limit=60")).Content.ReadAsStringAsync())!;
        Assert.AreEqual("quiet", afterReadUpdatedList.Sessions.Single(s => s.Id == "pin-c").AttentionState);
        CollectionAssert.AreEqual(
            expectedUpdatedPinned,
            afterReadUpdatedList.Sessions.Where(s => s.Section == "pinned").Select(s => s.Id).ToArray());

        // 3. Account settings switched to sessionListOrderingModeV1 = "created" -> orders pinned by createdAt desc
        _fakeRelay.SetAccountSettings(new JObject
        {
            ["sessionListOrderingModeV1"] = "created"
        });

        var createdModeList = JsonConvert.DeserializeObject<HappierSessionListResponse>(
            await (await Http.GetAsync("/api/happier/sessions?limit=60")).Content.ReadAsStringAsync())!;
        Assert.AreEqual("created", createdModeList.OrderingMode);
        Assert.AreEqual("spinner", createdModeList.WorkingIndicatorStyle);
        CollectionAssert.AreEqual(
            new[] { "pin-b", "pin-c", "pin-a" },
            createdModeList.Sessions.Where(s => s.Section == "pinned").Select(s => s.Id).ToArray());
    }
}
