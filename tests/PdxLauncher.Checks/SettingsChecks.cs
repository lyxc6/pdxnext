namespace PdxLauncher.Checks;

using System.Text.RegularExpressions;

using PdxLauncher.App.Services;
using PdxLauncher.Core.Abstractions;
using PdxLauncher.Core.Configuration;

/// <summary>
/// 设置读写自检：全字段往返一致、缺文件/坏文件回退默认、延迟写能被 Flush 立刻落盘。
/// 用临时目录，不碰真实 data\settings.json。
/// </summary>
public static class SettingsChecks
{
    public static int Run(IFileSystem fs)
    {
        ArgumentNullException.ThrowIfNull(fs);
        var before = ChecksContext.Failures;

        var directory = Path.Combine(Path.GetTempPath(), "pdx-settings-check-" + Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "settings.json");

        try
        {
            CheckRoundTrip(fs, path);
            CheckMissingFile(fs, path);
            CheckBrokenFile(fs, path);
            CheckDeferredFlush(fs, path);
            CheckSingleSettingsInstance();
            CheckPageVeilResources();
        }
        finally
        {
            if (fs.FileExists(path))
            {
                fs.Delete(path);
            }
        }

        return ChecksContext.Failures == before ? 0 : 1;
    }

    private static void CheckRoundTrip(IFileSystem fs, string path)
    {
        var original = new AppSettings
        {
            UiLanguage = "en-US",
            WindowWidth = 1280.5,
            WindowHeight = 800.25,
            WindowX = 320,
            WindowY = -1,
            LastGameId = "ck3",
            LastGameInstallRoot = @"D:\Games\CK3",
            LastSettingsSection = 4,
            McpEnabled = false,
            AlwaysOnTop = true,
            PageVeilEnabled = true,
            ModEditorLeftPaneVisible = true,
            PdxRememberMe = true,
            ProxyMode = ProxyModes.Manual,
            ProxyUrl = "http://127.0.0.1:7890",
            TranslateEnabled = true,
            KeepTranslationModelLoaded = false,
            TranslateEngineMode = TranslationEngineModes.Custom,
            TranslateBaseUrl = "https://api.example.com/v1",
            TranslateApiKey = "sk-test-key",
            TranslateModel = "gpt-4o-mini",
            TranslateTargetLanguage = "en-US",
            TranslateNamesEnabled = true,
            TranslateDescriptionEnabled = true,
            TranslateChangelogEnabled = true,
            TranslateCommentsEnabled = true,
            TranslateCacheDays = 30,
            WorkshopSearchHistory = ["ck3", "mod"],
        };

        using (var store = new AppSettingsStore(fs, new SilentLogger(), path))
        {
            var saved = store.Save(original);
            ChecksContext.Check("设置：保存成功", saved.IsSuccess, saved.ErrorMessage);
        }

        using (var store = new AppSettingsStore(fs, new SilentLogger(), path))
        {
            var loaded = store.Load();
            ChecksContext.Equal("设置：界面语言往返", "en-US", loaded.UiLanguage);
            ChecksContext.Equal("设置：窗口宽往返", 1280.5, loaded.WindowWidth);
            ChecksContext.Equal("设置：窗口高往返", 800.25, loaded.WindowHeight);
            ChecksContext.Equal("设置：窗口 X 往返", 320, loaded.WindowX);
            ChecksContext.Equal("设置：窗口 Y 往返", -1, loaded.WindowY);
            ChecksContext.Equal("设置：上次游戏往返", "ck3", loaded.LastGameId);
            ChecksContext.Equal("设置：上次安装目录往返", @"D:\Games\CK3", loaded.LastGameInstallRoot);
            ChecksContext.Equal("设置：设置页分节往返", 4, loaded.LastSettingsSection ?? -1);
            ChecksContext.Check("设置：MCP 总开关往返（关）", !loaded.McpEnabled);

            ChecksContext.Check("设置：置顶往返", loaded.AlwaysOnTop);
            ChecksContext.Check("设置：页面背景遮罩往返（开）", loaded.PageVeilEnabled);
            ChecksContext.Check("设置：Mod 编辑页左栏显示往返（开）", loaded.ModEditorLeftPaneVisible);
            ChecksContext.Check("设置：保持登录往返", loaded.PdxRememberMe);
            ChecksContext.Equal("设置：代理模式往返", ProxyModes.Manual, loaded.ProxyMode);
            ChecksContext.Equal("设置：代理地址往返", "http://127.0.0.1:7890", loaded.ProxyUrl);
            ChecksContext.Check("设置：翻译开关往返", loaded.TranslateEnabled);
            ChecksContext.Check("设置：翻译模型常驻开关往返（关）", !loaded.KeepTranslationModelLoaded);
            ChecksContext.Check("设置：翻译模型常驻默认关（空闲可卸载约 1.3GB）", !new AppSettings().KeepTranslationModelLoaded);
            ChecksContext.Equal("设置：翻译引擎模式往返", TranslationEngineModes.Custom, loaded.TranslateEngineMode);
            ChecksContext.Equal("设置：翻译接口地址往返", "https://api.example.com/v1", loaded.TranslateBaseUrl);
            ChecksContext.Equal("设置：翻译密钥往返", "sk-test-key", loaded.TranslateApiKey);
            ChecksContext.Equal("设置：翻译模型往返", "gpt-4o-mini", loaded.TranslateModel);
            ChecksContext.Equal("设置：翻译目标语言往返", "en-US", loaded.TranslateTargetLanguage);
            ChecksContext.Check("设置：翻译名称开关往返", loaded.TranslateNamesEnabled);
            ChecksContext.Check("设置：翻译简介开关往返", loaded.TranslateDescriptionEnabled);
            ChecksContext.Check("设置：翻译更新日志开关往返", loaded.TranslateChangelogEnabled);
            ChecksContext.Check("设置：翻译评论开关往返", loaded.TranslateCommentsEnabled);
            ChecksContext.Equal("设置：翻译缓存天数往返", 30, loaded.TranslateCacheDays);
            ChecksContext.Equal("设置：工坊搜索历史条数往返", 2, loaded.WorkshopSearchHistory.Count);
            ChecksContext.Equal("设置：工坊搜索历史顺序往返（第一条）", "ck3", loaded.WorkshopSearchHistory[0]);
            ChecksContext.Equal("设置：工坊搜索历史顺序往返（第二条）", "mod", loaded.WorkshopSearchHistory[1]);
        }

        // null 字段按 WhenWritingNull 不写进文件。
        var text = fs.ReadAllText(path);
        ChecksContext.Check("设置：null 字段不落盘", !text.Contains("\"lastSettingsSection\": null", StringComparison.Ordinal), text);
        ChecksContext.Check("设置：工坊搜索历史以 camelCase 落盘", text.Contains("\"workshopSearchHistory\"", StringComparison.Ordinal), text);
        ChecksContext.Check("设置：页面背景遮罩以 camelCase 落盘", text.Contains("\"pageVeilEnabled\": true", StringComparison.Ordinal), text);
    }

    private static void CheckMissingFile(IFileSystem fs, string path)
    {
        if (fs.FileExists(path))
        {
            fs.Delete(path);
        }

        using var store = new AppSettingsStore(fs, new SilentLogger(), path);
        var loaded = store.Load();
        ChecksContext.Equal("设置：缺文件时窗口 X 默认 -1", -1, loaded.WindowX);
        ChecksContext.Equal("设置：缺文件时窗口 Y 默认 -1", -1, loaded.WindowY);
        ChecksContext.Check("设置：缺文件时没有记住的分节", loaded.LastSettingsSection is null);
        ChecksContext.Check("设置：缺文件时 Mod 编辑页左栏默认关闭", !loaded.ModEditorLeftPaneVisible);
        ChecksContext.Check("设置：缺文件时页面背景遮罩默认关闭", !loaded.PageVeilEnabled);
        ChecksContext.Check("设置：缺文件时工坊搜索历史是空列表", loaded.WorkshopSearchHistory is { Count: 0 });
        ChecksContext.Check("设置：缺文件时不崩溃（默认语言）", loaded.UiLanguage is null or "zh-CN" or "en-US");
    }

    private static void CheckBrokenFile(IFileSystem fs, string path)
    {
        fs.EnsureDirectory(Path.GetDirectoryName(path) ?? string.Empty);
        fs.WriteAllTextAtomic(path, "{ 这不是 JSON");

        using var store = new AppSettingsStore(fs, new SilentLogger(), path);
        var loaded = store.Load();
        ChecksContext.Equal("设置：坏文件回退默认（窗口 X）", -1, loaded.WindowX);
        ChecksContext.Check("设置：坏文件回退默认（游戏）", loaded.LastGameId is null);
    }

    private static void CheckDeferredFlush(IFileSystem fs, string path)
    {
        var settings = new AppSettings { LastGameId = "victoria3" };

        using var store = new AppSettingsStore(fs, new SilentLogger(), path);

        store.SaveDeferred(settings);
        ChecksContext.Check("设置：延迟写在 Flush 前处于待写状态", store.HasPendingWrite);

        var flushed = store.Flush();
        ChecksContext.Check("设置：Flush 成功", flushed.IsSuccess, flushed.ErrorMessage);
        ChecksContext.Check("设置：Flush 后没有待写", !store.HasPendingWrite);

        using var reload = new AppSettingsStore(fs, new SilentLogger(), path);
        ChecksContext.Equal("设置：Flush 后值已落盘", "victoria3", reload.Load().LastGameId);
    }

    /// <summary>
    /// 全局只允许有一个 <see cref="AppSettings"/> 实例。
    /// <para>
    /// 出过的事：<c>AppServices.Initialize</c> 里又读了一遍设置，于是
    /// <c>UpdateService</c> 拿的是 App.xaml.cs 读的那份、<c>AppServices.Settings</c> 却是另一份。
    /// 谁后写盘谁赢——用户在设置页配好的代理就这样被整份覆盖抹掉，
    /// 重启后又变成直连，然后工坊连不上 Steam（DNS 被污染）就永远转圈。
    /// 这里把「只加载一次」钉成源码断言。
    /// </para>
    /// </summary>
    private static void CheckSingleSettingsInstance()
    {
        var source = ReadWorkspaceFile("src", "PdxLauncher.App", "Services", "AppServices.cs");
        if (source is null)
        {
            return;
        }

        ChecksContext.Check(
            "设置：AppServices 用传入的设置实例",
            source.Contains("Settings = settings;", StringComparison.Ordinal));
        ChecksContext.Check(
            "设置：不再二次加载设置（会覆盖代理配置）",
            !source.Contains("settingsStore.Load()", StringComparison.Ordinal));
    }

    /// <summary>
    /// 页面纱资源回归：只有一个全局画笔，17 个内容页必须用 StaticResource 引用同一对象，
    /// 并覆盖「开关 × 深浅 × 高对比度」的颜色决策与设置事件链路。
    /// </summary>
    private static void CheckPageVeilResources()
    {
        var root = FindWorkspaceRoot();
        if (root is null)
        {
            return;
        }

        var appXaml = File.ReadAllText(Path.Combine(root, "src", "PdxLauncher.App", "App.xaml"));
        ChecksContext.Equal(
            "页面纱：全局画笔只定义一次",
            1,
            Regex.Matches(appXaml, "x:Key=\"PdxPageVeilBrush\"", RegexOptions.CultureInvariant).Count);
        ChecksContext.Check(
            "页面纱：全局画笔是 SolidColorBrush",
            appXaml.Contains("<SolidColorBrush x:Key=\"PdxPageVeilBrush\"", StringComparison.Ordinal));

        // 固定页面清单：新增页面漏配画笔时这里不会「因为文件没进集合」而误判通过。
        var expectedPages = new[]
        {
            "AccountPage.xaml", "AchievementsPage.xaml", "AddModsPage.xaml", "CrashAnalysisPage.xaml",
            "DiagnosticsPage.xaml", "DlcPage.xaml", "GameLibraryPage.xaml", "McpKeyEditorPage.xaml",
            "ModEditorPage.xaml", "ModLibraryPage.xaml", "ModsPage.xaml", "ModStudioPage.xaml",
            "SaveBackupsPage.xaml", "SavesPage.xaml", "SettingsPage.xaml", "WorkshopDetailPage.xaml",
            "WorkshopPage.xaml",
        };
        foreach (var page in expectedPages)
        {
            var path = Path.Combine(root, "src", "PdxLauncher.App", "Views", page);
            ChecksContext.Check("页面纱：页面存在 " + page, File.Exists(path));
            if (!File.Exists(path))
            {
                continue;
            }

            var source = File.ReadAllText(path);
            ChecksContext.Check(
                "页面纱：StaticResource 引用 " + page,
                Regex.IsMatch(
                    source,
                    "<Page[\\s\\S]*?Background=\"{StaticResource PdxPageVeilBrush}\"",
                    RegexOptions.CultureInvariant)
                && !source.Contains("ThemeResource PdxPageVeilBrush", StringComparison.Ordinal));
        }

        var home = File.ReadAllText(Path.Combine(root, "src", "PdxLauncher.App", "Views", "HomePage.xaml"));
        ChecksContext.Check(
            "页面纱：主页保持透明例外",
            Regex.IsMatch(home, "<Page[\\s\\S]*?Background=\"Transparent\"", RegexOptions.CultureInvariant));

        // 颜色决策纯函数：高对比度优先，其次开关，最后深浅主题。
        ChecksContext.Equal("页面纱：关 + 深色 = 透明", PageVeilPolicy.Transparent, PageVeilPolicy.Resolve(false, false, PageVeilThemeKind.Dark));
        ChecksContext.Equal("页面纱：关 + 浅色 = 透明", PageVeilPolicy.Transparent, PageVeilPolicy.Resolve(false, false, PageVeilThemeKind.Light));
        ChecksContext.Equal("页面纱：开 + 深色 = 旧版深纱", PageVeilPolicy.DarkVeil, PageVeilPolicy.Resolve(true, false, PageVeilThemeKind.Dark));
        ChecksContext.Equal("页面纱：开 + 浅色 = 旧版白纱", PageVeilPolicy.LightVeil, PageVeilPolicy.Resolve(true, false, PageVeilThemeKind.Light));
        ChecksContext.Equal("页面纱：高对比度 + 关仍然是黑纱", PageVeilPolicy.HighContrastVeil, PageVeilPolicy.Resolve(false, true, PageVeilThemeKind.Dark));
        ChecksContext.Equal("页面纱：高对比度 + 开仍然是黑纱", PageVeilPolicy.HighContrastVeil, PageVeilPolicy.Resolve(true, true, PageVeilThemeKind.Light));

        // 整窗遮罩（ShellScrim）：没有背景图恒不显示；有图时跟同一个开关，高对比度始终保留。
        ChecksContext.Check("整窗遮罩：无背景图 = 隐藏", !PageVeilPolicy.ScrimVisible(false, false, false));
        ChecksContext.Check("整窗遮罩：无背景图 + 开关开 = 隐藏", !PageVeilPolicy.ScrimVisible(false, true, false));
        ChecksContext.Check("整窗遮罩：无背景图 + 高对比度 = 隐藏", !PageVeilPolicy.ScrimVisible(false, false, true));
        ChecksContext.Check("整窗遮罩：有图 + 关 = 隐藏", !PageVeilPolicy.ScrimVisible(true, false, false));
        ChecksContext.Check("整窗遮罩：有图 + 开 = 显示", PageVeilPolicy.ScrimVisible(true, true, false));
        ChecksContext.Check("整窗遮罩：有图 + 高对比度 + 关 = 显示", PageVeilPolicy.ScrimVisible(true, false, true));
        ChecksContext.Check("整窗遮罩：有图 + 高对比度 + 开 = 显示", PageVeilPolicy.ScrimVisible(true, true, true));

        var viewModel = File.ReadAllText(Path.Combine(root, "src", "PdxLauncher.App", "ViewModels", "SettingsViewModel.cs"));
        ChecksContext.Check(
            "页面纱：保存后广播 PageVeilChanged",
            viewModel.Contains("afterSave: AppServices.NotifyPageVeilChanged", StringComparison.Ordinal));

        var mainWindow = File.ReadAllText(Path.Combine(root, "src", "PdxLauncher.App", "MainWindow.xaml.cs"));
        ChecksContext.Check(
            "页面纱：主窗口订阅 PageVeilChanged",
            mainWindow.Contains("AppServices.PageVeilChanged += OnPageVeilChanged", StringComparison.Ordinal));
        ChecksContext.Check(
            "页面纱：关窗时退订 PageVeilChanged",
            mainWindow.Contains("AppServices.PageVeilChanged -= OnPageVeilChanged", StringComparison.Ordinal));
        ChecksContext.Check(
            "页面纱：WM_SETTINGCHANGE 也会刷新",
            mainWindow.Contains("message == 0x001A", StringComparison.Ordinal));
        ChecksContext.Check(
            "整窗遮罩：主窗口统一走 UpdateShellScrimVisibility",
            Regex.Matches(mainWindow, "UpdateShellScrimVisibility\\(\\)", RegexOptions.CultureInvariant).Count >= 5
            && mainWindow.Contains("PageVeilPolicy.ScrimVisible(", StringComparison.Ordinal));
        ChecksContext.Check(
            "整窗遮罩：切开关后同步刷新",
            mainWindow.Contains("PageVeilTheme.Apply(RootGrid.ActualTheme);", StringComparison.Ordinal)
            && mainWindow.Contains("UpdateShellScrimVisibility();", StringComparison.Ordinal));

        // 内容宿主底色（NavigationView 的 ContentGrid）：关 = 全透明，开 = 框架那层灰。
        // 框架模板键 NavigationViewContentBackground 只认控件级作用域 —— App.xaml 里的同名条目
        // 会被 XamlControlsResources 合并字典压掉，所以覆盖必须写在 MainWindow.xaml 里。
        ChecksContext.Equal("内容区底色：关 + 深色 = 透明", PageVeilPolicy.Transparent, PageVeilPolicy.ResolveContentArea(false, false, PageVeilThemeKind.Dark));
        ChecksContext.Equal("内容区底色：关 + 浅色 = 透明", PageVeilPolicy.Transparent, PageVeilPolicy.ResolveContentArea(false, false, PageVeilThemeKind.Light));
        ChecksContext.Equal("内容区底色：开 + 深色 = 框架灰", PageVeilPolicy.DarkContentArea, PageVeilPolicy.ResolveContentArea(true, false, PageVeilThemeKind.Dark));
        ChecksContext.Equal("内容区底色：开 + 浅色 = 框架白", PageVeilPolicy.LightContentArea, PageVeilPolicy.ResolveContentArea(true, false, PageVeilThemeKind.Light));
        ChecksContext.Equal("内容区底色：高对比度 + 关 = 黑", PageVeilPolicy.HighContrastContentArea, PageVeilPolicy.ResolveContentArea(false, true, PageVeilThemeKind.Dark));
        ChecksContext.Equal("内容区底色：高对比度 + 开 = 黑", PageVeilPolicy.HighContrastContentArea, PageVeilPolicy.ResolveContentArea(true, true, PageVeilThemeKind.Light));

        var mainWindowXaml = File.ReadAllText(Path.Combine(root, "src", "PdxLauncher.App", "MainWindow.xaml"));
        ChecksContext.Check(
            "内容区底色：NavigationView 级作用域覆盖框架键",
            Regex.IsMatch(
                mainWindowXaml,
                "<NavigationView\\.Resources>[\\s\\S]*?NavigationViewContentBackground\"[\\s\\S]*?ResourceKey=\"PdxContentAreaBrush\"",
                RegexOptions.CultureInvariant));
        ChecksContext.Check(
            "内容区底色：App.xaml 不再靠 Application 级覆盖该键",
            !Regex.IsMatch(appXaml, "x:Key=\"NavigationViewContentBackground\"", RegexOptions.CultureInvariant));
        ChecksContext.Check(
            "内容区底色：PageVeilTheme 同步刷新内容区画笔",
            File.ReadAllText(Path.Combine(root, "src", "PdxLauncher.App", "Services", "PageVeilTheme.cs"))
                .Contains("PageVeilPolicy.ResolveContentArea(", StringComparison.Ordinal));
    }

    private static string? FindWorkspaceRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "PdxLauncher.sln")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        return null;
    }

    /// <summary>读仓库里的一个源码文件；找不到返回 null（自检不因此失败）。</summary>
    private static string? ReadWorkspaceFile(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "tests", "fixtures")))
            {
                var path = Path.Combine(new[] { dir.FullName }.Concat(parts).ToArray());
                return File.Exists(path) ? File.ReadAllText(path) : null;
            }

            dir = dir.Parent;
        }

        return null;
    }

    private sealed class SilentLogger : IAppLogger
    {
        public void Info(string message)
        {
        }

        public void Warn(string message)
        {
        }

        public void Error(string message, Exception? exception = null)
        {
        }
    }
}
