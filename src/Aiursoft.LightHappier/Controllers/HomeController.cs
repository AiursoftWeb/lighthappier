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
            PreferDarkTheme = preferDark
        };

        return View(model);
    }
}
