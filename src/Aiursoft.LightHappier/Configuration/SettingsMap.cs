using Aiursoft.LightHappier.Models;

namespace Aiursoft.LightHappier.Configuration;

public class SettingsMap
{
    public const string ProjectName = "ProjectName";
    public const string BrandName = "BrandName";
    public const string BrandHomeUrl = "BrandHomeUrl";
    public const string ProjectLogo = "ProjectLogo";
    public const string AllowUserAdjustNickname = "Allow_User_Adjust_Nickname";
    public const string Icp = "Icp";
    public const string DummyNumber = "DummyNumber";
    public const string DummyChoice = "DummyChoice";
    public const string HappierServerUrl = "Happier_ServerUrl";
    public const string HappierAccessKeyJson = "Happier_AccessKeyJson";
    public const string HappierDefaultMachineId = "Happier_DefaultMachineId";
    public const string HappierDefaultDirectory = "Happier_DefaultDirectory";
    public const string HappierDefaultBackend = "Happier_DefaultBackend";
    public const string HappierDefaultPermissionMode = "Happier_DefaultPermissionMode";
    public const string HappierOpenAiApiKey = "Happier_OpenAiApiKey";
    public const string HappierOpenAiDefaultSessionId = "Happier_OpenAiDefaultSessionId";
    public const string HappierOpenAiResponseTimeoutSeconds = "Happier_OpenAiResponseTimeoutSeconds";

    public class FakeLocalizer
    {
        public string this[string name] => name;
    }

    private static readonly FakeLocalizer Localizer = new();

    public static readonly List<GlobalSettingDefinition> Definitions = new()
    {
        new GlobalSettingDefinition
        {
            Key = ProjectName,
            Name = Localizer["Project Name"],
            Description = Localizer["The name of the project displayed in the frontend."],
            Type = SettingType.Text,
            DefaultValue = "Aiursoft LightHappier"
        },
        new GlobalSettingDefinition
        {
            Key = BrandName,
            Name = Localizer["Brand Name"],
            Description = Localizer["The brand name displayed in the footer."],
            Type = SettingType.Text,
            DefaultValue = "Aiursoft"
        },
        new GlobalSettingDefinition
        {
            Key = BrandHomeUrl,
            Name = Localizer["Brand Home URL"],
            Description = Localizer[" The link to the brand's home page."],
            Type = SettingType.Text,
            DefaultValue = "https://www.aiursoft.com/"
        },
        new GlobalSettingDefinition
        {
            Key = ProjectLogo,
            Name = Localizer["Project Logo"],
            Description = Localizer["The logo of the project displayed in the navbar and footer. Support jpg, png, svg."],
            Type = SettingType.File,
            DefaultValue = "",
            Subfolder = "project-logo",
            AllowedExtensions = "jpg png svg",
            MaxSizeInMb = 5
        },
        new GlobalSettingDefinition
        {
            Key = AllowUserAdjustNickname,
            Name = Localizer["Allow User Adjust Nickname"],
            Description = Localizer["Allow users to adjust their nickname in the profile management page."],
            Type = SettingType.Bool,
            DefaultValue = "True"
        },
        new GlobalSettingDefinition
        {
            Key = Icp,
            Name = Localizer["ICP Number"],
            Description = Localizer["The ICP license number for China mainland users. Leave empty to hide."],
            Type = SettingType.Text,
            DefaultValue = ""
        },
        new GlobalSettingDefinition
        {
            Key = HappierServerUrl,
            Name = Localizer["Happier Server URL"],
            Description = Localizer["Base URL of the upstream Happier relay server (for example http://relay:3005 or https://happier.aiursoft.com)."],
            Type = SettingType.Text,
            DefaultValue = "https://happier.aiursoft.com"
        },
        new GlobalSettingDefinition
        {
            Key = HappierAccessKeyJson,
            Name = Localizer["Happier Access Key JSON"],
            Description = Localizer["JSON content of Happier access.key containing token and account encryption material. Stored encrypted at rest."],
            Type = SettingType.Secret,
            DefaultValue = ""
        },
        new GlobalSettingDefinition
        {
            Key = HappierDefaultMachineId,
            Name = Localizer["Happier Default Machine ID"],
            Description = Localizer["Optional preferred Happier machine ID when starting a new session. Leave empty to auto-select the active machine."],
            Type = SettingType.Text,
            DefaultValue = ""
        },
        new GlobalSettingDefinition
        {
            Key = HappierDefaultDirectory,
            Name = Localizer["Happier Default Directory"],
            Description = Localizer["Default workspace directory pre-filled when starting a new session."],
            Type = SettingType.Text,
            DefaultValue = "/home/anduin"
        },
        new GlobalSettingDefinition
        {
            Key = HappierDefaultBackend,
            Name = Localizer["Happier Default Backend"],
            Description = Localizer["Default built-in agent backend when starting a new session (for example agy, codex, claude, gemini, or opencode)."],
            Type = SettingType.Text,
            DefaultValue = "agy"
        },
        new GlobalSettingDefinition
        {
            Key = HappierDefaultPermissionMode,
            Name = Localizer["Happier Default Permission Mode"],
            Description = Localizer["Default permission mode when starting a new session (for example yolo or default)."],
            Type = SettingType.Text,
            DefaultValue = "yolo"
        },
        new GlobalSettingDefinition
        {
            Key = HappierOpenAiApiKey,
            Name = Localizer["OpenAI-Compatible API Key"],
            Description = Localizer["Static Bearer API key for /v1/models and /v1/chat/completions (for example MiGPT or Home Assistant). Leave empty to disable /v1 endpoints."],
            Type = SettingType.Secret,
            DefaultValue = ""
        },
        new GlobalSettingDefinition
        {
            Key = HappierOpenAiDefaultSessionId,
            Name = Localizer["OpenAI API Default Session ID"],
            Description = Localizer["Default Happier session ID used when /v1/chat/completions receives model='default' or a generic model name such as gpt-4o."],
            Type = SettingType.Text,
            DefaultValue = ""
        },
        new GlobalSettingDefinition
        {
            Key = HappierOpenAiResponseTimeoutSeconds,
            Name = Localizer["OpenAI API Response Timeout (Seconds)"],
            Description = Localizer["Maximum seconds /v1/chat/completions waits for the Happier session to finish replying (5-600)."],
            Type = SettingType.Number,
            DefaultValue = "120"
        },
        new GlobalSettingDefinition
        {
            Key = DummyNumber,
            Name = Localizer["Dummy Number"],
            Description = Localizer["A dummy number for testing."],
            Type = SettingType.Number,
            DefaultValue = "0"
        },
        new GlobalSettingDefinition
        {
            Key = DummyChoice,
            Name = Localizer["Dummy Choice"],
            Description = Localizer["A dummy choice for testing."],
            Type = SettingType.Choice,
            DefaultValue = "A",
            ChoiceOptions = new Dictionary<string, string>
            {
                { "A", "Option A" },
                { "B", "Option B" }
            }
        }
    };
}
