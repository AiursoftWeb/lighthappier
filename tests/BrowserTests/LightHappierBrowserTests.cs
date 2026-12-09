using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using static Microsoft.Playwright.Assertions;

using Aiursoft.LightHappier.Tests.FakeRelay;

namespace Aiursoft.LightHappier.Tests.BrowserTests;

[TestClass]
public class LightHappierBrowserTests : BrowserTestBase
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
    public async Task HandcraftedConsoleListsMessagesSendsOptionsAndSpawnsWithoutUiStack()
    {
        await Page.SetViewportSizeAsync(1280, 800);

        // Sign in via standard Login page
        await Page.GotoAsync("/Account/Login?returnUrl=%2F");
        var form = Page.Locator("form").Filter(new() { Has = Page.Locator("#EmailOrUserName") });
        await form.Locator("#EmailOrUserName").FillAsync("admin@default.com");
        await form.Locator("#Password").FillAsync("Admin@123456!");

        var homeAssetPaths = new List<string>();
        Page.Request += (_, req) =>
        {
            if (Uri.TryCreate(req.Url, UriKind.Absolute, out var uri))
            {
                homeAssetPaths.Add(uri.AbsolutePath);
            }
        };

        await form.Locator("button[type=submit]").ClickAsync();
        await Expect(Page).ToHaveURLAsync(new Regex(@"\/(?:#session=.*)?$"));

        // Verify zero heavy UiStack AdminKit assets were requested by the handcrafted console
        Assert.IsFalse(
            homeAssetPaths.Any(p => p.StartsWith("/node_modules/@aiursoft/uistack/", StringComparison.OrdinalIgnoreCase)),
            "Home console must not load any UiStack framework assets.");

        // 1. Session list & auto-selected active session with minimal single-line chrome
        await Expect(Page.Locator("#session-list .session-item").First).ToContainTextAsync("Build Aiursoft.LightHappier");
        await Expect(Page.Locator("#chat-title")).ToHaveTextAsync("Build Aiursoft.LightHappier");

        // Low-frequency metadata & tab traffic counter are tucked inside the ⓘ popover by default
        var infoPopover = Page.Locator("#session-info-popover");
        await Expect(infoPopover).Not.ToBeVisibleAsync();
        await Expect(Page.Locator("#net-badge")).Not.ToBeVisibleAsync();

        await Page.Locator("#btn-session-info").ClickAsync();
        await Expect(infoPopover).ToBeVisibleAsync();
        await Expect(Page.Locator("#info-backend")).ToHaveTextAsync("agy");
        await Expect(Page.Locator("#info-host")).ToHaveTextAsync("proart-worker");
        await Expect(Page.Locator("#info-path")).ToHaveTextAsync("/home/anduin/Source/Repos/Aiursoft/aspnetcore-web/LightHappier");
        await Expect(Page.Locator("#info-session-id")).ToHaveTextAsync("sess-active");
        await Expect(Page.Locator("#net-badge")).ToContainTextAsync("KB");
        await Page.Locator("#btn-session-info").ClickAsync();
        await Expect(infoPopover).Not.ToBeVisibleAsync();

        // Topbar low-frequency utilities live under the global ··· menu
        await Page.Locator("#btn-topbar-menu").ClickAsync();
        await Expect(Page.Locator("#topbar-menu")).ToBeVisibleAsync();
        var initialTheme = await Page.Locator("html").GetAttributeAsync("data-theme");
        await Page.Locator("#btn-theme-toggle").ClickAsync();
        await Expect(Page.Locator("#topbar-menu")).Not.ToBeVisibleAsync();
        await Expect(Page.Locator("html")).ToHaveAttributeAsync("data-theme", initialTheme == "dark" ? "light" : "dark");

        // 2. Runtime model picker displays discovered active model ("Neon") and switches neon -> carbon live over E2EE Socket.IO
        var modelPickerBtn = Page.Locator("#btn-model-picker");
        await Expect(modelPickerBtn).ToHaveAttributeAsync("data-model-id", "neon");
        await Expect(Page.Locator("#chat-model-label")).ToHaveTextAsync("Neon");

        await modelPickerBtn.ClickAsync();
        var modelMenu = Page.Locator("#model-picker-menu");
        await Expect(modelMenu).ToBeVisibleAsync();
        await Expect(modelMenu.Locator("[data-model-option='neon']")).ToHaveAttributeAsync("aria-checked", "true");
        await modelMenu.Locator("[data-model-option='carbon']").ClickAsync();

        await Expect(modelPickerBtn).ToHaveAttributeAsync("data-model-id", "carbon");
        await Expect(Page.Locator("#chat-model-label")).ToHaveTextAsync("Carbon");
        Assert.AreEqual(
            "carbon",
            _fakeRelay!.GetSession("sess-active").PlainMetadata["modelOverrideV1"]?["modelId"]?.Value<string>());

        // Custom model dialog allows entering an arbitrary model ID as well
        await modelPickerBtn.ClickAsync();
        await modelMenu.Locator("[data-model-custom='true']").ClickAsync();
        await Expect(Page.Locator("#model-dialog")).ToBeVisibleAsync();
        await Page.Locator("#custom-model-input").FillAsync("neon");
        await Page.Locator("#btn-submit-model").ClickAsync();
        await Expect(modelPickerBtn).ToHaveAttributeAsync("data-model-id", "neon");
        await Expect(Page.Locator("#chat-model-label")).ToHaveTextAsync("Neon");

        // 3. Last N messages, collapsed tool summary, rich @aiursoft/uistack-markdown-ui GFM rendering, and <options> chips
        await Expect(Page.Locator(".tool-pill-line")).ToContainTextAsync("run_command \u00d72");
        var mdBody = Page.Locator(".msg-row-agent .msg-body.markdown-content").First;
        await Expect(mdBody.Locator("h3")).ToHaveTextAsync("Root Cause Analysis");
        await Expect(mdBody.Locator(".lh-table-wrap table.lh-md-table")).ToContainTextAsync("~2 KB");
        await Expect(mdBody.Locator(".lh-code-block .lh-code-lang")).ToHaveTextAsync("csharp");
        await Expect(mdBody.Locator(".lh-code-block .lh-code-copy")).ToHaveTextAsync("Copy");
        await Expect(mdBody.Locator("code.hljs.language-csharp .hljs-keyword").First).ToHaveTextAsync("public");
        await Expect(mdBody.Locator(".lh-file-ref")).ToHaveTextAsync("HappierService.cs");
        await Expect(mdBody.Locator(".lh-file-ref")).ToHaveAttributeAsync(
            "data-file-path",
            new Regex(@"HappierService\.cs:L120$"));

        var runTestsChip = Page.Locator(".option-chip", new() { HasTextString = "Run tests" });
        await Expect(runTestsChip).ToBeVisibleAsync();

        var screenshotTarget = Environment.GetEnvironmentVariable("LIGHTHAPPIER_SAVE_SCREENSHOT_PATH");
        if (!string.IsNullOrWhiteSpace(screenshotTarget))
        {
            await Page.ScreenshotAsync(new() { Path = screenshotTarget });
        }

        // 4. Tapping an <options> chip sends a message immediately
        await runTestsChip.ClickAsync();
        await Expect(Page.Locator(".msg-row-user .msg-bubble").Last).ToHaveTextAsync("Run tests");

        // 5. Spawning a new session via the dialog modal (with optional modelId)
        await Page.Locator("#btn-new-session").ClickAsync();
        await Expect(Page.Locator("#spawn-dialog")).ToBeVisibleAsync();
        await Expect(Page.Locator("#spawn-machine option").First).ToContainTextAsync("proart-worker");

        await Page.Locator("#spawn-directory").FillAsync("/home/anduin/new-work");
        await Page.Locator("#spawn-model").FillAsync("carbon");
        await Page.Locator("#spawn-initial-msg").FillAsync("Hello from Playwright!");
        await Page.Locator("#btn-submit-spawn").ClickAsync();

        await Expect(Page.Locator("#chat-title")).ToContainTextAsync("Spawned in new-work");
        await Expect(Page.Locator("#btn-model-picker")).ToHaveAttributeAsync("data-model-id", "carbon");
        await Expect(Page.Locator("#chat-model-label")).ToHaveTextAsync("Carbon");
        await Expect(Page.Locator(".msg-row-user .msg-bubble").First).ToHaveTextAsync("Hello from Playwright!");
    }

    [TestMethod]
    public async Task SidebarParityDotsReadStatePinRenameAndSearchInBrowser()
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        // Place green-dot sess-active ABOVE blue-dot sess-working and quiet sess-active-older by CreatedAt
        _fakeRelay!.GetSession("sess-active").CreatedAt = now - 100_000;
        _fakeRelay.UpsertCustomSession(
            id: "sess-working",
            title: "Background Migration Worker",
            path: "/home/anduin/worker",
            backend: "claude",
            active: true,
            thinking: true,
            latestTurnStatus: "running",
            seq: 4,
            lastViewedSessionSeq: 4,
            createdAt: now - 300_000);
        _fakeRelay.UpsertCustomSession(
            id: "sess-active-older",
            title: "Older Quiet Active Session",
            path: "/home/anduin/older",
            backend: "agy",
            active: true,
            thinking: false,
            latestTurnStatus: "completed",
            seq: 2,
            lastViewedSessionSeq: 2,
            createdAt: now - 500_000);

        await Page.SetViewportSizeAsync(1280, 800);
        await Page.GotoAsync("/Account/Login?returnUrl=%2F");
        var form = Page.Locator("form").Filter(new() { Has = Page.Locator("#EmailOrUserName") });
        await form.Locator("#EmailOrUserName").FillAsync("admin@default.com");
        await form.Locator("#Password").FillAsync("Admin@123456!");
        await form.Locator("button[type=submit]").ClickAsync();
        await Expect(Page).ToHaveURLAsync(new Regex(@"\/(?:#session=.*)?$"));

        // 1. Section headers (ACTIVE & INACTIVE initially; PINNED hidden when empty)
        await Expect(Page.Locator("[data-section-header='pinned']")).ToHaveCountAsync(0);
        await Expect(Page.Locator("[data-section-header='active']")).ToHaveTextAsync("Active");
        await Expect(Page.Locator("[data-section-header='inactive']")).ToHaveTextAsync("Inactive");

        // Sidebar rows only expose a single ··· trigger instead of duplicate pin/more buttons
        await Expect(Page.Locator(".session-action-pin")).ToHaveCountAsync(0);

        // 2. Dot colors & stable CreatedAt-based ordering (matching upstream Happier default attentionPromotion=off):
        //    - sess-active is index 0 with green dot (data-dot="ready", preserved during passive preview)
        //    - sess-working is index 1 with blue spinner (data-dot="working")
        //    - sess-active-older is index 2 with quiet state
        //    - sess-idle is index 3 (INACTIVE) with ZERO dots and shows relative time instead
        var sessionRows = Page.Locator("#session-list .session-item");
        await Expect(sessionRows.Nth(0)).ToHaveAttributeAsync("data-session-id", "sess-active");
        await Expect(sessionRows.Nth(1)).ToHaveAttributeAsync("data-session-id", "sess-working");
        await Expect(sessionRows.Nth(2)).ToHaveAttributeAsync("data-session-id", "sess-active-older");
        await Expect(sessionRows.Nth(3)).ToHaveAttributeAsync("data-session-id", "sess-idle");
        await Expect(Page.Locator("[data-session-id='sess-working'] [data-dot='working']")).ToBeVisibleAsync();

        var activeRow = Page.Locator("[data-session-id='sess-active']");
        await Expect(activeRow.Locator("[data-dot='ready']")).ToBeVisibleAsync();

        var idleRow = Page.Locator("[data-session-id='sess-idle']");
        await Expect(idleRow).ToHaveAttributeAsync("data-attention", "quiet");
        await Expect(idleRow.Locator("[data-dot]")).ToHaveCountAsync(0);
        await Expect(idleRow.Locator(".session-time")).ToBeVisibleAsync();

        // 3. Clicking green-dot sess-active clears its green dot immediately WITHOUT jumping to the bottom of ACTIVE!
        await activeRow.Locator(".session-main").ClickAsync();
        await Expect(Page.Locator("#chat-title")).ToHaveTextAsync("Build Aiursoft.LightHappier");
        await Expect(activeRow).ToHaveAttributeAsync("data-attention", "quiet");
        await Expect(activeRow.Locator("[data-dot]")).ToHaveCountAsync(0);
        await Expect(sessionRows.Nth(0)).ToHaveAttributeAsync("data-session-id", "sess-active");
        await Expect(sessionRows.Nth(1)).ToHaveAttributeAsync("data-session-id", "sess-working");
        await Expect(sessionRows.Nth(2)).ToHaveAttributeAsync("data-session-id", "sess-active-older");

        // 4. Row action menu ("···") -> Mark as unread restores the green dot without reordering
        await activeRow.HoverAsync();
        await activeRow.Locator(".session-action-more").ClickAsync();
        await Expect(Page.Locator("#row-action-menu")).ToBeVisibleAsync();
        await Page.Locator("#menu-btn-read").ClickAsync();
        await Expect(activeRow.Locator("[data-dot='ready']")).ToBeVisibleAsync();
        await Expect(sessionRows.Nth(0)).ToHaveAttributeAsync("data-session-id", "sess-active");

        // Clicking sess-active again marks it read, removes the green dot, and keeps exact row order
        await activeRow.Locator(".session-main").ClickAsync();
        await Expect(activeRow.Locator("[data-dot]")).ToHaveCountAsync(0);
        await Expect(sessionRows.Nth(0)).ToHaveAttributeAsync("data-session-id", "sess-active");
        await Expect(sessionRows.Nth(1)).ToHaveAttributeAsync("data-session-id", "sess-working");

        // 5. Pinning sess-idle via sidebar "···" menu hoists it into a new PINNED section at the very top
        await idleRow.HoverAsync();
        await idleRow.Locator(".session-action-more").ClickAsync();
        await Expect(Page.Locator("#row-action-menu")).ToBeVisibleAsync();
        await Page.Locator("#menu-btn-pin").ClickAsync();
        await Expect(Page.Locator("[data-section-header='pinned']")).ToHaveTextAsync("Pinned");
        await Expect(Page.Locator("#session-list .session-item").First).ToHaveAttributeAsync("data-session-id", "sess-idle");
        await Expect(idleRow).ToHaveAttributeAsync("data-section", "pinned");
        await Expect(idleRow).ToHaveAttributeAsync("data-pinned", "true");

        // 6. Renaming & changing recent messages window via chat header "···" menu syncs upstream cleanly
        await Page.Locator("#btn-chat-actions").ClickAsync();
        var chatActionMenu = Page.Locator("#chat-action-menu");
        await Expect(chatActionMenu).ToBeVisibleAsync();
        await chatActionMenu.Locator("[data-msg-limit='25']").ClickAsync();
        await Expect(chatActionMenu).Not.ToBeVisibleAsync();

        await Page.Locator("#btn-chat-actions").ClickAsync();
        await Expect(chatActionMenu.Locator("[data-msg-limit='25']")).ToHaveClassAsync(new Regex(@"\bis-active\b"));
        await Page.Locator("#chat-menu-rename").ClickAsync();
        await Expect(Page.Locator("#rename-dialog")).ToBeVisibleAsync();
        await Page.Locator("#rename-title-input").FillAsync("Happier Parity Verified");
        await Page.Locator("#btn-submit-rename").ClickAsync();

        await Expect(Page.Locator("#chat-title")).ToHaveTextAsync("Happier Parity Verified");
        await Expect(activeRow.Locator(".session-title")).ToHaveTextAsync("Happier Parity Verified");
        Assert.AreEqual(
            "Happier Parity Verified",
            _fakeRelay.GetSession("sess-active").PlainMetadata["summary"]?["text"]?.Value<string>());

        // 7. Instant search & clear button
        await Page.Locator("#session-search").FillAsync("Caddy");
        await Expect(Page.Locator("#btn-clear-search")).ToBeVisibleAsync();
        await Expect(Page.Locator("#session-list .session-item")).ToHaveCountAsync(1);
        await Expect(Page.Locator("#session-list .session-item").First).ToContainTextAsync("Proart Caddy Log Audit");

        await Page.Locator("#btn-clear-search").ClickAsync();
        await Expect(Page.Locator("#session-list .session-item")).ToHaveCountAsync(4);
    }

    [TestMethod]
    public async Task StopInFlightTurnAndArchiveUnarchiveSessionsInBrowser()
    {
        _fakeRelay!.UpsertCustomSession(
            id: "sess-runaway",
            title: "Runaway Agent Loop",
            path: "/home/anduin/runaway",
            backend: "agy",
            active: true,
            thinking: true,
            latestTurnStatus: "running",
            seq: 4,
            lastViewedSessionSeq: 4);

        await Page.SetViewportSizeAsync(1280, 800);
        await Page.GotoAsync("/Account/Login?returnUrl=%2F");
        var form = Page.Locator("form").Filter(new() { Has = Page.Locator("#EmailOrUserName") });
        await form.Locator("#EmailOrUserName").FillAsync("admin@default.com");
        await form.Locator("#Password").FillAsync("Admin@123456!");
        await form.Locator("button[type=submit]").ClickAsync();
        await Expect(Page).ToHaveURLAsync(new Regex(@"\/(?:#session=.*)?$"));

        // 1. Working session is auto-selected at the top; Stop button + thinking indicator are prominently visible
        var runawayRow = Page.Locator("[data-session-id='sess-runaway']");
        await Expect(Page.Locator("#chat-title")).ToHaveTextAsync("Runaway Agent Loop");
        await Expect(runawayRow.Locator("[data-dot='working']")).ToBeVisibleAsync();
        await Expect(Page.Locator("#thinking-bar")).ToBeVisibleAsync();
        await Expect(Page.Locator("#btn-abort-session")).ToBeVisibleAsync();
        await Expect(Page.Locator("#abort-btn-label")).ToHaveTextAsync("Stop");

        // 2. Clicking Stop aborts the in-flight turn over E2EE Socket.IO without killing the active session
        await Page.Locator("#btn-abort-session").ClickAsync();
        await Expect(Page.Locator("#btn-abort-session")).Not.ToBeVisibleAsync();
        await Expect(Page.Locator("#thinking-bar")).Not.ToBeVisibleAsync();
        await Expect(runawayRow.Locator("[data-dot='working']")).ToHaveCountAsync(0);
        Assert.IsTrue(_fakeRelay.GetSession("sess-runaway").Active);
        Assert.IsFalse(_fakeRelay.GetSession("sess-runaway").Thinking);

        // 3. Archive an active session directly from the chat header "···" menu (auto-stops active runner + hides from sidebar)
        await Page.Locator("#btn-chat-actions").ClickAsync();
        await Expect(Page.Locator("#chat-action-menu")).ToBeVisibleAsync();
        await Expect(Page.Locator("#chat-menu-label-archive")).ToHaveTextAsync("Archive session");
        await Page.Locator("#chat-menu-archive").ClickAsync();

        await Expect(runawayRow).ToHaveCountAsync(0);
        await Expect(Page.Locator("#chat-title")).ToHaveTextAsync("Build Aiursoft.LightHappier");
        Assert.IsFalse(_fakeRelay.GetSession("sess-runaway").Active);
        Assert.IsGreaterThan(0L, _fakeRelay.GetSession("sess-runaway").ArchivedAt ?? 0L);

        // 4. Archive an inactive session via its sidebar row "···" menu
        var idleRow = Page.Locator("[data-session-id='sess-idle']");
        await idleRow.HoverAsync();
        await idleRow.Locator(".session-action-more").ClickAsync();
        await Expect(Page.Locator("#row-action-menu")).ToBeVisibleAsync();
        await Expect(Page.Locator("#menu-label-archive")).ToHaveTextAsync("Archive session");
        await Page.Locator("#menu-btn-archive").ClickAsync();
        await Expect(idleRow).ToHaveCountAsync(0);

        // 5. Toggle "Show archived sessions" in the sidebar toolbar to reveal the ARCHIVED section
        var archiveToggleBtn = Page.Locator("#btn-toggle-archived");
        await Expect(archiveToggleBtn).ToHaveAttributeAsync("aria-pressed", "false");
        await archiveToggleBtn.ClickAsync();
        await Expect(archiveToggleBtn).ToHaveAttributeAsync("aria-pressed", "true");
        await Expect(Page.Locator("[data-section-header='archived']")).ToHaveTextAsync("Archived");
        await Expect(Page.Locator("[data-session-id='sess-runaway']")).ToHaveAttributeAsync("data-archived", "true");
        await Expect(Page.Locator("[data-session-id='sess-idle']")).ToHaveAttributeAsync("data-archived", "true");
        await Expect(Page.Locator("[data-session-id='sess-archived']")).ToHaveAttributeAsync("data-archived", "true");

        // 6. Unarchive sess-idle via sidebar row "···" menu -> moves back to INACTIVE and stays visible after hiding archived
        var archivedIdleRow = Page.Locator("[data-session-id='sess-idle']");
        await archivedIdleRow.HoverAsync();
        await archivedIdleRow.Locator(".session-action-more").ClickAsync();
        await Expect(Page.Locator("#menu-label-archive")).ToHaveTextAsync("Unarchive session");
        await Page.Locator("#menu-btn-archive").ClickAsync();

        await Expect(archivedIdleRow).ToHaveAttributeAsync("data-archived", "false");
        await Expect(archivedIdleRow).ToHaveAttributeAsync("data-section", "inactive");

        await archiveToggleBtn.ClickAsync();
        await Expect(archiveToggleBtn).ToHaveAttributeAsync("aria-pressed", "false");
        await Expect(Page.Locator("[data-section-header='archived']")).ToHaveCountAsync(0);
        await Expect(Page.Locator("[data-session-id='sess-idle']")).ToBeVisibleAsync();
    }

    [TestMethod]
    public async Task AccountUpdatedOrderingModeAndPulseWorkingIndicatorMatchUpstreamUi()
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        const long bucketMs = 5 * 60_000L;
        var bucketRecent = (now / bucketMs) * bucketMs + 10_000;
        var bucketMid = bucketRecent - (4 * bucketMs);
        var bucketOld = bucketRecent - (12 * bucketMs);

        _fakeRelay!.SetAccountSettings(new JObject
        {
            ["sessionListOrderingModeV1"] = "updated",
            ["sessionListNarrowWorkingIndicatorStyle"] = "pulse"
        });

        // Pin 3 sessions where oldest pinnedAt has oldest activity, while newest pinnedAt has newest activity + green ready dot
        _fakeRelay.UpsertCustomSession(
            id: "pin-oldest-act",
            title: "Pinned Oldest Activity",
            path: "/home/anduin/old",
            backend: "agy",
            active: true,
            thinking: false,
            seq: 3,
            lastViewedSessionSeq: 3,
            meaningfulActivityAt: bucketOld,
            createdAt: now - 900_000);
        _fakeRelay.UpsertCustomSession(
            id: "pin-working-pulse",
            title: "Pinned Working Pulse",
            path: "/home/anduin/work",
            backend: "agy",
            active: true,
            thinking: true,
            latestTurnStatus: "running",
            seq: 4,
            lastViewedSessionSeq: 4,
            meaningfulActivityAt: bucketMid,
            createdAt: now - 600_000);
        _fakeRelay.UpsertCustomSession(
            id: "pin-recent-ready",
            title: "Pinned Recent Ready",
            path: "/home/anduin/recent",
            backend: "agy",
            active: true,
            thinking: false,
            latestTurnStatus: "completed",
            seq: 6,
            lastViewedSessionSeq: 2,
            meaningfulActivityAt: bucketRecent,
            createdAt: now - 300_000);

        _fakeRelay.SetPinned("pin-oldest-act", true, pinnedAt: 1000);
        _fakeRelay.SetPinned("pin-working-pulse", true, pinnedAt: 2000);
        _fakeRelay.SetPinned("pin-recent-ready", true, pinnedAt: 3000);

        await Page.SetViewportSizeAsync(1280, 800);
        await Page.GotoAsync("/Account/Login?returnUrl=%2F");
        var form = Page.Locator("form").Filter(new() { Has = Page.Locator("#EmailOrUserName") });
        await form.Locator("#EmailOrUserName").FillAsync("admin@default.com");
        await form.Locator("#Password").FillAsync("Admin@123456!");
        await form.Locator("button[type=submit]").ClickAsync();
        await Expect(Page).ToHaveURLAsync(new Regex(@"\/(?:#session=.*)?$"));

        var pinnedRows = Page.Locator("#session-list .session-item[data-section='pinned']");
        await Expect(pinnedRows).ToHaveCountAsync(3);
        await Expect(pinnedRows.Nth(0)).ToHaveAttributeAsync("data-session-id", "pin-recent-ready");
        await Expect(pinnedRows.Nth(1)).ToHaveAttributeAsync("data-session-id", "pin-working-pulse");
        await Expect(pinnedRows.Nth(2)).ToHaveAttributeAsync("data-session-id", "pin-oldest-act");

        // Working row honors sessionListNarrowWorkingIndicatorStyle = "pulse"
        var workingDot = Page.Locator("[data-session-id='pin-working-pulse'] [data-dot='working']");
        await Expect(workingDot).ToBeVisibleAsync();
        await Expect(workingDot).ToHaveAttributeAsync("data-working-style", "pulse");
        await Expect(workingDot).ToHaveClassAsync(new Regex(@"\bis-pulse\b"));

        // Clicking green ready pinned row clears its green dot while keeping exact pinned row order
        var readyRow = Page.Locator("[data-session-id='pin-recent-ready']");
        await Expect(readyRow.Locator("[data-dot='ready']")).ToBeVisibleAsync();
        await readyRow.Locator(".session-main").ClickAsync();
        await Expect(readyRow.Locator("[data-dot]")).ToHaveCountAsync(0);
        await Expect(pinnedRows.Nth(0)).ToHaveAttributeAsync("data-session-id", "pin-recent-ready");
        await Expect(pinnedRows.Nth(1)).ToHaveAttributeAsync("data-session-id", "pin-working-pulse");
        await Expect(pinnedRows.Nth(2)).ToHaveAttributeAsync("data-session-id", "pin-oldest-act");
    }
    [TestMethod]
    public async Task ComposerEnterInsertsNewlineAndCtrlEnterSendsMessage()
    {
        await Page.SetViewportSizeAsync(1280, 800);
        await Page.GotoAsync("/Account/Login?returnUrl=%2F");
        var form = Page.Locator("form").Filter(new() { Has = Page.Locator("#EmailOrUserName") });
        await form.Locator("#EmailOrUserName").FillAsync("admin@default.com");
        await form.Locator("#Password").FillAsync("Admin@123456!");
        await form.Locator("button[type=submit]").ClickAsync();
        await Expect(Page).ToHaveURLAsync(new Regex(@"\/(?:#session=.*)?$"));

        var composer = Page.Locator("#composer-input");
        await Expect(composer).ToBeVisibleAsync();

        var initialCount = _fakeRelay!.ReceivedPendingRecords.Count;
        await composer.ClickAsync();
        await composer.PressSequentiallyAsync("Line one");
        await composer.PressAsync("Enter");
        await composer.PressSequentiallyAsync("Line two");

        await Expect(composer).ToHaveValueAsync("Line one\nLine two");
        Assert.AreEqual(initialCount, _fakeRelay.ReceivedPendingRecords.Count, "Pressing Enter must insert a newline instead of sending.");

        await composer.PressAsync("Control+Enter");
        await Expect(composer).ToHaveValueAsync("");
        await Expect(Page.Locator("#message-list")).ToContainTextAsync("Line one");
        await Expect(Page.Locator("#message-list")).ToContainTextAsync("Line two");
        Assert.AreEqual(initialCount + 1, _fakeRelay.ReceivedPendingRecords.Count);
    }

    [TestMethod]
    public async Task TopbarFontSizeSettingScalesUiPersistsAcrossReloadAndFitsMobile()
    {
        await Page.SetViewportSizeAsync(1280, 800);
        await Page.GotoAsync("/Account/Login?returnUrl=%2F");
        var form = Page.Locator("form").Filter(new() { Has = Page.Locator("#EmailOrUserName") });
        await form.Locator("#EmailOrUserName").FillAsync("admin@default.com");
        await form.Locator("#Password").FillAsync("Admin@123456!");
        await form.Locator("button[type=submit]").ClickAsync();
        await Expect(Page).ToHaveURLAsync(new Regex(@"\/(?:#session=.*)?$"));

        await Expect(Page.Locator("#session-list .session-item").First).ToBeVisibleAsync();
        await Expect(Page.Locator(".msg-bubble").First).ToBeVisibleAsync();

        // 1. Default ("sm" / Small) preserves the exact 13.5px message bubble and 13px session title baseline
        await Expect(Page.Locator("html")).ToHaveAttributeAsync("data-font-size", "sm");
        var smallBubblePx = await Page.EvaluateAsync<double>("parseFloat(getComputedStyle(document.querySelector(\".msg-bubble\")).fontSize)");
        var smallTitlePx = await Page.EvaluateAsync<double>("parseFloat(getComputedStyle(document.querySelector(\".session-title\")).fontSize)");
        Assert.IsLessThan(0.1, Math.Abs(smallBubblePx - 13.5), $"Expected default message font-size ~13.5px, got {smallBubblePx}");
        Assert.IsLessThan(0.1, Math.Abs(smallTitlePx - 13.0), $"Expected default session-title font-size ~13.0px, got {smallTitlePx}");

        // 2. Open topbar menu and inspect all 5 font-size pills
        await Page.Locator("#btn-topbar-menu").ClickAsync();
        var topbarMenu = Page.Locator("#topbar-menu");
        await Expect(topbarMenu).ToBeVisibleAsync();
        var pills = topbarMenu.Locator(".lh-font-pill[data-font-size]");
        await Expect(pills).ToHaveCountAsync(5);
        await Expect(topbarMenu.Locator("[data-font-size=\"sm\"]")).ToHaveAttributeAsync("aria-pressed", "true");

        // 3. Switching sizes keeps the menu open for live preview and scales computed typography monotonically
        var bubbleSizes = new List<double>();
        var titleSizes = new List<double>();
        foreach (var size in new[] { "xs", "sm", "md", "lg", "xl" })
        {
            var pill = topbarMenu.Locator($"[data-font-size=\"{size}\"]");
            await Page.RunAndWaitForResponseAsync(
                () => pill.ClickAsync(),
                r => r.Url.Contains("/api/switch-font-size") && r.Status == 200);
            await Expect(topbarMenu).ToBeVisibleAsync();
            await Expect(Page.Locator("html")).ToHaveAttributeAsync("data-font-size", size);
            await Expect(pill).ToHaveAttributeAsync("aria-pressed", "true");

            bubbleSizes.Add(await Page.EvaluateAsync<double>("parseFloat(getComputedStyle(document.querySelector(\".msg-bubble\")).fontSize)"));
            titleSizes.Add(await Page.EvaluateAsync<double>("parseFloat(getComputedStyle(document.querySelector(\".session-title\")).fontSize)"));
        }

        for (var i = 1; i < bubbleSizes.Count; i++)
        {
            Assert.IsGreaterThan(bubbleSizes[i - 1], bubbleSizes[i], $"Expected .msg-bubble size[{i}] > size[{i - 1}]");
            Assert.IsGreaterThan(titleSizes[i - 1], titleSizes[i], $"Expected .session-title size[{i}] > size[{i - 1}]");
        }

        // 4. Persisted "lg" cookie renders SSR data-font-size="lg" after full reload
        var lgPill = topbarMenu.Locator("[data-font-size=\"lg\"]");
        await Page.RunAndWaitForResponseAsync(
            () => lgPill.ClickAsync(),
            r => r.Url.Contains("/api/switch-font-size") && r.Status == 200);

        await Page.ReloadAsync();
        await Expect(Page.Locator("html")).ToHaveAttributeAsync("data-font-size", "lg");
        await Expect(Page.Locator(".msg-bubble").First).ToBeVisibleAsync();
        var reloadedLgBubblePx = await Page.EvaluateAsync<double>("parseFloat(getComputedStyle(document.querySelector(\".msg-bubble\")).fontSize)");
        Assert.IsGreaterThan(17.0, reloadedLgBubblePx);

        // 5. Even at "xl" on a narrow mobile viewport (390x844), topbar menu and workspace have zero horizontal overflow
        await Page.SetViewportSizeAsync(390, 844);
        await Page.Locator("#btn-topbar-menu").ClickAsync();
        await Expect(topbarMenu).ToBeVisibleAsync();
        var xlPill = topbarMenu.Locator("[data-font-size=\"xl\"]");
        await Page.RunAndWaitForResponseAsync(
            () => xlPill.ClickAsync(),
            r => r.Url.Contains("/api/switch-font-size") && r.Status == 200);

        var bounds = await Page.EvaluateAsync<double[]>("(() => { const r = document.getElementById(\"topbar-menu\").getBoundingClientRect(); return [r.left, r.right, document.documentElement.scrollWidth, window.innerWidth]; })()");
        Assert.IsGreaterThanOrEqualTo(0.0, bounds[0]);
        Assert.IsLessThanOrEqualTo(390.0, bounds[1]);
        Assert.IsLessThanOrEqualTo(bounds[3], bounds[2]);
    }
}
