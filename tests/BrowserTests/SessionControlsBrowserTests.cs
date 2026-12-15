using System.Text.RegularExpressions;
using Aiursoft.LightHappier.Tests.FakeRelay;
using Newtonsoft.Json.Linq;
using static Microsoft.Playwright.Assertions;

namespace Aiursoft.LightHappier.Tests.BrowserTests;

[TestClass]
public class SessionControlsBrowserTests : BrowserTestBase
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

    private void SeedAgyControlsOnActiveSession()
    {
        var active = _fakeRelay!.GetSession("sess-active");
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        active.PlainMetadata["sessionConfigOptionsV1"] = new JObject
        {
            ["v"] = 1,
            ["provider"] = "agy",
            ["updatedAt"] = now,
            ["configOptions"] = new JArray
            {
                new JObject
                {
                    ["id"] = "thought_level",
                    ["name"] = "Thinking",
                    ["category"] = "thought_level",
                    ["type"] = "select",
                    ["currentValue"] = "medium",
                    ["options"] = new JArray
                    {
                        new JObject { ["value"] = "low", ["name"] = "Low" },
                        new JObject { ["value"] = "medium", ["name"] = "Medium" },
                        new JObject { ["value"] = "high", ["name"] = "High" }
                    }
                }
            }
        };
        active.PlainMetadata["sessionModesV1"] = new JObject
        {
            ["v"] = 1,
            ["provider"] = "agy",
            ["updatedAt"] = now,
            ["currentModeId"] = "build",
            ["availableModes"] = new JArray
            {
                new JObject { ["id"] = "build", ["name"] = "Build" },
                new JObject { ["id"] = "plan", ["name"] = "Plan" }
            }
        };
        active.MetadataVersion++;
    }

    [TestMethod]
    public async Task RuntimePopoverSwitchesThoughtLevelSessionModePermissionAndSpawnOverridesWork()
    {
        SeedAgyControlsOnActiveSession();
        await Page.SetViewportSizeAsync(1280, 820);
        await SignInAsAdminAsync();

        // 1. Header pill shows model label ("Neon") AND thinking badge ("Medium")
        await Expect(Page.Locator("#chat-model-label")).ToHaveTextAsync("Neon");
        await Expect(Page.Locator("#chat-effort-badge")).ToBeVisibleAsync();
        await Expect(Page.Locator("#chat-effort-badge")).ToHaveTextAsync("Medium");

        // 2. Open runtime popover and switch Thinking: Medium -> High
        await Page.Locator("#btn-model-picker").ClickAsync();
        var menu = Page.Locator("#model-picker-menu");
        await Expect(menu).ToBeVisibleAsync();
        await menu.Locator("[data-config-option-id='thought_level'][data-config-option-value='high']").ClickAsync();
        await Expect(Page.Locator("#chat-effort-badge")).ToHaveTextAsync("High");

        // 3. Switch Session Mode: Build -> Plan
        await Page.Locator("#btn-model-picker").ClickAsync();
        await menu.Locator("[data-session-mode-option='plan']").ClickAsync();

        // 4. Switch Permission Mode: yolo -> safe-yolo
        await Page.Locator("#btn-model-picker").ClickAsync();
        await menu.Locator("[data-permission-mode-option='safe-yolo']").ClickAsync();

        // 5. Verify Session Details (ⓘ) popover reflects updated Thinking, Session Mode, and Permission Mode
        await Page.Locator("#btn-session-info").ClickAsync();
        await Expect(Page.Locator("#session-info-popover")).ToBeVisibleAsync();
        await Expect(Page.Locator("#info-effort")).ToHaveTextAsync("High");
        await Expect(Page.Locator("#info-mode")).ToHaveTextAsync("Plan");
        await Expect(Page.Locator("#info-permission")).ToHaveTextAsync("safe-yolo");
        await Page.Locator("#btn-session-info").ClickAsync();

        // 6. Open New Session dialog -> agy exposes Thinking & Session Mode dropdowns and submits them
        await Page.Locator("#btn-new-session").ClickAsync();
        await Expect(Page.Locator("#spawn-dialog")).ToBeVisibleAsync();
        await Expect(Page.Locator("#spawn-effort-field")).ToBeVisibleAsync();
        await Expect(Page.Locator("#spawn-mode-field")).ToBeVisibleAsync();
        await Page.Locator("#spawn-effort").SelectOptionAsync("high");
        await Page.Locator("#spawn-mode").SelectOptionAsync("plan");
        await Page.Locator("#btn-submit-spawn").ClickAsync();
        await Expect(Page.Locator("#spawn-dialog")).Not.ToBeVisibleAsync();

        Assert.IsTrue(_fakeRelay!.RpcCalls.TryDequeue(out var spawnRpc));
        Assert.AreEqual("plan", spawnRpc!.DecryptedParams?["agentModeId"]?.Value<string>());
        Assert.AreEqual(
            "high",
            spawnRpc.DecryptedParams?["sessionConfigOptionOverrides"]?["overrides"]?["thought_level"]?["value"]?.Value<string>());
    }

    [TestMethod]
    public async Task RuntimeControlsPopoverHasZeroHorizontalOverflowAcrossMobileAndDesktop()
    {
        SeedAgyControlsOnActiveSession();

        await Page.SetViewportSizeAsync(320, 568);
        await SignInAsAdminAsync();
        await Page.Locator("[data-session-id='sess-active']").ClickAsync();
        await Expect(Page.Locator("#chat-effort-badge")).ToHaveTextAsync("Medium");
        await AssertNoHorizontalOverflowAsync("320x568 chat header with effort badge");

        await Page.Locator("#btn-model-picker").ClickAsync();
        await Expect(Page.Locator("#model-picker-menu")).ToBeVisibleAsync();
        await AssertNoHorizontalOverflowAsync("320x568 runtime controls popover");
        await Page.Locator("#btn-model-picker").ClickAsync();

        await Page.SetViewportSizeAsync(390, 844);
        await Page.Locator("#btn-model-picker").ClickAsync();
        await Expect(Page.Locator("#model-picker-menu")).ToBeVisibleAsync();
        await AssertNoHorizontalOverflowAsync("390x844 runtime controls popover");
        await Page.Locator("#btn-model-picker").ClickAsync();

        await Page.SetViewportSizeAsync(1440, 900);
        await Page.Locator("#btn-model-picker").ClickAsync();
        await Expect(Page.Locator("#model-picker-menu")).ToBeVisibleAsync();
        await AssertNoHorizontalOverflowAsync("1440x900 runtime controls popover");
    }
}
