using System.Text.RegularExpressions;
using Aiursoft.LightHappier.Tests.FakeRelay;
using static Microsoft.Playwright.Assertions;

namespace Aiursoft.LightHappier.Tests.BrowserTests;

[TestClass]
public class StreamingMessageUpsertBrowserTests : BrowserTestBase
{
    private FakeHappierRelayServer? _fakeRelay;

    protected override string[] ServerArguments =>
        _fakeRelay is null
            ? ["AppSettings:AuthProvider=Local"]
            :
            [
                "AppSettings:AuthProvider=Local",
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
    public async Task BrowserAutomaticallyUpdatesInPlaceStreamedAgentReplyWithoutManualRefresh()
    {
        // Seed user message A and initial streaming prefix of agent reply B
        _fakeRelay!.AppendUserMessage("sess-active", "Explain how LightHappier handles streaming.");
        _fakeRelay.SetSessionThinking("sess-active", true);
        var streamSeq = _fakeRelay.UpsertStreamedAgentMessage(
            sessionId: "sess-active",
            localId: "stream-browser-1",
            markdownMessage: "Opening prefix of reply B...",
            segmentState: "streaming",
            segmentLocalId: "assistant-browser-seg-1",
            updatedAtMs: 1_000);

        await Page.SetViewportSizeAsync(1280, 800);
        await Page.GotoAsync("/Account/Login?returnUrl=%2F");
        var loginForm = Page.Locator("form").Filter(new() { Has = Page.Locator("#EmailOrUserName") });
        await loginForm.Locator("#EmailOrUserName").FillAsync("admin@default.com");
        await loginForm.Locator("#Password").FillAsync("Admin@123456!");
        await loginForm.Locator("button[type=submit]").ClickAsync();
        await Expect(Page).ToHaveURLAsync(new Regex(@"\/(?:#session=.*)?$"));
        await Expect(Page.Locator("#chat-title")).ToHaveTextAsync("Build Aiursoft.LightHappier");

        // 1. Browser initially sees the opening prefix of reply B
        var agentBubbles = Page.Locator(".msg-row-agent .msg-bubble");
        await Expect(Page.Locator("#message-list")).ToContainTextAsync("Opening prefix of reply B...");
        var initialAgentCount = await agentBubbles.CountAsync();

        // 2. Upstream updates the SAME seq in-place (didUpdate=true, session.Seq stays streamSeq!) and marks complete
        var finalSeq = _fakeRelay.UpsertStreamedAgentMessage(
            sessionId: "sess-active",
            localId: "stream-browser-1",
            markdownMessage: "Opening prefix of reply B...\n\nComplete conclusion after streaming finished.\n\n<options>\n<option>Apply patch</option>\n</options>",
            segmentState: "complete",
            segmentLocalId: "assistant-browser-seg-1",
            updatedAtMs: 2_500);
        _fakeRelay.SetSessionThinking("sess-active", false);
        Assert.AreEqual(streamSeq, finalSeq);

        // 3. Without refreshing the page, the next delta poll automatically replaces B in-place with full text & options
        await Expect(Page.Locator("#message-list")).ToContainTextAsync(
            "Complete conclusion after streaming finished.",
            new() { Timeout = 10_000 });
        await Expect(Page.Locator(".option-chip", new() { HasText = "Apply patch" })).ToBeVisibleAsync();

        // Ensure reply B was updated in-place rather than duplicated as a second bubble
        await Expect(agentBubbles).ToHaveCountAsync(initialAgentCount);
    }
}
