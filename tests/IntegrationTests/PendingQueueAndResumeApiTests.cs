using System.Net;
using System.Text;
using Aiursoft.LightHappier.Services.Happier;
using Aiursoft.LightHappier.Tests.FakeRelay;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Aiursoft.LightHappier.Tests.IntegrationTests;

[TestClass]
public class PendingQueueAndResumeApiTests : TestBase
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
    public async Task SendModesAccountPreferencesSteerCapabilitiesAndNonSteerableDemotionWorkEndToEnd()
    {
        var active = _fakeRelay!.GetSession("sess-active");
        active.Thinking = true;
        active.LatestTurnStatus = "running";
        active.RetainPendingMessages = true;
        _fakeRelay.SetSteerCapabilities("sess-active", supported: true, available: true);

        // Configure account settings: legacy queue_for_review maps to server_pending -> defaultBusySendBehavior = wait_for_turn
        _fakeRelay.SetAccountSettings(new JObject
        {
            ["sessionMessageSendMode"] = "agent_queue",
            ["sessionBusySteerSendPolicy"] = "queue_for_review"
        });

        await LoginAsAdmin();
        var csrf = await GetAntiCsrfToken("/");

        // 1. Session list exposes synced account send-mode prefs while keeping steerCapabilities omitted & payload tiny (< 4 KB)
        var listResp = await Http.GetAsync("/api/happier/sessions?limit=40");
        listResp.EnsureSuccessStatusCode();
        var listRaw = await listResp.Content.ReadAsStringAsync();
        Assert.IsLessThan(4096, Encoding.UTF8.GetByteCount(listRaw));
        var listDto = JsonConvert.DeserializeObject<HappierSessionListResponse>(listRaw)!;
        Assert.AreEqual("agent_queue", listDto.MessageSendMode);
        Assert.AreEqual("server_pending", listDto.BusySteerSendPolicy);
        Assert.AreEqual("wait_for_turn", listDto.DefaultBusySendBehavior);
        Assert.IsNull(listDto.Sessions.Single(s => s.Id == "sess-active").SteerCapabilities);

        // 2. Single-session messages endpoint exposes live steerCapabilities from cached agentState
        var msgDto = JsonConvert.DeserializeObject<HappierMessagesResponse>(
            await (await Http.GetAsync("/api/happier/sessions/sess-active/messages?limit=12")).Content.ReadAsStringAsync())!;
        Assert.IsNotNull(msgDto.Session.SteerCapabilities);
        Assert.IsTrue(msgDto.Session.SteerCapabilities.InFlightSteerSupported);
        Assert.IsTrue(msgDto.Session.SteerCapabilities.InFlightSteerAvailable);
        Assert.IsFalse(msgDto.Session.SteerCapabilities.ControlledByUser);

        // 3. Auto mode follows account preference (wait_for_turn -> enqueue) and stamps sentFrom = "web"
        var autoSend = await PostJsonAsync<HappierSendMessageResponse>(
            "/api/happier/sessions/sess-active/messages",
            csrf,
            new { text = "Wait for turn by default", localId = "loc-auto", sendMode = "auto" });
        Assert.IsTrue(autoSend.Ok);
        Assert.AreEqual("enqueue", autoSend.RequestedAction);
        Assert.IsTrue(_fakeRelay.ReceivedPendingPosts.TryDequeue(out var autoPost));
        Assert.AreEqual("sess-active", autoPost!.SessionId);
        Assert.AreEqual("loc-auto", autoPost.LocalId);
        Assert.AreEqual("enqueue", autoPost.RequestedActionKind);
        Assert.AreEqual("web", autoPost.DecryptedRecord["meta"]?["sentFrom"]?.Value<string>());
        Assert.AreEqual("default", autoPost.DecryptedRecord["meta"]?["happierDeliveryIntentV1"]?.Value<string>());
        _fakeRelay.RpcCalls.TryDequeue(out _); // wake

        // 4. Explicit steer mode sends steer_if_active + explicit_immediate
        var steerSend = await PostJsonAsync<HappierSendMessageResponse>(
            "/api/happier/sessions/sess-active/messages",
            csrf,
            new { text = "Also check edge case B", localId = "loc-steer", sendMode = "steer" });
        Assert.AreEqual("steer_if_active", steerSend.RequestedAction);
        Assert.IsTrue(_fakeRelay.ReceivedPendingPosts.TryDequeue(out var steerPost));
        Assert.AreEqual("steer_if_active", steerPost!.RequestedActionKind);
        Assert.AreEqual("explicit_immediate", steerPost.DecryptedRecord["meta"]?["happierDeliveryIntentV1"]?.Value<string>());
        _fakeRelay.RpcCalls.TryDequeue(out _); // wake

        // 5. Non-steerable slash commands (/clear, /compact) are safely demoted from steer -> enqueue
        var compactSend = await PostJsonAsync<HappierSendMessageResponse>(
            "/api/happier/sessions/sess-active/messages",
            csrf,
            new { text = "/compact focus on pending queue", localId = "loc-compact", sendMode = "steer" });
        Assert.AreEqual("enqueue", compactSend.RequestedAction);
        Assert.IsTrue(_fakeRelay.ReceivedPendingPosts.TryDequeue(out var compactPost));
        Assert.AreEqual("enqueue", compactPost!.RequestedActionKind);
        _fakeRelay.RpcCalls.TryDequeue(out _); // wake

        var clearSend = await PostJsonAsync<HappierSendMessageResponse>(
            "/api/happier/sessions/sess-active/messages",
            csrf,
            new { text = "/clear", localId = "loc-clear", sendMode = "steer" });
        Assert.AreEqual("enqueue", clearSend.RequestedAction);
        _fakeRelay.ReceivedPendingPosts.TryDequeue(out _);
        _fakeRelay.RpcCalls.TryDequeue(out _); // wake

        // 6. Explicit interrupt mode while busy invokes session.pendingInput.interruptAndRun RPC
        var interruptSend = await PostJsonAsync<HappierSendMessageResponse>(
            "/api/happier/sessions/sess-active/messages",
            csrf,
            new { text = "Stop and pivot immediately", localId = "loc-interrupt", sendMode = "interrupt" });
        Assert.AreEqual("send_now", interruptSend.RequestedAction);
        Assert.AreEqual("interrupted", interruptSend.DeliveryStatus);
        Assert.IsTrue(_fakeRelay.ReceivedPendingPosts.TryDequeue(out var intPost));
        Assert.AreEqual("send_now", intPost!.RequestedActionKind);
        Assert.AreEqual("interrupt", intPost.DecryptedRecord["meta"]?["happierDeliveryIntentV1"]?.Value<string>());
        Assert.IsTrue(_fakeRelay.RpcCalls.TryDequeue(out var intRpc));
        Assert.AreEqual("sess-active:session.pendingInput.interruptAndRun", intRpc!.Method);
        Assert.AreEqual("loc-interrupt", intRpc.DecryptedParams?["localId"]?.Value<string>());

        // 7. When session is controlled locally by user, steer is unavailable and demotes to enqueue
        _fakeRelay.SetSteerCapabilities("sess-active", supported: true, available: true, controlledByUser: true);
        var controlledMsgDto = JsonConvert.DeserializeObject<HappierMessagesResponse>(
            await (await Http.GetAsync("/api/happier/sessions/sess-active/messages?limit=12")).Content.ReadAsStringAsync())!;
        Assert.IsTrue(controlledMsgDto.Session.SteerCapabilities?.ControlledByUser ?? false);
        Assert.IsFalse(controlledMsgDto.Session.SteerCapabilities?.InFlightSteerAvailable ?? true);
        Assert.AreEqual("controlled_by_user", controlledMsgDto.Session.SteerCapabilities?.InFlightSteerUnavailableReason);

        var demotedSend = await PostJsonAsync<HappierSendMessageResponse>(
            "/api/happier/sessions/sess-active/messages",
            csrf,
            new { text = "Should demote to queue", localId = "loc-demoted", sendMode = "steer" });
        Assert.AreEqual("enqueue", demotedSend.RequestedAction);
    }

    [TestMethod]
    public async Task PendingQueueCrudActionInterruptAndBlockedRecoveryWorkEndToEnd()
    {
        var active = _fakeRelay!.GetSession("sess-active");
        active.Thinking = true;
        active.LatestTurnStatus = "running";
        active.RetainPendingMessages = true;
        _fakeRelay.SetSteerCapabilities("sess-active", supported: true, available: true);

        _fakeRelay.SeedPendingMessage("sess-active", "q-1", "First queued follow-up");
        _fakeRelay.SeedPendingMessage(
            "sess-active",
            "q-blocked",
            "Blocked steer attempt",
            "steer_now",
            deliveryState: "blocked",
            deliveryBlockedReason: "steering_unavailable");

        await LoginAsAdmin();
        var csrf = await GetAntiCsrfToken("/");

        // 1. CSRF required on mutating pending endpoints
        using (var noCsrfDel = new HttpRequestMessage(HttpMethod.Delete, "/api/happier/sessions/sess-active/pending/q-1"))
        {
            Assert.AreEqual(HttpStatusCode.BadRequest, (await Http.SendAsync(noCsrfDel)).StatusCode);
        }

        // 2. GET /pending decrypts and returns both items
        var listResp = await Http.GetAsync("/api/happier/sessions/sess-active/pending");
        listResp.EnsureSuccessStatusCode();
        var listDto = JsonConvert.DeserializeObject<HappierPendingMessagesResponse>(await listResp.Content.ReadAsStringAsync())!;
        Assert.HasCount(2, listDto.PendingMessages);
        Assert.AreEqual(2, listDto.PendingCount);
        Assert.AreEqual(1, listDto.PendingBlockedCount);
        Assert.AreEqual("First queued follow-up", listDto.PendingMessages[0].Text);
        Assert.AreEqual("blocked", listDto.PendingMessages[1].DeliveryState);
        Assert.AreEqual("steering_unavailable", listDto.PendingMessages[1].DeliveryBlockedReason);

        // 3. PATCH /pending/:localId edits E2EE pending message text
        using (var editReq = new HttpRequestMessage(HttpMethod.Patch, "/api/happier/sessions/sess-active/pending/q-1"))
        {
            editReq.Content = new StringContent("""{"text":"Edited queued follow-up"}""", Encoding.UTF8, "application/json");
            editReq.Headers.Add("RequestVerificationToken", csrf);
            var editResp = await Http.SendAsync(editReq);
            editResp.EnsureSuccessStatusCode();
            var editDto = JsonConvert.DeserializeObject<HappierPendingMessagesResponse>(await editResp.Content.ReadAsStringAsync())!;
            Assert.AreEqual("Edited queued follow-up", editDto.PendingMessages.Single(x => x.LocalId == "q-1").Text);
        }

        // 4. PATCH /pending/:localId/action promotes enqueue -> steer_now and wakes runner
        using (var actionReq = new HttpRequestMessage(HttpMethod.Patch, "/api/happier/sessions/sess-active/pending/q-1/action"))
        {
            actionReq.Content = new StringContent("""{"action":"steer_now"}""", Encoding.UTF8, "application/json");
            actionReq.Headers.Add("RequestVerificationToken", csrf);
            var actionResp = await Http.SendAsync(actionReq);
            actionResp.EnsureSuccessStatusCode();
            var actionDto = JsonConvert.DeserializeObject<HappierPendingMessagesResponse>(await actionResp.Content.ReadAsStringAsync())!;
            Assert.AreEqual("steer_now", actionDto.PendingMessages.Single(x => x.LocalId == "q-1").RequestedAction);
        }

        Assert.IsTrue(_fakeRelay.RpcCalls.TryDequeue(out var wakeAfterAction));
        Assert.AreEqual("sess-active:session.pendingQueue.wake.v1", wakeAfterAction!.Method);

        // 5. Blocked delivery recovery: send_as_new clears blocked state & wakes runner
        var retryDto = await PostJsonAsync<HappierPendingMessagesResponse>(
            "/api/happier/sessions/sess-active/pending/q-blocked/recover",
            csrf,
            new { action = "send_as_new" });
        Assert.AreEqual(0, retryDto.PendingBlockedCount);
        var unblocked = retryDto.PendingMessages.Single(x => x.LocalId == "q-blocked");
        Assert.IsNull(unblocked.DeliveryState);
        Assert.AreEqual("enqueue", unblocked.RequestedAction);
        Assert.IsTrue(_fakeRelay.RpcCalls.TryDequeue(out var wakeAfterRetry));
        Assert.AreEqual("sess-active:session.pendingQueue.wake.v1", wakeAfterRetry!.Method);

        // 6. Interrupt & Run executes RPC and materializes message; also test fallback when RPC unsupported
        var intDto = await PostJsonAsync<HappierInterruptAndRunResponse>(
            "/api/happier/sessions/sess-active/pending/q-1/interrupt-and-run",
            csrf,
            new { });
        Assert.IsTrue(intDto.Ok);
        Assert.AreEqual("interrupted", intDto.Status);
        Assert.IsFalse(intDto.FallbackUsed);
        Assert.IsFalse(intDto.PendingMessages.Any(x => x.LocalId == "q-1"));
        Assert.IsTrue(_fakeRelay.RpcCalls.TryDequeue(out var intRpc));
        Assert.AreEqual("sess-active:session.pendingInput.interruptAndRun", intRpc!.Method);

        // Fallback when runner does not implement interruptAndRun
        _fakeRelay.SimulateInterruptAndRunUnsupported = true;
        var fallbackDto = await PostJsonAsync<HappierInterruptAndRunResponse>(
            "/api/happier/sessions/sess-active/pending/q-blocked/interrupt-and-run",
            csrf,
            new { });
        Assert.IsTrue(fallbackDto.Ok);
        Assert.IsTrue(fallbackDto.FallbackUsed);
        Assert.AreEqual("send_now", fallbackDto.PendingMessages.Single(x => x.LocalId == "q-blocked").RequestedAction);
        Assert.IsTrue(_fakeRelay.RpcCalls.TryDequeue(out var fallbackAbort));
        Assert.AreEqual("sess-active:abort", fallbackAbort!.Method);
        Assert.IsTrue(_fakeRelay.RpcCalls.TryDequeue(out var fallbackWake));
        Assert.AreEqual("sess-active:session.pendingQueue.wake.v1", fallbackWake!.Method);

        // 7. DELETE /pending/:localId cancels queued item
        using (var delReq = new HttpRequestMessage(HttpMethod.Delete, "/api/happier/sessions/sess-active/pending/q-blocked"))
        {
            delReq.Headers.Add("RequestVerificationToken", csrf);
            var delResp = await Http.SendAsync(delReq);
            delResp.EnsureSuccessStatusCode();
            var delDto = JsonConvert.DeserializeObject<HappierPendingMessagesResponse>(await delResp.Content.ReadAsStringAsync())!;
            Assert.IsEmpty(delDto.PendingMessages);
        }
    }

    [TestMethod]
    public async Task InactiveAgySessionResumeForwardsVendorSessionIdRuntimeDescriptorAndModes()
    {
        var agyIdle = _fakeRelay!.UpsertCustomSession(
            id: "sess-agy-idle",
            title: "Sleeping AGY Session",
            path: "/home/anduin/agy-work",
            backend: "agy",
            active: false,
            thinking: false);
        agyIdle.PlainMetadata["agySessionId"] = "agy-vendor-conv-98765";
        agyIdle.PlainMetadata["permissionMode"] = "safe-yolo";
        agyIdle.PlainMetadata["permissionModeUpdatedAt"] = 1_700_000_100_000L;
        agyIdle.PlainMetadata["transcriptStorage"] = "persisted";
        agyIdle.PlainMetadata["agentRuntimeDescriptorV1"] = new JObject
        {
            ["v"] = 1,
            ["providerId"] = "agy",
            ["provider"] = new JObject { ["backendMode"] = "acp" }
        };
        agyIdle.PlainMetadata["sessionModeOverrideV1"] = new JObject
        {
            ["v"] = 1,
            ["updatedAt"] = 1_700_000_200_000L,
            ["modeId"] = "plan"
        };
        agyIdle.MetadataVersion++;

        await LoginAsAdmin();
        var csrf = await GetAntiCsrfToken("/");

        var sendDto = await PostJsonAsync<HappierSendMessageResponse>(
            "/api/happier/sessions/sess-agy-idle/messages",
            csrf,
            new { text = "Resume our AGY conversation" });
        Assert.IsTrue(sendDto.Ok);
        Assert.AreEqual("resumed", sendDto.DeliveryStatus);
        Assert.AreEqual("send_now", sendDto.RequestedAction);

        Assert.IsTrue(_fakeRelay.RpcCalls.TryDequeue(out var resumeRpc));
        Assert.AreEqual("machine-proart:spawn-happy-session.provider-safe.v1", resumeRpc!.Method);
        Assert.AreEqual("resume-session", resumeRpc.DecryptedParams?["type"]?.Value<string>());
        Assert.AreEqual("sess-agy-idle", resumeRpc.DecryptedParams?["sessionId"]?.Value<string>());
        Assert.AreEqual("agy-vendor-conv-98765", resumeRpc.DecryptedParams?["resume"]?.Value<string>());
        Assert.AreEqual("safe-yolo", resumeRpc.DecryptedParams?["permissionMode"]?.Value<string>());
        Assert.AreEqual(1_700_000_100_000L, resumeRpc.DecryptedParams?["permissionModeUpdatedAt"]?.Value<long>());
        Assert.AreEqual("plan", resumeRpc.DecryptedParams?["agentModeId"]?.Value<string>());
        Assert.AreEqual(1_700_000_200_000L, resumeRpc.DecryptedParams?["agentModeUpdatedAt"]?.Value<long>());
        Assert.AreEqual("persisted", resumeRpc.DecryptedParams?["transcriptStorage"]?.Value<string>());
        Assert.AreEqual("agy", resumeRpc.DecryptedParams?["agentRuntimeDescriptorV1"]?["providerId"]?.Value<string>());
    }

    private async Task<T> PostJsonAsync<T>(string url, string csrf, object body)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, url);
        req.Content = new StringContent(JsonConvert.SerializeObject(body), Encoding.UTF8, "application/json");
        req.Headers.Add("RequestVerificationToken", csrf);
        var resp = await Http.SendAsync(req);
        resp.EnsureSuccessStatusCode();
        return JsonConvert.DeserializeObject<T>(await resp.Content.ReadAsStringAsync())!;
    }
}
