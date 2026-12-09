using System.Text.RegularExpressions;
using static Microsoft.Playwright.Assertions;

using Aiursoft.LightHappier.Tests.FakeRelay;

namespace Aiursoft.LightHappier.Tests.BrowserTests;

[TestClass]
public class PwaAttentionVisibilityBrowserTests : BrowserTestBase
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
    public async Task PwaMetaUnreadTitleBadgesFaviconAndAdaptiveVisibilitySyncWorkEndToEnd()
    {
        // Configure deterministic initial state:
        // - sess-active: quiet & already read
        // - sess-idle: completed with unread messages (ready dot -> badge count 1)
        var active = _fakeRelay!.GetSession("sess-active");
        active.Thinking = false;
        active.Active = true;
        active.LastViewedSessionSeq = active.Seq;

        var idle = _fakeRelay.GetSession("sess-idle");
        idle.Thinking = false;
        idle.Active = false;
        idle.Seq = 6;
        idle.LastViewedSessionSeq = 2;

        // Use mobile viewport (< 860px) so boot stays on list view without auto-opening a session
        await Page.SetViewportSizeAsync(390, 844);

        await Page.GotoAsync("/Account/Login?returnUrl=%2F");
        var form = Page.Locator("form").Filter(new() { Has = Page.Locator("#EmailOrUserName") });
        await form.Locator("#EmailOrUserName").FillAsync("admin@default.com");
        await form.Locator("#Password").FillAsync("Admin@123456!");
        await form.Locator("button[type=submit]").ClickAsync();
        await Expect(Page).ToHaveURLAsync(new Regex(@"\/$"));

        // 1. PWA head meta & live theme-color synchronization
        await Expect(Page.Locator("link[rel='manifest']")).ToHaveAttributeAsync("href", "/manifest.webmanifest");
        var themeMeta = Page.Locator("#meta-theme-color");
        await Expect(themeMeta).ToHaveAttributeAsync("content", "#111827");

        // 2. Unread ready session on list view sets (1) title badge on base brand title and green status favicon
        var appEl = Page.Locator("#lh-app");
        await Expect(appEl).ToHaveAttributeAsync("data-badge-count", "1");
        await Expect(Page).ToHaveTitleAsync("(1) Aiursoft LightHappier");
        await Expect(Page.Locator("#app-favicon")).ToHaveAttributeAsync("data-favicon-state", "ready");
        await Expect(Page.Locator("#app-favicon")).ToHaveAttributeAsync("href", new Regex("^data:image/svg\\+xml,"));

        // 3. Urgent permission request promotes title badge to (2 !) and urgent amber favicon
        _fakeRelay.UpsertCustomSession(
            id: "sess-urgent",
            title: "Approve Production Migration",
            path: "/home/anduin/Source/Repos/Prod",
            backend: "codex",
            active: true,
            thinking: false,
            seq: 4,
            lastViewedSessionSeq: 4,
            pendingPermissionRequestCount: 1);

        await Page.Locator("#btn-refresh-sessions").ClickAsync();
        await Expect(appEl).ToHaveAttributeAsync("data-badge-count", "2");
        await Expect(appEl).ToHaveAttributeAsync("data-urgent-count", "1");
        await Expect(Page).ToHaveTitleAsync("(2 !) Aiursoft LightHappier");
        await Expect(Page.Locator("#app-favicon")).ToHaveAttributeAsync("data-favicon-state", "urgent");

        // Clicking sess-idle opens the session ("<Session Title> — LightHappier") and clears its unread dot locally (2 -> 1)
        var urgent = _fakeRelay.GetSession("sess-urgent");
        urgent.PendingPermissionRequestCount = 0;
        active.Thinking = true;

        await Page.Locator(".session-item[data-session-id='sess-idle']").ClickAsync();
        await Expect(appEl).ToHaveAttributeAsync("data-unread-count", "0");
        await Expect(appEl).ToHaveAttributeAsync("data-badge-count", "1");
        await Expect(Page).ToHaveTitleAsync("(1 !) Proart Caddy Log Audit \u2014 LightHappier");

        // Navigating back to mobile list restores base brand title, and refreshing picks up [1 Working]
        await Page.Locator("#btn-back-sessions").ClickAsync();
        await Expect(Page).ToHaveTitleAsync("(1 !) Aiursoft LightHappier");

        await Page.Locator("#btn-refresh-sessions").ClickAsync();
        await Expect(appEl).ToHaveAttributeAsync("data-badge-count", "0");
        await Expect(appEl).ToHaveAttributeAsync("data-urgent-count", "0");
        await Expect(appEl).ToHaveAttributeAsync("data-working-count", "1");
        await Expect(Page).ToHaveTitleAsync("[1 Working] Aiursoft LightHappier");
        await Expect(Page.Locator("#app-favicon")).ToHaveAttributeAsync("data-favicon-state", "working");

        // All sessions become quiet -> clean base title and original /favicon.svg restored on list view
        active.Thinking = false;
        await Page.Locator("#btn-refresh-sessions").ClickAsync();
        await Expect(Page).ToHaveTitleAsync("Aiursoft LightHappier");
        await Expect(Page.Locator("#app-favicon")).ToHaveAttributeAsync("data-favicon-state", "quiet");
        await Expect(Page.Locator("#app-favicon")).ToHaveAttributeAsync("href", "/favicon.svg");

        // 4. Active session "<Session Title> — LightHappier" format, live rename, and adaptive sync lifecycle
        await Page.Locator(".session-item[data-session-id='sess-active']").ClickAsync();
        await Expect(Page).ToHaveTitleAsync("Build Aiursoft.LightHappier \u2014 LightHappier");
        await Expect(appEl).ToHaveAttributeAsync("data-sync-mode", "foreground");
        await Expect(appEl).ToHaveAttributeAsync("data-chat-poll-paused", "false");
        await Expect(appEl).ToHaveAttributeAsync("data-list-interval-ms", "20000");

        // Renaming the active session immediately updates document.title
        await Page.Locator("#btn-chat-actions").ClickAsync();
        await Page.Locator("#chat-menu-rename").ClickAsync();
        await Expect(Page.Locator("#rename-dialog")).ToBeVisibleAsync();
        await Page.Locator("#rename-title-input").FillAsync("Ship Session Page Title");
        await Page.Locator("#btn-submit-rename").ClickAsync();
        await Expect(Page).ToHaveTitleAsync("Ship Session Page Title \u2014 LightHappier");

        // Simulate tab hidden -> pauses chat delta polling and switches list cadence to low-power 120s
        await Page.EvaluateAsync("""
            () => {
                Object.defineProperty(document, 'hidden', { configurable: true, get: () => true });
                document.dispatchEvent(new Event('visibilitychange'));
            }
            """);
        await Expect(appEl).ToHaveAttributeAsync("data-sync-mode", "background");
        await Expect(appEl).ToHaveAttributeAsync("data-chat-poll-paused", "true");
        await Expect(appEl).ToHaveAttributeAsync("data-list-interval-ms", "120000");

        // Simulate network offline -> pauses all timers and displays offline banner
        await Context.SetOfflineAsync(true);
        await Expect(appEl).ToHaveAttributeAsync("data-sync-mode", "offline");
        await Expect(appEl).ToHaveAttributeAsync("data-list-interval-ms", "0");
        await Expect(Page.Locator("#offline-banner")).ToBeVisibleAsync();

        // While offline/hidden, sess-idle finishes a new turn with unread output and upstream agent updates active session title
        idle.Seq = 9;
        idle.LastViewedSessionSeq = 6;
        active.PlainMetadata["summary"]!["text"] = "Agent Updated Session Title";
        active.MetadataVersion += 1;

        // Restore connection and bring tab back to foreground -> instant deduplicated wakeup sync updates unread badge + upstream title
        await Page.EvaluateAsync("""
            () => {
                Object.defineProperty(document, 'hidden', { configurable: true, get: () => false });
            }
            """);
        await Context.SetOfflineAsync(false);

        await Expect(Page.Locator("#offline-banner")).ToBeHiddenAsync();
        await Expect(appEl).ToHaveAttributeAsync("data-sync-mode", "foreground");
        await Expect(appEl).ToHaveAttributeAsync("data-chat-poll-paused", "false");
        await Expect(appEl).ToHaveAttributeAsync("data-badge-count", "1");
        await Expect(Page).ToHaveTitleAsync("(1) Agent Updated Session Title \u2014 LightHappier");

        // Toggling theme updates <meta name="theme-color"> for standalone OS window chrome
        await Page.EvaluateAsync("""
            () => {
                const toggle = document.getElementById('btn-theme-toggle');
                if (toggle) {
                    toggle.click();
                }
            }
            """);
        await Expect(themeMeta).ToHaveAttributeAsync("content", "#ffffff");
    }
}
