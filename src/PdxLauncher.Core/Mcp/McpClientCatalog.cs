namespace PdxLauncher.Core.Mcp;

/// <summary>客户端配置格式。</summary>
public enum McpClientConfigFormat
{
    Json,
    Toml,
}

/// <summary>一个 MCP 客户端的安装元数据。</summary>
public sealed record McpClientDescriptor(
    McpClientKind Kind,
    string DisplayName,
    McpClientConfigFormat Format,
    string UserConfigPath,
    string? ProjectConfigPath,
    string ConfigRoot,
    bool RequiresRestart = true);

/// <summary>六类 MCP 客户端的统一目录；设置页、新手页和自检共用。</summary>
public static class McpClientCatalog
{
    public static IReadOnlyList<McpClientDescriptor> All { get; } =
    [
        new(McpClientKind.ClaudeDesktop, "Claude Desktop", McpClientConfigFormat.Json,
            @"%APPDATA%\Claude\claude_desktop_config.json", null, "mcpServers"),
        new(McpClientKind.ClaudeCode, "Claude Code", McpClientConfigFormat.Json,
            "~/.claude.json", ".mcp.json", "mcpServers"),
        new(McpClientKind.Codex, "Codex", McpClientConfigFormat.Toml,
            "~/.codex/config.toml", null, "mcp_servers"),
        new(McpClientKind.Cursor, "Cursor", McpClientConfigFormat.Json,
            "~/.cursor/mcp.json", ".cursor/mcp.json", "mcpServers"),
        new(McpClientKind.VsCode, "VS Code", McpClientConfigFormat.Json,
            @"%APPDATA%\Code\User\settings.json", ".vscode/settings.json", "servers"),
        new(McpClientKind.ZCode, "ZCode", McpClientConfigFormat.Json,
            "~/.zcode/cli/config.json", ".zcode/config.json", "mcp.servers"),
    ];

    public static McpClientDescriptor? Find(McpClientKind kind) =>
        All.FirstOrDefault(client => client.Kind == kind);
}
