using System.Text.RegularExpressions;
using Aiursoft.LightHappier.Tests.FakeRelay;
using static Microsoft.Playwright.Assertions;

namespace Aiursoft.LightHappier.Tests.BrowserTests;

[TestClass]
public class PendingQueueBrowserTests : BrowserTestBase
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

    private async Task SignInAsAdminAsync()
    {
        await Page.GotoAsync("/Account/Login?returnUrl=%2F");
        var form = Page.Locator("form").Filter(new() { Has = Page.Locator("#EmailOrUserName") });
        await form.Locator("#EmailOrUserName").FillAsync("admin@default.com");
        await form.Locator("#Password").FillAsync("Admin@123456!");
        await form.Locator("button[type=submit]").ClickAsync();
        await Expect(Page).ToHaveURLAsync(new Regex(@"\/(?:#session=.*)?$"));
    }

    private async Task AssertNoHorizontalOverflowAsync(string stage)
    {
        var metrics = await Page.EvaluateAsync<int[]>("""
            () => [
                window.innerWidth,
                document.documentElement.scrollWidth,
                document.body ? document.body.scrollWidth : 0
            ]
            """);
        Assert.IsLessThanOrEqualTo(
            metrics[0],
            metrics[1],
            $"Horizontal overflow on documentElement during '{stage}': scrollWidth={metrics[1]}, innerWidth={metrics[0]}.");
        Assert.IsLessThanOrEqualTo(
            metrics[0],
            metrics[2],
            $"Horizontal overflow on document.body during '{stage}': scrollWidth={metrics[2]}, innerWidth={metrics[0]}.");
    }

    [TestMethod]
    public async Task BusySendModeQueueTrayEditSteerInterruptBlockedRecoveryAndReloadPersistEndToEnd()
    {
        var active = _fakeRelay!.GetSession("sess-active");
        active.Thinking = true;
        active.LatestTurnStatus = "running";
        active.RetainPendingMessages = true;
        _fakeRelay.SetSteerCapabilities("sess-active", supported: true, available: true);
        _fakeRelay.SeedPendingMessage(
            "sess-active",
            "q-blocked-1",
            "Blocked follow-up needs attention",
            "steer_now",
            deliveryState: "blocked",
            deliveryBlockedReason: "steering_unavailable");

        await Page.SetViewportSizeAsync(1280, 820);
        await SignInAsAdminAsync();

        // 1. Busy mode bar is visible and defaults to Steer
        await Expect(Page.Locator("#composer-mode-bar")).ToBeVisibleAsync();
        await Expect(Page.Locator(".lh-mode-pill[data-send-mode='steer']")).ToHaveAttributeAsync("aria-pressed", "true");

        // 2. Blocked pending item is visible in #pending-queue-tray with Retry & Dismiss actions
        var blockedCard = Page.Locator("#pending-queue-tray .lh-queue-item[data-local-id='q-blocked-1']");
        await Expect(blockedCard).ToBeVisibleAsync();
        await Expect(blockedCard).ToContainTextAsync("Blocked");
        await Expect(blockedCard).ToContainTextAsync("Steering unavailable");

        // Retry blocked message -> becomes Queued
        await blockedCard.Locator("[data-queue-action='send_as_new']").ClickAsync();
        await Expect(blockedCard).ToContainTextAsync("Queued");
        await Expect(blockedCard).ToHaveAttributeAsync("data-delivery-state", "");

        // 3. Switch send mode to Queue and submit a new message -> lands in queue tray (deduplicated from optimistic bubble)
        await Page.Locator(".lh-mode-pill[data-send-mode='queue']").ClickAsync();
        await Expect(Page.Locator(".lh-mode-pill[data-send-mode='queue']")).ToHaveAttributeAsync("aria-pressed", "true");

        await Page.Locator("#composer-input").FillAsync("Queued task for next turn");
        await Page.Locator("#btn-send-msg").ClickAsync();

        var newQueuedCard = Page.Locator("#pending-queue-tray .lh-queue-item").Filter(new() { HasText = "Queued task for next turn" });
        await Expect(newQueuedCard).ToBeVisibleAsync();
        await Expect(newQueuedCard).ToHaveAttributeAsync("data-requested-action", "enqueue");

        // 4. Reload page -> server-persisted queued messages stay visible in #pending-queue-tray
        await Page.ReloadAsync();
        await Expect(Page.Locator("#pending-queue-tray .lh-queue-item").Filter(new() { HasText = "Queued task for next turn" })).ToBeVisibleAsync();

        // 5. Inline Edit updates queued message text
        var queuedCardAfterReload = Page.Locator("#pending-queue-tray .lh-queue-item").Filter(new() { HasText = "Queued task for next turn" });
        var queuedLocalId = await queuedCardAfterReload.GetAttributeAsync("data-local-id");
        Assert.IsFalse(string.IsNullOrWhiteSpace(queuedLocalId));
        var cardByLocalId = Page.Locator($"#pending-queue-tray .lh-queue-item[data-local-id='{queuedLocalId}']");
        await cardByLocalId.Locator("[data-queue-action='edit']").ClickAsync();
        await cardByLocalId.Locator(".lh-queue-edit-input").FillAsync("Edited queued task v2");
        await cardByLocalId.Locator("[data-queue-action='save_edit']").ClickAsync();

        var editedCard = Page.Locator($"#pending-queue-tray .lh-queue-item[data-local-id='{queuedLocalId}']");
        await Expect(editedCard).ToContainTextAsync("Edited queued task v2");

        // 6. Click Steer on queued item -> status updates to Steering
        await editedCard.Locator("[data-queue-action='steer_now']").ClickAsync();
        await Expect(editedCard).ToHaveAttributeAsync("data-requested-action", "steer_now");
        await Expect(editedCard).ToContainTextAsync("Steering");

        // 7. Click Interrupt & Run -> item moves out of pending tray into transcript
        await editedCard.Locator("[data-queue-action='interrupt_and_run']").ClickAsync();
        await Expect(editedCard).ToHaveCountAsync(0);
        await Expect(Page.Locator("#message-list .msg-row-user").Filter(new() { HasText = "Edited queued task v2" })).ToBeVisibleAsync();

        // 8. Click Remove on remaining queued item -> tray hides cleanly
        var remainingCard = Page.Locator("#pending-queue-tray .lh-queue-item[data-local-id='q-blocked-1']");
        await remainingCard.Locator("[data-queue-action='delete']").ClickAsync();
        await Expect(Page.Locator("#pending-queue-tray")).Not.ToBeVisibleAsync();
    }

    [TestMethod]
    public async Task ControlledByUserDisablesSteerAndMobileViewportsHaveZeroOverflow()
    {
        var active = _fakeRelay!.GetSession("sess-active");
        active.Thinking = true;
        active.LatestTurnStatus = "running";
        active.RetainPendingMessages = true;
        _fakeRelay.SetSteerCapabilities("sess-active", supported: true, available: true, controlledByUser: true);
        _fakeRelay.SeedPendingMessage(
            "sess-active",
            "q-long-mobile",
            "LongUnbrokenQueuedPayload_0123456789_ABCDEFGHIJKLMNOPQRSTUVWXYZ_ShouldWrapWithoutOverflowing320pxViewport");

        // 320x568 ultra-narrow mobile
        await Page.SetViewportSizeAsync(320, 568);
        await SignInAsAdminAsync();
        await Page.Locator("[data-session-id='sess-active']").ClickAsync();

        await Expect(Page.Locator("#composer-mode-bar")).ToBeVisibleAsync();
        await Expect(Page.Locator(".lh-mode-pill[data-send-mode='steer']")).ToBeDisabledAsync();
        await Expect(Page.Locator(".lh-mode-pill[data-send-mode='queue']")).ToHaveAttributeAsync("aria-pressed", "true");
        await Expect(Page.Locator("#composer-mode-hint")).ToContainTextAsync("Controlled locally in terminal");
        await Expect(Page.Locator("#pending-queue-tray")).ToBeVisibleAsync();
        await AssertNoHorizontalOverflowAsync("320x568 pending queue + mode bar");

        // 390x844 standard mobile
        await Page.SetViewportSizeAsync(390, 844);
        await AssertNoHorizontalOverflowAsync("390x844 pending queue + mode bar");

        // 1440x900 desktop
        await Page.SetViewportSizeAsync(1440, 900);
        await AssertNoHorizontalOverflowAsync("1440x900 pending queue + mode bar");
    }
}
