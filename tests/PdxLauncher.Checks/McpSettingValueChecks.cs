namespace PdxLauncher.Checks;

using PdxLauncher.Core.Abstractions;
using PdxLauncher.Core.Configuration;
using PdxLauncher.Core.Mcp;

/// <summary>
/// 设置值读 / 写同源自检：读快照的展示值能原样写回，哨兵值还原成 null，
/// 凭据与权限开关在写侧被明确拒绝。
/// </summary>
public static class McpSettingValueChecks
{
    public static int Run(IFileSystem fs)
    {
        ArgumentNullException.ThrowIfNull(fs);
        var before = ChecksContext.Failures;

        var settings = new AppSettings
        {
            AlwaysOnTop = true,
            UiLanguage = null,
            TranslateTargetLanguage = null,
            WorkshopPageSize = 30,
            TranslateCacheDays = 30,
            DlcDescriptionCacheDays = 7,
        };

        CheckRoundTrip(settings, nameof(AppSettings.AlwaysOnTop), true);
        CheckRoundTrip(settings, nameof(AppSettings.UiLanguage), null);
        CheckRoundTrip(settings, nameof(AppSettings.TranslateTargetLanguage), null);
        CheckRoundTrip(settings, nameof(AppSettings.WorkshopPageSize), 30);
        CheckRoundTrip(settings, nameof(AppSettings.DlcDescriptionCacheDays), 7);

        ChecksContext.Check(
            "follow-system 还原为 null",
            McpSettingValue.TryParse(nameof(AppSettings.UiLanguage), McpPageValueText.FollowSystem, out var system, out _)
            && system is null);
        ChecksContext.Check(
            "follow-ui 还原为 null",
            McpSettingValue.TryParse(nameof(AppSettings.TranslateTargetLanguage), McpPageValueText.FollowUi, out var followUi, out _)
            && followUi is null);
        ChecksContext.Check(
            "非法布尔被拒绝",
            !McpSettingValue.TryParse(nameof(AppSettings.AlwaysOnTop), "YES", out _, out var boolError)
            && boolError is not null);
        ChecksContext.Check(
            "凭据不可写",
            !McpSettingValue.TryParse(nameof(AppSettings.TranslateApiKey), "secret", out _, out var secretError)
            && (secretError?.Contains("凭据") ?? false));
        ChecksContext.Check(
            "MCP 权限开关不可写",
            !McpSettingValue.TryParse(nameof(AppSettings.McpEnabled), "true", out _, out var privilegedError)
            && (privilegedError?.Contains("权限") ?? false));
        ChecksContext.Check(
            "未知键不可写",
            !McpSettingValue.TryParse("NoSuchSetting", "x", out _, out _));

        return ChecksContext.Failures == before ? 0 : 1;
    }

    private static void CheckRoundTrip(AppSettings settings, string key, object? expected)
    {
        var text = McpPageValueText.FromSetting(settings, key);
        var parsed = McpSettingValue.TryParse(key, text, out var value, out var error);
        ChecksContext.Check(
            "设置值往返 " + key,
            parsed && Equals(value, expected),
            error ?? (value?.ToString() ?? "<null>"));
    }
}
