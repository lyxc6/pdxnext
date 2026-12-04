namespace PdxLauncher.Core.Mcp;

/// <summary>
/// MCP 工具名 → 界面文案键的推导规则。
/// <para>
/// 工具名是 ASCII 机器标识（<c>list_games</c>、<c>mcp_describe_capabilities</c>），
/// 界面要显示的是本地化名，两者靠 <c>SettingsMcpToolName*</c> 一族资源键对应起来：
/// 按下划线分段、每段首字母大写后拼接，<c>list_games</c> → <c>SettingsMcpToolNameListGames</c>。
/// </para>
/// <para>
/// 放在 Core 而不是 App：自检工程引用 Core 但不引用 App（App 是 WinExe + windows TFM），
/// 「目录里每个工具都有中英文案」这条断言要靠同一套推导。
/// </para>
/// </summary>
public static class McpToolNameKey
{
    /// <summary>资源名统一前缀，与 <c>SettingsMcpToolName*</c> 一族对齐。</summary>
    public const string Prefix = "SettingsMcpToolName";

    /// <summary>工具名 → 资源名；空或非法工具名返回 <see langword="null"/>。</summary>
    public static string? For(string? toolName)
    {
        if (string.IsNullOrWhiteSpace(toolName))
        {
            return null;
        }

        var builder = new System.Text.StringBuilder(Prefix);
        var hasSegment = false;
        foreach (var segment in toolName.Split('_', StringSplitOptions.RemoveEmptyEntries))
        {
            // 只接受 ASCII 字母数字分段：历史记录里可能有 "<invalid>" 这类占位名，
            // 拼出来的键既不可能存在于 .resw，也不该让调用方以为它有文案。
            if (!IsIdentifierSegment(segment))
            {
                return null;
            }

            hasSegment = true;
            builder.Append(char.ToUpperInvariant(segment[0]));
            builder.Append(segment, 1, segment.Length - 1);
        }

        return hasSegment ? builder.ToString() : null;
    }

    private static bool IsIdentifierSegment(string segment)
    {
        if (segment.Length == 0 || !char.IsAsciiLetter(segment[0]))
        {
            return false;
        }

        foreach (var character in segment)
        {
            if (!char.IsAsciiLetterOrDigit(character))
            {
                return false;
            }
        }

        return true;
    }
}
