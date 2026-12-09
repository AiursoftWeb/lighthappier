using Aiursoft.LightHappier.Authorization;
using Aiursoft.LightHappier.Configuration;
using Aiursoft.LightHappier.Entities;
using Aiursoft.LightHappier.Models.HomeViewModels;
using Aiursoft.LightHappier.Services;
using Aiursoft.LightHappier.Services.Authentication;
using Aiursoft.LightHappier.Services.Happier;
using Aiursoft.WebTools.Attributes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Newtonsoft.Json;

namespace Aiursoft.LightHappier.Controllers;

[LimitPerMin]
public class HomeController(
    SignInManager<User> signInManager,
    IAuthorizationService authorizationService,
    GlobalSettingsService globalSettingsService,
    HappierService happierService) : Controller
{
    public async Task<IActionResult> Index()
    {
        var projectName = await globalSettingsService.GetSettingValueAsync(SettingsMap.ProjectName);
        var isAuthenticated = signInManager.IsSignedIn(User);
        var canTalk = false;
        var displayName = string.Empty;

        if (isAuthenticated)
        {
            var authResult = await authorizationService.AuthorizeAsync(User, AppPermissionNames.TalkWithHappier);
            canTalk = authResult.Succeeded;
            displayName = User.Claims.FirstOrDefault(c => c.Type == UserClaimsPrincipalFactory.DisplayNameClaimType)?.Value
                          ?? User.Identity?.Name
                          ?? "User";
        }

        var status = await happierService.GetStatusAsync();
        var themeCookie = Request.Cookies[ThemeController.ThemeCookieKey];
        var preferDark = themeCookie is null || string.Equals(themeCookie, true.ToString(), StringComparison.OrdinalIgnoreCase);
        var fontSize = ThemeController.NormalizeFontSize(Request.Cookies[ThemeController.FontSizeCookieKey]);

        var model = new IndexViewModel
        {
            AppName = string.IsNullOrWhiteSpace(projectName) ? "LightHappier" : projectName,
            IsAuthenticated = isAuthenticated,
            CanTalkWithHappier = canTalk,
            UserDisplayName = displayName,
            HappierConfigured = status.Configured,
            HappierServerUrl = status.ServerUrl,
            DefaultDirectory = status.DefaultDirectory,
            DefaultBackend = status.DefaultBackend,
            DefaultPermissionMode = status.DefaultPermissionMode,
            PreferDarkTheme = preferDark,
            FontSize = fontSize
        };

        return View(model);
    }

    [AllowAnonymous]
    [HttpGet("/manifest.webmanifest")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> Manifest()
    {
        var projectName = await globalSettingsService.GetSettingValueAsync(SettingsMap.ProjectName);
        var appName = string.IsNullOrWhiteSpace(projectName) ? "LightHappier" : projectName.Trim();
        var compactCandidate = appName.StartsWith("Aiursoft ", StringComparison.OrdinalIgnoreCase) && appName.Length > 14
            ? appName["Aiursoft ".Length..].Trim()
            : appName;
        var shortName = compactCandidate.Length <= 24 ? compactCandidate : compactCandidate[..24];
        var themeCookie = Request.Cookies[ThemeController.ThemeCookieKey];
        var preferDark = themeCookie is null || string.Equals(themeCookie, true.ToString(), StringComparison.OrdinalIgnoreCase);

        var manifest = new
        {
            id = "/",
            name = appName,
            short_name = shortName,
            description = "Ultra-lightweight web console for Happier sessions over mobile and low-bandwidth links.",
            start_url = "/",
            scope = "/",
            display = "standalone",
            orientation = "any",
            background_color = preferDark ? "#090d16" : "#f8fafc",
            theme_color = preferDark ? "#111827" : "#ffffff",
            icons = new object[]
            {
                new { src = "/favicon.svg", sizes = "any", type = "image/svg+xml", purpose = "any" },
                new { src = "/favicon-96x96.png", sizes = "96x96", type = "image/png", purpose = "any" },
                new { src = "/apple-touch-icon.png", sizes = "180x180", type = "image/png", purpose = "any" },
                new { src = "/icon-192.png", sizes = "192x192", type = "image/png", purpose = "any" },
                new { src = "/icon-512.png", sizes = "512x512", type = "image/png", purpose = "any" },
                new { src = "/icon-maskable-512.png", sizes = "512x512", type = "image/png", purpose = "maskable" }
            }
        };

        return Content(
            JsonConvert.SerializeObject(manifest, Formatting.Indented),
            "application/manifest+json; charset=utf-8");
    }
}
