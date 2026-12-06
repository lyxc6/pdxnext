namespace PdxLauncher.Core.Mcp;

using PdxLauncher.Core.Configuration;

/// <summary>
/// 设置项字段的「展示值」归一化。读快照与写命令共用同一套文本，
/// 否则「AI 读到 <c>true</c> → 写回 <c>True</c> → 读回不一致」这类问题会反复出现。
/// <para>
/// 可空设置项在这里补默认语义（null 表示跟随系统 / 默认布局），不要直接 <c>ToString()</c>。
/// 敏感字段不在此目录内，调用方只传 <see cref="McpSettingCatalog"/> 放行的键。
/// </para>
/// </summary>
public static class McpPageValueText
{
    /// <summary>「跟随系统」哨兵值。</summary>
    public const string FollowSystem = "follow-system";

    /// <summary>「跟随界面语言」哨兵值。</summary>
    public const string FollowUi = "follow-ui";

    /// <summary>布尔统一小写，与播放集 <c>isActive</c> 的写法一致。</summary>
    public static string Bool(bool value) => value ? "true" : "false";

    /// <summary>设置项的展示值；调用方只传 <see cref="McpSettingCatalog.ReadableKeys"/> 里的键。</summary>
    public static string FromSetting(AppSettings settings, string key)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return key switch
        {
            nameof(AppSettings.UiLanguage) => Language(settings.UiLanguage, FollowSystem),
            nameof(AppSettings.TranslateTargetLanguage) => Language(settings.TranslateTargetLanguage, FollowUi),
            nameof(AppSettings.BackgroundDisplayMode) => BackgroundDisplayModes.Normalize(settings.BackgroundDisplayMode),
            nameof(AppSettings.ModThumbnailSize) => ModThumbnailSizes.Normalize(settings.ModThumbnailSize),
            nameof(AppSettings.PlaySetPageDisplayMode) => PlaySetPageDisplayModes.Normalize(settings.PlaySetPageDisplayMode),
            nameof(AppSettings.TranslateEngineMode) => TranslationEngineModes.Normalize(settings.TranslateEngineMode),
            nameof(AppSettings.AlwaysOnTop) => Bool(settings.AlwaysOnTop),
            nameof(AppSettings.AutoCheckUpdates) => Bool(settings.AutoCheckUpdates),
            nameof(AppSettings.PageVeilEnabled) => Bool(settings.PageVeilEnabled),
            nameof(AppSettings.OnlineThemeRefreshEnabled) => Bool(settings.OnlineThemeRefreshEnabled),
            nameof(AppSettings.OnlineDlcDescriptionEnabled) => Bool(settings.OnlineDlcDescriptionEnabled),
            nameof(AppSettings.OnlineModThumbnailEnabled) => Bool(settings.OnlineModThumbnailEnabled),
            nameof(AppSettings.NewsFeedOnlineEnabled) => Bool(settings.NewsFeedOnlineEnabled),
            nameof(AppSettings.SteamWorkshopStateEnabled) => Bool(settings.SteamWorkshopStateEnabled),
            nameof(AppSettings.TranslateEnabled) => Bool(settings.TranslateEnabled),
            nameof(AppSettings.TranslateNamesEnabled) => Bool(settings.TranslateNamesEnabled),
            nameof(AppSettings.TranslateDescriptionEnabled) => Bool(settings.TranslateDescriptionEnabled),
            nameof(AppSettings.TranslateChangelogEnabled) => Bool(settings.TranslateChangelogEnabled),
            nameof(AppSettings.TranslateCommentsEnabled) => Bool(settings.TranslateCommentsEnabled),
            nameof(AppSettings.KeepTranslationModelLoaded) => Bool(settings.KeepTranslationModelLoaded),
            nameof(AppSettings.DiagnosticsLogWrap) => Bool(settings.DiagnosticsLogWrap),
            nameof(AppSettings.DiagnosticsLogAutoRefresh) => Bool(settings.DiagnosticsLogAutoRefresh),
            nameof(AppSettings.DiagnosticsOverviewLive) => Bool(settings.DiagnosticsOverviewLive),
            nameof(AppSettings.ModEditorLeftPaneVisible) => Bool(settings.ModEditorLeftPaneVisible),
            nameof(AppSettings.ShowModEditorNav) => Bool(settings.ShowModEditorNav),
            // 权限开关可读不可写：让 AI 知道 MCP/工坊当前的开关状态。
            nameof(AppSettings.McpEnabled) => Bool(settings.McpEnabled),
            nameof(AppSettings.SteamWorkshopSubscribeEnabled) => Bool(settings.SteamWorkshopSubscribeEnabled),
            nameof(AppSettings.PdxRememberMe) => Bool(settings.PdxRememberMe),
            nameof(AppSettings.WorkshopPageSize) => settings.WorkshopPageSize.ToString(System.Globalization.CultureInfo.InvariantCulture),
            nameof(AppSettings.DlcDescriptionCacheDays) => settings.DlcDescriptionCacheDays.ToString(System.Globalization.CultureInfo.InvariantCulture),
            nameof(AppSettings.ModThumbnailCacheDays) => settings.ModThumbnailCacheDays.ToString(System.Globalization.CultureInfo.InvariantCulture),
            nameof(AppSettings.TranslateCacheDays) => settings.TranslateCacheDays.ToString(System.Globalization.CultureInfo.InvariantCulture),
            nameof(AppSettings.SaveBackupMaxTotalBytes) => settings.SaveBackupMaxTotalBytes.ToString(System.Globalization.CultureInfo.InvariantCulture),
            nameof(AppSettings.TranslateBaseUrl) => settings.TranslateBaseUrl ?? string.Empty,
            nameof(AppSettings.TranslateModel) => settings.TranslateModel ?? string.Empty,
            nameof(AppSettings.TranslateMicrosoftRegion) => settings.TranslateMicrosoftRegion ?? string.Empty,
            _ => string.Empty,
        };
    }

    /// <summary>null / 空白表示「跟随系统」或「跟随界面语言」，各自用不同哨兵值，避免回写时混淆。</summary>
    public static string Language(string? value, string fallback) =>
        string.IsNullOrWhiteSpace(value) ? fallback : UiLanguages.Normalize(value);
}
