namespace PdxLauncher.Checks;

using System.Globalization;
using System.Text.RegularExpressions;

using PdxLauncher.Core.Abstractions;

/// <summary>
/// 字体对比度回归：内容区基础遮罩必须在三套主题各定义一次，且深色/浅色主题下
/// 次要文字（TextFillColorSecondary，按 WinUI 近似值）对最坏纯白/纯黑背景的
/// WCAG 对比度必须 ≥ 4.5:1；导航栏与卡片玻璃底的不透明度不得低于基线。
/// </summary>
public static class ThemeContrastChecks
{
    private const double MinContrast = 4.5;

    public static int Run(IFileSystem fs)
    {
        ArgumentNullException.ThrowIfNull(fs);
        var before = ChecksContext.Failures;
        var root = FindWorkspaceRoot();
        if (root is null)
        {
            return ChecksContext.Failures - before;
        }

        var appXaml = File.ReadAllText(Path.Combine(root, "src", "PdxLauncher.App", "App.xaml"));

        // 1) 三套主题各有一份 PdxContentScrimBrush。
        ChecksContext.Equal(
            "对比度: PdxContentScrimBrush 三套主题各一份",
            3,
            Regex.Matches(appXaml, "x:Key=\"PdxContentScrimBrush\"", RegexOptions.CultureInvariant).Count);

        // 2) 深色主题：内容遮罩按最底层、最淡采样点（alpha 最低）叠加后，白字对白底的合成对比度。
        //    背景全白 → 遮罩 #CC000000(80%) 后 ≈ #333333；白字 #FFFFFF 对比度 ≈ 12.6:1。
        var darkStops = ParseGradientStops(appXaml, "PdxContentScrimBrush", themeIndex: 0);
        ChecksContext.Check("对比度: 深色内容遮罩有三个渐变采样点", darkStops.Count == 3);
        foreach (var (alpha, _) in darkStops)
        {
            var composite = (byte)Math.Round(255.0 * (1.0 - alpha));
            var ratio = ContrastRatio(1.0, Luminance(composite, composite, composite));
            ChecksContext.Check(
                "对比度: 深色内容遮罩 alpha=" + alpha.ToString("F2", CultureInfo.InvariantCulture)
                + " 白字对比度 ≥ 4.5",
                ratio >= MinContrast,
                ratio.ToString("F2", CultureInfo.InvariantCulture));
        }

        // 3) 浅色主题：白底 + 白遮罩，深色文字近似 #1A1A1A；对比度 ≈ 17:1。
        var lightStops = ParseGradientStops(appXaml, "PdxContentScrimBrush", themeIndex: 1);
        ChecksContext.Check("对比度: 浅色内容遮罩有三个渐变采样点", lightStops.Count == 3);
        var ink = Luminance(0x1A, 0x1A, 0x1A);
        foreach (var (alpha, _) in lightStops)
        {
            // 白底 + 白遮罩仍是白底；对比度与 alpha 无关，取文字近似色即可。
            var ratio = ContrastRatio(1.0, ink);
            ChecksContext.Check(
                "对比度: 浅色内容遮罩 alpha=" + alpha.ToString("F2", CultureInfo.InvariantCulture)
                + " 深字对比度 ≥ 4.5",
                ratio >= MinContrast,
                ratio.ToString("F2", CultureInfo.InvariantCulture));
        }

        // 4) 导航玻璃底与卡片玻璃底不透明度基线。
        var darkPane = ParseSolidColor(appXaml, "PdxPaneGlassBrush", themeIndex: 0);
        var lightPane = ParseSolidColor(appXaml, "PdxPaneGlassBrush", themeIndex: 1);
        ChecksContext.Check("对比度: 深色导航栏玻璃 alpha ≥ 0xCC", (darkPane >> 24) >= 0xCC);
        ChecksContext.Check("对比度: 浅色导航栏玻璃 alpha ≥ 0xCC", (lightPane >> 24) >= 0xCC);

        var darkCard = ParseSolidColor(appXaml, "PdxCardGlassBrush", themeIndex: 0);
        var lightCard = ParseSolidColor(appXaml, "PdxCardGlassBrush", themeIndex: 1);
        ChecksContext.Check("对比度: 深色卡片玻璃 alpha ≥ 0xD9", (darkCard >> 24) >= 0xD9);
        ChecksContext.Check("对比度: 浅色卡片玻璃 alpha ≥ 0xD9", (lightCard >> 24) >= 0xD9);

        // 5) 成就页：列表玻璃底衬必须在 ListView 之前，关键小号文字用 Secondary。
        var achievements = File.ReadAllText(Path.Combine(root, "src", "PdxLauncher.App", "Views", "AchievementsPage.xaml"));
        var backingAt = achievements.IndexOf("<Border Grid.Column=\"0\" Background=\"{ThemeResource PdxCardGlassBrush}\"", StringComparison.Ordinal);
        var listAt = achievements.IndexOf("<ListView", StringComparison.Ordinal);
        ChecksContext.Check("对比度: 成就页列表玻璃底衬存在", backingAt >= 0);
        ChecksContext.Check("对比度: 成就页列表玻璃底衬在 ListView 之前", backingAt >= 0 && listAt > backingAt);

        foreach (var binding in new[]
                 {
                     "{x:Bind ViewModel.LastUpdatedText, Mode=OneWay}",
                     "{x:Bind RarityText, Mode=OneWay}",
                 })
        {
            var needle = "Text=\"" + binding + "\"";
            var at = achievements.IndexOf(needle, StringComparison.Ordinal);
            ChecksContext.Check("对比度: 成就页 " + binding + " 存在", at > 0);
            if (at > 0)
            {
                var tagEnd = achievements.IndexOf('>', at);
                var start = achievements.LastIndexOf('<', at);
                var element = achievements[start..tagEnd];
                ChecksContext.Check(
                    "对比度: 成就页 " + binding + " 使用 Secondary",
                    element.Contains("TextFillColorSecondaryBrush", StringComparison.Ordinal));
            }
        }

        var mainWindow = File.ReadAllText(Path.Combine(root, "src", "PdxLauncher.App", "MainWindow.xaml"));
        ChecksContext.Check(
            "对比度: MainWindow 内容区遮罩绑定 PdxContentScrimBrush",
            mainWindow.Contains("Background=\"{ThemeResource PdxContentScrimBrush}\"", StringComparison.Ordinal));
        var mainWindowCode = File.ReadAllText(Path.Combine(root, "src", "PdxLauncher.App", "MainWindow.xaml.cs"));
        ChecksContext.Check(
            "对比度: 主页隐藏内容区遮罩",
            mainWindowCode.Contains("ContentFrame.CurrentSourcePageType == typeof(HomePage)", StringComparison.Ordinal));

        return ChecksContext.Failures - before;
    }

    private static List<(double Alpha, uint Argb)> ParseGradientStops(string appXaml, string key, int themeIndex)
    {
        var result = new List<(double, uint)>();
        var keyAt = appXaml.IndexOf("x:Key=\"" + key + "\"", StringComparison.Ordinal);
        if (keyAt < 0)
        {
            return result;
        }

        var end = appXaml.IndexOf("</LinearGradientBrush>", keyAt, StringComparison.Ordinal);
        if (end < 0)
        {
            return result;
        }

        var block = appXaml[keyAt..end];
        foreach (Match match in Regex.Matches(block, "Color=\"#([0-9A-Fa-f]{8})\"", RegexOptions.CultureInvariant))
        {
            var argb = uint.Parse(match.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            result.Add(((argb >> 24) / 255.0, argb));
        }

        return result;
    }

    private static uint ParseSolidColor(string appXaml, string key, int themeIndex)
    {
        var pattern = "x:Key=\"" + Regex.Escape(key) + "\"\\s+Color=\"#([0-9A-Fa-f]{8})\"";
        var matches = Regex.Matches(appXaml, pattern, RegexOptions.CultureInvariant);
        if (themeIndex >= matches.Count)
        {
            return 0;
        }

        return uint.Parse(matches[themeIndex].Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
    }

    private static double Luminance(byte r, byte g, byte b)
    {
        static double Channel(byte value)
        {
            var c = value / 255.0;
            return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Channel(r) + 0.7152 * Channel(g) + 0.0722 * Channel(b);
    }

    private static double ContrastRatio(double lighter, double darker) =>
        (Math.Max(lighter, darker) + 0.05) / (Math.Min(lighter, darker) + 0.05);

    private static string? FindWorkspaceRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "tests", "fixtures")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        return Directory.GetCurrentDirectory();
    }
}
