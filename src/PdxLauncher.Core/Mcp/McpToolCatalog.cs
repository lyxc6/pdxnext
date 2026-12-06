namespace PdxLauncher.Core.Mcp;

/// <summary>MCP 工具目录的唯一事实源，设置页与 MCP 服务共用。</summary>
public static class McpToolCatalog
{
    public static readonly IReadOnlyList<McpToolDescriptor> Tools =
    [
        new("list_games", "列出游戏", "列出已安装的 Paradox 游戏和可上传状态。", McpToolRisk.ReadOnly),
        new("list_mods", "列出本地 Mod", "列出某款游戏下可上传的目录型本地 Mod。", McpToolRisk.ReadOnly),
        new("list_tags", "列出标签", "列出某款游戏上传时可选的 Steam 标签机器名。", McpToolRisk.ReadOnly),
        new("get_upload_draft", "读取上传草稿", "读取某个 Mod 的上传草稿或描述符默认值。", McpToolRisk.ReadOnly),
        new("save_upload_draft", "写入上传草稿", "写入上传表单草稿；不会发布 Mod。", McpToolRisk.Write, McpCapabilityCatalog.UploadWrite),
        new("clear_upload_draft", "删除上传草稿", "删除某个 Mod 的上传草稿。", McpToolRisk.Write, McpCapabilityCatalog.UploadWrite),
        new("mcp_describe_capabilities", "查看 MCP 能力", "列出当前密钥可用的作用域和工具。", McpToolRisk.ReadOnly),
        new("get_playsets_page", "读取播放集页", "按游戏读取播放集列表；可分页。", McpToolRisk.ReadOnly, McpCapabilityCatalog.PlaySetsRead),
        new("get_play_set_detail", "读取播放集详情", "读取某个播放集的 Mod 行与 DLC 行；写操作前先取 id。", McpToolRisk.ReadOnly, McpCapabilityCatalog.PlaySetsRead),
        new("get_settings_page", "读取设置页", "读取可公开的设置项；不包含密钥、代理凭据和账号信息。", McpToolRisk.ReadOnly, McpCapabilityCatalog.SettingsRead),
        new("get_save_backups", "列出存档备份", "列出某款游戏的存档备份。", McpToolRisk.ReadOnly, McpCapabilityCatalog.SavesWrite),
        new("get_workshop_subscription", "读取订阅状态", "读取某个工坊条目的实时订阅状态。", McpToolRisk.ReadOnly, McpCapabilityCatalog.WorkshopWrite),
        new("set_setting", "修改设置项", "直接修改白名单设置项；由运行中的启动器执行。", McpToolRisk.Write, McpCapabilityCatalog.SettingsWrite),
        new("create_play_set", "新建播放集", "按名称新建播放集；由运行中的启动器执行。", McpToolRisk.Write, McpCapabilityCatalog.PlaySetsWrite),
        new("rename_play_set", "重命名播放集", "修改播放集名称；由运行中的启动器执行。", McpToolRisk.Write, McpCapabilityCatalog.PlaySetsWrite),
        new("delete_play_set", "删除播放集", "删除播放集及其 Mod / DLC 行；活动播放集不允许删除。", McpToolRisk.Write, McpCapabilityCatalog.PlaySetsWrite),
        new("set_active_play_set", "激活播放集", "把播放集设为活动集并重写游戏加载文件。", McpToolRisk.Write, McpCapabilityCatalog.PlaySetsWrite),
        new("set_mod_enabled", "启用或禁用 Mod", "在某个播放集里启用或禁用一条 Mod。", McpToolRisk.Write, McpCapabilityCatalog.PlaySetsWrite),
        new("set_mod_order", "调整 Mod 顺序", "调整某个播放集里 Mod 的加载顺序。", McpToolRisk.Write, McpCapabilityCatalog.PlaySetsWrite),
        new("set_dlc_enabled", "启用或禁用 DLC", "在某个播放集里启用或禁用一项 DLC。", McpToolRisk.Write, McpCapabilityCatalog.PlaySetsWrite),
        new("subscribe_workshop_item", "订阅工坊条目", "通过 Steam 订阅创意工坊条目；需要先在设置里打开直连订阅。", McpToolRisk.Write, McpCapabilityCatalog.WorkshopWrite),
        new("unsubscribe_workshop_item", "取消订阅工坊条目", "通过 Steam 取消订阅创意工坊条目。", McpToolRisk.Write, McpCapabilityCatalog.WorkshopWrite),
        new("create_save_backup", "新建存档备份", "把某个存档文件备份到存档备份库。", McpToolRisk.Write, McpCapabilityCatalog.SavesWrite),
        new("restore_save_backup", "恢复存档备份", "把某个备份恢复成存档文件；默认不覆盖同名存档。", McpToolRisk.Write, McpCapabilityCatalog.SavesWrite),
        new("delete_save_backup", "删除存档备份", "删除一条存档备份及其 sidecar。", McpToolRisk.Write, McpCapabilityCatalog.SavesWrite),
    ];

    /// <summary>按工具名查找目录项。</summary>
    public static McpToolDescriptor? Find(string name) =>
        Tools.FirstOrDefault(tool => string.Equals(tool.Name, name, StringComparison.Ordinal));
}
