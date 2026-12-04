namespace PdxLauncher.Core.Mcp;

/// <summary>
/// MCP 密钥可勾选的业务能力目录。能力是用户能理解的授权单位，
/// 每个能力映射到一组工具；存储仍写在 <c>mcp_access_keys.allowed_tools</c>
/// 这一列（逗号分隔的能力 id），不需要改表结构。
/// <para>
/// 读写分开：<c>*.read</c> 只放行读取工具，<c>*.write</c> 只放行写工具。
/// 写工具一律经运行中的 App 执行（命令桥），MCP 进程自己不改盘。
/// </para>
/// </summary>
public static class McpCapabilityCatalog
{
    public const string GamesRead = "games.read";
    public const string UploadRead = McpPermissionScopes.UploadRead;
    public const string UploadWrite = McpPermissionScopes.UploadWrite;
    public const string PlaySetsRead = McpPermissionScopes.PlaySetsRead;
    public const string PlaySetsWrite = "playsets.write";
    public const string SettingsRead = McpPermissionScopes.SettingsRead;
    public const string SettingsWrite = "settings.write";
    public const string WorkshopWrite = "workshop.write";
    public const string SavesWrite = "saves.write";

    /// <summary>已登记的能力；顺序即设置页的显示顺序。</summary>
    public static readonly IReadOnlyList<string> All =
    [
        GamesRead,
        UploadRead,
        UploadWrite,
        PlaySetsRead,
        PlaySetsWrite,
        SettingsRead,
        SettingsWrite,
        WorkshopWrite,
        SavesWrite,
    ];

    /// <summary>没有密钥时的兼容模式只给读取能力；写入必须由密钥显式授权。</summary>
    public static readonly IReadOnlyList<string> ReadOnly =
    [
        GamesRead,
        UploadRead,
        PlaySetsRead,
        SettingsRead,
    ];

    private static readonly Dictionary<string, string[]> ToolsByCapability =
        new(StringComparer.Ordinal)
        {
            [GamesRead] = ["list_games", "list_mods", "list_tags"],
            [UploadRead] = ["get_upload_draft"],
            [UploadWrite] = ["save_upload_draft", "clear_upload_draft"],
            [PlaySetsRead] = ["get_playsets_page", "get_play_set_detail"],
            [PlaySetsWrite] =
            [
                "create_play_set",
                "rename_play_set",
                "delete_play_set",
                "set_active_play_set",
                "set_mod_enabled",
                "set_mod_order",
                "set_dlc_enabled",
            ],
            [SettingsRead] = ["get_settings_page"],
            [SettingsWrite] = ["set_setting"],
            [WorkshopWrite] = ["get_workshop_subscription", "subscribe_workshop_item", "unsubscribe_workshop_item"],
            [SavesWrite] = ["get_save_backups", "create_save_backup", "restore_save_backup", "delete_save_backup"],
        };

    /// <summary>
    /// 老版本写进库里的作用域/工具名 → 新能力，用于读旧密钥时归一化。
    /// <para>
    /// 旧的「提议变更」（<c>*.plan</c> / <c>*.write.safe</c>）一律降为对应的<b>读</b>能力：
    /// 它原本只能提交计划、由用户在界面批准，读权限严格弱于它，不构成静默提权。
    /// 写能力必须由用户在密钥编辑页重新勾选。
    /// </para>
    /// </summary>
    private static readonly Dictionary<string, string[]> LegacyAliases =
        new(StringComparer.Ordinal)
        {
            [McpPermissionScopes.PlaySetsWriteSafe] = [PlaySetsRead],
            ["playsets.plan"] = [PlaySetsRead],
            [McpPermissionScopes.SettingsWriteSafe] = [SettingsRead],
            ["settings.plan"] = [SettingsRead],
            ["get_playsets_page"] = [PlaySetsRead],
            ["get_settings_page"] = [SettingsRead],
            ["get_upload_draft"] = [UploadRead],
            ["save_upload_draft"] = [UploadWrite],
            ["clear_upload_draft"] = [UploadWrite],
            ["create_change_plan"] = [PlaySetsRead, SettingsRead],
            ["list_games"] = [GamesRead],
            ["list_mods"] = [GamesRead],
            ["list_tags"] = [GamesRead],
        };

    public static bool IsValid(string? capability) =>
        capability is not null && All.Contains(capability, StringComparer.Ordinal);

    /// <summary>判断该项能力是否放行该工具。</summary>
    public static bool AllowsTool(string capability, string toolName)
    {
        // 能力发现是元工具：任何持至少一项有效能力的密钥都可调用，不暴露业务数据。
        if (string.Equals(toolName, "mcp_describe_capabilities", StringComparison.Ordinal))
        {
            return IsValid(capability);
        }

        return ToolsByCapability.TryGetValue(capability, out var tools)
            && tools.Contains(toolName, StringComparer.Ordinal);
    }

    /// <summary>该工具需要哪一项能力（目录里的第一项）；用于错误提示与目录展示。</summary>
    public static string? CapabilityFor(string toolName)
    {
        foreach (var capability in All)
        {
            if (AllowsTool(capability, toolName))
            {
                return capability;
            }
        }

        return null;
    }

    /// <summary>写在写能力分组里、但本身只读的辅助工具（查订阅状态 / 列备份）。</summary>
    private static readonly HashSet<string> ReadHelpersInWriteGroups = new(StringComparer.Ordinal)
    {
        "get_workshop_subscription",
        "get_save_backups",
    };

    /// <summary>该工具是否属于写操作（写操作经命令桥交给运行中的 App）。</summary>
    public static bool IsWriteTool(string toolName) =>
        !ReadHelpersInWriteGroups.Contains(toolName)
        && (ToolsByCapability[PlaySetsWrite].Contains(toolName, StringComparer.Ordinal)
            || ToolsByCapability[SettingsWrite].Contains(toolName, StringComparer.Ordinal)
            || ToolsByCapability[WorkshopWrite].Contains(toolName, StringComparer.Ordinal)
            || ToolsByCapability[SavesWrite].Contains(toolName, StringComparer.Ordinal)
            || ToolsByCapability[UploadWrite].Contains(toolName, StringComparer.Ordinal));

    /// <summary>
    /// 把库里的旧值（作用域、工具名、<c>*</c>）归一到能力列表。
    /// 旧版对任意密钥都隐式放行只读工具，所以只要旧值里出现过任何作用域，
    /// 就补上 <see cref="GamesRead"/>，避免升级后 AI 突然看不到游戏列表。
    /// </summary>
    public static IReadOnlyList<string> Normalize(IReadOnlyList<string> stored)
    {
        if (stored.Any(item => string.Equals(item, "*", StringComparison.Ordinal)))
        {
            return All;
        }

        if (stored.Count == 0)
        {
            return [];
        }

        var result = new List<string>();
        var sawLegacy = false;
        foreach (var item in stored)
        {
            if (IsValid(item))
            {
                AddDistinct(result, item);
                continue;
            }

            sawLegacy = true;
            if (LegacyAliases.TryGetValue(item, out var aliases))
            {
                foreach (var alias in aliases)
                {
                    AddDistinct(result, alias);
                }
            }
            else if (McpPermissionScopes.IsValid(item))
            {
                AddDistinct(result, MapLegacyScope(item));
            }
        }

        if (sawLegacy)
        {
            AddDistinct(result, GamesRead);
        }

        return result;
    }

    /// <summary>新密钥按能力排序落库，保证列表稳定。</summary>
    public static string ToStorage(IReadOnlyList<string> capabilities)
    {
        var ordered = All
            .Where(capability => capabilities.Contains(capability, StringComparer.Ordinal))
            .ToArray();
        return ordered.Length == 0 ? string.Empty : string.Join(',', ordered);
    }

    /// <summary>旧作用域常量 → 新能力；未登记的作用域（含 <c>changeplans.approve</c>）一律丢弃。</summary>
    private static string? MapLegacyScope(string scope) => scope switch
    {
        McpPermissionScopes.UploadRead => UploadRead,
        McpPermissionScopes.UploadWrite => UploadWrite,
        McpPermissionScopes.PlaySetsRead => PlaySetsRead,
        McpPermissionScopes.SettingsRead => SettingsRead,
        _ => null,
    };

    private static void AddDistinct(List<string> list, string? capability)
    {
        if (capability is not null && !list.Contains(capability, StringComparer.Ordinal))
        {
            list.Add(capability);
        }
    }
}
