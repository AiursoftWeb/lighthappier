using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Aiursoft.LightHappier.Services.Happier;
using Aiursoft.LightHappier.Tests.FakeRelay;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Aiursoft.LightHappier.Tests.IntegrationTests;

[TestClass]
public class OpenAiApiControllerTests : TestBase
{
    private const string TestApiKey = "lh-living-room-test-key-12345";
    private FakeHappierRelayServer? _fakeRelay;

    protected override string[] ServerArguments =>
        _fakeRelay is null
            ? []
            :
            [
                $"Happier:ServerUrl={_fakeRelay.BaseUrl}",
                $"Happier:AccessKeyJson={_fakeRelay.AccessKeyJson}",
                $"Happier:OpenAiApiKey={TestApiKey}",
                "Happier:OpenAiDefaultSessionId=sess-active",
                "Happier:OpenAiResponseTimeoutSeconds=15"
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
    public async Task EnforcesBearerApiKeyAndListsModels()
    {
        // Missing key -> 401
        var unauthResp = await Http.GetAsync("/v1/models");
        Assert.AreEqual(HttpStatusCode.Unauthorized, unauthResp.StatusCode);
        var unauthJson = JObject.Parse(await unauthResp.Content.ReadAsStringAsync());
        Assert.AreEqual("invalid_api_key", unauthJson["error"]?["code"]?.Value<string>());

        // Wrong key -> 401
        using var wrongReq = new HttpRequestMessage(HttpMethod.Get, "/v1/models");
        wrongReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "wrong-key");
        var wrongResp = await Http.SendAsync(wrongReq);
        Assert.AreEqual(HttpStatusCode.Unauthorized, wrongResp.StatusCode);

        // Valid Bearer key -> 200 with default + sessions
        using var okReq = new HttpRequestMessage(HttpMethod.Get, "/v1/models");
        okReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", TestApiKey);
        var okResp = await Http.SendAsync(okReq);
        okResp.EnsureSuccessStatusCode();
        var models = JsonConvert.DeserializeObject<OpenAiModelListResponse>(await okResp.Content.ReadAsStringAsync())!;
        Assert.AreEqual("list", models.Object);
        Assert.IsTrue(models.Data.Any(m => m.Id == "default"));
        Assert.IsTrue(models.Data.Any(m => m.Id == "sess-active"));

        // Valid x-api-key header also works
        using var xKeyReq = new HttpRequestMessage(HttpMethod.Get, "/v1/models");
        xKeyReq.Headers.Add("x-api-key", TestApiKey);
        var xKeyResp = await Http.SendAsync(xKeyReq);
        xKeyResp.EnsureSuccessStatusCode();
    }

    [TestMethod]
    public async Task ChatCompletionRoutesGenericModelToDefaultSessionAndAwaitsReply()
    {
        var relay = _fakeRelay!;
        var initialPosts = relay.ReceivedPendingPosts.Count;

        // Background simulator: watch for incoming user post, toggle Thinking, append agent reply.
        var replyTask = Task.Run(async () =>
        {
            var deadline = DateTimeOffset.UtcNow.AddSeconds(10);
            while (DateTimeOffset.UtcNow < deadline && relay.ReceivedPendingPosts.Count <= initialPosts)
            {
                await Task.Delay(50);
            }

            relay.SetSessionThinking("sess-active", true);
            await Task.Delay(250);
            relay.AppendAgentMessage("sess-active", "好的，已经帮你把书房窗帘拉上了。");
            relay.SetSessionThinking("sess-active", false);
        });

        var payload = new
        {
            model = "gpt-4o",
            messages = new object[]
            {
                new { role = "system", content = "You are a voice assistant." },
                new { role = "user", content = "Earlier history that should not be replayed" },
                new { role = "assistant", content = "Earlier reply" },
                new
                {
                    role = "user",
                    content = new object[]
                    {
                        new { type = "text", text = "把书房窗帘拉上" }
                    }
                }
            }
        };

        using var req = new HttpRequestMessage(HttpMethod.Post, "/v1/chat/completions");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", TestApiKey);
        req.Content = new StringContent(JsonConvert.SerializeObject(payload), Encoding.UTF8, "application/json");

        var resp = await Http.SendAsync(req);
        await replyTask;

        resp.EnsureSuccessStatusCode();
        var body = JsonConvert.DeserializeObject<OpenAiChatCompletionResponse>(await resp.Content.ReadAsStringAsync())!;
        Assert.AreEqual("chat.completion", body.Object);
        Assert.AreEqual("gpt-4o", body.Model);
        Assert.HasCount(1, body.Choices);
        Assert.AreEqual("assistant", body.Choices[0].Message.Role);
        Assert.AreEqual("好的，已经帮你把书房窗帘拉上了。", body.Choices[0].Message.Content);
        Assert.AreEqual("stop", body.Choices[0].FinishReason);

        // Verify only the latest user prompt was forwarded to the default session.
        Assert.IsTrue(relay.ReceivedPendingPosts.Count > initialPosts);
        var lastPost = relay.ReceivedPendingPosts.Last();
        Assert.AreEqual("sess-active", lastPost.SessionId);
        Assert.AreEqual("把书房窗帘拉上", lastPost.DecryptedRecord["content"]?["text"]?.Value<string>());
    }

    [TestMethod]
    public async Task ChatCompletionStreamingEmitsOpenAiSseChunks()
    {
        var relay = _fakeRelay!;
        var initialPosts = relay.ReceivedPendingPosts.Count;

        var replyTask = Task.Run(async () =>
        {
            var deadline = DateTimeOffset.UtcNow.AddSeconds(10);
            while (DateTimeOffset.UtcNow < deadline && relay.ReceivedPendingPosts.Count <= initialPosts)
            {
                await Task.Delay(50);
            }

            relay.SetSessionThinking("sess-active", true);
            await Task.Delay(200);
            relay.AppendAgentMessage("sess-active", "客厅现在20.6度，湿度50%。");
            relay.SetSessionThinking("sess-active", false);
        });

        var payload = new
        {
            model = "sess-active",
            stream = true,
            messages = new[]
            {
                new { role = "user", content = "客厅现在几度" }
            }
        };

        using var req = new HttpRequestMessage(HttpMethod.Post, "/v1/chat/completions");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", TestApiKey);
        req.Content = new StringContent(JsonConvert.SerializeObject(payload), Encoding.UTF8, "application/json");

        var resp = await Http.SendAsync(req);
        await replyTask;

        resp.EnsureSuccessStatusCode();
        Assert.AreEqual("text/event-stream", resp.Content.Headers.ContentType?.MediaType);
        var sse = await resp.Content.ReadAsStringAsync();
        Assert.Contains("\"object\":\"chat.completion.chunk\"", sse);
        Assert.Contains("客厅现在20.6度，湿度50%。", sse);
        Assert.Contains("\"finish_reason\":\"stop\"", sse);
        Assert.Contains("data: [DONE]", sse);
    }

    [TestMethod]
    public async Task DirectSessionMessageEndpointAcceptsBearerWithoutCsrf()
    {
        var relay = _fakeRelay!;
        var initialPosts = relay.ReceivedPendingPosts.Count;

        using var req = new HttpRequestMessage(HttpMethod.Post, "/v1/sessions/sess-active/messages");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", TestApiKey);
        req.Content = new StringContent("""{"text":"直发消息测试"}""", Encoding.UTF8, "application/json");

        var resp = await Http.SendAsync(req);
        Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);

        Assert.IsTrue(relay.ReceivedPendingPosts.Count > initialPosts);
        var lastPost = relay.ReceivedPendingPosts.Last();
        Assert.AreEqual("sess-active", lastPost.SessionId);
        Assert.AreEqual("直发消息测试", lastPost.DecryptedRecord["content"]?["text"]?.Value<string>());
    }

    [TestMethod]
    public async Task ChatCompletionAwaitsInPlaceStreamedAgentMessageWithoutTruncation()
    {
        var relay = _fakeRelay!;
        var initialPosts = relay.ReceivedPendingPosts.Count;
        var part1 = "列昂尼德·伊里奇·勃列日涅夫是苏联历史上任期第二长的最高领导人。出生与";
        var part2 = part1 + "早年经历：1906年生于乌克兰冶金工人家庭，二战期间任红军政工干部。";
        var fullText = part2 + "1964年至1982年执政18年，完整结尾。";

        var replyTask = Task.Run(async () =>
        {
            var deadline = DateTimeOffset.UtcNow.AddSeconds(10);
            while (DateTimeOffset.UtcNow < deadline && relay.ReceivedPendingPosts.Count <= initialPosts)
            {
                await Task.Delay(50);
            }

            relay.SetSessionThinking("sess-active", true);
            // Chunk 1 creates a new seq row while still streaming
            var seq1 = relay.UpsertStreamedAgentMessage("sess-active", "stream-bio-1", part1, "streaming");
            await Task.Delay(650); // Let /v1 poll observe chunk 1 and advance cursor past seq1

            // Chunk 2 updates the EXACT same seq row in-place (didUpdate=true, session.Seq unchanged!)
            var seq2 = relay.UpsertStreamedAgentMessage("sess-active", "stream-bio-1", part2, "streaming");
            Assert.AreEqual(seq1, seq2);
            await Task.Delay(650);

            // Final chunk completes the same seq row in-place
            var seq3 = relay.UpsertStreamedAgentMessage("sess-active", "stream-bio-1", fullText, "complete");
            Assert.AreEqual(seq1, seq3);
            relay.SetSessionThinking("sess-active", false);
        });

        var payload = new
        {
            model = "default",
            messages = new[]
            {
                new { role = "user", content = "详细介绍勃列日涅夫的一生" }
            }
        };

        using var req = new HttpRequestMessage(HttpMethod.Post, "/v1/chat/completions");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", TestApiKey);
        req.Content = new StringContent(JsonConvert.SerializeObject(payload), Encoding.UTF8, "application/json");

        var resp = await Http.SendAsync(req);
        await replyTask;

        resp.EnsureSuccessStatusCode();
        var body = JsonConvert.DeserializeObject<OpenAiChatCompletionResponse>(await resp.Content.ReadAsStringAsync())!;
        Assert.AreEqual(fullText, body.Choices[0].Message.Content);
        Assert.AreEqual("stop", body.Choices[0].FinishReason);
    }

    [TestMethod]
    public async Task ChatCompletionStreamingEmitsAllInPlaceGrowthDeltas()
    {
        var relay = _fakeRelay!;
        var initialPosts = relay.ReceivedPendingPosts.Count;
        var part1 = "第一段开始，";
        var part2 = part1 + "第二段原地追加，";
        var fullText = part2 + "第三段完整收尾。";

        var replyTask = Task.Run(async () =>
        {
            var deadline = DateTimeOffset.UtcNow.AddSeconds(10);
            while (DateTimeOffset.UtcNow < deadline && relay.ReceivedPendingPosts.Count <= initialPosts)
            {
                await Task.Delay(50);
            }

            relay.SetSessionThinking("sess-active", true);
            relay.UpsertStreamedAgentMessage("sess-active", "stream-sse-1", part1, "streaming");
            await Task.Delay(650);
            relay.UpsertStreamedAgentMessage("sess-active", "stream-sse-1", part2, "streaming");
            await Task.Delay(650);
            relay.UpsertStreamedAgentMessage("sess-active", "stream-sse-1", fullText, "complete");
            relay.SetSessionThinking("sess-active", false);
        });

        var payload = new
        {
            model = "sess-active",
            stream = true,
            messages = new[]
            {
                new { role = "user", content = "测试流式原地追加" }
            }
        };

        using var req = new HttpRequestMessage(HttpMethod.Post, "/v1/chat/completions");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", TestApiKey);
        req.Content = new StringContent(JsonConvert.SerializeObject(payload), Encoding.UTF8, "application/json");

        var resp = await Http.SendAsync(req);
        await replyTask;

        resp.EnsureSuccessStatusCode();
        var sse = await resp.Content.ReadAsStringAsync();
        var reassembled = new StringBuilder();
        foreach (var line in sse.Split('\n'))
        {
            if (!line.StartsWith("data: ", StringComparison.Ordinal) || line.Trim() == "data: [DONE]")
            {
                continue;
            }

            var chunk = JsonConvert.DeserializeObject<OpenAiChatCompletionChunk>(line["data: ".Length..]);
            var content = chunk?.Choices.FirstOrDefault()?.Delta.Content;
            if (!string.IsNullOrEmpty(content))
            {
                reassembled.Append(content);
            }
        }

        Assert.AreEqual(fullText, reassembled.ToString());
    }
}

[TestClass]
public class OpenAiApiDisabledTests : TestBase
{
    [TestMethod]
    public async Task ReturnsServiceUnavailableWhenApiKeyNotConfigured()
    {
        var resp = await Http.GetAsync("/v1/models");
        Assert.AreEqual(HttpStatusCode.ServiceUnavailable, resp.StatusCode);
        var json = JObject.Parse(await resp.Content.ReadAsStringAsync());
        Assert.AreEqual("openai_api_disabled", json["error"]?["code"]?.Value<string>());
    }
}
