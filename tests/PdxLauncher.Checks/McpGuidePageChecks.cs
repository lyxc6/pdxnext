namespace PdxLauncher.Checks;

using PdxLauncher.Core.Abstractions;

/// <summary>MCP 新手引导子页：入口、导航返回、六客户端配置与双语文案契约。</summary>
public static class McpGuidePageChecks
{
    public static int Run(IFileSystem fs)
    {
        ArgumentNullException.ThrowIfNull(fs);
        var before = ChecksContext.Failures;
        var root = FindWorkspaceRoot();
        var page = Read(root, "src", "PdxLauncher.App", "Views", "McpGuidePage.xaml");
        var code = Read(root, "src", "PdxLauncher.App", "Views", "McpGuidePage.xaml.cs");
        var vm = Read(root, "src", "PdxLauncher.App", "ViewModels", "McpGuideViewModel.cs");
        var navigation = Read(root, "src", "PdxLauncher.App", "Services", "NavigationService.cs");
        var settings = Read(root, "src", "PdxLauncher.App", "Views", "SettingsPage.xaml");
        var settingsCode = Read(root, "src", "PdxLauncher.App", "Views", "SettingsPage.xaml.cs");
        var shell = Read(root, "src", "PdxLauncher.App", "MainWindow.xaml.cs");

        ChecksContext.Check("MCP 新手页: XAML 与 code-behind 存在", page.Length > 0 && code.Length > 0);
        ChecksContext.Check("MCP 新手页: 轻量 VM 存在", vm.Length > 0);
        ChecksContext.Check("MCP 新手页: 不缓存且使用页面纱", page.Contains("NavigationCacheMode=\"Disabled\"", StringComparison.Ordinal) && page.Contains("PdxPageVeilBrush", StringComparison.Ordinal));
        ChecksContext.Check("MCP 新手页: 页头与滚动区 AutomationId", page.Contains("btnMcpGuideBack", StringComparison.Ordinal) && page.Contains("scrMcpGuide", StringComparison.Ordinal));
        ChecksContext.Check("MCP 新手页: 六客户端选择与配置复制", page.Contains("cmbMcpGuideClient", StringComparison.Ordinal) && page.Contains("btnMcpGuideCopyConfig", StringComparison.Ordinal));
        ChecksContext.Check("MCP 新手页: 单独复制密钥", page.Contains("btnMcpGuideCopyKey", StringComparison.Ordinal));
        ChecksContext.Check("MCP 新手页: 配置来自统一生成器", vm.Contains("McpClientConfigGenerator.Create", StringComparison.Ordinal) && vm.Contains("McpClientCatalog.All", StringComparison.Ordinal));
        ChecksContext.Check("MCP 新手页: 导航 Tag 与类型映射", navigation.Contains("McpGuideTag", StringComparison.Ordinal) && navigation.Contains("PdxLauncher.App.Views.McpGuidePage", StringComparison.Ordinal));
        ChecksContext.Check("MCP 新手页: 设置页有入口与事件", settings.Contains("btnOpenMcpGuide", StringComparison.Ordinal) && settingsCode.Contains("McpGuideRequested", StringComparison.Ordinal));
        ChecksContext.Check("MCP 新手页: MainWindow 接收入口与返回", shell.Contains("OnMcpGuideOpenRequested", StringComparison.Ordinal) && shell.Contains("OnMcpGuideRequested", StringComparison.Ordinal));

        var zh = I18nResw.Read(root, "zh-CN");
        var en = I18nResw.Read(root, "en-US");
        foreach (var key in new[]
                 {
                     "McpGuideTitle",
                     "McpGuideSubtitle",
                     "McpGuideStepService",
                     "McpGuideStepClient",
                     "McpGuideStepAuth",
                     "McpGuideStepConfig",
                     "McpGuideStepVerify",
                     "McpGuideCopyKey",
                     "McpGuideConfigPath",
                     "McpGuideRestartHint",
                 })
        {
            ChecksContext.Check("MCP 新手页: zh-CN 有 " + key, I18nResw.Get(zh, key) is { Length: > 0 });
            ChecksContext.Check("MCP 新手页: en-US 有 " + key, I18nResw.Get(en, key) is { Length: > 0 });
        }

        return ChecksContext.Failures == before ? 0 : 1;
    }

    private static string Read(string root, params string[] parts) =>
        File.Exists(Path.Combine(new[] { root }.Concat(parts).ToArray()))
            ? File.ReadAllText(Path.Combine(new[] { root }.Concat(parts).ToArray()))
            : string.Empty;

    private static string FindWorkspaceRoot()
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

        return Directory.GetCurrentDirectory();
    }
}
