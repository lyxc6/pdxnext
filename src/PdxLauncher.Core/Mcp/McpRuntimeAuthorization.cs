namespace PdxLauncher.Core.Mcp;

using PdxLauncher.Core.Configuration;

/// <summary>
/// MCP 进程每次请求使用的授权快照。密钥和总开关都从持久化存储重新读取，
/// 避免运行中的进程继续持有启动时的旧权限。
/// </summary>
public sealed class McpRuntimeAuthorization
{
    private readonly McpAccessKeyStore _keys;
    private readonly AppSettingsStore _settings;
    private readonly string? _rawToken;
    private readonly bool _commandEnabled;

    public McpRuntimeAuthorization(
        McpAccessKeyStore keys,
        AppSettingsStore settings,
        string? rawToken,
        bool commandEnabled)
    {
        _keys = keys ?? throw new ArgumentNullException(nameof(keys));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _rawToken = rawToken;
        _commandEnabled = commandEnabled;
    }

    public McpAuthorizationSnapshot Evaluate()
    {
        var enabled = _commandEnabled && _settings.Load().McpEnabled;
        var supplied = !string.IsNullOrWhiteSpace(_rawToken);
        var key = supplied ? _keys.Authenticate(_rawToken!) : null;
        var state = McpAccessStatePolicy.Resolve(supplied, key);
        return new McpAuthorizationSnapshot(enabled, state, key);
    }
}

public sealed record McpAuthorizationSnapshot(
    bool Enabled,
    McpAccessState AccessState,
    McpAuthorizedKey? AuthorizedKey);
