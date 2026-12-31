using System.Text.RegularExpressions;
using Aiursoft.LightHappier.Tests.FakeRelay;
using Newtonsoft.Json.Linq;
using static Microsoft.Playwright.Assertions;

namespace Aiursoft.LightHappier.Tests.BrowserTests;

[TestClass]
public class PendingRequestsBrowserTests : BrowserTestBase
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
    public async Task PermissionApprovalInteractiveQuestionsDraftStabilityAndMobileZhCnWorkEndToEnd()
    {
        // Seed initial tool permission card on sess-active before desktop boot
        _fakeRelay!.UpsertPendingPermissionRequest(
            sessionId: "sess-active",
            requestId: "req-browser-perm-1",
            tool: "Bash",
            arguments: new JObject
            {
                ["command"] = "dotnet test --no-build",
                ["description"] = "Run regression suite"
            },
            occurrenceId: "occ-browser-1");

        await Page.SetViewportSizeAsync(1280, 800);

        await Page.GotoAsync("/Account/Login?returnUrl=%2F");
        var loginForm = Page.Locator("form").Filter(new() { Has = Page.Locator("#EmailOrUserName") });
        await loginForm.Locator("#EmailOrUserName").FillAsync("admin@default.com");
        await loginForm.Locator("#Password").FillAsync("Admin@123456!");
        await loginForm.Locator("button[type=submit]").ClickAsync();
        await Expect(Page).ToHaveURLAsync(new Regex(@"\/(?:#session=.*)?$"));

        // 1. Permission card renders above #composer-form with tool badge, command preview, and 3 actions
        var dock = Page.Locator("#pending-requests-dock");
        await Expect(dock).ToBeVisibleAsync();

        var permCard = dock.Locator(".lh-req-card[data-request-id='req-browser-perm-1']");
        await Expect(permCard).ToBeVisibleAsync();
        await Expect(permCard.Locator(".lh-req-badge")).ToContainTextAsync("Permission required");
        await Expect(permCard.Locator(".lh-req-tool")).ToHaveTextAsync("Bash");
        await Expect(permCard.Locator(".lh-req-summary")).ToHaveTextAsync("dotnet test --no-build");
        await Expect(permCard.Locator(".lh-req-detail")).ToHaveTextAsync("Run regression suite");

        await permCard.Locator(".lh-req-btn-allow-session").ClickAsync();
        await Expect(dock).ToBeHiddenAsync();

        var allowRpc = _fakeRelay.RpcCalls.Last(c =>
            c.Method.EndsWith(":session.permission.respondToOccurrence.v1", StringComparison.Ordinal));
        Assert.AreEqual("approved_for_session", allowRpc.DecryptedParams?["decision"]?.Value<string>());

        // 2. Interactive multi-question card: empty hint, draft preservation across sync, and custom + multi-select submission
        _fakeRelay.UpsertPendingQuestionRequest(
            sessionId: "sess-active",
            requestId: "req-browser-q-1",
            occurrenceId: "occ-q-browser-1",
            questions: new JArray
            {
                new JObject
                {
                    ["id"] = "q-cluster",
                    ["header"] = "Cluster",
                    ["question"] = "Where should we deploy this build?",
                    ["multiSelect"] = false,
                    ["options"] = new JArray
                    {
                        new JObject { ["label"] = "Staging", ["value"] = "staging", ["description"] = "Internal QA" },
                        new JObject { ["label"] = "Production", ["value"] = "prod" },
                        new JObject { ["isOther"] = true, ["label"] = "Enter custom cluster..." }
                    }
                },
                new JObject
                {
                    ["id"] = "q-suites",
                    ["question"] = "Which test suites should run?",
                    ["multiSelect"] = true,
                    ["options"] = new JArray
                    {
                        new JObject { ["label"] = "Integration", ["value"] = "Integration" },
                        new JObject { ["label"] = "Playwright, Mobile", ["value"] = "Playwright, Mobile" }
                    }
                }
            });

        // Trigger active window refresh via session action menu
        await Page.Locator("#btn-chat-actions").ClickAsync();
        await Page.Locator("#chat-menu-refresh").ClickAsync();

        var qCard = dock.Locator(".lh-req-card[data-request-id='req-browser-q-1']");
        await Expect(qCard).ToBeVisibleAsync();
        await Expect(qCard.Locator(".lh-req-badge")).ToContainTextAsync("Question from agent");

        // Submitting without answers shows client-side guidance without firing a 400 fetch
        await qCard.Locator(".lh-req-btn-submit").ClickAsync();
        await Expect(Page.Locator("#error-toast")).ToContainTextAsync("Select or enter an answer first.");

        var clusterBlock = qCard.Locator(".lh-q-block[data-question-key='q-cluster']");
        var suitesBlock = qCard.Locator(".lh-q-block[data-question-key='q-suites']");

        // Pick predefined option first, then type freeform answer -> predefined option cleanly unselects in single-select mode
        var stagingBtn = clusterBlock.Locator(".lh-q-option[data-option-value='staging']");
        await stagingBtn.ClickAsync();
        await Expect(stagingBtn).ToHaveAttributeAsync("aria-pressed", "true");

        var freeformInput = clusterBlock.Locator(".lh-q-freeform-input");
        await freeformInput.FillAsync("hk-edge-canary");
        await Expect(stagingBtn).ToHaveAttributeAsync("aria-pressed", "false");

        // Multi-select both options
        await suitesBlock.Locator(".lh-q-option[data-option-value='Integration']").ClickAsync();
        await suitesBlock.Locator(".lh-q-option[data-option-value='Playwright, Mobile']").ClickAsync();

        // Trigger another window refresh (simulating 2.5s pollDelta/sync) and verify in-progress drafts are untouched!
        await Page.Locator("#btn-chat-actions").ClickAsync();
        await Page.Locator("#chat-menu-refresh").ClickAsync();
        await Expect(freeformInput).ToHaveValueAsync("hk-edge-canary");
        await Expect(suitesBlock.Locator(".lh-q-option[data-option-value='Integration']"))
            .ToHaveAttributeAsync("aria-pressed", "true");
        await Expect(suitesBlock.Locator(".lh-q-option[data-option-value='Playwright, Mobile']"))
            .ToHaveAttributeAsync("aria-pressed", "true");

        await qCard.Locator(".lh-req-btn-submit").ClickAsync();
        await Expect(dock).ToBeHiddenAsync();

        var qRpc = _fakeRelay.RpcCalls.Last(c =>
            c.Method.EndsWith(":session.structuredQuestion.respond.v1", StringComparison.Ordinal));
        var answersObj = qRpc.DecryptedParams?["structuredAnswersV1"] as JObject;
        Assert.IsNotNull(answersObj);
        CollectionAssert.AreEqual(
            new[] { "hk-edge-canary" },
            answersObj["q-cluster"]!.Values<string>().ToArray());
        CollectionAssert.AreEqual(
            new[] { "Integration", "Playwright, Mobile" },
            answersObj["q-suites"]!.Values<string>().ToArray());

        // 3. Ultra-narrow 320x568 mobile + zh-CN localization via /Culture/Set + zero horizontal overflow
        var longTokenPath = "/home/anduin/Source/Worktrees/" + new string('x', 140) + "/deploy.sh --force";
        _fakeRelay.UpsertPendingPermissionRequest(
            sessionId: "sess-active",
            requestId: "req-mobile-zh-perm",
            tool: "Bash",
            arguments: new JObject { ["command"] = longTokenPath });

        _fakeRelay.UpsertPendingQuestionRequest(
            sessionId: "sess-active",
            requestId: "req-mobile-zh-q",
            questions: new JArray
            {
                new JObject
                {
                    ["id"] = "q-zh",
                    ["question"] = "是否继续执行清理任务_" + new string('长', 40) + "?",
                    ["options"] = new JArray { "继续执行", "稍后处理" }
                }
            });

        await Page.SetViewportSizeAsync(320, 568);
        var setCultureForm = Page.APIRequest.CreateFormData();
        setCultureForm.Set("culture", "zh-CN");
        setCultureForm.Set("returnUrl", "/");
        var cultureResp = await Page.APIRequest.PostAsync("/Culture/Set", new Microsoft.Playwright.APIRequestContextOptions
        {
            Form = setCultureForm,
            MaxRedirects = 0
        });
        Assert.AreEqual(302, cultureResp.Status);
        await Page.GotoAsync("/");
        await Page.Locator(".session-item[data-session-id='sess-active']").ClickAsync();

        var zhPermCard = dock.Locator(".lh-req-card[data-request-id='req-mobile-zh-perm']");
        var zhQCard = dock.Locator(".lh-req-card[data-request-id='req-mobile-zh-q']");
        await Expect(zhPermCard).ToBeVisibleAsync();
        await Expect(zhQCard).ToBeVisibleAsync();

        await Expect(zhPermCard.Locator(".lh-req-badge")).ToContainTextAsync("需要权限审批");
        await Expect(zhPermCard.Locator(".lh-req-btn-approve")).ToHaveTextAsync("允许");
        await Expect(zhPermCard.Locator(".lh-req-btn-allow-session")).ToHaveTextAsync("本会话始终允许");
        await Expect(zhPermCard.Locator(".lh-req-btn-deny")).ToHaveTextAsync("拒绝");

        await Expect(zhQCard.Locator(".lh-req-badge")).ToContainTextAsync("代理提问");
        await Expect(zhQCard.Locator(".lh-req-btn-submit")).ToHaveTextAsync("提交回答");
        await Expect(zhQCard.Locator(".lh-req-btn-dismiss")).ToHaveTextAsync("跳过");

        var docScrollWidth = await Page.EvaluateAsync<int>("() => document.documentElement.scrollWidth");
        Assert.IsLessThanOrEqualTo(320, docScrollWidth, $"Expected zero horizontal overflow at 320px width, got {docScrollWidth}px.");

        // Deny permission card & dismiss question card on mobile
        await zhPermCard.Locator(".lh-req-btn-deny").ClickAsync();
        await Expect(zhPermCard).ToHaveCountAsync(0);

        await zhQCard.Locator(".lh-req-btn-dismiss").ClickAsync();
        await Expect(dock).ToBeHiddenAsync();
    }
}
