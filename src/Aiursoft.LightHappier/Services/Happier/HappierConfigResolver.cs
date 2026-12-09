using Aiursoft.LightHappier.Configuration;
using Aiursoft.Scanner.Abstractions;
using Microsoft.Extensions.Options;

namespace Aiursoft.LightHappier.Services.Happier;

public class HappierConfigResolver(
    IOptions<HappierSettings> happierOptions,
    GlobalSettingsService globalSettingsService) : IScopedDependency
{
    public async Task<HappierStatusResponse> GetStatusAsync()
    {
        var cfg = await ResolveRuntimeConfigAsync();
        var variant = cfg.Credentials?.AccountVariant switch
        {
            HappierEncryptionVariant.DataKey => "dataKey",
            HappierEncryptionVariant.Legacy => "legacy",
            HappierEncryptionVariant.Plain => "plain",
            _ => "unconfigured"
        };

        return new HappierStatusResponse
        {
            Configured = cfg.Credentials is not null,
            ServerUrl = cfg.ServerUrl,
            EncryptionVariant = variant,
            DefaultDirectory = cfg.DefaultDirectory,
            DefaultBackend = cfg.DefaultBackend,
            DefaultPermissionMode = cfg.DefaultPermissionMode
        };
    }

    internal async Task<ResolvedHappierConfig> RequireConfiguredAsync()
    {
        var cfg = await ResolveRuntimeConfigAsync();
        if (cfg.Credentials is null)
        {
            throw new HappierApiException(
                "Happier credentials are not configured yet. Set Happier:AccessKeyJson in configuration or Global Settings.",
                "happier_unconfigured",
                503);
        }

        return cfg;
    }

    internal async Task<ResolvedHappierConfig> ResolveRuntimeConfigAsync()
    {
        var opt = happierOptions.Value;

        var globalServerUrl = await globalSettingsService.GetSettingValueAsync(SettingsMap.HappierServerUrl);
        var serverUrl = HappierValueParsing.FirstNonBlank(opt.ServerUrl, globalServerUrl, "https://happier.aiursoft.com")
            .TrimEnd('/');

        var globalAccessKeyJson = await globalSettingsService.GetSettingValueAsync(SettingsMap.HappierAccessKeyJson);
        var accessKeyJson = HappierValueParsing.FirstNonBlank(opt.AccessKeyJson, globalAccessKeyJson, string.Empty);

        var credentials = HappierCrypto.TryParseCredentials(
            accessKeyJson: accessKeyJson,
            token: opt.Token,
            machineKeyBase64: opt.MachineKey,
            publicKeyBase64: opt.PublicKey,
            legacySecretBase64: opt.LegacySecret);

        var defaultMachineId = HappierValueParsing.FirstNonBlank(
            opt.DefaultMachineId,
            await globalSettingsService.GetSettingValueAsync(SettingsMap.HappierDefaultMachineId),
            string.Empty);
        var defaultDirectory = HappierValueParsing.FirstNonBlank(
            opt.DefaultDirectory,
            await globalSettingsService.GetSettingValueAsync(SettingsMap.HappierDefaultDirectory),
            "/home/anduin");
        var defaultBackend = HappierValueParsing.FirstNonBlank(
            opt.DefaultBackend,
            await globalSettingsService.GetSettingValueAsync(SettingsMap.HappierDefaultBackend),
            "agy");
        var defaultPermissionMode = HappierValueParsing.FirstNonBlank(
            opt.DefaultPermissionMode,
            await globalSettingsService.GetSettingValueAsync(SettingsMap.HappierDefaultPermissionMode),
            "yolo");

        return new ResolvedHappierConfig(
            ServerUrl: serverUrl,
            Credentials: credentials,
            DefaultMachineId: defaultMachineId,
            DefaultDirectory: defaultDirectory,
            DefaultBackend: defaultBackend,
            DefaultPermissionMode: defaultPermissionMode);
    }
}
