using System.Text.RegularExpressions;
using Aiursoft.LightHappier.Configuration;
using Aiursoft.LightHappier.Services;
using static Microsoft.Playwright.Assertions;

namespace Aiursoft.LightHappier.Tests.BrowserTests;

[TestClass]
public class DashboardGuideBrowserTests : BrowserTestBase
{
    protected override string[] ServerArguments => ["AppSettings:AuthProvider=Local", "Happier:ServerUrl="];
    [TestMethod]
    public async Task DashboardRendersTopologyDiagramSetupGuideAndAdminLiveChecks()
    {
        await Page.SetViewportSizeAsync(1440, 1080);

        var unauthResponse = await Page.GotoAsync("/Dashboard/Index");
        Assert.IsNotNull(unauthResponse);
        Assert.IsTrue(unauthResponse.Ok, $"/Dashboard/Index returned HTTP {unauthResponse.Status}");

        await Expect(Page.Locator("h1.display-4")).ToBeVisibleAsync();
        await Expect(Page.Locator("#lh-live-readiness")).ToHaveCountAsync(0);
        await Expect(Page.Locator("#lh-topology-section")).ToBeVisibleAsync();
        await Expect(Page.Locator("#lh-setup-steps")).ToBeVisibleAsync();
        await Expect(Page.Locator("#lh-pro-tips")).ToBeVisibleAsync();

        var diagram = Page.Locator("#lh-topology-diagram");
        await Expect(diagram).ToBeVisibleAsync();
        await Expect(diagram).ToHaveJSPropertyAsync("complete", true);
        var naturalWidth = await diagram.EvaluateAsync<int>("img => img.naturalWidth");
        Assert.IsTrue(naturalWidth >= 1000, $"Expected topology.svg naturalWidth >= 1000, got {naturalWidth}.");

        var publicKey = Convert.ToBase64String(new byte[32]);
        var machineKey = Convert.ToBase64String(Enumerable.Repeat((byte)9, 32).ToArray());
        using (var scope = Server!.Services.CreateScope())
        {
            var settings = scope.ServiceProvider.GetRequiredService<GlobalSettingsService>();
            await settings.UpdateSettingAsync(SettingsMap.HappierServerUrl, "http://happier:3005");
            await settings.UpdateSettingAsync(
                SettingsMap.HappierAccessKeyJson,
                $$$"""{"token":"tok-browser-test","encryption":{"publicKey":"{{{publicKey}}}","machineKey":"{{{machineKey}}}"}}""");
        }

        await Page.GotoAsync("/Account/Login?returnUrl=%2FDashboard%2FIndex");
        var form = Page.Locator("form").Filter(new() { Has = Page.Locator("#EmailOrUserName") });
        await form.Locator("#EmailOrUserName").FillAsync("admin@default.com");
        await form.Locator("#Password").FillAsync("Admin@123456!");
        await form.Locator("button[type=submit]").ClickAsync();
        await Expect(Page).ToHaveURLAsync(new Regex("/Dashboard/Index$", RegexOptions.IgnoreCase));

        await Expect(Page.Locator("#lh-live-readiness")).ToBeVisibleAsync();
        await Expect(Page.Locator("#lh-check-relay")).ToContainTextAsync("Local / Co-located");
        await Expect(Page.Locator("#lh-check-credentials")).ToContainTextAsync("Configured (dataKey)");
        await Expect(Page.Locator("#lh-check-access")).ToContainTextAsync("TalkWithHappier");

        var previewDir = Environment.GetEnvironmentVariable("LIGHTHAPPIER_DASHBOARD_PREVIEW_DIR");
        if (!string.IsNullOrWhiteSpace(previewDir))
        {
            Directory.CreateDirectory(previewDir);
            await Page.ScreenshotAsync(new()
            {
                Path = Path.Combine(previewDir, "dashboard-guide-light.png"),
                FullPage = true
            });
        }

        await Page.EvaluateAsync("""
            async () => {
                await fetch('/api/switch-theme', {
                    method: 'POST',
                    headers: { 'Content-Type': 'application/json' },
                    body: JSON.stringify({ theme: 'dark' })
                });
            }
            """);
        await Page.ReloadAsync();
        await Expect(Page.Locator("#lh-topology-diagram")).ToHaveJSPropertyAsync("complete", true);

        if (!string.IsNullOrWhiteSpace(previewDir))
        {
            await Page.ScreenshotAsync(new()
            {
                Path = Path.Combine(previewDir, "dashboard-guide-dark.png"),
                FullPage = true
            });
        }
    }
}
