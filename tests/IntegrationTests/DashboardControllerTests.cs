using System.Net;
using Aiursoft.LightHappier.Configuration;
using Aiursoft.LightHappier.Controllers;
using Aiursoft.LightHappier.Services;

namespace Aiursoft.LightHappier.Tests.IntegrationTests;

[TestClass]
public class DashboardControllerTests : TestBase
{
    protected override string[] ServerArguments => ["Happier:ServerUrl="];

    private async Task SetGlobalSettingAsync(string key, string value)
    {
        using var scope = Server!.Services.CreateScope();
        var settings = scope.ServiceProvider.GetRequiredService<GlobalSettingsService>();
        await settings.UpdateSettingAsync(key, value);
    }
    [TestMethod]
    public void IsInternalOrLoopbackServerUrl_ClassifiesPublicAndInternalUrlsAccurately()
    {
        string[] internalUrls =
        [
            "http://127.0.0.1:3005",
            "http://localhost:3005",
            "http://[::1]:3005",
            "http://happier:3005",
            "http://happier_relay:3005",
            "http://10.12.0.5:3005",
            "http://172.18.0.4:3005",
            "http://192.168.50.10:3005",
            "http://100.88.1.2:3005",
            "http://[fd12:3456::1]:3005",
            "http://happier.docker.internal:3005",
            "http://happier.default.svc.cluster.local:3005",
            "http://relay.local:3005"
        ];

        foreach (var url in internalUrls)
        {
            Assert.IsTrue(
                DashboardController.IsInternalOrLoopbackServerUrl(url),
                $"Expected internal/co-located URL classification for '{url}'.");
        }

        string?[] externalOrInvalidUrls =
        [
            "https://happier.aiursoft.com",
            "https://relay.example.com:3005",
            "http://8.8.8.8:3005",
            "http://172.32.0.1:3005",
            "http://100.128.0.1:3005",
            "",
            null,
            "not-a-url",
            "ftp://happier:3005"
        ];

        foreach (var url in externalOrInvalidUrls)
        {
            Assert.IsFalse(
                DashboardController.IsInternalOrLoopbackServerUrl(url),
                $"Expected external/invalid URL classification for '{url}'.");
        }
    }

    [TestMethod]
    public async Task GetIndex_Unauthenticated_ShowsGuideAndTopologyWithoutLeakingLiveConfig()
    {
        await SetGlobalSettingAsync(SettingsMap.HappierServerUrl, "http://private-relay-node:3005");

        var response = await Http.GetAsync("/Dashboard/Index");
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync();

        StringAssert.Contains(html, "id=\"lh-topology-section\"");
        StringAssert.Contains(html, "/images/topology.svg");
        StringAssert.Contains(html, "id=\"lh-setup-steps\"");
        StringAssert.Contains(html, "id=\"lh-pro-tips\"");
        Assert.IsFalse(html.Contains("id=\"lh-live-readiness\"", StringComparison.Ordinal));
        Assert.IsFalse(html.Contains("private-relay-node", StringComparison.Ordinal));

        var svgResponse = await Http.GetAsync("/images/topology.svg");
        Assert.AreEqual(HttpStatusCode.OK, svgResponse.StatusCode);
        var svgText = await svgResponse.Content.ReadAsStringAsync();
        StringAssert.Contains(svgText, "LightHappier Deployment Topology");
    }

    [TestMethod]
    public async Task GetIndex_SignedInUnprivilegedUser_ShowsPermissionNoticeWithoutLeakingLiveConfig()
    {
        await SetGlobalSettingAsync(SettingsMap.HappierServerUrl, "http://private-relay-node:3005");

        await RegisterAndLoginAsync();

        var response = await Http.GetAsync("/Dashboard/Index");
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync();

        StringAssert.Contains(html, "id=\"lh-permission-notice\"");
        Assert.IsFalse(html.Contains("id=\"lh-live-readiness\"", StringComparison.Ordinal));
        Assert.IsFalse(html.Contains("private-relay-node", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task GetIndex_SignedInAdmin_ReflectsRelayTopologyAndCredentialReadiness()
    {
        await SetGlobalSettingAsync(SettingsMap.HappierServerUrl, "https://happier.aiursoft.com");
        await SetGlobalSettingAsync(SettingsMap.HappierAccessKeyJson, string.Empty);
        await LoginAsAdmin();

        var initialResponse = await Http.GetAsync("/Dashboard/Index");
        Assert.AreEqual(HttpStatusCode.OK, initialResponse.StatusCode);
        var initialHtml = await initialResponse.Content.ReadAsStringAsync();

        StringAssert.Contains(initialHtml, "id=\"lh-live-readiness\"");
        StringAssert.Contains(initialHtml, "External WAN URL");
        StringAssert.Contains(initialHtml, "Not Configured");

        var publicKey = Convert.ToBase64String(new byte[32]);
        var machineKey = Convert.ToBase64String(Enumerable.Repeat((byte)7, 32).ToArray());
        var accessKeyJson =
            $$$"""{"token":"secret-bearer-token-xyz","encryption":{"publicKey":"{{{publicKey}}}","machineKey":"{{{machineKey}}}"}}""";

        await SetGlobalSettingAsync(SettingsMap.HappierServerUrl, "http://happier_relay:3005");
        await SetGlobalSettingAsync(SettingsMap.HappierAccessKeyJson, accessKeyJson);

        var readyResponse = await Http.GetAsync("/Dashboard/Index");
        Assert.AreEqual(HttpStatusCode.OK, readyResponse.StatusCode);
        var readyHtml = await readyResponse.Content.ReadAsStringAsync();

        StringAssert.Contains(readyHtml, "Local / Co-located");
        StringAssert.Contains(readyHtml, "http://happier_relay:3005");
        StringAssert.Contains(readyHtml, "Configured (dataKey)");
        Assert.IsFalse(readyHtml.Contains("secret-bearer-token-xyz", StringComparison.Ordinal));
        Assert.IsFalse(readyHtml.Contains(machineKey, StringComparison.Ordinal));
    }
}
