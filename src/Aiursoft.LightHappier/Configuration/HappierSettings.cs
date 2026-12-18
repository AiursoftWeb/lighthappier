namespace Aiursoft.LightHappier.Configuration;

public class HappierSettings
{
    public string ServerUrl { get; set; } = "https://happier.aiursoft.com";

    public string AccessKeyJson { get; set; } = string.Empty;

    public string Token { get; set; } = string.Empty;

    public string MachineKey { get; set; } = string.Empty;

    public string PublicKey { get; set; } = string.Empty;

    public string LegacySecret { get; set; } = string.Empty;

    public string DefaultMachineId { get; set; } = string.Empty;

    public string DefaultDirectory { get; set; } = "/home/anduin";

    public string DefaultBackend { get; set; } = "agy";

    public string DefaultPermissionMode { get; set; } = "yolo";

    public string OpenAiApiKey { get; set; } = string.Empty;

    public string OpenAiDefaultSessionId { get; set; } = string.Empty;

    public int OpenAiResponseTimeoutSeconds { get; set; } = 120;
}
