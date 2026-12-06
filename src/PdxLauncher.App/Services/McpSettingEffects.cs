namespace PdxLauncher.App.Services;

using PdxLauncher.App.Localization;
using PdxLauncher.Core.Configuration;
using PdxLauncher.Core.Mcp;

/// <summary>
/// 设置项写入后的运行时副作用。核心规则：先落盘，再施加副作用；
/// 需要 UI 线程的副作用只由 <see cref="McpCommandServer"/> 在 DispatcherQueue 上调用。
/// </summary>
public static class McpSettingEffects
{
    /// <summary>该键是否有必须在 UI 线程上施加的副作用。</summary>
    public static bool NeedsUiThread(string key) => key switch
    {
        nameof(AppSettings.AlwaysOnTop) => true,
        nameof(AppSettings.UiLanguage) => true,
        _ => false,
    };

    /// <summary>
    /// 施加不需要 UI 线程的副作用。需要 UI 线程的键在这里只做无副作用的检查，
    /// 真正动作由 <see cref="ApplyOnUiThread"/> 完成。
    /// </summary>
    public static string? Apply(string key, object? value)
    {
        switch (key)
        {
            case nameof(AppSettings.BackgroundDisplayMode):
                AppServices.NotifyBackgroundDisplayChanged();
                break;
            case nameof(AppSettings.PageVeilEnabled):
                AppServices.NotifyPageVeilChanged();
                break;
            case nameof(AppSettings.ModEditorLeftPaneVisible):
                AppServices.NotifyModEditorPaneVisibilityChanged();
                break;
            case nameof(AppSettings.ShowModEditorNav):
                AppServices.NotifyModEditorNavVisibilityChanged();
                break;
            case nameof(AppSettings.AlwaysOnTop):
                return AlwaysOnTopService.IsSupported
                    ? null
                    : Localizer.Instance.T(Keys.ShellAlwaysOnTopUnsupported);
        }

        return null;
    }

    /// <summary>
    /// 在 UI 线程上施加副作用。值从已落盘的内存设置读取（<paramref name="value"/> 是展示文本，
    /// 不能直接当布尔用）。返回 null 表示成功，否则是可展示给 AI 的原因。
    /// </summary>
    public static string? ApplyOnUiThread(string key, object? value)
    {
        switch (key)
        {
            case nameof(AppSettings.AlwaysOnTop):
                return AlwaysOnTopService.Set(AppServices.Settings.AlwaysOnTop, out var error)
                    ? null
                    : error;

            case nameof(AppSettings.UiLanguage):
                Localizer.Instance.Apply(AppServices.Settings.UiLanguage);
                return null;

            default:
                return Apply(key, value);
        }
    }
}
