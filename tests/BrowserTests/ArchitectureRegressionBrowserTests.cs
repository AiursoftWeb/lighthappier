using System.Text.RegularExpressions;
using Aiursoft.LightHappier.Tests.FakeRelay;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Aiursoft.LightHappier.Tests.BrowserTests;

[TestClass]
public class ArchitectureRegressionBrowserTests : BrowserTestBase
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
        var viewportWidth = metrics[0];
        var docScrollWidth = metrics[1];
        var bodyScrollWidth = metrics[2];

        Assert.IsLessThanOrEqualTo(
            viewportWidth,
            docScrollWidth,
            $"Horizontal overflow on documentElement during '{stage}': scrollWidth={docScrollWidth}, innerWidth={viewportWidth}.");
        Assert.IsLessThanOrEqualTo(
            viewportWidth,
            bodyScrollWidth,
            $"Horizontal overflow on document.body during '{stage}': scrollWidth={bodyScrollWidth}, innerWidth={viewportWidth}.");
    }

    [TestMethod]
    public async Task ChineseLocalizationRendersLiveAcrossSplitViewsPopoversDialogsAndDynamicJsModules()
    {
        await Context.SetExtraHTTPHeadersAsync(new Dictionary<string, string>
        {
            ["Accept-Language"] = "zh-CN,zh;q=0.9"
        });
        await Page.SetViewportSizeAsync(1280, 800);

        // 1. Anonymous Gate page in zh-CN (Index.cshtml)
        await Page.GotoAsync("/");
        await Expect(Page.Locator("html")).ToHaveAttributeAsync("lang", "zh");
        await Expect(Page.Locator(".brand-chip")).ToContainTextAsync("超轻量 Web 控制台");
        await Expect(Page.Locator(".gate-actions a")).ToHaveTextAsync("登录");

        // 2. Sign in and verify zh-CN across Index + _Popovers + _Dialogs + _LocalizationData -> JS modules
        await SignInAsAdminAsync();
        await Expect(Page.Locator("html")).ToHaveAttributeAsync("lang", "zh");
        await Expect(Page.Locator("#session-search")).ToHaveAttributeAsync("placeholder", "筛选会话...");
        await Expect(Page.Locator("#btn-send-msg")).ToHaveTextAsync("发送");

        // Dynamic JS section headers & tool summary pill sourced from _LocalizationData.zh-CN.resx
        await Expect(Page.Locator("[data-section-header='active']")).ToHaveTextAsync("活跃");
        await Expect(Page.Locator("[data-section-header='inactive']")).ToHaveTextAsync("未激活");
        await Expect(Page.Locator(".tool-pill-line")).ToContainTextAsync("工具: run_command \u00d72");

        // _Popovers.zh-CN.resx: Topbar menu & Session Info popover
        await Page.Locator("#btn-topbar-menu").ClickAsync();
        await Expect(Page.Locator("#topbar-menu")).ToBeVisibleAsync();
        await Expect(Page.Locator("#btn-theme-toggle")).ToContainTextAsync("切换主题");
        await Expect(Page.Locator("#topbar-menu")).ToContainTextAsync("管理控制台");
        await Page.Locator("#btn-topbar-menu").ClickAsync();
        await Expect(Page.Locator("#topbar-menu")).Not.ToBeVisibleAsync();

        await Page.Locator("#btn-session-info").ClickAsync();
        await Expect(Page.Locator("#session-info-popover")).ToBeVisibleAsync();
        await Expect(Page.Locator("#session-info-popover")).ToContainTextAsync("机器");
        await Expect(Page.Locator("#info-status")).ToHaveTextAsync("待审核");
        await Page.Locator("#btn-session-info").ClickAsync();
        await Expect(Page.Locator("#session-info-popover")).Not.ToBeVisibleAsync();

        // Pinning via row action menu dynamically flips section header & label to zh-CN ("已固定" / "取消固定会话")
        var idleRow = Page.Locator("[data-session-id='sess-idle']");
        await idleRow.HoverAsync();
        await idleRow.Locator(".session-action-more").ClickAsync();
        await Expect(Page.Locator("#row-action-menu")).ToBeVisibleAsync();
        await Expect(Page.Locator("#menu-label-pin")).ToHaveTextAsync("置顶会话");
        await Page.Locator("#menu-btn-pin").ClickAsync();

        await Expect(Page.Locator("[data-section-header='pinned']")).ToHaveTextAsync("已固定");
        await idleRow.HoverAsync();
        await idleRow.Locator(".session-action-more").ClickAsync();
        await Expect(Page.Locator("#menu-label-pin")).ToHaveTextAsync("取消固定会话");

        // _Dialogs.zh-CN.resx: Rename dialog & Spawn dialog
        await Page.Locator("#menu-btn-rename").ClickAsync();
        await Expect(Page.Locator("#rename-dialog")).ToBeVisibleAsync();
        await Expect(Page.Locator("#rename-dialog")).ToContainTextAsync("会话标题");
        await Expect(Page.Locator("#btn-submit-rename")).ToHaveTextAsync("保存");
        await Page.Locator("#btn-cancel-rename").ClickAsync();
        await Expect(Page.Locator("#rename-dialog")).Not.ToBeVisibleAsync();

        await Page.Locator("#btn-new-session").ClickAsync();
        await Expect(Page.Locator("#spawn-dialog")).ToBeVisibleAsync();
        await Expect(Page.Locator("#spawn-dialog h3")).ToHaveTextAsync("新建 Happier 会话");
        await Expect(Page.Locator("#spawn-dialog")).ToContainTextAsync("工作区目录");
        await Expect(Page.Locator("#spawn-dialog")).ToContainTextAsync("代理后端");
        await Expect(Page.Locator("#btn-submit-spawn")).ToHaveTextAsync("创建会话");
        await Page.Locator("#btn-close-spawn").ClickAsync();
        await Expect(Page.Locator("#spawn-dialog")).Not.ToBeVisibleAsync();
    }

    [TestMethod]
    public async Task MultiViewportZeroHorizontalOverflowAcrossUltraNarrowMobileStandardMobileAndDesktop()
    {
        // Seed an extra session with a very long unbroken identifier/path to stress-test flex truncation at 320px
        _fakeRelay!.UpsertCustomSession(
            id: "sess-long-unbroken",
            title: "SuperLongUnbrokenSessionTitle_0123456789_ABCDEFGHIJKLMNOPQRSTUVWXYZ_ArchitectureAudit",
            path: "/home/anduin/Source/Worktrees/very-long-unbroken-directory-segment-without-spaces-0123456789/src",
            backend: "agy",
            active: true,
            thinking: false);

        // 1. Ultra-narrow 320x568 anonymous Gate
        await Page.SetViewportSizeAsync(320, 568);
        await Page.GotoAsync("/");
        await Expect(Page.Locator(".gate-card")).ToBeVisibleAsync();
        await AssertNoHorizontalOverflowAsync("320x568 anonymous gate");

        // 2. Sign in at ultra-narrow 320x568 -> mobile session list view (chat pane hidden)
        await SignInAsAdminAsync();
        await Expect(Page.Locator("body")).ToHaveAttributeAsync("data-mobile-view", "list");
        await Expect(Page.Locator("#session-list .session-item").First).ToBeVisibleAsync();
        await Expect(Page.Locator(".lh-chat-pane")).Not.ToBeVisibleAsync();
        await AssertNoHorizontalOverflowAsync("320x568 mobile session list");

        // 3. Open rich Markdown session at 320x568 (GFM table, code block, options chips, popovers, dialogs)
        await Page.Locator("[data-session-id='sess-active']").ClickAsync();
        await Expect(Page.Locator("body")).ToHaveAttributeAsync("data-mobile-view", "chat");
        await Expect(Page.Locator(".lh-sidebar")).Not.ToBeVisibleAsync();
        await Expect(Page.Locator("#btn-back-sessions")).ToBeVisibleAsync();
        await Expect(Page.Locator(".lh-table-wrap table.lh-md-table")).ToBeVisibleAsync();
        await AssertNoHorizontalOverflowAsync("320x568 mobile active chat with GFM table & code block");
        await AssertComposerFullyWithinViewportAsync("320x568 mobile active chat");

        // Open popovers & modal dialog at 320x568 and verify floating clamping keeps viewport overflow at 0
        await Page.Locator("#btn-session-info").ClickAsync();
        await Expect(Page.Locator("#session-info-popover")).ToBeVisibleAsync();
        await AssertNoHorizontalOverflowAsync("320x568 session info popover");

        await Page.Locator("#btn-chat-actions").ClickAsync();
        await Expect(Page.Locator("#chat-action-menu")).ToBeVisibleAsync();
        await AssertNoHorizontalOverflowAsync("320x568 chat action menu");

        await Page.Locator("#btn-model-picker").ClickAsync();
        await Expect(Page.Locator("#model-picker-menu")).ToBeVisibleAsync();
        await AssertNoHorizontalOverflowAsync("320x568 model picker menu");

        await Page.Locator("#btn-new-session").ClickAsync();
        await Expect(Page.Locator("#spawn-dialog")).ToBeVisibleAsync();
        await AssertNoHorizontalOverflowAsync("320x568 spawn dialog modal");
        await Page.Locator("#btn-cancel-spawn").ClickAsync();

        // Mobile back button returns cleanly to list view and clears #session hash
        await Page.Locator("#btn-back-sessions").ClickAsync();
        await Expect(Page.Locator("body")).ToHaveAttributeAsync("data-mobile-view", "list");
        await Expect(Page).ToHaveURLAsync(new Regex(@"\/$"));

        // 4. Standard mobile 390x844 list & chat
        await Page.SetViewportSizeAsync(390, 844);
        await AssertNoHorizontalOverflowAsync("390x844 mobile session list");
        await Page.Locator("[data-session-id='sess-active']").ClickAsync();
        await Expect(Page.Locator("#chat-title")).ToHaveTextAsync("Build Aiursoft.LightHappier");
        await AssertNoHorizontalOverflowAsync("390x844 mobile active chat");
        await AssertComposerFullyWithinViewportAsync("390x844 mobile active chat");

        // 5. Wide desktop 1440x900 two-pane layout (both sidebar and active chat simultaneously visible)
        await Page.SetViewportSizeAsync(1440, 900);
        await Expect(Page.Locator(".lh-sidebar")).ToBeVisibleAsync();
        await Expect(Page.Locator(".lh-chat-pane")).ToBeVisibleAsync();
        await AssertNoHorizontalOverflowAsync("1440x900 desktop two-pane workspace");
        await AssertComposerFullyWithinViewportAsync("1440x900 desktop two-pane workspace");
    }

    private static readonly byte[] MinimalValidPngBytes =
    [
        0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A,
        0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52,
        0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x01,
        0x08, 0x06, 0x00, 0x00, 0x00, 0x1F, 0x15, 0xC4,
        0x89, 0x00, 0x00, 0x00, 0x0A, 0x49, 0x44, 0x41,
        0x54, 0x78, 0x9C, 0x63, 0x00, 0x01, 0x00, 0x00,
        0x05, 0x00, 0x01, 0x0D, 0x0A, 0x2D, 0xB4, 0x00,
        0x00, 0x00, 0x00, 0x49, 0x45, 0x4E, 0x44, 0xAE,
        0x42, 0x60, 0x82
    ];

    private async Task CaptureOptionalScreenshotAsync(string fileName)
    {
        var dir = Environment.GetEnvironmentVariable("LH_CAPTURE_SCREENSHOT_DIR");
        if (string.IsNullOrWhiteSpace(dir))
        {
            return;
        }

        Directory.CreateDirectory(dir);
        await Page.ScreenshotAsync(new()
        {
            Path = Path.Combine(dir, fileName),
            FullPage = false
        });
    }

    private async Task AssertComposerFullyWithinViewportAsync(string contextLabel)
    {
        var viewport = await Page.EvaluateAsync<double[]>(
            "() => [window.innerWidth, Math.min(window.innerHeight, window.visualViewport?.height || window.innerHeight)]");
        var viewportWidth = viewport[0];
        var viewportHeight = viewport[1];

        foreach (var selector in new[] { "#composer-form", "#composer-input", "#btn-attach-image", "#btn-send-msg" })
        {
            var locator = Page.Locator(selector);
            await Expect(locator).ToBeVisibleAsync();
            var box = await locator.BoundingBoxAsync();
            Assert.IsNotNull(box, $"Expected bounding box for {selector} in {contextLabel}.");
            Assert.IsGreaterThanOrEqualTo(
                30,
                box.Height,
                $"Expected {selector} to be full height in {contextLabel} (height={box.Height:F1}px).");
            Assert.IsGreaterThanOrEqualTo(
                -0.5,
                box.X,
                $"Expected {selector} left >= 0 in {contextLabel} (x={box.X:F1}px).");
            Assert.IsLessThanOrEqualTo(
                viewportWidth + 1,
                box.X + box.Width,
                $"Expected {selector} right ({box.X + box.Width:F1}px) <= viewportWidth ({viewportWidth:F1}px) in {contextLabel}.");
            Assert.IsGreaterThanOrEqualTo(
                0,
                box.Y,
                $"Expected {selector} top >= 0 in {contextLabel} (y={box.Y:F1}px).");
            Assert.IsLessThanOrEqualTo(
                viewportHeight + 1,
                box.Y + box.Height,
                $"Expected {selector} bottom ({box.Y + box.Height:F1}px) to fit within viewport height ({viewportHeight:F1}px) in {contextLabel}.");
        }

        // Hit-test the 3 interactive composer controls via document.elementFromPoint to prove nothing covers them
        foreach (var interactiveSelector in new[] { "#composer-input", "#btn-attach-image", "#btn-send-msg" })
        {
            var hitOk = await Page.EvaluateAsync<bool>(
                """
                (sel) => {
                    const el = document.querySelector(sel);
                    if (!el) return false;
                    const rect = el.getBoundingClientRect();
                    const cx = rect.left + rect.width / 2;
                    const cy = rect.top + rect.height / 2;
                    const hit = document.elementFromPoint(cx, cy);
                    return !!hit && (hit === el || el.contains(hit));
                }
                """,
                interactiveSelector);
            Assert.IsTrue(
                hitOk,
                $"Hit-test failed for {interactiveSelector} in {contextLabel}: element center is covered or outside the viewport.");
        }
    }

    [TestMethod]
    public async Task MobileComposerStaysPinnedInsideViewportForLongChatsAndShrinkingVisualViewport()
    {
        // Seed 18 multi-paragraph Markdown messages, active thinking busy bar, a pending approval card, AND 3 queued messages
        for (var i = 1; i <= 18; i++)
        {
            _fakeRelay!.AppendUserMessage("sess-active", $"Mobile scroll stress message #{i}: checking bottom composer anchoring.");
            _fakeRelay.AppendAgentMessage(
                "sess-active",
                $"### Detailed Reply #{i}\n\n- Verified mobile flex containment (`min-height: 0`)\n- Verified `position: fixed` shell tracks live `visualViewport`\n- Verified `https://happier-light.aiursoft.com/sessions/{i}` wraps cleanly without pushing `#composer-form` off-screen.");
        }

        var active = _fakeRelay!.GetSession("sess-active");
        active.Thinking = true;
        active.LatestTurnStatus = "running";
        _fakeRelay.SetSteerCapabilities("sess-active", supported: true, available: true);
        _fakeRelay.UpsertPendingPermissionRequest(
            sessionId: "sess-active",
            requestId: "req-mobile-stress-1",
            tool: "Bash",
            arguments: new Newtonsoft.Json.Linq.JObject
            {
                ["command"] = "dotnet test Aiursoft.LightHappier.sln --filter MobileComposer",
                ["description"] = "Verify stacked pending dock and queue tray do not clip composer on mobile"
            },
            occurrenceId: "occ-mobile-stress-1");
        for (var q = 1; q <= 3; q++)
        {
            _fakeRelay.SeedPendingMessage(
                "sess-active",
                $"q-mobile-{q}",
                $"Queued mobile follow-up #{q} verifying vertical stacking constraints.",
                "queue");
        }

        await Page.SetViewportSizeAsync(412, 915);
        await SignInAsAdminAsync();
        await Page.Locator("[data-session-id='sess-active']").ClickAsync();
        await Expect(Page.Locator("#chat-title")).ToHaveTextAsync("Build Aiursoft.LightHappier");
        await Expect(Page.Locator("#message-list .msg-row")).Not.ToHaveCountAsync(0);
        await Expect(Page.Locator("#pending-requests-dock")).ToBeVisibleAsync();
        await Expect(Page.Locator("#pending-queue-tray")).ToBeVisibleAsync();
        await Expect(Page.Locator("#composer-mode-bar")).ToBeVisibleAsync();

        // 1. Stacked docks + busy bar + long chat at 412x915 Android viewport
        await AssertNoHorizontalOverflowAsync("412x915 stacked docks + long mobile chat");
        await AssertComposerFullyWithinViewportAsync("412x915 stacked docks + long mobile chat");
        await CaptureOptionalScreenshotAsync("01-mobile-412x915-stacked-docks.png");

        // 2. Soft keyboard open (412x520) with ALL docks + busy bar STILL open simultaneously
        await Page.SetViewportSizeAsync(412, 520);
        await AssertNoHorizontalOverflowAsync("412x520 keyboard + stacked docks");
        await AssertComposerFullyWithinViewportAsync("412x520 keyboard + stacked docks");
        await CaptureOptionalScreenshotAsync("02-mobile-412x520-keyboard-stacked.png");

        var syncedHeight = await Page.EvaluateAsync<string>(
            "() => getComputedStyle(document.documentElement).getPropertyValue('--lh-vv-height').trim()");
        Assert.AreEqual("520px", syncedHeight);

        // 3. Extreme short ultra-narrow mobile viewport (320x460) with stacked docks still open
        await Page.SetViewportSizeAsync(320, 460);
        await AssertNoHorizontalOverflowAsync("320x460 extreme short viewport + stacked docks");
        await AssertComposerFullyWithinViewportAsync("320x460 extreme short viewport + stacked docks");
        await CaptureOptionalScreenshotAsync("03-mobile-320x460-extreme.png");

        // 4. Restore to 412x915, clear docks via real mobile clicks, and execute full core mobile workflow (attach image + type + send + verify)
        await Page.SetViewportSizeAsync(412, 915);
        await Page.Locator("#pending-requests-dock .lh-req-btn-allow-session").ClickAsync();
        await Expect(Page.Locator("#pending-requests-dock")).ToBeHiddenAsync();
        for (var q = 0; q < 3; q++)
        {
            await Page.Locator("#pending-queue-tray .lh-queue-btn-danger").First.ClickAsync();
        }
        await Expect(Page.Locator("#pending-queue-tray")).ToBeHiddenAsync();
        active.Thinking = false;
        active.LatestTurnStatus = "completed";
        await Page.Locator("#btn-chat-actions").ClickAsync();
        await Page.Locator("#chat-menu-refresh").ClickAsync();
        await Expect(Page.Locator("#composer-mode-bar")).ToBeHiddenAsync();

        var canScroll = await Page.EvaluateAsync<bool>(
            "() => { const el = document.getElementById('chat-scroll'); return !!el && el.scrollHeight > el.clientHeight; }");
        Assert.IsTrue(canScroll, "Expected #chat-scroll to scroll internally instead of expanding past the viewport.");
        await AssertComposerFullyWithinViewportAsync("412x915 restored normal mobile chat");
        await CaptureOptionalScreenshotAsync("04-mobile-412x915-normal.png");

        // Stage image on mobile, verify composer stays within viewport & hit-testable, then send text + image
        await Page.Locator("#composer-file-input").SetInputFilesAsync(
        [
            new FilePayload
            {
                Name = "mobile-e2e.png",
                MimeType = "image/png",
                Buffer = MinimalValidPngBytes
            }
        ]);
        await Expect(Page.Locator("#composer-attachments .lh-staged-item")).ToHaveCountAsync(1);
        await AssertComposerFullyWithinViewportAsync("412x915 mobile chat with staged image");
        await Page.Locator("#composer-input").FillAsync("Sent from mobile E2E with image");
        await Page.Locator("#btn-send-msg").ClickAsync();
        await Expect(Page.Locator("#composer-attachments")).ToBeHiddenAsync();
        await Expect(Page.Locator("#message-list")).ToContainTextAsync("Sent from mobile E2E with image");
        await Expect(Page.Locator(".msg-attachment-pill").Filter(new() { HasText = "mobile-e2e.png" })).ToBeVisibleAsync();
        await Expect(Page.Locator("#btn-send-msg")).ToBeEnabledAsync();
        await Expect(Page.Locator("#error-toast")).ToBeHiddenAsync();
        await AssertComposerFullyWithinViewportAsync("412x915 after mobile send");
        await CaptureOptionalScreenshotAsync("05-mobile-412x915-after-send.png");
    }

    [TestMethod]
    public async Task CrossModuleCopyPaginationMultilineKeyboardHistorySpawnSuggestionsThemeAndOfflineWork()
    {
        // Seed 12 extra turns on sess-idle (total 13 messages) so 8-message window exercises pagination
        for (var i = 2; i <= 13; i++)
        {
            if (i % 2 == 0)
            {
                _fakeRelay!.AppendAgentMessage("sess-idle", $"Historical assistant reply #{i}");
            }
            else
            {
                _fakeRelay!.AppendUserMessage("sess-idle", $"Historical user follow-up #{i}");
            }
        }

        var idle = _fakeRelay!.GetSession("sess-idle");
        idle.LastViewedSessionSeq = idle.Seq;

        await Context.GrantPermissionsAsync(["clipboard-read", "clipboard-write"]);
        await Page.SetViewportSizeAsync(1280, 800);
        await SignInAsAdminAsync();

        await Expect(Page.Locator("#chat-title")).ToHaveTextAsync("Build Aiursoft.LightHappier");

        // 1. Code block copy button, keyboard Enter on file:// badge, and ⓘ info copy buttons
        var codeCopyBtn = Page.Locator(".lh-code-block .lh-code-copy").First;
        await codeCopyBtn.ClickAsync();
        await Expect(codeCopyBtn).ToHaveTextAsync("Copied");
        await Expect(codeCopyBtn).ToHaveClassAsync(new Regex(@"\bis-copied\b"));
        var copiedCode = await Page.EvaluateAsync<string>("() => navigator.clipboard.readText()");
        Assert.Contains("public sealed record SessionSummary(string Id, bool Pinned);", copiedCode);

        var fileRef = Page.Locator(".lh-file-ref").First;
        await fileRef.FocusAsync();
        await Page.Keyboard.PressAsync("Enter");
        await Expect(fileRef).ToHaveClassAsync(new Regex(@"\bis-copied\b"));
        var copiedFilePath = await Page.EvaluateAsync<string>("() => navigator.clipboard.readText()");
        Assert.EndsWith("HappierService.cs:L120", copiedFilePath);

        await Page.Locator("#btn-session-info").ClickAsync();
        await Expect(Page.Locator("#session-info-popover")).ToBeVisibleAsync();
        await Page.Locator("#btn-copy-info-path").ClickAsync();
        await Expect(Page.Locator("#btn-copy-info-path")).ToHaveTextAsync("Copied");
        Assert.AreEqual(
            "/home/anduin/Source/Repos/Aiursoft/aspnetcore-web/LightHappier",
            await Page.EvaluateAsync<string>("() => navigator.clipboard.readText()"));

        await Page.Locator("#btn-copy-info-id").ClickAsync();
        await Expect(Page.Locator("#btn-copy-info-id")).ToHaveTextAsync("Copied");
        Assert.AreEqual(
            "sess-active",
            await Page.EvaluateAsync<string>("() => navigator.clipboard.readText()"));
        await Page.Keyboard.PressAsync("Escape");
        await Expect(Page.Locator("#session-info-popover")).Not.ToBeVisibleAsync();

        // 2. Ctrl+K search focus -> filter -> Escape clear, plus right-click contextmenu -> Escape dismiss
        await Page.Keyboard.PressAsync("Control+k");
        await Expect(Page.Locator("#session-search")).ToBeFocusedAsync();
        await Page.Keyboard.TypeAsync("Build");
        await Expect(Page.Locator("#session-list .session-item")).ToHaveCountAsync(1);
        await Page.Keyboard.PressAsync("Escape");
        await Expect(Page.Locator("#session-search")).ToHaveValueAsync(string.Empty);
        await Expect(Page.Locator("#session-list .session-item")).ToHaveCountAsync(2);

        await Page.Locator("[data-session-id='sess-idle']").ClickAsync(new() { Button = MouseButton.Right });
        await Expect(Page.Locator("#row-action-menu")).ToBeVisibleAsync();
        await Page.Keyboard.PressAsync("Escape");
        await Expect(Page.Locator("#row-action-menu")).Not.ToBeVisibleAsync();

        // 3. 8-message window pill + Load older messages pagination on 13-message sess-idle
        await Page.Locator("[data-session-id='sess-idle']").ClickAsync();
        await Expect(Page.Locator("#chat-title")).ToHaveTextAsync("Proart Caddy Log Audit");

        await Page.Locator("#btn-chat-actions").ClickAsync();
        await Page.Locator("#chat-action-menu [data-msg-limit='8']").ClickAsync();
        await Expect(Page.Locator("#message-list .msg-row")).ToHaveCountAsync(8);
        await Expect(Page.Locator("#older-wrap")).ToBeVisibleAsync();
        await Expect(Page.Locator("#message-list .msg-row").First).ToContainTextAsync("Historical assistant reply #6");

        await Page.Locator("#btn-load-older").ClickAsync();
        await Expect(Page.Locator("#message-list .msg-row")).ToHaveCountAsync(13);
        await Expect(Page.Locator("#older-wrap")).Not.ToBeVisibleAsync();
        await Expect(Page.Locator("#message-list .msg-row").First).ToContainTextAsync("Inspect recent Caddy latency spikes.");

        // 4. Browser Back / Forward (popstate) navigation across #session=... hashes
        await Page.Locator("[data-session-id='sess-active']").ClickAsync();
        await Expect(Page.Locator("#chat-title")).ToHaveTextAsync("Build Aiursoft.LightHappier");

        await Page.GoBackAsync();
        await Expect(Page.Locator("#chat-title")).ToHaveTextAsync("Proart Caddy Log Audit");

        await Page.GoForwardAsync();
        await Expect(Page.Locator("#chat-title")).ToHaveTextAsync("Build Aiursoft.LightHappier");

        // 5. Multiline composer Shift+Enter auto-grow vs Ctrl+Enter submit
        var composer = Page.Locator("#composer-input");
        await composer.ClickAsync();
        var singleRowHeight = await composer.EvaluateAsync<int>("el => el.offsetHeight");
        await Page.Keyboard.TypeAsync("First line");
        await Page.Keyboard.PressAsync("Shift+Enter");
        await Page.Keyboard.TypeAsync("Second line");
        await Expect(composer).ToHaveValueAsync("First line\nSecond line");
        var multiRowHeight = await composer.EvaluateAsync<int>("el => el.offsetHeight");
        Assert.IsGreaterThan(singleRowHeight, multiRowHeight, "Composer textarea should auto-grow on Shift+Enter.");

        await Page.Keyboard.PressAsync("Control+Enter");
        await Expect(composer).ToHaveValueAsync(string.Empty);
        await Expect(Page.Locator(".msg-row-user .msg-bubble").Last).ToHaveTextAsync("First line\nSecond line");

        // 6. Spawn dialog dynamic model <datalist> updates when switching #spawn-backend (spawn-dialog <-> session-model)
        await Page.Locator("#btn-new-session").ClickAsync();
        await Expect(Page.Locator("#spawn-dialog")).ToBeVisibleAsync();
        await Expect(Page.Locator("#spawn-backend")).ToHaveValueAsync("agy");
        var agyModels = await Page.Locator("#spawn-models-list option")
            .EvaluateAllAsync<string[]>("opts => opts.map(o => o.value)");
        CollectionAssert.Contains(agyModels, "neon");
        CollectionAssert.Contains(agyModels, "carbon");

        await Page.Locator("#spawn-backend").SelectOptionAsync("codex");
        var codexModels = await Page.Locator("#spawn-models-list option")
            .EvaluateAllAsync<string[]>("opts => opts.map(o => o.value)");
        CollectionAssert.DoesNotContain(codexModels, "neon");

        await Page.Locator("#spawn-backend").SelectOptionAsync("agy");
        var restoredAgyModels = await Page.Locator("#spawn-models-list option")
            .EvaluateAllAsync<string[]>("opts => opts.map(o => o.value)");
        CollectionAssert.Contains(restoredAgyModels, "neon");
        await Page.Locator("#btn-cancel-spawn").ClickAsync();

        // 7. Theme toggle persists across full Page.ReloadAsync()
        await Page.Locator("#btn-topbar-menu").ClickAsync();
        await Page.Locator("#btn-theme-toggle").ClickAsync();
        await Expect(Page.Locator("html")).ToHaveAttributeAsync("data-theme", "light");
        await Expect(Page.Locator("#meta-theme-color")).ToHaveAttributeAsync("content", "#ffffff");

        await Page.ReloadAsync();
        await Expect(Page.Locator("html")).ToHaveAttributeAsync("data-theme", "light");
        await Expect(Page.Locator("#meta-theme-color")).ToHaveAttributeAsync("content", "#ffffff");
        await Expect(Page.Locator("#chat-title")).ToHaveTextAsync("Build Aiursoft.LightHappier");

        // 8. Offline -> Online network recovery updates banner, net-badge, and sync-mode cleanly
        var appEl = Page.Locator("#lh-app");
        await Context.SetOfflineAsync(true);
        await Expect(Page.Locator("#offline-banner")).ToBeVisibleAsync();
        await Expect(appEl).ToHaveAttributeAsync("data-sync-mode", "offline");
        await Expect(Page.Locator("#net-badge")).ToHaveClassAsync(new Regex(@"\bis-offline\b"));

        await Context.SetOfflineAsync(false);
        await Expect(Page.Locator("#offline-banner")).Not.ToBeVisibleAsync();
        await Expect(appEl).ToHaveAttributeAsync("data-sync-mode", "foreground");
        await Expect(appEl).ToHaveAttributeAsync("data-chat-poll-paused", "false");
    }

    [TestMethod]
    public async Task AdversarialMarkdownXssProtectionAndLiteFallbackRenderSafelyInBrowser()
    {
        const string adversarialMarkdown =
            """
            Adversarial Audit **Bold** and `inline`:

            <script>window.__lhXssExecuted = "script-tag";</script>
            <img src="x" onerror="window.__lhXssExecuted = 'img-onerror'" />

            [Javascript Link](javascript:window.__lhXssExecuted='js-href')
            [Data Link](data:text/html,<script>window.__lhXssExecuted='data-href'</script>)
            [Safe File](file:///tmp/safe-audit.txt#L42)
            [Quoted File](file:///tmp/evil%22%20onfocus=%22window.__lhXssExecuted=1)

            ```bash
            echo "lite-and-full-renderer"
            ```
            """;

        _fakeRelay!.AppendAgentMessage("sess-active", adversarialMarkdown);

        await Page.SetViewportSizeAsync(1280, 800);
        await SignInAsAdminAsync();

        // 1. Full @aiursoft/uistack-markdown-ui pipeline neutralizes XSS while preserving file:// & code decoration
        var lastAgentMsg = Page.Locator(".msg-row-agent .msg-body").Last;
        await Expect(lastAgentMsg).ToContainTextAsync("Adversarial Audit");
        await Expect(lastAgentMsg.Locator("strong")).ToHaveTextAsync("Bold");
        await Expect(lastAgentMsg.Locator(".lh-file-ref").First).ToHaveAttributeAsync("data-file-path", "/tmp/safe-audit.txt:L42");
        await Expect(lastAgentMsg.Locator(".lh-file-ref").Last).ToHaveAttributeAsync(
            "data-file-path",
            "/tmp/evil\" onfocus=\"window.__lhXssExecuted=1");
        await Expect(lastAgentMsg.Locator(".lh-code-block .lh-code-lang")).ToHaveTextAsync("bash");

        await Expect(Page.Locator("#message-list script")).ToHaveCountAsync(0);
        await Expect(Page.Locator("#message-list [onerror]")).ToHaveCountAsync(0);
        await Expect(Page.Locator("#message-list [onfocus]")).ToHaveCountAsync(0);
        await Expect(Page.Locator("#message-list a[href^='javascript:']")).ToHaveCountAsync(0);
        await Expect(Page.Locator("#message-list a[href^='data:']")).ToHaveCountAsync(0);
        var xssFlag = await Page.EvaluateAsync<string?>("() => window.__lhXssExecuted ?? null");
        Assert.IsNull(xssFlag, "Adversarial Markdown must never execute script payloads.");

        // 2. Lite-Markdown progressive fallback (when async uistack-markdown-ui bundle has not loaded yet)
        await Page.RouteAsync(
            "**/node_modules/@aiursoft/uistack-markdown-ui/dist/index.global.js*",
            route => route.FulfillAsync(new()
            {
                Status = 200,
                ContentType = "text/javascript",
                Body = "/* simulate slow/unavailable markdown-ui global */"
            }));

        await Page.ReloadAsync();
        var fallbackMsg = Page.Locator(".msg-row-agent .msg-body").Last;
        await Expect(fallbackMsg.Locator("strong")).ToHaveTextAsync("Bold");
        await Expect(fallbackMsg.Locator(".lh-code-block .lh-code-lang")).ToHaveTextAsync("bash");
        await Expect(fallbackMsg.Locator(".lh-code-block .lh-code-copy")).ToHaveTextAsync("Copy");
        await Expect(Page.Locator("#message-list script")).ToHaveCountAsync(0);
        var fallbackXssFlag = await Page.EvaluateAsync<string?>("() => window.__lhXssExecuted ?? null");
        Assert.IsNull(fallbackXssFlag, "Lite Markdown fallback must escape HTML/script payloads.");
    }
}
