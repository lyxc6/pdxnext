namespace PdxLauncher.App.Services;

/// <summary>页面纱选择时需要的主题类别（与 WinUI 无关，供自检直测决策表）。</summary>
internal enum PageVeilThemeKind
{
    Dark,
    Light,
}

/// <summary>
/// 页面背景纱的颜色决策：内容页恒用旧版灰纱保证背景图上的文字可读，主页例外（XAML 直接透明）；
/// 整窗渐变压暗才受设置开关控制。高对比度一律走不透明黑。
/// <para>
/// 刻意不引用任何 WinUI 类型：检查工程把源码链接进来直接测「深浅 × 高对比度」决策，
/// 而不是去扫 <c>PageVeilTheme.cs</c> 的字符串。判据错了的表现是高对比度下页面变透明（可读性回归）、
/// 或内容页跟着背景压暗开关一起变透明（正文看不清）。
/// </para>
/// </summary>
internal static class PageVeilPolicy
{
    /// <summary>深色主题、旧版页面纱（#991B1B1F）。</summary>
    public const uint DarkVeil = 0x991B1B1F;

    /// <summary>浅色主题、旧版页面纱（#99FFFFFF）。</summary>
    public const uint LightVeil = 0x99FFFFFF;

    /// <summary>高对比度页面纱：不透明黑。</summary>
    public const uint HighContrastVeil = 0xFF000000;

    /// <summary>完全透明。</summary>
    public const uint Transparent = 0x00000000;

    /// <summary>
    /// 当前应使用的 ARGB 值：高对比度 → 黑纱，否则按深浅主题返回旧版灰/白纱。
    /// 与「背景遮罩」开关无关，开关只管整窗渐变压暗。
    /// </summary>
    public static uint Resolve(bool highContrast, PageVeilThemeKind theme)
    {
        if (highContrast)
        {
            return HighContrastVeil;
        }

        return theme == PageVeilThemeKind.Light ? LightVeil : DarkVeil;
    }

    /// <summary>
    /// 整窗遮罩（<c>ShellScrim</c>，含标题栏顶部渐隐带）是否显示：没有背景图时恒不显示；
    /// 有图时跟设置开关，高对比度始终保留（纯黑遮罩保证前景对比度）。
    /// </summary>
    public static bool ScrimVisible(bool hasBackground, bool enabled, bool highContrast) =>
        hasBackground && (highContrast || enabled);

    /// <summary>内容宿主（NavigationView 的 ContentGrid）底色：恒透明，高对比度用不透明黑。</summary>
    public const uint HighContrastContentArea = 0xFF000000;

    /// <summary>
    /// 内容宿主底色的 ARGB：非高对比度恒透明（整窗背景图原样透出，主页才不会被额外压灰），
    /// 高对比度一律不透明黑。内容页的可读性由页面纱负责。
    /// </summary>
    public static uint ResolveContentArea(bool highContrast)
    {
        return highContrast ? HighContrastContentArea : Transparent;
    }
}
