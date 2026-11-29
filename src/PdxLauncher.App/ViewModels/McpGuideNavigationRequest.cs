namespace PdxLauncher.App.ViewModels;

using PdxLauncher.Core.Mcp;

/// <summary>设置 → MCP → 新手引导的导航参数；一次性密钥只在内存中传递。</summary>
public sealed record McpGuideNavigationRequest(
    string ExePath,
    string DataRoot,
    bool Enabled,
    McpCreatedAccessKey? SelectedKey);

/// <summary>新手引导返回设置页时携带的标记。</summary>
public sealed record McpGuideNavigationResult(bool ReturnToMcp = true);
