using System.Text.RegularExpressions;
using Aiursoft.LightHappier.Tests.FakeRelay;
using static Microsoft.Playwright.Assertions;

namespace Aiursoft.LightHappier.Tests.BrowserTests;

[TestClass]
public class CopyMessageMarkdownBrowserTests : BrowserTestBase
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
    public async Task OneClickCopyButtonCopiesFullRawAgentMarkdownAndUserMessageWithoutOverflow()
    {
        const string userPrompt = "Summarize the rollout checklist with **exact** markdown.";
        const string rawMarkdown = """
            ## Rollout Checklist

            - Verify **zero** warnings from `./lint.sh`
            - Inspect [GitLab MR](https://gitlab.aiursoft.com/aiursoft/lighthappier)

            ```bash
            dotnet test Aiursoft.LightHappier.sln
            ```
            """;

        _fakeRelay!.AppendUserMessage("sess-active", userPrompt);
        _fakeRelay.AppendAgentMessage("sess-active", rawMarkdown + "\n\n<options>\n<option>Looks good</option>\n</options>");

        await Context.GrantPermissionsAsync(["clipboard-read", "clipboard-write"]);
        await Page.SetViewportSizeAsync(1440, 900);
        await Page.GotoAsync("/Account/Login?returnUrl=%2F");
        var loginForm = Page.Locator("form").Filter(new() { Has = Page.Locator("#EmailOrUserName") });
        await loginForm.Locator("#EmailOrUserName").FillAsync("admin@default.com");
        await loginForm.Locator("#Password").FillAsync("Admin@123456!");
        await loginForm.Locator("button[type=submit]").ClickAsync();
        await Expect(Page).ToHaveURLAsync(new Regex(@"\/(?:#session=.*)?$"));
        await Expect(Page.Locator("#chat-title")).ToHaveTextAsync("Build Aiursoft.LightHappier");

        // 1. Agent message renders a one-click Copy button that copies full raw Markdown (stripped of <options>)
        var agentRow = Page.Locator(".msg-row-agent").Last;
        var agentCopyBtn = agentRow.Locator(".msg-copy-btn");
        await Expect(agentCopyBtn).ToBeVisibleAsync();
        await Expect(agentCopyBtn.Locator("svg")).ToHaveCountAsync(1);
        await Expect(agentCopyBtn.Locator(".lh-copy-label")).ToHaveTextAsync("Copy");

        await agentCopyBtn.ClickAsync();
        await Expect(agentCopyBtn).ToHaveClassAsync(new Regex(@"\bis-copied\b"));
        await Expect(agentCopyBtn.Locator(".lh-copy-label")).ToHaveTextAsync("Copied");
        await Expect(agentCopyBtn.Locator("svg")).ToHaveCountAsync(1);

        var copiedMarkdown = await Page.EvaluateAsync<string>("() => navigator.clipboard.readText()");
        Assert.AreEqual(rawMarkdown.Replace("\r\n", "\n"), copiedMarkdown.Replace("\r\n", "\n"));

        // 2. User message also renders a one-click Copy button that copies the exact user text
        var userRow = Page.Locator(".msg-row-user").Last;
        var userCopyBtn = userRow.Locator(".msg-copy-btn");
        await Expect(userCopyBtn).ToBeVisibleAsync();
        await userCopyBtn.ClickAsync();
        await Expect(userCopyBtn).ToHaveClassAsync(new Regex(@"\bis-copied\b"));
        var copiedUser = await Page.EvaluateAsync<string>("() => navigator.clipboard.readText()");
        Assert.AreEqual(userPrompt, copiedUser);

        // 3. Verify zero horizontal overflow at desktop and mobile widths
        foreach (var (w, h) in new[] { (1440, 900), (390, 844), (320, 568) })
        {
            await Page.SetViewportSizeAsync(w, h);
            var overflow = await Page.EvaluateAsync<int>("() => document.documentElement.scrollWidth - window.innerWidth");
            Assert.IsLessThanOrEqualTo(0, overflow, $"Horizontal overflow detected at {w}x{h} (overflow={overflow}px).");
        }
    }
}
