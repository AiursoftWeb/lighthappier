using Aiursoft.LightHappier.Models.ManageViewModels;
using Aiursoft.WebTools.Attributes;
using Microsoft.AspNetCore.Mvc;

namespace Aiursoft.LightHappier.Controllers;

/// <summary>
/// This controller is used to handle theme related actions like switch theme.
/// </summary>
[LimitPerMin]
public class ThemeController : ControllerBase
{
    public const string ThemeCookieKey = "prefer-dark";
    public const string FontSizeCookieKey = "font-size";
    public const string DefaultFontSize = "sm";

    private static readonly HashSet<string> ValidFontSizes = new(StringComparer.OrdinalIgnoreCase)
    {
        "xs",
        "sm",
        "md",
        "lg",
        "xl"
    };

    public static string NormalizeFontSize(string? fontSize)
    {
        if (!string.IsNullOrWhiteSpace(fontSize))
        {
            var trimmed = fontSize.Trim();
            if (ValidFontSizes.Contains(trimmed))
            {
                return trimmed.ToLowerInvariant();
            }
        }

        return DefaultFontSize;
    }

    [Route("api/switch-theme")]
    [HttpPost]
    public IActionResult SwitchTheme([FromBody]SwitchThemeViewModel model)
    {
        var preferDark = model.Theme == "dark";
        Response.Cookies.Append(
            key: ThemeCookieKey,
            value: preferDark.ToString(),
            new CookieOptions { Expires = DateTimeOffset.UtcNow.AddYears(1) }
        );
        return Ok();
    }

    [Route("api/switch-font-size")]
    [HttpPost]
    public IActionResult SwitchFontSize([FromBody]SwitchFontSizeViewModel? model)
    {
        if (model is null || !ModelState.IsValid)
        {
            return BadRequest(ModelState);
        }

        var trimmed = model.FontSize.Trim();
        if (!ValidFontSizes.Contains(trimmed))
        {
            return BadRequest(new { error = "Unsupported font size." });
        }

        var normalized = trimmed.ToLowerInvariant();
        Response.Cookies.Append(
            key: FontSizeCookieKey,
            value: normalized,
            new CookieOptions { Expires = DateTimeOffset.UtcNow.AddYears(1) }
        );
        return Ok(new { fontSize = normalized });
    }
}
