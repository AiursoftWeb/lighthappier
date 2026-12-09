using System.Net;
using System.Net.Sockets;
using Aiursoft.LightHappier.Authorization;
using Aiursoft.LightHappier.Entities;
using Aiursoft.LightHappier.Models.DashboardViewModels;
using Aiursoft.LightHappier.Services;
using Aiursoft.LightHappier.Services.Happier;
using Aiursoft.UiStack.Navigation;
using Aiursoft.WebTools.Attributes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;

namespace Aiursoft.LightHappier.Controllers;

[LimitPerMin]
public class DashboardController(
    SignInManager<User> signInManager,
    IAuthorizationService authorizationService,
    HappierService happierService) : Controller
{
    private static readonly string[] InternalHostSuffixes =
    [
        ".local",
        ".internal",
        ".lan",
        ".home.arpa",
        ".docker.internal",
        ".svc.cluster.local"
    ];

    [RenderInNavBar(
        NavGroupName = "Features",
        NavGroupOrder = 1,
        CascadedLinksGroupName = "Home",
        CascadedLinksIcon = "home",
        CascadedLinksOrder = 1,
        LinkText = "Index",
        LinkOrder = 1)]
    public async Task<IActionResult> Index()
    {
        var isAuthenticated = signInManager.IsSignedIn(User);
        var canTalk = false;
        var canManageSettings = false;
        var canReadRoles = false;

        if (isAuthenticated)
        {
            canTalk = (await authorizationService.AuthorizeAsync(User, AppPermissionNames.TalkWithHappier)).Succeeded;
            canManageSettings = (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanManageGlobalSettings)).Succeeded;
            canReadRoles = (await authorizationService.AuthorizeAsync(User, AppPermissionNames.CanReadRoles)).Succeeded;
        }

        var showLiveDiagnostics = isAuthenticated && (canTalk || canManageSettings);
        if (!showLiveDiagnostics)
        {
            return this.StackView(new IndexViewModel
            {
                IsAuthenticated = isAuthenticated,
                CanTalkWithHappier = canTalk,
                CanManageGlobalSettings = canManageSettings,
                CanReadRoles = canReadRoles,
                ShowLiveDiagnostics = false
            });
        }

        var status = await happierService.GetStatusAsync();
        return this.StackView(new IndexViewModel
        {
            IsAuthenticated = true,
            CanTalkWithHappier = canTalk,
            CanManageGlobalSettings = canManageSettings,
            CanReadRoles = canReadRoles,
            ShowLiveDiagnostics = true,
            HappierConfigured = status.Configured,
            EncryptionVariant = status.EncryptionVariant,
            HappierServerUrl = status.ServerUrl,
            IsCoLocatedInternalUrl = IsInternalOrLoopbackServerUrl(status.ServerUrl),
            DefaultDirectory = status.DefaultDirectory,
            DefaultBackend = status.DefaultBackend,
            DefaultPermissionMode = status.DefaultPermissionMode
        });
    }

    public static bool IsInternalOrLoopbackServerUrl(string? serverUrl)
    {
        if (string.IsNullOrWhiteSpace(serverUrl) ||
            !Uri.TryCreate(serverUrl.Trim(), UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            string.IsNullOrWhiteSpace(uri.Host))
        {
            return false;
        }

        if (uri.IsLoopback)
        {
            return true;
        }

        var host = uri.Host.Trim('[', ']');
        if (IPAddress.TryParse(host, out var ip))
        {
            return IsPrivateOrLoopbackIp(ip);
        }

        if (!host.Contains('.'))
        {
            return true;
        }

        return InternalHostSuffixes.Any(suffix => host.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsPrivateOrLoopbackIp(IPAddress ip)
    {
        if (IPAddress.IsLoopback(ip))
        {
            return true;
        }

        if (ip.IsIPv4MappedToIPv6)
        {
            ip = ip.MapToIPv4();
        }

        var bytes = ip.GetAddressBytes();
        if (ip.AddressFamily == AddressFamily.InterNetwork && bytes.Length == 4)
        {
            // 10.0.0.0/8, 127.0.0.0/8, 169.254.0.0/16, 172.16.0.0/12, 192.168.0.0/16, 100.64.0.0/10
            return bytes[0] == 10 ||
                   bytes[0] == 127 ||
                   (bytes[0] == 169 && bytes[1] == 254) ||
                   (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31) ||
                   (bytes[0] == 192 && bytes[1] == 168) ||
                   (bytes[0] == 100 && bytes[1] >= 64 && bytes[1] <= 127);
        }

        if (ip.AddressFamily == AddressFamily.InterNetworkV6 && bytes.Length == 16)
        {
            // fc00::/7 (ULA) or fe80::/10 (Link-local)
            return (bytes[0] & 0xFE) == 0xFC ||
                   (bytes[0] == 0xFE && (bytes[1] & 0xC0) == 0x80);
        }

        return false;
    }
}
