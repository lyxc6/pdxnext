namespace PdxLauncher.App.Services;

using PdxLauncher.App.Localization;
using PdxLauncher.Core.Mcp;

/// <summary>
/// MCP 工具名的界面文本：把库里的 ASCII 机器名（<c>list_games</c>）翻成当前语言的短名，
/// 再拼上原始名给筛选下拉用。
/// <para>
/// 文案不放在 <see cref="McpToolCatalog.DisplayName"/> 里 —— 那是中文硬编码、Core 也没有资源表；
/// 这里按 <see cref="McpToolNameKey"/> 推导出的键去查当前 <see cref="ResourceContext"/>，
/// 所以切语言后重新调用就会拿到新语言的文案。
/// </para>
/// </summary>
public static class McpToolNameText
{
    /// <summary>筛选下拉项与记录行共用的分隔符：中文名在前、机器名在后。</summary>
    private const string NameSeparator = " · ";

    /// <summary>
    /// 当前语言的工具短名；目录里没有这个名字（历史记录里的 <c>&lt;invalid&gt;</c>、
    /// 已下线的工具）或文案缺失时返回空串，由调用方决定回退成只显示机器名。
    /// </summary>
    public static string Text(string? toolName)
    {
        if (string.IsNullOrWhiteSpace(toolName) || McpToolCatalog.Find(toolName) is null)
        {
            return string.Empty;
        }

        if (McpToolNameKey.For(toolName) is not { } key)
        {
            return string.Empty;
        }

        var text = Localizer.Instance.T(key);

        // Localizer 缺键时回 <c>⟨key⟩</c> 占位：那不是文案，别当成短名显示。
        return text.Length > 0 && text[0] != '⟨' ? text : string.Empty;
    }

    public static bool HasText(string? toolName) => Text(toolName).Length > 0;

    /// <summary>「中文名 · 机器名」；没有本地化名时退回机器名本身。</summary>
    public static string Label(string toolName)
    {
        var text = Text(toolName);
        return text.Length == 0 ? toolName : text + NameSeparator + toolName;
    }
}
