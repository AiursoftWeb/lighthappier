using Aiursoft.UiStack.Layout;

namespace Aiursoft.LightHappier.Models.DashboardViewModels;

public class IndexViewModel : UiStackLayoutViewModel
{
    public IndexViewModel()
    {
        PageTitle = "Dashboard";
    }

    public bool IsAuthenticated { get; init; }

    public bool CanTalkWithHappier { get; init; }

    public bool CanManageGlobalSettings { get; init; }

    public bool CanReadRoles { get; init; }

    public bool ShowLiveDiagnostics { get; init; }

    public bool HappierConfigured { get; init; }

    public string EncryptionVariant { get; init; } = "unconfigured";

    public string HappierServerUrl { get; init; } = string.Empty;

    public bool IsCoLocatedInternalUrl { get; init; }

    public string DefaultDirectory { get; init; } = string.Empty;

    public string DefaultBackend { get; init; } = string.Empty;

    public string DefaultPermissionMode { get; init; } = string.Empty;
}
