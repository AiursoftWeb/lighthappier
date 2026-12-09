namespace Aiursoft.LightHappier.Models.HomeViewModels;

public class IndexViewModel
{
    public string AppName { get; init; } = "LightHappier";

    public bool IsAuthenticated { get; init; }

    public bool CanTalkWithHappier { get; init; }

    public string UserDisplayName { get; init; } = string.Empty;

    public bool HappierConfigured { get; init; }

    public string HappierServerUrl { get; init; } = string.Empty;

    public string DefaultDirectory { get; init; } = "/home/anduin";

    public string DefaultBackend { get; init; } = "agy";

    public string DefaultPermissionMode { get; init; } = "yolo";

    public bool PreferDarkTheme { get; init; } = true;

    public string FontSize { get; init; } = "sm";
}
