using System.Text.RegularExpressions;
using static Microsoft.Playwright.Assertions;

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

        // Verify zero UiStack assets were requested by the handcrafted console
        Assert.IsFalse(
            homeAssetPaths.Any(p => p.StartsWith("/node_modules/@aiursoft/uistack/", StringComparison.OrdinalIgnoreCase)),
            "Home console must not load any UiStack framework assets.");

        // 1. Session list & auto-selected active session
        await Expect(Page.Locator("#session-list .session-item").First).ToContainTextAsync("Build Aiursoft.LightHappier");
        await Expect(Page.Locator("#chat-title")).ToHaveTextAsync("Build Aiursoft.LightHappier");

        // 2. Last N messages, collapsed tool summary, and <options> chips
        await Expect(Page.Locator(".tool-pill-line")).ToContainTextAsync("run_command ×2");
        var runTestsChip = Page.Locator(".option-chip", new() { HasTextString = "Run tests" });
        await Expect(runTestsChip).ToBeVisibleAsync();

        var screenshotTarget = Environment.GetEnvironmentVariable("LIGHTHAPPIER_SAVE_SCREENSHOT_PATH");
        if (!string.IsNullOrWhiteSpace(screenshotTarget))
        {
            await Page.ScreenshotAsync(new() { Path = screenshotTarget });
        }

        // 3. Tapping an <options> chip sends a message immediately
        await runTestsChip.ClickAsync();
        await Expect(Page.Locator(".msg-row-user .msg-bubble").Last).ToHaveTextAsync("Run tests");

        // 4. Spawning a new session via the dialog modal
        await Page.Locator("#btn-new-session").ClickAsync();
        await Expect(Page.Locator("#spawn-dialog")).ToBeVisibleAsync();
        await Expect(Page.Locator("#spawn-machine option").First).ToContainTextAsync("proart-worker");

        await Page.Locator("#spawn-directory").FillAsync("/home/anduin/new-work");
        await Page.Locator("#spawn-initial-msg").FillAsync("Hello from Playwright!");
        await Page.Locator("#btn-submit-spawn").ClickAsync();

        await Expect(Page.Locator("#chat-title")).ToContainTextAsync("Spawned in new-work");
        await Expect(Page.Locator(".msg-row-user .msg-bubble").First).ToHaveTextAsync("Hello from Playwright!");
    }
}
