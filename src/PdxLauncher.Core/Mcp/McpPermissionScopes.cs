namespace PdxLauncher.Core.Mcp;

/// <summary>
/// MCP 旧版作用域常量。新密钥改用 <see cref="McpCapabilityCatalog"/> 的能力 id；
/// 这里只为读旧密钥时归一化而保留，不要再往新代码里写这些值。
/// </summary>
public static class McpPermissionScopes
{
    public const string UploadRead = "upload.read";
    public const string UploadWrite = "upload.write";
    public const string PlaySetsRead = "playsets.read";

    /// <summary>旧版「安全写播放集」，已由 <see cref="McpCapabilityCatalog.PlaySetsWrite"/> 取代。</summary>
    public const string PlaySetsWriteSafe = "playsets.write.safe";

    /// <summary>旧版未落地的危险写作用域，只用于归一。</summary>
    public const string PlaySetsWriteDangerous = "playsets.write.dangerous";

    public const string SettingsRead = "settings.read";

    /// <summary>旧版「安全写设置」，已由 <see cref="McpCapabilityCatalog.SettingsWrite"/> 取代。</summary>
    public const string SettingsWriteSafe = "settings.write.safe";

    /// <summary>旧版实验性设置作用域，只用于归一。</summary>
    public const string SettingsExperimental = "settings.experimental";

    /// <summary>旧版「批准变更计划」作用域；批准流程已移除，只用于归一。</summary>
    public const string ChangePlansApprove = "changeplans.approve";

    /// <summary>旧版本写进密钥的已登记作用域；新密钥改用 <see cref="McpCapabilityCatalog"/>。</summary>
    private static readonly HashSet<string> Known = new(StringComparer.Ordinal)
    {
        UploadRead,
        UploadWrite,
        PlaySetsRead,
        PlaySetsWriteSafe,
        PlaySetsWriteDangerous,
        SettingsRead,
        SettingsWriteSafe,
        SettingsExperimental,
        ChangePlansApprove,
    };

    /// <summary>判断字符串是否是已登记的作用域。</summary>
    public static bool IsValid(string? scope) => scope is not null && Known.Contains(scope);
}
