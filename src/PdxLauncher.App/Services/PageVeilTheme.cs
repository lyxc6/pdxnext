namespace PdxLauncher.App.Services;

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

/// <summary>
/// 内容页背景纱的全局控制：更新 App.xaml 顶层 PdxPageVeilBrush，页面用 StaticResource 引用同一画笔。
/// 开关、深浅主题切换、系统高对比度切换都会重新着色；颜色决策见 <see cref="PageVeilPolicy"/>。
/// </summary>
public static class PageVeilTheme
{
    private const string BrushKey = "PdxPageVeilBrush";

    /// <summary>按当前设置和实际主题刷新页面纱；只允许在 UI 线程调用。</summary>
    public static void Apply(ElementTheme theme)
    {
        if (Application.Current is not { } app
            || app.Resources[BrushKey] is not SolidColorBrush brush)
        {
            return;
        }

        var enabled = AppServices.IsInitialized && AppServices.Settings.PageVeilEnabled;
        brush.Color = ColorFromArgb(PageVeilPolicy.Resolve(
            enabled,
            TitleBarTheme.IsHighContrast(),
            theme == ElementTheme.Light ? PageVeilThemeKind.Light : PageVeilThemeKind.Dark));
    }

    private static Color ColorFromArgb(uint argb) =>
        Color.FromArgb(
            (byte)((argb >> 24) & 0xFF),
            (byte)((argb >> 16) & 0xFF),
            (byte)((argb >> 8) & 0xFF),
            (byte)(argb & 0xFF));
}
