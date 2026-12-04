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

        return ChecksContext.Failures == before ? 0 : 1;
    }
}
