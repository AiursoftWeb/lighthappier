using Aiursoft.LightHappier.Services.Happier;
using Aiursoft.LightHappier.Tests.FakeRelay;
using Newtonsoft.Json;

namespace Aiursoft.LightHappier.Tests.IntegrationTests;

[TestClass]
public class StreamingMessageUpsertTests : TestBase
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
    public async Task DeltaPollWithRefreshFromSeqFetchesInPlaceUpdatedStreamingMessageWithoutSeqIncrement()
    {
        await LoginAsAdmin();

        _fakeRelay!.AppendUserMessage("sess-active", "Please summarize the deployment plan.");
        _fakeRelay.SetSessionThinking("sess-active", true);
        var streamSeq = _fakeRelay.UpsertStreamedAgentMessage(
            sessionId: "sess-active",
            localId: "stream-commit-1",
            markdownMessage: "Here is the opening part of B...",
            segmentState: "streaming",
            segmentLocalId: "assistant-seg-1",
            updatedAtMs: 1_000);

        // 1. Initial window sees the streaming prefix and streamState="streaming"
        using (var initResp = await Http.GetAsync("/api/happier/sessions/sess-active/messages?limit=12"))
        {
            initResp.EnsureSuccessStatusCode();
            var initDto = JsonConvert.DeserializeObject<HappierMessagesResponse>(
                await initResp.Content.ReadAsStringAsync())!;
            Assert.AreEqual(streamSeq, initDto.LatestSeq);

            var streamMsg = initDto.Messages.Last(m => m.Role == "agent");
            Assert.AreEqual(streamSeq, streamMsg.Seq);
            Assert.AreEqual("Here is the opening part of B...", streamMsg.Text);
            Assert.AreEqual("streaming", streamMsg.StreamState);
            Assert.AreEqual("assistant-seg-1", streamMsg.StreamSegmentLocalId);
        }

        // 2. Agent updates the EXACT SAME row in-place (seq stays streamSeq!) and finishes thinking
        var updatedSeq = _fakeRelay.UpsertStreamedAgentMessage(
            sessionId: "sess-active",
            localId: "stream-commit-1",
            markdownMessage: "Here is the opening part of B...\n\nAnd here is the complete body of B.\n\n<options>\n<option>Ship now</option>\n</options>",
            segmentState: "complete",
            segmentLocalId: "assistant-seg-1",
            updatedAtMs: 2_500);
        _fakeRelay.SetSessionThinking("sess-active", false);
        Assert.AreEqual(streamSeq, updatedSeq, "In-place streaming update must keep the same seq.");

        // 3. Idle delta poll WITHOUT refreshFromSeq still preserves the zero-fetch fast path
        using (var fastResp = await Http.GetAsync($"/api/happier/sessions/sess-active/messages?afterSeq={streamSeq}"))
        {
            fastResp.EnsureSuccessStatusCode();
            var fastDto = JsonConvert.DeserializeObject<HappierMessagesResponse>(
                await fastResp.Content.ReadAsStringAsync())!;
            Assert.IsEmpty(fastDto.Messages);
        }

        // 4. Tail-refresh delta poll WITH refreshFromSeq fetches the updated full message and clears streamState
        using (var refreshResp = await Http.GetAsync(
                   $"/api/happier/sessions/sess-active/messages?afterSeq={streamSeq}&refreshFromSeq={streamSeq}"))
        {
            refreshResp.EnsureSuccessStatusCode();
            var refreshDto = JsonConvert.DeserializeObject<HappierMessagesResponse>(
                await refreshResp.Content.ReadAsStringAsync())!;
            var finalMsg = refreshDto.Messages.FirstOrDefault(m => m.Seq == streamSeq);
            Assert.IsNotNull(finalMsg);
            Assert.AreEqual("Here is the opening part of B...\n\nAnd here is the complete body of B.", finalMsg.Text);
            Assert.IsNull(finalMsg.StreamState);
            Assert.AreEqual("assistant-seg-1", finalMsg.StreamSegmentLocalId);
            CollectionAssert.AreEqual(new[] { "Ship now" }, finalMsg.Options);
        }
    }

    [TestMethod]
    public async Task CollapsesMultipleDurableSnapshotsSharingSameStreamSegmentLocalId()
    {
        await LoginAsAdmin();

        _fakeRelay!.UpsertStreamedAgentMessage(
            sessionId: "sess-active",
            localId: "durable-1",
            markdownMessage: "The",
            segmentState: "streaming",
            segmentLocalId: "assistant-seg-multi",
            updatedAtMs: 2_000,
            forceNewRow: true);

        _fakeRelay.UpsertStreamedAgentMessage(
            sessionId: "sess-active",
            localId: "durable-2",
            markdownMessage: "The full sentence.",
            segmentState: "complete",
            segmentLocalId: "assistant-seg-multi",
            updatedAtMs: 3_000,
            forceNewRow: true);

        // Out-of-order stale snapshot with older updatedAtMs must not overwrite newer snapshot
        _fakeRelay.UpsertStreamedAgentMessage(
            sessionId: "sess-active",
            localId: "durable-stale",
            markdownMessage: "STALE",
            segmentState: "streaming",
            segmentLocalId: "assistant-seg-multi",
            updatedAtMs: 1_000,
            forceNewRow: true);

        using var resp = await Http.GetAsync("/api/happier/sessions/sess-active/messages?limit=12");
        resp.EnsureSuccessStatusCode();
        var dto = JsonConvert.DeserializeObject<HappierMessagesResponse>(
            await resp.Content.ReadAsStringAsync())!;

        var matches = dto.Messages.Where(m => m.StreamSegmentLocalId == "assistant-seg-multi").ToList();
        Assert.HasCount(1, matches);
        Assert.AreEqual("The full sentence.", matches[0].Text);
        Assert.IsNull(matches[0].StreamState);
    }
}
