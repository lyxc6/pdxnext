namespace PdxLauncher.Checks;

using PdxLauncher.Core.Abstractions;
using PdxLauncher.Core.Mcp;

/// <summary>MCP 工具目录的权限映射与危险操作边界自检。</summary>
public static class McpToolCatalogChecks
{
    public static int Run(IFileSystem fs)
    {
        ArgumentNullException.ThrowIfNull(fs);
        var before = ChecksContext.Failures;

        var capability = McpToolCatalog.Find("mcp_describe_capabilities");
        var playsets = McpToolCatalog.Find("get_playsets_page");
        var settings = McpToolCatalog.Find("get_settings_page");
        var setSetting = McpToolCatalog.Find("set_setting");
        var createPlaySet = McpToolCatalog.Find("create_play_set");

        ChecksContext.Check("能力发现工具在目录中", capability is not null);
        ChecksContext.Check("播放集只读工具在目录中", playsets is not null);
        ChecksContext.Check("设置只读工具在目录中", settings is not null);
        ChecksContext.Check("设置写入工具在目录中", setSetting is not null);
        ChecksContext.Check("播放集写入工具在目录中", createPlaySet is not null);
        ChecksContext.Check(
            "变更计划工具已移除",
            McpToolCatalog.Find("create_change_plan") is null
            && McpToolCatalog.Find("apply_change_plan") is null);
        ChecksContext.Check("播放集工具要求读取能力", playsets?.Capability == McpCapabilityCatalog.PlaySetsRead);
        ChecksContext.Check("设置工具要求读取能力", settings?.Capability == McpCapabilityCatalog.SettingsRead);
        ChecksContext.Check("设置写工具要求设置写能力", setSetting?.Capability == McpCapabilityCatalog.SettingsWrite);
        ChecksContext.Check("播放集写工具要求播放集写能力", createPlaySet?.Capability == McpCapabilityCatalog.PlaySetsWrite);
        ChecksContext.Check(
            "每个工具都能被目录里的某项能力放行",
            McpToolCatalog.Tools.All(tool => McpCapabilityCatalog.CapabilityFor(tool.Name) is not null));
        ChecksContext.Check(
            "写工具的风险标记与能力一致",
            McpToolCatalog.Tools.All(tool =>
                (tool.Risk == McpToolRisk.Write) == McpCapabilityCatalog.IsWriteTool(tool.Name)));
        ChecksContext.Check("工具名无重复", McpToolCatalog.Tools.Count == McpToolCatalog.Tools.Select(tool => tool.Name).Distinct().Count());

        // 调用记录与工具筛选都要显示「本地化名 · 机器名」，目录里每个工具必须在两种语言里都有短名。
        // 键名由 McpToolNameKey.For 推导，和 App 取文案走的是同一套规则。
        var root = I18nResw.RepoRoot();
        var zh = I18nResw.Read(root, I18nResw.SimplifiedChinese);
        var en = I18nResw.Read(root, I18nResw.English);
        var missingZh = McpToolCatalog.Tools
            .Where(tool => I18nResw.Get(zh, McpToolNameKey.For(tool.Name) ?? string.Empty) is not { Length: > 0 })
            .Select(tool => tool.Name)
            .ToArray();
        var missingEn = McpToolCatalog.Tools
            .Where(tool => I18nResw.Get(en, McpToolNameKey.For(tool.Name) ?? string.Empty) is not { Length: > 0 })
            .Select(tool => tool.Name)
            .ToArray();
        ChecksContext.Check(
            "工具短名: zh-CN 覆盖目录全部工具",
            missingZh.Length == 0,
            missingZh.Length == 0 ? null : string.Join(", ", missingZh));
        ChecksContext.Check(
            "工具短名: en-US 覆盖目录全部工具",
            missingEn.Length == 0,
            missingEn.Length == 0 ? null : string.Join(", ", missingEn));
        ChecksContext.Equal(
            "工具短名: 下划线工具名按段首字母大写",
            "SettingsMcpToolNameMcpDescribeCapabilities",
            McpToolNameKey.For("mcp_describe_capabilities"));
        ChecksContext.Check("工具短名: 非法工具名不产键", McpToolNameKey.For("<invalid>") is null);

        return ChecksContext.Failures == before ? 0 : 1;
    }
}
