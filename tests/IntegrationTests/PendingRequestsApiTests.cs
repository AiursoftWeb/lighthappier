using System.Net;
using System.Text;
using Aiursoft.LightHappier.Services.Happier;
using Aiursoft.LightHappier.Tests.FakeRelay;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Aiursoft.LightHappier.Tests.IntegrationTests;

[TestClass]
public class PendingRequestsApiTests : TestBase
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
    public async Task PermissionApprovalSessionAllowDenyAndOccurrenceFallbackWorkEndToEnd()
    {
        await LoginAsAdmin();
        var csrf = await GetAntiCsrfToken("/");

        var baseTs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        _fakeRelay!.UpsertPendingPermissionRequest(
            sessionId: "sess-active",
            requestId: "req-bash",
            tool: "Bash",
            arguments: new JObject
            {
                ["command"] = "git push origin main",
                ["description"] = "Push feature branch"
            },
            occurrenceId: "occ-bash-1",
            createdAt: baseTs + 10);

        _fakeRelay.UpsertPendingPermissionRequest(
            sessionId: "sess-active",
            requestId: "req-edit",
            tool: "Edit",
            arguments: new JObject
            {
                ["file_path"] = "/home/anduin/app/Startup.cs",
                ["new_string"] = "services.AddMemoryCache();"
            },
            occurrenceId: "occ-edit-1",
            createdAt: baseTs + 20);

        // 1a. With only tool permissions pending, session list projects "permission" and stays tiny (< 4 KB)
        var permListResp = await Http.GetAsync("/api/happier/sessions?limit=40");
        permListResp.EnsureSuccessStatusCode();
        var permListRaw = await permListResp.Content.ReadAsStringAsync();
        Assert.IsLessThan(4096, Encoding.UTF8.GetByteCount(permListRaw));
        var permListDto = JsonConvert.DeserializeObject<HappierSessionListResponse>(permListRaw)!;
        Assert.AreEqual("permission", permListDto.Sessions.Single(s => s.Id == "sess-active").AttentionState);

        // Add ExitPlanMode (user_action), which promotes attention priority from "permission" to "action"
        _fakeRelay.UpsertPendingPermissionRequest(
            sessionId: "sess-active",
            requestId: "req-plan",
            tool: "ExitPlanMode",
            arguments: new JObject
            {
                ["plan"] = "1. Add pending requests dock\n2. Verify E2EE Socket.IO RPCs"
            },
            createdAt: baseTs + 30);

        // Also inject a lingering request entry already covered by completedRequests with matching occurrenceId
        var activeRecord = _fakeRelay.GetSession("sess-active");
        ((JObject)activeRecord.PlainAgentState!["requests"]!)["req-already-done"] = new JObject
        {
            ["tool"] = "Bash",
            ["occurrenceId"] = "occ-done-1",
            ["arguments"] = new JObject { ["command"] = "echo done" },
            ["createdAt"] = baseTs + 5
        };
        ((JObject)activeRecord.PlainAgentState["completedRequests"]!)["req-already-done"] = new JObject
        {
            ["tool"] = "Bash",
            ["occurrenceId"] = "occ-done-1",
            ["status"] = "approved"
        };

        // 1b. Session list still strips agentState and stays tiny (< 4 KB) while projecting higher-rank "action"
        var listResp = await Http.GetAsync("/api/happier/sessions?limit=40");
        listResp.EnsureSuccessStatusCode();
        var listRaw = await listResp.Content.ReadAsStringAsync();
        Assert.IsLessThan(4096, Encoding.UTF8.GetByteCount(listRaw));
        var listDto = JsonConvert.DeserializeObject<HappierSessionListResponse>(listRaw)!;
        var activeSummary = listDto.Sessions.Single(s => s.Id == "sess-active");
        Assert.AreEqual("action", activeSummary.AttentionState);

        // 2. Active window decrypts E2EE agentState on-demand and filters out completedRequests
        var msgResp = await Http.GetAsync("/api/happier/sessions/sess-active/messages?limit=12");
        msgResp.EnsureSuccessStatusCode();
        var msgDto = JsonConvert.DeserializeObject<HappierMessagesResponse>(await msgResp.Content.ReadAsStringAsync())!;
        Assert.HasCount(3, msgDto.PendingRequests);

        Assert.AreEqual("req-bash", msgDto.PendingRequests[0].Id);
        Assert.AreEqual("permission", msgDto.PendingRequests[0].Kind);
        Assert.AreEqual("permission", msgDto.PendingRequests[0].CardType);
        Assert.IsTrue(msgDto.PendingRequests[0].AllowSessionApproval);
        Assert.AreEqual("git push origin main", msgDto.PendingRequests[0].Summary);
        Assert.AreEqual("Push feature branch", msgDto.PendingRequests[0].Detail);

        Assert.AreEqual("req-edit", msgDto.PendingRequests[1].Id);
        Assert.AreEqual("/home/anduin/app/Startup.cs", msgDto.PendingRequests[1].Summary);
        Assert.AreEqual("services.AddMemoryCache();", msgDto.PendingRequests[1].Detail);

        Assert.AreEqual("req-plan", msgDto.PendingRequests[2].Id);
        Assert.AreEqual("user_action", msgDto.PendingRequests[2].Kind);
        Assert.IsFalse(msgDto.PendingRequests[2].AllowSessionApproval);
        Assert.AreEqual("1. Add pending requests dock", msgDto.PendingRequests[2].Summary);

        // Older pagination (beforeSeq) skips pendingRequests evaluation
        var olderResp = await Http.GetAsync("/api/happier/sessions/sess-active/messages?limit=2&beforeSeq=3");
        olderResp.EnsureSuccessStatusCode();
        var olderDto = JsonConvert.DeserializeObject<HappierMessagesResponse>(await olderResp.Content.ReadAsStringAsync())!;
        Assert.IsEmpty(olderDto.PendingRequests);

        // 3. Respond endpoint enforces CSRF
        using var noCsrfReq = new HttpRequestMessage(
            HttpMethod.Post,
            "/api/happier/sessions/sess-active/requests/req-bash/respond");
        noCsrfReq.Content = new StringContent("""{"decision":"allow"}""", Encoding.UTF8, "application/json");
        var noCsrfResp = await Http.SendAsync(noCsrfReq);
        Assert.AreEqual(HttpStatusCode.BadRequest, noCsrfResp.StatusCode);

        // 4. Approve req-bash via modern session.permission.respondToOccurrence.v1 RPC
        var allowBashResp = await PostRespondAsync("sess-active", "req-bash", csrf, new
        {
            decision = "allow",
            occurrenceId = "occ-bash-1"
        });
        Assert.AreEqual(HttpStatusCode.OK, allowBashResp.StatusCode);
        var allowBashDto = JsonConvert.DeserializeObject<HappierRespondRequestResponse>(
            await allowBashResp.Content.ReadAsStringAsync())!;
        Assert.IsTrue(allowBashDto.Ok);
        Assert.HasCount(2, allowBashDto.PendingRequests);

        Assert.IsTrue(_fakeRelay.RpcCalls.TryDequeue(out var bashRpc));
        Assert.AreEqual("sess-active:session.permission.respondToOccurrence.v1", bashRpc!.Method);
        Assert.IsTrue(bashRpc.DecryptedParams?["approved"]?.Value<bool>());
        Assert.AreEqual("approved", bashRpc.DecryptedParams?["decision"]?.Value<string>());
        Assert.AreEqual("occ-bash-1", bashRpc.DecryptedParams?["occurrenceId"]?.Value<string>());

        // 5. Fallback to legacy :permission when :session.permission.respondToOccurrence.v1 is unavailable
        _fakeRelay.SimulateOccurrencePermissionV1Unsupported = true;
        var allowSessionResp = await PostRespondAsync("sess-active", "req-edit", csrf, new
        {
            decision = "allow_session",
            occurrenceId = "occ-edit-1"
        });
        Assert.AreEqual(HttpStatusCode.OK, allowSessionResp.StatusCode);
        var allowSessionDto = JsonConvert.DeserializeObject<HappierRespondRequestResponse>(
            await allowSessionResp.Content.ReadAsStringAsync())!;
        Assert.HasCount(1, allowSessionDto.PendingRequests);
        Assert.AreEqual("req-plan", allowSessionDto.PendingRequests[0].Id);
        Assert.AreEqual("action", allowSessionDto.Session?.AttentionState);

        Assert.IsTrue(_fakeRelay.RpcCalls.TryDequeue(out var editLegacyRpc));
        Assert.AreEqual("sess-active:permission", editLegacyRpc!.Method);
        Assert.IsTrue(editLegacyRpc.DecryptedParams?["approved"]?.Value<bool>());
        Assert.AreEqual("approved_for_session", editLegacyRpc.DecryptedParams?["decision"]?.Value<string>());

        // 6. Deny req-plan with reason -> clears all pending requests
        var denyPlanResp = await PostRespondAsync("sess-active", "req-plan", csrf, new
        {
            decision = "deny",
            reason = "Please split step 2 first"
        });
        Assert.AreEqual(HttpStatusCode.OK, denyPlanResp.StatusCode);
        var denyPlanDto = JsonConvert.DeserializeObject<HappierRespondRequestResponse>(
            await denyPlanResp.Content.ReadAsStringAsync())!;
        Assert.IsEmpty(denyPlanDto.PendingRequests);
        Assert.AreNotEqual("permission", denyPlanDto.Session?.AttentionState);
        Assert.AreNotEqual("action", denyPlanDto.Session?.AttentionState);

        Assert.IsTrue(_fakeRelay.RpcCalls.TryDequeue(out var denyPlanRpc));
        Assert.AreEqual("sess-active:permission", denyPlanRpc!.Method);
        Assert.IsFalse(denyPlanRpc.DecryptedParams?["approved"]?.Value<bool>());
        Assert.AreEqual("denied", denyPlanRpc.DecryptedParams?["decision"]?.Value<string>());
        Assert.AreEqual("Please split step 2 first", denyPlanRpc.DecryptedParams?["reason"]?.Value<string>());

        // 7. Re-submitting an already-handled request returns 409 Conflict
        var staleResp = await PostRespondAsync("sess-active", "req-plan", csrf, new
        {
            decision = "allow"
        });
        Assert.AreEqual(HttpStatusCode.Conflict, staleResp.StatusCode);

        // 8. Inactive session and invalid decision validation
        var inactiveResp = await PostRespondAsync("sess-idle", "req-any", csrf, new
        {
            decision = "allow"
        });
        Assert.AreEqual(HttpStatusCode.Conflict, inactiveResp.StatusCode);

        var badDecisionResp = await PostRespondAsync("sess-active", "req-any", csrf, new
        {
            decision = "maybe"
        });
        Assert.AreEqual(HttpStatusCode.BadRequest, badDecisionResp.StatusCode);
    }

    [TestMethod]
    public async Task StructuredQuestionAnswersV1AndLegacyPermissionFallbackWorkEndToEnd()
    {
        await LoginAsAdmin();
        var csrf = await GetAntiCsrfToken("/");

        _fakeRelay!.UpsertPendingQuestionRequest(
            sessionId: "sess-active",
            requestId: "req-ask-v1",
            occurrenceId: "occ-q-1",
            supportsStructuredAnswersV1: true,
            questions: new JArray
            {
                new JObject
                {
                    ["id"] = "q-target",
                    ["header"] = "Deployment Target",
                    ["question"] = "Which environment should we deploy to?",
                    ["multiSelect"] = false,
                    ["options"] = new JArray
                    {
                        new JObject
                        {
                            ["label"] = "Staging (Recommended)",
                            ["value"] = "staging",
                            ["description"] = "Safe pre-production verification"
                        },
                        new JObject
                        {
                            ["label"] = "Production",
                            ["value"] = "production"
                        },
                        new JObject
                        {
                            ["isOther"] = true,
                            ["label"] = "Specify custom cluster..."
                        }
                    }
                },
                new JObject
                {
                    ["question"] = "Which checks must run?",
                    ["multiSelect"] = true,
                    ["freeform"] = new JObject { ["placeholder"] = "Add extra suite..." },
                    ["options"] = new JArray
                    {
                        new JObject { ["label"] = "Unit, integration", ["value"] = "Unit, integration" },
                        new JObject { ["label"] = "Playwright browser", ["value"] = "Playwright browser" }
                    }
                }
            });

        var msgResp = await Http.GetAsync("/api/happier/sessions/sess-active/messages?limit=12");
        msgResp.EnsureSuccessStatusCode();
        var msgDto = JsonConvert.DeserializeObject<HappierMessagesResponse>(await msgResp.Content.ReadAsStringAsync())!;
        Assert.HasCount(1, msgDto.PendingRequests);
        var qCard = msgDto.PendingRequests[0];
        Assert.AreEqual("question", qCard.CardType);
        Assert.AreEqual("user_action", qCard.Kind);
        Assert.IsNotNull(qCard.Questions);
        Assert.HasCount(2, qCard.Questions);

        Assert.AreEqual("q-target", qCard.Questions[0].Key);
        Assert.AreEqual("Deployment Target", qCard.Questions[0].Header);
        Assert.IsFalse(qCard.Questions[0].MultiSelect);
        Assert.IsTrue(qCard.Questions[0].AllowsFreeform);
        Assert.AreEqual("Specify custom cluster...", qCard.Questions[0].FreeformPlaceholder);
        Assert.HasCount(2, qCard.Questions[0].Options);

        Assert.AreEqual("Which checks must run?", qCard.Questions[1].Key);
        Assert.IsTrue(qCard.Questions[1].MultiSelect);
        Assert.IsTrue(qCard.Questions[1].AllowsFreeform);
        Assert.AreEqual("Add extra suite...", qCard.Questions[1].FreeformPlaceholder);

        // Empty answers rejected with 400
        var emptyAnsResp = await PostRespondAsync("sess-active", "req-ask-v1", csrf, new
        {
            decision = "answer",
            answers = new Dictionary<string, List<string>>()
        });
        Assert.AreEqual(HttpStatusCode.BadRequest, emptyAnsResp.StatusCode);

        // Modern v1 structured question RPC preserves exact multi-value arrays including commas
        var answerV1Resp = await PostRespondAsync("sess-active", "req-ask-v1", csrf, new
        {
            decision = "answer",
            occurrenceId = "occ-q-1",
            answers = new Dictionary<string, List<string>>
            {
                ["q-target"] = ["eu-west-canary"],
                ["Which checks must run?"] = ["Unit, integration", "Playwright browser"]
            }
        });
        Assert.AreEqual(HttpStatusCode.OK, answerV1Resp.StatusCode);

        Assert.IsTrue(_fakeRelay.RpcCalls.TryDequeue(out var v1Rpc));
        Assert.AreEqual("sess-active:session.structuredQuestion.respond.v1", v1Rpc!.Method);
        Assert.AreEqual("occ-q-1", v1Rpc.DecryptedParams?["occurrenceId"]?.Value<string>());
        var structuredV1 = v1Rpc.DecryptedParams?["structuredAnswersV1"] as JObject;
        Assert.IsNotNull(structuredV1);
        CollectionAssert.AreEqual(
            new[] { "eu-west-canary" },
            structuredV1["q-target"]!.Values<string>().ToArray());
        CollectionAssert.AreEqual(
            new[] { "Unit, integration", "Playwright browser" },
            structuredV1["Which checks must run?"]!.Values<string>().ToArray());

        // Legacy runner fallback when structuredQuestion.respond.v1 is unavailable
        _fakeRelay.SimulateStructuredQuestionV1Unsupported = true;
        _fakeRelay.UpsertPendingQuestionRequest(
            sessionId: "sess-active",
            requestId: "req-ask-legacy",
            supportsStructuredAnswersV1: false,
            questions: new JArray
            {
                new JObject
                {
                    ["id"] = "q-env",
                    ["question"] = "Pick targets",
                    ["multiSelect"] = true,
                    ["options"] = new JArray { "Staging", "Production" }
                }
            });

        var legacyAnsResp = await PostRespondAsync("sess-active", "req-ask-legacy", csrf, new
        {
            decision = "answer",
            answers = new Dictionary<string, List<string>>
            {
                ["q-env"] = ["Staging", "Production"]
            }
        });
        Assert.AreEqual(HttpStatusCode.OK, legacyAnsResp.StatusCode);

        Assert.IsTrue(_fakeRelay.RpcCalls.TryDequeue(out var legacyRpc));
        Assert.AreEqual("sess-active:permission", legacyRpc!.Method);
        Assert.IsTrue(legacyRpc.DecryptedParams?["approved"]?.Value<bool>());
        Assert.AreEqual("Staging, Production", legacyRpc.DecryptedParams?["answers"]?["q-env"]?.Value<string>());
    }

    [TestMethod]
    public async Task AgentStatePreviewFormatsAndReissuedOccurrenceIdFilteringWorkEndToEnd()
    {
        await LoginAsAdmin();
        var baseTs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        // 1. Re-issued requestId with a NEW occurrenceId must NOT be suppressed by an older completedRequests entry
        _fakeRelay!.UpsertPendingPermissionRequest(
            sessionId: "sess-active",
            requestId: "req-reissued",
            tool: "Bash",
            arguments: new JObject
            {
                ["command"] = new JArray { "docker", "ps", "-a" },
                ["cwd"] = "/srv/containers"
            },
            occurrenceId: "occ-new-2",
            createdAt: baseTs + 10);

        var activeRecord = _fakeRelay.GetSession("sess-active");
        ((JObject)activeRecord.PlainAgentState!["completedRequests"]!)["req-reissued"] = new JObject
        {
            ["tool"] = "Bash",
            ["occurrenceId"] = "occ-old-1",
            ["status"] = "approved"
        };

        // 2. WebFetch URL preview and generic MCP JSON preview
        _fakeRelay.UpsertPendingPermissionRequest(
            sessionId: "sess-active",
            requestId: "req-url",
            tool: "WebFetch",
            arguments: new JObject
            {
                ["url"] = "https://gitlab.aiursoft.com/aiursoft/lighthappier"
            },
            createdAt: baseTs + 20);

        _fakeRelay.UpsertPendingPermissionRequest(
            sessionId: "sess-active",
            requestId: "req-mcp",
            tool: "mcp__db__query",
            arguments: new JObject
            {
                ["table"] = "sessions",
                ["limit"] = 5
            },
            createdAt: baseTs + 30);

        var msgResp = await Http.GetAsync("/api/happier/sessions/sess-active/messages?limit=12");
        msgResp.EnsureSuccessStatusCode();
        var msgDto = JsonConvert.DeserializeObject<HappierMessagesResponse>(await msgResp.Content.ReadAsStringAsync())!;
        Assert.HasCount(3, msgDto.PendingRequests);

        Assert.AreEqual("req-reissued", msgDto.PendingRequests[0].Id);
        Assert.AreEqual("occ-new-2", msgDto.PendingRequests[0].OccurrenceId);
        Assert.AreEqual("docker ps -a", msgDto.PendingRequests[0].Summary);
        Assert.AreEqual("/srv/containers", msgDto.PendingRequests[0].Detail);

        Assert.AreEqual("req-url", msgDto.PendingRequests[1].Id);
        Assert.AreEqual("https://gitlab.aiursoft.com/aiursoft/lighthappier", msgDto.PendingRequests[1].Summary);
        Assert.IsNull(msgDto.PendingRequests[1].Detail);

        Assert.AreEqual("req-mcp", msgDto.PendingRequests[2].Id);
        Assert.AreEqual("""{"table":"sessions","limit":5}""", msgDto.PendingRequests[2].Summary);
    }

    private async Task<HttpResponseMessage> PostRespondAsync(
        string sessionId,
        string requestId,
        string csrfToken,
        object payload)
    {
        using var req = new HttpRequestMessage(
            HttpMethod.Post,
            $"/api/happier/sessions/{sessionId}/requests/{requestId}/respond");
        req.Content = new StringContent(JsonConvert.SerializeObject(payload), Encoding.UTF8, "application/json");
        req.Headers.Add("RequestVerificationToken", csrfToken);
        return await Http.SendAsync(req);
    }
}
