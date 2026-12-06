namespace PdxLauncher.Core.Mcp;

using System.Globalization;

using PdxLauncher.Core.Configuration;

/// <summary>
/// 把 <see cref="McpPageValueText"/> 的展示值反向解析成可写进 <see cref="AppSettings"/> 的强类型值。
/// 读快照与写命令共用同一套文本，保证「读到什么就能原样写回什么」。
/// </summary>
public static class McpSettingValue
{
    private static readonly Type[] SupportedTypes =
    [
        typeof(string), typeof(bool), typeof(int), typeof(long), typeof(double), typeof(DateTimeOffset),
    ];

    /// <summary>
    /// 解析一个设置值。失败时返回可展示的原因，绝不静默吞掉。
    /// <c>follow-system</c> / <c>follow-ui</c> 哨兵只在可空字符串字段上还原成 null。
    /// </summary>
    public static bool TryParse(string key, string text, out object? value, out string? error)
    {
        value = null;
        error = null;

        if (!McpSettingCatalog.IsWritable(key))
        {
            error = McpSettingCatalog.IsSecret(key)
                ? "该设置是凭据，MCP 不允许读写。"
                : McpSettingCatalog.IsPrivileged(key)
                    ? "该设置是权限或安全开关，MCP 不允许修改；请在启动器界面操作。"
                    : "该设置不在 MCP 可写白名单内。";
            return false;
        }

        var property = typeof(AppSettings).GetProperty(key);
        if (property is null || !property.CanWrite)
        {
            error = "未知设置项：" + key;
            return false;
        }

        var type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
        if (!SupportedTypes.Contains(type))
        {
            error = "该设置项类型不受 MCP 支持：" + property.PropertyType.Name;
            return false;
        }

        if (type == typeof(string))
        {
            // string / string? 在运行时都是 typeof(string)，无法用 Nullable.GetUnderlyingType 区分；
            // 哨兵值一律还原成 null —— 这些字段本来就都能为 null（跟随系统 / 未配置）。
            if (IsFollowSentinel(text))
            {
                value = null;
                return true;
            }

            value = text;
            return true;
        }

        if (type == typeof(bool))
        {
            if (bool.TryParse(text, out var boolean))
            {
                value = boolean;
                return true;
            }

            error = "布尔值必须是 true 或 false。";
            return false;
        }

        if (type == typeof(int))
        {
            if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var integer))
            {
                value = integer;
                return true;
            }

            error = "整数格式不正确。";
            return false;
        }

        if (type == typeof(long))
        {
            if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var longValue))
            {
                value = longValue;
                return true;
            }

            error = "整数格式不正确。";
            return false;
        }

        if (type == typeof(double))
        {
            if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
            {
                value = number;
                return true;
            }

            error = "数字格式不正确。";
            return false;
        }

        if (type == typeof(DateTimeOffset) && DateTimeOffset.TryParse(
                text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var timestamp))
        {
            value = timestamp;
            return true;
        }

        error = "设置值无法解析为 " + type.Name + "。";
        return false;
    }

    private static bool IsFollowSentinel(string text) =>
        string.Equals(text, McpPageValueText.FollowSystem, StringComparison.OrdinalIgnoreCase)
        || string.Equals(text, McpPageValueText.FollowUi, StringComparison.OrdinalIgnoreCase);
}
