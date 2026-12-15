using System.Net;
using System.Text;
using Aiursoft.LightHappier.Services.Happier;
using Aiursoft.LightHappier.Tests.FakeRelay;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Aiursoft.LightHappier.Tests.IntegrationTests;

[TestClass]
public class SessionControlsAndModelsApiTests : TestBase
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

    private void SeedAgyRuntimeControls(string sessionId)
    {
        var session = _fakeRelay!.GetSession(sessionId);
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        session.PlainMetadata["sessionModelsV1"] = new JObject
        {
            ["v"] = 1,
            ["provider"] = "agy",
            ["updatedAt"] = now,
            ["currentModelId"] = "gemini-4-neon",
            ["availableModels"] = new JArray
            {
                new JObject
                {
                    ["id"] = "gemini-4-neon",
                    ["name"] = "Gemini 4 Neon",
                    ["description"] = "Primary reasoning family",
                    ["modelOptions"] = new JArray
                    {
                        new JObject
                        {
                            ["id"] = "thought_level",
                            ["name"] = "Thinking",
                            ["category"] = "thought_level",
                            ["type"] = "select",
                            ["currentValue"] = "medium",
                            ["options"] = new JArray
                            {
                                new JObject { ["value"] = "low", ["name"] = "Low" },
                                new JObject { ["value"] = "medium", ["name"] = "Medium" },
                                new JObject { ["value"] = "high", ["name"] = "High" },
                                new JObject { ["value"] = "xhigh", ["name"] = "Max" }
                            }
                        }
                    }
                },
                new JObject
                {
                    ["id"] = "gemini-3.8-flash",
                    ["name"] = "Gemini 3.8 Flash",
                    ["description"] = "Fast coding family"
                }
            }
        };

        session.PlainMetadata["sessionConfigOptionsV1"] = new JObject
        {
            ["v"] = 1,
            ["provider"] = "agy",
            ["updatedAt"] = now,
            ["configOptions"] = new JArray
            {
                new JObject
                {
                    ["id"] = "model",
                    ["name"] = "Model",
                    ["type"] = "select",
                    ["currentValue"] = "gemini-4-neon"
                },
                new JObject
                {
                    ["id"] = "thought_level",
                    ["name"] = "Thinking",
                    ["category"] = "thought_level",
                    ["type"] = "select",
                    ["currentValue"] = "medium",
                    ["options"] = new JArray
                    {
                        new JObject { ["value"] = "low", ["name"] = "Low" },
                        new JObject { ["value"] = "medium", ["name"] = "Medium" },
                        new JObject { ["value"] = "high", ["name"] = "High" },
                        new JObject { ["value"] = "xhigh", ["name"] = "Max" }
                    }
                },
                new JObject
                {
                    ["id"] = "web_search",
                    ["name"] = "Web Search",
                    ["type"] = "boolean",
                    ["currentValue"] = true
                }
            }
        };

        session.PlainMetadata["sessionModesV1"] = new JObject
        {
            ["v"] = 1,
            ["provider"] = "agy",
            ["updatedAt"] = now,
            ["currentModeId"] = "build",
            ["availableModes"] = new JArray
            {
                new JObject { ["id"] = "build", ["name"] = "Build", ["description"] = "Full edit & execution mode" },
                new JObject { ["id"] = "plan", ["name"] = "Plan", ["description"] = "Read-only planning mode" }
            }
        };
        session.MetadataVersion++;
    }

    [TestMethod]
    public async Task ConfigOptionsSessionModesAndPermissionModeSwitchingWorkEndToEnd()
    {
        SeedAgyRuntimeControls("sess-active");
        await LoginAsAdmin();
        var csrf = await GetAntiCsrfToken("/");

        // 1. Session list omits configOptions and availableSessionModes to stay under 4 KB
        var listRaw = await (await Http.GetAsync("/api/happier/sessions?limit=40")).Content.ReadAsStringAsync();
        Assert.IsLessThan(4096, Encoding.UTF8.GetByteCount(listRaw));
        var listDto = JsonConvert.DeserializeObject<HappierSessionListResponse>(listRaw)!;
        var listRow = listDto.Sessions.Single(s => s.Id == "sess-active");
        Assert.IsNull(listRow.ConfigOptions);
        Assert.IsNull(listRow.AvailableSessionModes);
        Assert.AreEqual("build", listRow.CurrentSessionModeId);

        // 2. Single-session messages endpoint returns configOptions (skipping duplicate 'model') and availableSessionModes
        var msgDto = JsonConvert.DeserializeObject<HappierMessagesResponse>(
            await (await Http.GetAsync("/api/happier/sessions/sess-active/messages?limit=12")).Content.ReadAsStringAsync())!;
        Assert.IsNotNull(msgDto.Session.ConfigOptions);
        CollectionAssert.AreEqual(
            new[] { "thought_level", "web_search" },
            msgDto.Session.ConfigOptions.Select(o => o.Id).ToArray());
        Assert.AreEqual("medium", msgDto.Session.ConfigOptions[0].CurrentValue);
        Assert.AreEqual("true", msgDto.Session.ConfigOptions[1].CurrentValue);
        Assert.IsNotNull(msgDto.Session.AvailableSessionModes);
        CollectionAssert.AreEqual(
            new[] { "build", "plan" },
            msgDto.Session.AvailableSessionModes.Select(m => m.Id).ToArray());

        // 3. CSRF enforcement on all 3 new endpoints
        foreach (var path in new[]
                 {
                     "/api/happier/sessions/sess-active/config-option",
                     "/api/happier/sessions/sess-active/mode",
                     "/api/happier/sessions/sess-active/permission-mode"
                 })
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, path);
            req.Content = new StringContent("""{"configId":"thought_level","value":"high","modeId":"plan","permissionMode":"safe-yolo"}""", Encoding.UTF8, "application/json");
            Assert.AreEqual(HttpStatusCode.BadRequest, (await Http.SendAsync(req)).StatusCode);
        }

        // 4. Switch thought_level via reasoning_effort alias -> maps cleanly to thought_level & mirrors both metadata keys
        var cfgDto = await PostJsonAsync<HappierSetConfigOptionResponse>(
            "/api/happier/sessions/sess-active/config-option",
            csrf,
            new { configId = "reasoning_effort", value = "high" });
        Assert.IsTrue(cfgDto.Ok);
        Assert.AreEqual("thought_level", cfgDto.ConfigId);
        Assert.AreEqual("high", cfgDto.Value);
        Assert.IsFalse(cfgDto.PendingSync);
        Assert.AreEqual("socket", cfgDto.Transport);

        var plainMeta = _fakeRelay!.GetSession("sess-active").PlainMetadata;
        Assert.AreEqual("high", plainMeta["sessionConfigOptionOverridesV1"]?["overrides"]?["thought_level"]?["value"]?.Value<string>());
        Assert.AreEqual("high", plainMeta["acpConfigOptionOverridesV1"]?["overrides"]?["thought_level"]?["value"]?.Value<string>());

        // Boolean option persists as JSON boolean when runner has not immediately applied -> pendingSync = true
        _fakeRelay.SimulateRunnerImmediateModelApply = false;
        var boolDto = await PostJsonAsync<HappierSetConfigOptionResponse>(
            "/api/happier/sessions/sess-active/config-option",
            csrf,
            new { configId = "web_search", value = "false" });
        Assert.IsTrue(boolDto.Ok);
        Assert.AreEqual("false", boolDto.Value);
        Assert.IsTrue(boolDto.PendingSync);
        Assert.AreEqual(JTokenType.Boolean, _fakeRelay.GetSession("sess-active").PlainMetadata["sessionConfigOptionOverridesV1"]?["overrides"]?["web_search"]?["value"]?.Type);

        // 5. Switch session mode (build -> plan) with HTTP PATCH fallback when Socket.IO is unavailable
        _fakeRelay.SimulateSocketMetadataUnavailable = true;
        var modeDto = await PostJsonAsync<HappierSetSessionModeResponse>(
            "/api/happier/sessions/sess-active/mode",
            csrf,
            new { modeId = "plan" });
        Assert.IsTrue(modeDto.Ok);
        Assert.AreEqual("plan", modeDto.CurrentSessionModeId);
        Assert.IsTrue(modeDto.SessionModePendingSync);
        Assert.AreEqual("http-patch", modeDto.Transport);
        Assert.AreEqual("plan", _fakeRelay.GetSession("sess-active").PlainMetadata["sessionModeOverrideV1"]?["modeId"]?.Value<string>());
        Assert.AreEqual("plan", _fakeRelay.GetSession("sess-active").PlainMetadata["acpSessionModeOverrideV1"]?["modeId"]?.Value<string>());

        // 6. In-session permission mode switch accepts canonical & alias tokens and rejects invalid tokens
        _fakeRelay.SimulateSocketMetadataUnavailable = false;
        _fakeRelay.SimulateRunnerImmediateModelApply = true;
        var permDto = await PostJsonAsync<HappierSetPermissionModeResponse>(
            "/api/happier/sessions/sess-active/permission-mode",
            csrf,
            new { permissionMode = "acceptEdits" });
        Assert.IsTrue(permDto.Ok);
        Assert.AreEqual("safe-yolo", permDto.PermissionMode);
        Assert.IsGreaterThan(0L, permDto.PermissionModeUpdatedAt);
        Assert.AreEqual("safe-yolo", permDto.Session?.PermissionMode);
        Assert.AreEqual("safe-yolo", _fakeRelay.GetSession("sess-active").PlainMetadata["permissionMode"]?.Value<string>());

        // Next outgoing message reflects updated permissionMode = "safe-yolo"
        await PostJsonAsync<HappierSendMessageResponse>(
            "/api/happier/sessions/sess-active/messages",
            csrf,
            new { text = "Verify updated permission mode" });
        Assert.IsTrue(_fakeRelay.ReceivedPendingRecords.TryDequeue(out var sentMsg));
        Assert.AreEqual("safe-yolo", sentMsg!["meta"]?["permissionMode"]?.Value<string>());

        // Invalid permission mode returns 400
        using var badPermReq = new HttpRequestMessage(HttpMethod.Post, "/api/happier/sessions/sess-active/permission-mode");
        badPermReq.Content = new StringContent("""{"permissionMode":"super-dangerous"}""", Encoding.UTF8, "application/json");
        badPermReq.Headers.Add("RequestVerificationToken", csrf);
        Assert.AreEqual(HttpStatusCode.BadRequest, (await Http.SendAsync(badPermReq)).StatusCode);
    }

    [TestMethod]
    public async Task LegacyFamilyEffortModelIdNormalizationAndSpawnOverridesWorkEndToEnd()
    {
        SeedAgyRuntimeControls("sess-active");
        var active = _fakeRelay!.GetSession("sess-active");
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        // Simulate a legacy saved modelOverrideV1 using <family>-<effort> while runner confirms <family>
        active.PlainMetadata["modelOverrideV1"] = new JObject
        {
            ["v"] = 1,
            ["updatedAt"] = now + 50,
            ["modelId"] = "gemini-4-neon-medium"
        };
        active.MetadataVersion++;

        await LoginAsAdmin();
        var csrf = await GetAntiCsrfToken("/");

        // 1. Reading the session normalizes "gemini-4-neon-medium" -> "gemini-4-neon" with ModelPendingSync = false
        var msgDto = JsonConvert.DeserializeObject<HappierMessagesResponse>(
            await (await Http.GetAsync("/api/happier/sessions/sess-active/messages?limit=8")).Content.ReadAsStringAsync())!;
        Assert.AreEqual("gemini-4-neon", msgDto.Session.CurrentModelId);
        Assert.IsFalse(msgDto.Session.ModelPendingSync);

        // 2. Switching to legacy "<family>-<effort>" atomically splits into model family + thought_level override
        var switchDto = await PostJsonAsync<HappierSetModelResponse>(
            "/api/happier/sessions/sess-active/model",
            csrf,
            new { modelId = "gemini-4-neon-xhigh" });
        Assert.IsTrue(switchDto.Ok);
        Assert.AreEqual("gemini-4-neon", switchDto.CurrentModelId);
        Assert.IsFalse(switchDto.ModelPendingSync);
        var updatedMeta = _fakeRelay.GetSession("sess-active").PlainMetadata;
        Assert.AreEqual("gemini-4-neon", updatedMeta["modelOverrideV1"]?["modelId"]?.Value<string>());
        Assert.AreEqual("xhigh", updatedMeta["sessionConfigOptionOverridesV1"]?["overrides"]?["thought_level"]?["value"]?.Value<string>());

        // 3. Spawn targets expose discovered agy configOptions & modes, and spawn forwards agentModeId + sessionConfigOptionOverrides
        var targetsDto = JsonConvert.DeserializeObject<HappierSpawnTargetsResponse>(
            await (await Http.GetAsync("/api/happier/spawn-targets")).Content.ReadAsStringAsync())!;
        Assert.IsNotNull(targetsDto.ConfigOptionsByBackend);
        Assert.IsTrue(targetsDto.ConfigOptionsByBackend.ContainsKey("agy"));
        Assert.IsTrue(targetsDto.ConfigOptionsByBackend["agy"].Any(o => o.Id == "thought_level"));
        Assert.IsNotNull(targetsDto.ModesByBackend);
        Assert.IsTrue(targetsDto.ModesByBackend.ContainsKey("agy"));
        CollectionAssert.AreEqual(
            new[] { "build", "plan" },
            targetsDto.ModesByBackend["agy"].Select(m => m.Id).ToArray());

        var spawnDto = await PostJsonAsync<HappierSpawnSessionResponse>(
            "/api/happier/sessions/spawn",
            csrf,
            new
            {
                machineId = "machine-proart",
                directory = "/home/anduin/CICI",
                backend = "agy",
                permissionMode = "plan",
                modelId = "gemini-4-neon-high",
                agentModeId = "plan"
            });
        Assert.IsTrue(spawnDto.Ok);
        Assert.AreEqual("gemini-4-neon", spawnDto.Session?.CurrentModelId);
        Assert.AreEqual("plan", spawnDto.Session?.PermissionMode);
        Assert.AreEqual("plan", spawnDto.Session?.CurrentSessionModeId);

        Assert.IsTrue(_fakeRelay.RpcCalls.TryDequeue(out var spawnRpc));
        Assert.AreEqual("gemini-4-neon", spawnRpc!.DecryptedParams?["modelId"]?.Value<string>());
        Assert.AreEqual("plan", spawnRpc.DecryptedParams?["agentModeId"]?.Value<string>());
        Assert.IsGreaterThan(0L, spawnRpc.DecryptedParams?["agentModeUpdatedAt"]?.Value<long>() ?? 0L);
        Assert.AreEqual(
            "high",
            spawnRpc.DecryptedParams?["sessionConfigOptionOverrides"]?["overrides"]?["thought_level"]?["value"]?.Value<string>());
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
