namespace PdxLauncher.App.Services;

/// <summary>页面纱选择时需要的主题类别（与 WinUI 无关，供自检直测决策表）。</summary>
internal enum PageVeilThemeKind
{
    Dark,
    Light,
}

/// <summary>
/// 页面背景纱的颜色决策：高对比度优先，其次看设置开关，最后按深浅主题取旧版颜色。
/// <para>
/// 刻意不引用任何 WinUI 类型：检查工程把源码链接进来直接测「开关 × 深浅 × 高对比度」九种组合，
/// 而不是去扫 <c>PageVeilTheme.cs</c> 的字符串。判据错了的表现是高对比度下页面变透明（可读性回归）、
/// 或开关打开后颜色与旧版不一致。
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
    /// 当前应使用的 ARGB 值。<paramref name="highContrast"/> 为真时无论开关如何都返回黑纱；
    /// 否则开关关闭返回透明，开启按主题返回旧版颜色。
    /// </summary>
    public static uint Resolve(bool enabled, bool highContrast, PageVeilThemeKind theme)
    {
        if (highContrast)
        {
            return HighContrastVeil;
        }

        if (!enabled)
        {
            return Transparent;
        }

        return theme == PageVeilThemeKind.Light ? LightVeil : DarkVeil;
    }

    /// <summary>
    /// 整窗遮罩（<c>ShellScrim</c>，含标题栏顶部渐隐带）是否显示：没有背景图时恒不显示；
    /// 有图时跟页面纱共用同一个开关，高对比度始终保留（纯黑遮罩保证前景对比度）。
    /// </summary>
    public static bool ScrimVisible(bool hasBackground, bool enabled, bool highContrast) =>
        hasBackground && (highContrast || enabled);

    /// <summary>内容宿主（NavigationView 的 ContentGrid）底色：与框架一致，暗色 30% 灰。</summary>
    public const uint DarkContentArea = 0x4C3A3A3A;

    /// <summary>内容宿主底色：与框架一致，浅色 50% 白。</summary>
    public const uint LightContentArea = 0x80FFFFFF;

    /// <summary>内容宿主底色：高对比度用不透明黑，保证前景文字对比度。</summary>
    public const uint HighContrastContentArea = 0xFF000000;

    /// <summary>
    /// 内容宿主底色的 ARGB：<paramref name="enabled"/> 为真时按主题给回框架那层灰，
    /// 否则全透明（整窗背景图原样透出）。高对比度一律不透明黑。
    /// </summary>
    public static uint ResolveContentArea(bool enabled, bool highContrast, PageVeilThemeKind theme)
    {
        if (highContrast)
        {
            return HighContrastContentArea;
        }

        if (!enabled)
        {
            return Transparent;
        }

        return theme == PageVeilThemeKind.Light ? LightContentArea : DarkContentArea;
    }
}
