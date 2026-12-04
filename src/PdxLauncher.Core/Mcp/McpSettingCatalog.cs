namespace PdxLauncher.Core.Mcp;

using System.Reflection;

using PdxLauncher.Core.Configuration;

/// <summary>
/// MCP 可见 / 可写的设置项目录，是读快照与写命令共用的唯一事实源。
/// <para>
/// 两条红线不随「全部可写」放开：
/// <list type="number">
///   <item><b>凭据类</b>（翻译 API key、代理地址、Steam DLL 路径）既不读也不写 —— 读出去是泄露，写进去是篡改。</item>
///   <item><b>权限开关类</b>（MCP 自己的总开关、访问密钥、工坊直连开关、记住登录）不写 ——
///   一个能给自己提权、改自己密钥的 AI 等于没有权限模型。这些仍可只读，让 AI 知道当前状态。</item>
/// </list>
/// 窗口几何、最后停留分节、更新检查时间戳这类纯 UI 状态一律不进入 MCP。
/// </para>
/// </summary>
public static class McpSettingCatalog
{
    /// <summary>凭据类：不读也不写。</summary>
    private static readonly HashSet<string> SecretKeys = new(StringComparer.Ordinal)
    {
        nameof(AppSettings.TranslateApiKey),
        nameof(AppSettings.TranslateMicrosoftKey),
        nameof(AppSettings.TranslateGoogleKey),
        nameof(AppSettings.ProxyUrl),
        nameof(AppSettings.SteamApiDllPath),
    };

    /// <summary>权限与安全开关类：可读，不可写。</summary>
    private static readonly HashSet<string> PrivilegedKeys = new(StringComparer.Ordinal)
    {
        nameof(AppSettings.McpEnabled),
        nameof(AppSettings.SteamWorkshopSubscribeEnabled),
        nameof(AppSettings.PdxRememberMe),
    };

    /// <summary>纯 UI / 会话状态：既不读也不写（读写无意义，写进去还会打乱用户的窗口与会话）。</summary>
    private static readonly HashSet<string> InternalKeys = new(StringComparer.Ordinal)
    {
        nameof(AppSettings.WindowWidth),
        nameof(AppSettings.WindowHeight),
        nameof(AppSettings.WindowX),
        nameof(AppSettings.WindowY),
        nameof(AppSettings.LastGameId),
        nameof(AppSettings.LastGameInstallRoot),
        nameof(AppSettings.LastSettingsSection),
        nameof(AppSettings.LastDiagnosticsSection),
        nameof(AppSettings.LastCrashAnalysisSection),
        nameof(AppSettings.LastUpdateCheckUtc),
        nameof(AppSettings.SkippedUpdateVersion),
        nameof(AppSettings.PreferredLaunchExePaths),
        nameof(AppSettings.WorkshopSearchHistory),
        nameof(AppSettings.ProxyMode),
        nameof(AppSettings.WriteDlcSignature),
        // 已废弃字段：不能用 nameof 引用（CS0618），按历史键名挡掉即可。
        "McpDraftWriteEnabled",
    };

    /// <summary>可读字段：非凭据、非内部状态的全部标量设置，按名称排序。</summary>
    public static readonly IReadOnlyList<string> ReadableKeys = typeof(AppSettings)
        .GetProperties(BindingFlags.Public | BindingFlags.Instance)
        .Where(property => property.CanRead && IsScalar(property.PropertyType))
        .Select(property => property.Name)
        .Where(name => !SecretKeys.Contains(name) && !InternalKeys.Contains(name))
        .OrderBy(static name => name, StringComparer.OrdinalIgnoreCase)
        .ToArray();

    /// <summary>可写字段：可读字段里去掉权限开关类。</summary>
    public static readonly IReadOnlyList<string> WritableKeys = ReadableKeys
        .Where(name => !PrivilegedKeys.Contains(name))
        .ToArray();

    /// <summary>该键是否可读。</summary>
    public static bool IsReadable(string? key) =>
        key is not null && ReadableKeys.Contains(key, StringComparer.Ordinal);

    /// <summary>该键是否可写。</summary>
    public static bool IsWritable(string? key) =>
        key is not null && WritableKeys.Contains(key, StringComparer.Ordinal);

    /// <summary>该键是否是凭据类（用于给出准确的拒绝原因）。</summary>
    public static bool IsSecret(string? key) => key is not null && SecretKeys.Contains(key);

    /// <summary>该键是否是权限开关类（用于给出准确的拒绝原因）。</summary>
    public static bool IsPrivileged(string? key) => key is not null && PrivilegedKeys.Contains(key);

    private static bool IsScalar(Type type) =>
        type == typeof(string)
        || type == typeof(bool)
        || type == typeof(int)
        || type == typeof(long)
        || type == typeof(double)
        || Nullable.GetUnderlyingType(type) is { } underlying && IsScalar(underlying);
}
