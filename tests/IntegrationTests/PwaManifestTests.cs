using Aiursoft.LightHappier.Configuration;
using Aiursoft.LightHappier.Controllers;
using Aiursoft.LightHappier.Services;
using Newtonsoft.Json.Linq;

namespace Aiursoft.LightHappier.Tests.IntegrationTests;

[TestClass]
public class PwaManifestTests : TestBase
{
    [TestMethod]
    public async Task HomeHeadIncludesPwaManifestAndStandaloneMetaTags()
    {
        var response = await Http.GetAsync("/");
        response.EnsureSuccessStatusCode();
        var html = await response.Content.ReadAsStringAsync();

        StringAssert.Contains(html, "rel=\"manifest\" href=\"/manifest.webmanifest\"");
        StringAssert.Contains(html, "name=\"apple-mobile-web-app-capable\" content=\"yes\"");
        StringAssert.Contains(html, "name=\"mobile-web-app-capable\" content=\"yes\"");
        StringAssert.Contains(html, "name=\"apple-mobile-web-app-status-bar-style\" content=\"black-translucent\"");
        StringAssert.Contains(html, "id=\"meta-theme-color\" content=\"#111827\"");
        StringAssert.Contains(html, "rel=\"apple-touch-icon\" sizes=\"180x180\" href=\"/apple-touch-icon.png\"");
    }

    [TestMethod]
    public async Task ManifestServesValidStandaloneJsonAndAllReferencedIconsExist()
    {
        using var scope = Server!.Services.CreateScope();
        var settings = scope.ServiceProvider.GetRequiredService<GlobalSettingsService>();
        var originalName = await settings.GetSettingValueAsync(SettingsMap.ProjectName);

        try
        {
            await settings.UpdateSettingAsync(SettingsMap.ProjectName, "Aiursoft LightHappier");

            var response = await Http.GetAsync("/manifest.webmanifest");
            response.EnsureSuccessStatusCode();
            Assert.AreEqual("application/manifest+json", response.Content.Headers.ContentType?.MediaType);

            var body = await response.Content.ReadAsStringAsync();
            var json = JObject.Parse(body);

            Assert.AreEqual("/", json["id"]?.Value<string>());
            Assert.AreEqual("Aiursoft LightHappier", json["name"]?.Value<string>());
            Assert.AreEqual("LightHappier", json["short_name"]?.Value<string>());
            Assert.AreEqual("/", json["start_url"]?.Value<string>());
            Assert.AreEqual("/", json["scope"]?.Value<string>());
            Assert.AreEqual("standalone", json["display"]?.Value<string>());
            Assert.AreEqual("#090d16", json["background_color"]?.Value<string>());
            Assert.AreEqual("#111827", json["theme_color"]?.Value<string>());

            var icons = json["icons"] as JArray;
            Assert.IsNotNull(icons);
            Assert.IsTrue(icons.Count >= 5, "Expected SVG, 96, 180, 192, 512, and maskable 512 icons.");

            var sizes = icons.Select(i => i["sizes"]?.Value<string>()).ToHashSet(StringComparer.OrdinalIgnoreCase);
            Assert.IsTrue(sizes.Contains("192x192"), "PWA manifest must include a 192x192 icon.");
            Assert.IsTrue(sizes.Contains("512x512"), "PWA manifest must include a 512x512 icon.");
            Assert.IsTrue(
                icons.Any(i => string.Equals(i["purpose"]?.Value<string>(), "maskable", StringComparison.OrdinalIgnoreCase)),
                "PWA manifest must include a maskable icon.");

            foreach (var icon in icons)
            {
                var src = icon["src"]?.Value<string>();
                var expectedType = icon["type"]?.Value<string>();
                Assert.IsFalse(string.IsNullOrWhiteSpace(src));

                var iconRes = await Http.GetAsync(src);
                iconRes.EnsureSuccessStatusCode();
                Assert.AreEqual(expectedType, iconRes.Content.Headers.ContentType?.MediaType, $"Unexpected MIME type for {src}");
                var bytes = await iconRes.Content.ReadAsByteArrayAsync();
                Assert.IsGreaterThan(100, bytes.Length, $"Icon {src} should not be empty.");
            }
        }
        finally
        {
            await settings.UpdateSettingAsync(SettingsMap.ProjectName, originalName);
        }
    }

    [TestMethod]
    public async Task ManifestReflectsCustomProjectNameAndLightThemeCookie()
    {
        using var scope = Server!.Services.CreateScope();
        var settings = scope.ServiceProvider.GetRequiredService<GlobalSettingsService>();
        var originalName = await settings.GetSettingValueAsync(SettingsMap.ProjectName);

        try
        {
            await settings.UpdateSettingAsync(SettingsMap.ProjectName, "PocketHappier");

            using var req = new HttpRequestMessage(HttpMethod.Get, "/manifest.webmanifest");
            req.Headers.Add("Cookie", $"{ThemeController.ThemeCookieKey}=False");
            var response = await Http.SendAsync(req);
            response.EnsureSuccessStatusCode();

            var json = JObject.Parse(await response.Content.ReadAsStringAsync());
            Assert.AreEqual("PocketHappier", json["name"]?.Value<string>());
            Assert.AreEqual("PocketHappier", json["short_name"]?.Value<string>());
            Assert.AreEqual("#f8fafc", json["background_color"]?.Value<string>());
            Assert.AreEqual("#ffffff", json["theme_color"]?.Value<string>());
        }
        finally
        {
            await settings.UpdateSettingAsync(SettingsMap.ProjectName, originalName);
        }
    }
}
