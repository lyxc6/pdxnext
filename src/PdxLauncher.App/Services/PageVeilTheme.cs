namespace PdxLauncher.App.Services;

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

/// <summary>
/// 内容页背景纱的全局控制：更新 App.xaml 顶层 PdxPageVeilBrush，页面用 StaticResource 引用同一画笔。
/// 同时更新 PdxContentAreaBrush（内容宿主 ContentGrid 的底色，MainWindow.xaml 的
/// NavigationView.Resources 把它接到框架的 NavigationViewContentBackground 键上）。
/// 开关、深浅主题切换、系统高对比度切换都会重新着色；颜色决策见 <see cref="PageVeilPolicy"/>。
/// </summary>
public static class PageVeilTheme
{
    private const string BrushKey = "PdxPageVeilBrush";
    private const string ContentAreaBrushKey = "PdxContentAreaBrush";

    /// <summary>按当前设置和实际主题刷新页面纱与内容区底色；只允许在 UI 线程调用。</summary>
    public static void Apply(ElementTheme theme)
    {
        if (Application.Current is not { } app)
        {
            return;
        }

        var enabled = AppServices.IsInitialized && AppServices.Settings.PageVeilEnabled;
        var highContrast = TitleBarTheme.IsHighContrast();
        var kind = theme == ElementTheme.Light ? PageVeilThemeKind.Light : PageVeilThemeKind.Dark;

        if (app.Resources[BrushKey] is SolidColorBrush brush)
        {
            brush.Color = ColorFromArgb(PageVeilPolicy.Resolve(enabled, highContrast, kind));
        }

        if (app.Resources[ContentAreaBrushKey] is SolidColorBrush contentArea)
        {
            contentArea.Color = ColorFromArgb(PageVeilPolicy.ResolveContentArea(enabled, highContrast, kind));
        }
    }

    private static Color ColorFromArgb(uint argb) =>
        Color.FromArgb(
            (byte)((argb >> 24) & 0xFF),
            (byte)((argb >> 16) & 0xFF),
            (byte)((argb >> 8) & 0xFF),
            (byte)(argb & 0xFF));
}
