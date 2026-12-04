namespace PdxLauncher.Checks;

using PdxLauncher.Core.Abstractions;
using PdxLauncher.Core.Mcp;

/// <summary>MCP 能力目录与密钥授权的语义自检：读写作权限分离，旧密钥不静默提权。</summary>
public static class McpCapabilityChecks
{
    public static int Run(IFileSystem fs)
    {
        ArgumentNullException.ThrowIfNull(fs);
        var before = ChecksContext.Failures;
        Console.WriteLine("[McpCapabilityChecks] 密钥能力与旧作用域迁移");

        ChecksContext.Check(
            "能力目录含九个能力",
            McpCapabilityCatalog.All.Count == 9);
        ChecksContext.Check(
            "读取能力覆盖旧版隐式放行的工具",
            McpCapabilityCatalog.ReadOnly.Any(capability => McpCapabilityCatalog.AllowsTool(capability, "list_games"))
            && McpCapabilityCatalog.ReadOnly.Any(capability => McpCapabilityCatalog.AllowsTool(capability, "get_upload_draft"))
            && McpCapabilityCatalog.ReadOnly.Any(capability => McpCapabilityCatalog.AllowsTool(capability, "get_playsets_page"))
            && McpCapabilityCatalog.ReadOnly.Any(capability => McpCapabilityCatalog.AllowsTool(capability, "get_settings_page")));
        ChecksContext.Check(
            "读取能力不含任何写入工具",
            !McpCapabilityCatalog.ReadOnly.Any(capability =>
                McpCapabilityCatalog.AllowsTool(capability, "save_upload_draft")
                || McpCapabilityCatalog.AllowsTool(capability, "clear_upload_draft")
                || McpCapabilityCatalog.AllowsTool(capability, "set_setting")
                || McpCapabilityCatalog.AllowsTool(capability, "create_play_set")));
        ChecksContext.Check(
            "写入能力只放行对应工具",
            McpCapabilityCatalog.AllowsTool(McpCapabilityCatalog.UploadWrite, "save_upload_draft")
            && !McpCapabilityCatalog.AllowsTool(McpCapabilityCatalog.UploadWrite, "set_setting")
            && !McpCapabilityCatalog.AllowsTool(McpCapabilityCatalog.SettingsWrite, "create_play_set"));
        ChecksContext.Check(
            "已移除的变更计划工具不被任何能力放行",
            !McpCapabilityCatalog.All.Any(capability =>
                McpCapabilityCatalog.AllowsTool(capability, "create_change_plan")));

        var readOnly = new McpAuthorizedKey("key-read", "只读", McpCapabilityCatalog.ReadOnly);
        var writer = new McpAuthorizedKey(
            "key-write",
            "上传写入",
            [McpCapabilityCatalog.GamesRead, McpCapabilityCatalog.UploadWrite]);
        var playSetWriter = new McpAuthorizedKey(
            "key-playsets",
            "播放集写入",
            [McpCapabilityCatalog.PlaySetsRead, McpCapabilityCatalog.PlaySetsWrite]);
        var settingsWriter = new McpAuthorizedKey(
            "key-settings",
            "设置写入",
            [McpCapabilityCatalog.SettingsRead, McpCapabilityCatalog.SettingsWrite]);
        var all = new McpAuthorizedKey("key-all", "全部", McpCapabilityCatalog.All);

        ChecksContext.Check("只读密钥允许读取工具", readOnly.Allows("get_playsets_page"));
        ChecksContext.Check("只读密钥拒绝写入草稿", !readOnly.Allows("save_upload_draft"));
        ChecksContext.Check("只读密钥拒绝写设置", !readOnly.Allows("set_setting"));
        ChecksContext.Check("上传写入密钥允许写入草稿", writer.Allows("save_upload_draft"));
        ChecksContext.Check("上传写入密钥不会顺带拿到播放集写入", !writer.Allows("create_play_set"));
        ChecksContext.Check("播放集写入密钥允许新建播放集", playSetWriter.Allows("create_play_set"));
        ChecksContext.Check("播放集写入密钥不放行设置写入", !playSetWriter.Allows("set_setting"));
        ChecksContext.Check("设置写入密钥允许修改设置", settingsWriter.Allows("set_setting"));
        ChecksContext.Check("设置写入密钥不放行播放集写入", !settingsWriter.Allows("create_play_set"));
        ChecksContext.Check("全部能力允许任意工具", all.Allows("save_upload_draft") && all.AllowsAllCapabilities);
        ChecksContext.Check("只读密钥允许能力发现元工具", readOnly.Allows("mcp_describe_capabilities"));
        ChecksContext.Check("全部能力密钥允许能力发现元工具", all.Allows("mcp_describe_capabilities"));
        ChecksContext.Check("未知工具默认拒绝", !readOnly.Allows("unknown_tool"));

        ChecksContext.Check(
            "空能力列表保持无能力，不升级为全部",
            McpCapabilityCatalog.Normalize([]).Count == 0);
        ChecksContext.Check(
            "旧 * 归一成全部能力",
            McpCapabilityCatalog.Normalize(["*"]).Count == McpCapabilityCatalog.All.Count);
        ChecksContext.Check(
            "旧的提议变更作用域只降为读，不升级成写",
            McpCapabilityCatalog.Normalize(["playsets.plan", "settings.plan"]) is var planMigrated
            && planMigrated.Contains(McpCapabilityCatalog.PlaySetsRead)
            && planMigrated.Contains(McpCapabilityCatalog.SettingsRead)
            && !planMigrated.Contains(McpCapabilityCatalog.PlaySetsWrite)
            && !planMigrated.Contains(McpCapabilityCatalog.SettingsWrite));
        ChecksContext.Check(
            "旧安全写作用域同样只降为读",
            McpCapabilityCatalog.Normalize(["playsets.write.safe", "settings.write.safe"]) is var safeMigrated
            && safeMigrated.Contains(McpCapabilityCatalog.PlaySetsRead)
            && safeMigrated.Contains(McpCapabilityCatalog.SettingsRead)
            && !safeMigrated.Contains(McpCapabilityCatalog.PlaySetsWrite)
            && !safeMigrated.Contains(McpCapabilityCatalog.SettingsWrite));
        ChecksContext.Check(
            "旧作用域归一并补上游戏浏览",
            McpCapabilityCatalog.Normalize(["upload.read", "playsets.write.safe"])
                is var migrated
            && migrated.Contains(McpCapabilityCatalog.GamesRead)
            && !migrated.Contains(McpCapabilityCatalog.UploadWrite));
        ChecksContext.Check(
            "旧工具名归一成对应能力",
            McpCapabilityCatalog.Normalize(["get_upload_draft", "save_upload_draft"])
                .Contains(McpCapabilityCatalog.UploadWrite));
        ChecksContext.Check(
            "旧的批准作用域被丢弃",
            !McpCapabilityCatalog.Normalize(["changeplans.approve", "games.read"])
                .Contains("changeplans.approve"));
        ChecksContext.Check(
            "落库按能力目录排序",
            McpCapabilityCatalog.ToStorage(
                [McpCapabilityCatalog.SettingsWrite, McpCapabilityCatalog.GamesRead])
                == McpCapabilityCatalog.GamesRead + "," + McpCapabilityCatalog.SettingsWrite);

        return ChecksContext.Failures == before ? 0 : 1;
    }
}
