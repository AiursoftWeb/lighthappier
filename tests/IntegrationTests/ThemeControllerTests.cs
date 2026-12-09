using System.Net;
using Aiursoft.LightHappier.Models.ManageViewModels;

namespace Aiursoft.LightHappier.Tests.IntegrationTests;

[TestClass]
public class ThemeControllerTests : TestBase
{
    [TestMethod]
    public async Task TestSwitchTheme()
    {
        var model = new SwitchThemeViewModel { Theme = "dark" };
        var response = await Http.PostAsJsonAsync("/api/switch-theme", model);
        response.EnsureSuccessStatusCode();

        // Verify cookie
        var cookies = response.Headers.GetValues("Set-Cookie");
        Assert.IsTrue(cookies.Any(c => c.Contains("prefer-dark=True")));
    }

    [TestMethod]
    [DataRow("xs", "xs")]
    [DataRow("sm", "sm")]
    [DataRow("md", "md")]
    [DataRow("lg", "lg")]
    [DataRow("xl", "xl")]
    [DataRow("LG", "lg")]
    public async Task TestSwitchFontSize(string input, string expectedNormalized)
    {
        var model = new SwitchFontSizeViewModel { FontSize = input };
        var response = await Http.PostAsJsonAsync("/api/switch-font-size", model);
        response.EnsureSuccessStatusCode();

        var cookies = response.Headers.GetValues("Set-Cookie");
        Assert.IsTrue(cookies.Any(c => c.Contains($"font-size={expectedNormalized}")));
    }

    [TestMethod]
    public async Task TestSwitchFontSizeRejectsUnknownValue()
    {
        var model = new SwitchFontSizeViewModel { FontSize = "huge" };
        var response = await Http.PostAsJsonAsync("/api/switch-font-size", model);
        Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [TestMethod]
    public async Task TestHomePageUsesSmallFontSizeByDefaultAndHonorsCookie()
    {
        var defaultHtml = await (await Http.GetAsync("/")).Content.ReadAsStringAsync();
        StringAssert.Contains(defaultHtml, "data-font-size=\"sm\"");

        using var xlRequest = new HttpRequestMessage(HttpMethod.Get, "/");
        xlRequest.Headers.Add("Cookie", "font-size=xl");
        var xlHtml = await (await Http.SendAsync(xlRequest)).Content.ReadAsStringAsync();
        StringAssert.Contains(xlHtml, "data-font-size=\"xl\"");

        using var invalidRequest = new HttpRequestMessage(HttpMethod.Get, "/");
        invalidRequest.Headers.Add("Cookie", "font-size=invalid");
        var fallbackHtml = await (await Http.SendAsync(invalidRequest)).Content.ReadAsStringAsync();
        StringAssert.Contains(fallbackHtml, "data-font-size=\"sm\"");
    }
}
