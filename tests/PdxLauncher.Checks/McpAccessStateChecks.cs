namespace PdxLauncher.Checks;

using PdxLauncher.Core.Abstractions;
using PdxLauncher.Core.Configuration;
using PdxLauncher.Core.Mcp;

/// <summary>
/// MCP 访问密钥状态与展示值归一化自检。
/// <para>
/// 这两组规则是「页面看起来能用、实际全开」的根源：证书校验失败不能退化成兼容模式，
/// 读快照的展示值必须与写命令的反向解析同源。断言钉死它们，避免再次静默回归。
/// </para>
/// </summary>
public static class McpAccessStateChecks
{
    public static int Run(IFileSystem fs)
    {
        ArgumentNullException.ThrowIfNull(fs);
        var before = ChecksContext.Failures;

        var authorized = new McpAuthorizedKey("key-1", "Claude", ["list_games"]);
        ChecksContext.Check(
            "没传密钥 = 兼容模式",
            McpAccessStatePolicy.Resolve(accessKeySupplied: false, authorized) == McpAccessState.Legacy);
        ChecksContext.Check(
            "传了有效密钥 = 已授权",
            McpAccessStatePolicy.Resolve(accessKeySupplied: true, authorized) == McpAccessState.Authorized);
        ChecksContext.Check(
            "传了无效密钥 = 拒绝（不能退化成兼容）",
            McpAccessStatePolicy.Resolve(accessKeySupplied: true, authorizedKey: null) == McpAccessState.Rejected);

        var settings = new AppSettings
        {
            UiLanguage = null,
            TranslateTargetLanguage = null,
            BackgroundDisplayMode = null,
            ModThumbnailSize = null,
            PlaySetPageDisplayMode = null,
            AlwaysOnTop = true,
            WorkshopPageSize = 30,
        };
        ChecksContext.Check("UiLanguage null → follow-system", McpPageValueText.FromSetting(settings, nameof(AppSettings.UiLanguage)) == "follow-system");
        ChecksContext.Check("TranslateTargetLanguage null → follow-ui", McpPageValueText.FromSetting(settings, nameof(AppSettings.TranslateTargetLanguage)) == "follow-ui");
        ChecksContext.Check("BackgroundDisplayMode null → cover", McpPageValueText.FromSetting(settings, nameof(AppSettings.BackgroundDisplayMode)) == BackgroundDisplayModes.Cover);
        ChecksContext.Check("ModThumbnailSize null → medium", McpPageValueText.FromSetting(settings, nameof(AppSettings.ModThumbnailSize)) == ModThumbnailSizes.Medium);
        ChecksContext.Check("PlaySetPageDisplayMode null → official", McpPageValueText.FromSetting(settings, nameof(AppSettings.PlaySetPageDisplayMode)) == PlaySetPageDisplayModes.OfficialLauncher);
        ChecksContext.Check("bool 统一小写", McpPageValueText.FromSetting(settings, nameof(AppSettings.AlwaysOnTop)) == "true");
        ChecksContext.Check("int 走不变文化", McpPageValueText.FromSetting(settings, nameof(AppSettings.WorkshopPageSize)) == "30");

        ChecksContext.Check("敏感键不返回值", McpPageValueText.FromSetting(settings, nameof(AppSettings.TranslateApiKey)) == string.Empty);

        var snapshot = McpPageSnapshotSource.Settings(settings, 0, 100);
        ChecksContext.Check(
            "设置快照覆盖全部可读字段",
            snapshot.Rows.Count == McpPageSnapshotSource.PublicSettingKeys.Count
            && snapshot.Rows.All(row => row.Values.ContainsKey("value") && row.Values.ContainsKey("writable")));
        ChecksContext.Check(
            "设置快照标注哪些字段可写",
            snapshot.Rows.All(row =>
                row.Values["writable"] == (McpSettingCatalog.IsWritable(row.Id) ? "true" : "false")));
        ChecksContext.Check(
            "凭据与权限开关可读不可写",
            McpSettingCatalog.IsReadable(nameof(AppSettings.McpEnabled))
            && !McpSettingCatalog.IsWritable(nameof(AppSettings.McpEnabled))
            && !McpSettingCatalog.IsReadable(nameof(AppSettings.TranslateApiKey))
            && !McpSettingCatalog.IsReadable(nameof(AppSettings.ProxyUrl)));

        return ChecksContext.Failures == before ? 0 : 1;
    }
}
