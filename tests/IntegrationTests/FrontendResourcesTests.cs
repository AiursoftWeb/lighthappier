using System.Net;
using System.Text.RegularExpressions;
using Aiursoft.LightHappier.Services.Happier;

namespace Aiursoft.LightHappier.Tests.IntegrationTests;

[TestClass]
public class FrontendResourcesTests : TestBase
{
    protected override string[] ServerArguments =>
        ["--applicationName", typeof(Startup).Assembly.GetName().Name!];

    [TestMethod]
    [DataRow("css/app.css", "text/css")]
    [DataRow("js/app.js", "text/javascript")]
    [DataRow("fonts/poppins-latin-400-normal.woff2", "font/woff2")]
    [DataRow("img/flags/cn.png", "image/png")]
    public async Task ServesApplicationUiStackAssets(string path, string contentType)
    {
        var response = await Http.GetAsync($"/node_modules/@aiursoft/uistack/dist/{path}");
        response.EnsureSuccessStatusCode();
        Assert.AreEqual(contentType, response.Content.Headers.ContentType?.MediaType);
        Assert.IsGreaterThan(0, (await response.Content.ReadAsByteArrayAsync()).Length);
    }

    [TestMethod]
    public async Task ServesSharedMarkdownUiBundle()
    {
        var response = await Http.GetAsync("/node_modules/@aiursoft/uistack-markdown-ui/dist/index.global.js");
        response.EnsureSuccessStatusCode();
        Assert.AreEqual("text/javascript", response.Content.Headers.ContentType?.MediaType);
        Assert.IsGreaterThan(0, (await response.Content.ReadAsByteArrayAsync()).Length);
    }

    [TestMethod]
    [DataRow("clickable-row.js")]
    [DataRow("auto-submit.js")]
    [DataRow("file-upload.js")]
    [DataRow("jobs.js")]
    [DataRow("delete-account.js")]
    [DataRow("system.js")]
    public async Task ServesExternalizedCommonScripts(string scriptName)
    {
        var response = await Http.GetAsync($"/scripts/{scriptName}");
        response.EnsureSuccessStatusCode();
        Assert.AreEqual("text/javascript", response.Content.Headers.ContentType?.MediaType);
        Assert.IsGreaterThan(0, (await response.Content.ReadAsByteArrayAsync()).Length);
    }

    [TestMethod]
    public async Task ServesBundledLightHappierAssetsAndBlocksRawSourcesAndLegacyPaths()
    {
        var cssResponse = await Http.GetAsync("/styles/lighthappier.min.css");
        cssResponse.EnsureSuccessStatusCode();
        Assert.AreEqual("text/css", cssResponse.Content.Headers.ContentType?.MediaType);
        var css = await cssResponse.Content.ReadAsStringAsync();
        Assert.Contains("--bg-canvas:", css);
        Assert.Contains("@media (max-width: 859px)", css);
        Assert.Contains("env(safe-area-inset-top, 0px)", css);

        var jsResponse = await Http.GetAsync("/scripts/lighthappier.min.js");
        jsResponse.EnsureSuccessStatusCode();
        Assert.AreEqual("text/javascript", jsResponse.Content.Headers.ContentType?.MediaType);
        var js = await jsResponse.Content.ReadAsStringAsync();
        Assert.StartsWith("(() => {", js);
        Assert.Contains("\"use strict\";", js);
        Assert.DoesNotContain("\nimport ", js);
        Assert.DoesNotContain("\nexport ", js);

        string[] expectedModules =
        [
            "context.mjs",
            "api.mjs",
            "markdown.mjs",
            "badges.mjs",
            "session-model.mjs",
            "popovers.mjs",
            "session-list.mjs",
            "model-picker.mjs",
            "spawn-dialog.mjs",
            "chat-sync.mjs",
            "main.mjs"
        ];
        foreach (var moduleName in expectedModules)
        {
            Assert.Contains($"// --- {moduleName} ---", js);
        }

        string[] nonExposedPaths =
        [
            "/Frontend/scripts/main.mjs",
            "/Frontend/styles/01-tokens-and-base.css",
            "/scripts/lighthappier.js",
            "/styles/lighthappier.css"
        ];
        foreach (var path in nonExposedPaths)
        {
            var resp = await Http.GetAsync(path);
            Assert.AreEqual(HttpStatusCode.NotFound, resp.StatusCode, $"Expected 404 for {path}.");
        }
    }

    [TestMethod]
    public async Task AuthenticatedConsoleRendersVersionedBundleUrlsAndAllFourSplitChineseViews()
    {
        await LoginAsAdmin();

        using var request = new HttpRequestMessage(HttpMethod.Get, "/");
        request.Headers.AcceptLanguage.ParseAdd("zh-CN,zh;q=0.9");
        var response = await Http.SendAsync(request);
        response.EnsureSuccessStatusCode();
        var rawHtml = await response.Content.ReadAsStringAsync();
        var html = WebUtility.HtmlDecode(rawHtml);

        Assert.Contains("<html lang=\"zh\"", html);

        var cssMatch = Regex.Match(rawHtml, @"href=""(/styles/lighthappier\.min\.css\?v=[^""]+)""");
        var jsMatch = Regex.Match(rawHtml, @"src=""(/scripts/lighthappier\.min\.js\?v=[^""]+)""");
        Assert.IsTrue(cssMatch.Success, "Expected cache-busted /styles/lighthappier.min.css?v=... link.");
        Assert.IsTrue(jsMatch.Success, "Expected cache-busted /scripts/lighthappier.min.js?v=... script.");

        (await Http.GetAsync(cssMatch.Groups[1].Value)).EnsureSuccessStatusCode();
        (await Http.GetAsync(jsMatch.Groups[1].Value)).EnsureSuccessStatusCode();

        // Index.cshtml localized strings
        Assert.Contains("筛选会话...", html);
        Assert.Contains("加载更早的消息", html);
        Assert.Contains("发送", html);

        // _Popovers.cshtml localized strings
        Assert.Contains("切换主题", html);
        Assert.Contains("置顶会话", html);
        Assert.Contains("标记为未读", html);
        Assert.Contains("刷新消息", html);

        // _Dialogs.cshtml localized strings
        Assert.Contains("新建 Happier 会话", html);
        Assert.Contains("工作区目录", html);
        Assert.Contains("代理后端", html);
        Assert.Contains("权限模式", html);
        Assert.Contains("创建会话", html);

        // _LocalizationData.cshtml localized data-* attributes
        Assert.Contains("data-section-pinned=\"已固定\"", html);
        Assert.Contains("data-status-thinking=\"工作中\"", html);
        Assert.Contains("data-status-ready=\"待审核\"", html);
        Assert.Contains("data-unpin-session=\"取消固定会话\"", html);
    }

    [TestMethod]
    public void HappierScopedServicesResolveCleanlyAcrossIndependentScopes()
    {
        Assert.IsNotNull(Server);

        using var scopeA = Server.Services.CreateScope();
        using var scopeB = Server.Services.CreateScope();

        Type[] serviceTypes =
        [
            typeof(HappierService),
            typeof(HappierConfigResolver),
            typeof(HappierRelayHttpClient),
            typeof(HappierSocketRpcClient),
            typeof(HappierPinSettingsService),
            typeof(HappierMetadataService),
            typeof(HappierSessionProjector),
            typeof(HappierLifecycleService)
        ];

        foreach (var serviceType in serviceTypes)
        {
            var a1 = scopeA.ServiceProvider.GetRequiredService(serviceType);
            var a2 = scopeA.ServiceProvider.GetRequiredService(serviceType);
            var b1 = scopeB.ServiceProvider.GetRequiredService(serviceType);

            Assert.AreSame(a1, a2, $"{serviceType.Name} must share its instance within the same DI scope.");
            Assert.AreNotSame(a1, b1, $"{serviceType.Name} must be isolated across distinct DI scopes.");
        }
    }
}
