namespace PdxLauncher.Mcp;

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

using PdxLauncher.Core.Abstractions;
using PdxLauncher.Core.Configuration;
using PdxLauncher.Core.Contracts;
using PdxLauncher.Core.Dlc;
using PdxLauncher.Core.Games;
using PdxLauncher.Core.Infrastructure;
using PdxLauncher.Core.Mcp;
using PdxLauncher.Core.ModStudio;
using PdxLauncher.Core.Saves;
using PdxLauncher.Core.Playsets;
using PdxLauncher.Core.Storage;
using PdxLauncher.Core.Steam;

/// <summary>一个 MCP 工具的调用结果：协议层只关心“是不是错误 + 给 AI 看的文本”。</summary>
internal readonly record struct McpToolResult(bool IsError, string Text);

/// <summary>
/// MCP 工具实现：把上传表单草稿暴露给 AI。
/// <para>
/// 工具只读写草稿文件，不发布、不改描述符、不碰 Steam。所有写操作先经过
/// <see cref="ModDescriptorRules"/> / <see cref="ModTagCatalog"/> / <see cref="ModPublishLimits"/>
/// 校验，避免 AI 写出启动器上传时才会失败的草稿。
/// </para>
/// </summary>
internal sealed class McpTools
{
    private static readonly JsonSerializerOptions PrettyJson = new() { WriteIndented = true };

    private readonly IFileSystem _fileSystem;
    private readonly IAppLogger _logger;
    private readonly ModUploadDraftStore _drafts;
    private readonly GameCatalog _gameCatalog;
    private readonly ModCatalog _modCatalog;
    private readonly PdxDatabase _database;
    private readonly PlaySetStoreRouter _playSetRouter;
    private readonly AppSettingsStore _settingsStore;
    private readonly ISaveGameBackupService _backups;
    private readonly McpCommandPipe _commandPipe;
    private readonly bool _legacyReadOnly;
    private McpAuthorizedKey? _authorizedKey;
    private string? _accessToken;

    private IReadOnlyList<GameInstallation>? _gameCache;
    private readonly Dictionary<string, IReadOnlyList<ModCandidate>> _modCache =
        new(StringComparer.OrdinalIgnoreCase);

    public McpTools(IFileSystem fileSystem, IAppLogger logger, string dataRoot)
        : this(fileSystem, logger, dataRoot, legacyReadOnly: false)
    {
    }

    /// <summary>
    /// 构造工具集合。带密钥时工具按密钥能力过滤；未传密钥的兼容模式只登记读取能力，
    /// 所以 <paramref name="legacyReadOnly"/> 只为 true 时（兼容模式）才砍掉写入工具。
    /// </summary>
    public McpTools(
        IFileSystem fileSystem,
        IAppLogger logger,
        string dataRoot,
        bool legacyReadOnly)
    {
        _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _drafts = new ModUploadDraftStore(fileSystem, dataRoot);
        _gameCatalog = new GameCatalog(fileSystem, logger);
        _modCatalog = new ModCatalog(fileSystem, logger);
        _legacyReadOnly = legacyReadOnly;
        _database = new PdxDatabase(fileSystem, logger, Path.Combine(dataRoot, PdxDatabase.FileName));
        var clock = new SystemClock();
        var documents = new SqliteJsonDocumentStore(_database, logger, clock);
        _settingsStore = new AppSettingsStore(documents, logger);
        _playSetRouter = new PlaySetStoreRouter(fileSystem, logger, clock, _database, _modCatalog, new DlcCatalog(fileSystem, logger));
        _backups = new SaveBackupService(fileSystem, logger, dataRoot);
        _commandPipe = new McpCommandPipe(AppContext.BaseDirectory);
    }

    /// <summary>协议层在认证成功后设置：写命令要用原始 token 让 App 二次认证。</summary>
    public void SetAccessToken(string? token) => _accessToken = token;

    /// <summary>tools/list 的返回。</summary>
    public JsonArray ListTools()
    {
        var tools = new JsonArray
        {
            Tool(
                "list_games",
                "列出已安装的 Paradox 游戏；canUpload=true 的游戏支持本启动器上传到 Steam 创意工坊。",
                Schema(new JsonObject())),

            Tool(
                "list_mods",
                "列出某款游戏下的本地 mod（只含能读描述符、可上传的目录型 mod）。",
                Schema(
                    new JsonObject
                    {
                        ["gameId"] = Property("string", "游戏 id，例如 victoria3、ck3。"),
                    },
                    "gameId")),

            Tool(
                "list_tags",
                "列出某款游戏上传时可选的 Steam 标签机器名；界面会按当前语言显示译文。",
                Schema(
                    new JsonObject
                    {
                        ["gameId"] = Property("string", "游戏 id，例如 victoria3、ck3。"),
                    },
                    "gameId")),

            Tool(
                "get_upload_draft",
                "读取某个 mod 的上传草稿；没有草稿时返回描述符里的默认标题、描述与标签。",
                Schema(
                    new JsonObject
                    {
                        ["gameId"] = Property("string", "游戏 id。"),
                        ["modPath"] = Property("string", "mod 目录全路径，来自 list_mods。"),
                    },
                    "gameId",
                    "modPath")),

            Tool(
                "mcp_describe_capabilities",
                "列出当前 MCP 密钥可用的作用域、工具和页面映射。",
                Schema(new JsonObject())),

            Tool(
                "get_playsets_page",
                "按游戏读取播放集页的业务数据；只返回展示字段并支持分页。",
                Schema(
                    new JsonObject
                    {
                        ["gameId"] = Property("string", "游戏 id；留空时取第一个已安装游戏。"),
                        ["offset"] = Property("integer", "分页起点，默认 0。"),
                        ["limit"] = Property("integer", "每页条数，默认 20，最大 100。"),
                    })),

            Tool(
                "get_settings_page",
                "读取设置页中可公开的设置项；每行带 writable 标记；不返回密钥、代理凭据、翻译 API key 或账号信息。",
                Schema(
                    new JsonObject
                    {
                        ["offset"] = Property("integer", "分页起点，默认 0。"),
                        ["limit"] = Property("integer", "每页条数，默认 20，最大 100。"),
                    })),

            Tool(
                "get_play_set_detail",
                "读取某个播放集的 Mod 行与 DLC 行；写 Mod / DLC 之前先取这里的 id。",
                Schema(
                    new JsonObject
                    {
                        ["gameId"] = Property("string", "游戏 id；留空时取当前游戏。"),
                        ["playSetId"] = Property("string", "播放集 id（get_playsets_page 返回的 id）。"),
                    },
                    "playSetId")),

            Tool(
                "get_save_backups",
                "列出某款游戏的存档备份（文件名、大小、时间、sha256）。",
                Schema(
                    new JsonObject
                    {
                        ["gameId"] = Property("string", "游戏 id；留空时取当前游戏。"),
                    })),

            Tool(
                "get_workshop_subscription",
                "通过运行中的启动器读取某个工坊条目的实时订阅状态；需要先打开启动器。",
                Schema(
                    new JsonObject
                    {
                        ["gameId"] = Property("string", "游戏 id；留空时取当前游戏。"),
                        ["itemId"] = Property("string", "工坊条目 id（publishedFileId）。"),
                    },
                    "itemId")),

        };

        if (!_legacyReadOnly)
        {
            tools.Add(Tool(
                "save_upload_draft",
                "写入（或部分更新）某个 mod 的上传草稿。只写草稿，不会发布；标题、描述、标签等会先按启动器的上传限制校验。",
                Schema(
                    new JsonObject
                    {
                        ["gameId"] = Property("string", "游戏 id。"),
                        ["modPath"] = Property("string", "mod 目录全路径，来自 list_mods。"),
                        ["title"] = Property("string", "工坊标题；不传则保留草稿/描述符里的值。"),
                        ["description"] = Property("string", "工坊描述，支持 BBCode。"),
                        ["tags"] = new JsonObject
                        {
                            ["type"] = "array",
                            ["items"] = new JsonObject { ["type"] = "string" },
                            ["description"] = "标签机器名，先用 list_tags 查看可用值。",
                        },
                        ["visibility"] = new JsonObject
                        {
                            ["type"] = "string",
                            ["enum"] = new JsonArray("public", "friends", "private", "unlisted"),
                            ["description"] = "可见性。",
                        },
                        ["changeNote"] = new JsonObject
                        {
                            ["type"] = new JsonArray("string", "null"),
                            ["description"] = "更新说明；null 表示不写。",
                        },
                        ["contentDescriptors"] = new JsonObject
                        {
                            ["type"] = "array",
                            ["items"] = new JsonObject
                            {
                                ["type"] = "integer",
                                ["minimum"] = 1,
                                ["maximum"] = 5,
                            },
                            ["description"] = "内容描述词 id：1 裸露 / 2 暴力 / 3 仅成人 / 4 频繁裸露 / 5 成人内容。",
                        },
                    },
                    "gameId",
                    "modPath")));
            tools.Add(Tool(
                "clear_upload_draft",
                "删除某个 mod 的上传草稿。",
                Schema(
                    new JsonObject
                    {
                        ["gameId"] = Property("string", "游戏 id。"),
                        ["modPath"] = Property("string", "mod 目录全路径。"),
                    },
                    "gameId",
                    "modPath")));
        }

        // 写工具由运行中的 App 执行；tools/list 里是否暴露仍由密钥能力过滤（见 McpServer.FilterTools）。
        tools.Add(Tool(
            "set_setting",
            "直接修改一个白名单设置项；由运行中的启动器执行。凭据与 MCP 权限开关不可写。",
            Schema(
                new JsonObject
                {
                    ["key"] = Property("string", "设置键；用 get_settings_page 查看，writable=true 的才可写。"),
                    ["value"] = Property("string", "展示值文本（与 get_settings_page 读到的 value 同格式）。"),
                },
                "key", "value")));

        tools.Add(Tool(
            "create_play_set",
            "在某款游戏下新建播放集；由运行中的启动器执行。",
            Schema(
                new JsonObject
                {
                    ["gameId"] = Property("string", "游戏 id。"),
                    ["name"] = Property("string", "新播放集名称。"),
                },
                "gameId", "name")));

        tools.Add(Tool(
            "rename_play_set",
            "重命名播放集；由运行中的启动器执行。",
            Schema(
                new JsonObject
                {
                    ["gameId"] = Property("string", "游戏 id。"),
                    ["playSetId"] = Property("string", "播放集 id。"),
                    ["name"] = Property("string", "新名称。"),
                },
                "gameId", "playSetId", "name")));

        tools.Add(Tool(
            "delete_play_set",
            "删除播放集及其 Mod / DLC 行；活动播放集不允许删除。",
            Schema(
                new JsonObject
                {
                    ["gameId"] = Property("string", "游戏 id。"),
                    ["playSetId"] = Property("string", "播放集 id。"),
                },
                "gameId", "playSetId")));

        tools.Add(Tool(
            "set_active_play_set",
            "激活播放集并重写游戏加载文件。",
            Schema(
                new JsonObject
                {
                    ["gameId"] = Property("string", "游戏 id。"),
                    ["playSetId"] = Property("string", "播放集 id。"),
                },
                "gameId", "playSetId")));

        tools.Add(Tool(
            "set_mod_enabled",
            "在某个播放集里启用或禁用一条 Mod；id 来自 get_play_set_detail。",
            Schema(
                new JsonObject
                {
                    ["gameId"] = Property("string", "游戏 id。"),
                    ["playSetId"] = Property("string", "播放集 id。"),
                    ["modId"] = Property("string", "mod id。"),
                    ["enabled"] = Property("boolean", "true 启用 / false 禁用。"),
                },
                "gameId", "playSetId", "modId", "enabled")));

        tools.Add(Tool(
            "set_mod_order",
            "调整某个播放集里 Mod 的加载顺序；modIds 必须是当前的全部 mod id。",
            Schema(
                new JsonObject
                {
                    ["gameId"] = Property("string", "游戏 id。"),
                    ["playSetId"] = Property("string", "播放集 id。"),
                    ["modIds"] = new JsonObject
                    {
                        ["type"] = "array",
                        ["items"] = new JsonObject { ["type"] = "string" },
                        ["description"] = "按目标顺序排列的全部 mod id。",
                    },
                },
                "gameId", "playSetId", "modIds")));

        tools.Add(Tool(
            "set_dlc_enabled",
            "在某个播放集里启用或禁用一项 DLC；dlcId 来自 get_play_set_detail。",
            Schema(
                new JsonObject
                {
                    ["gameId"] = Property("string", "游戏 id。"),
                    ["playSetId"] = Property("string", "播放集 id。"),
                    ["dlcId"] = Property("string", "DLC id。"),
                    ["enabled"] = Property("boolean", "true 启用 / false 禁用。"),
                },
                "gameId", "playSetId", "dlcId", "enabled")));

        tools.Add(Tool(
            "subscribe_workshop_item",
            "通过 Steam 订阅创意工坊条目；需要先在设置里打开工坊直连订阅。",
            Schema(
                new JsonObject
                {
                    ["gameId"] = Property("string", "游戏 id；留空时取当前游戏。"),
                    ["itemId"] = Property("string", "工坊条目 id（publishedFileId）。"),
                },
                "itemId")));

        tools.Add(Tool(
            "unsubscribe_workshop_item",
            "通过 Steam 取消订阅创意工坊条目，并清理本机内容。",
            Schema(
                new JsonObject
                {
                    ["gameId"] = Property("string", "游戏 id；留空时取当前游戏。"),
                    ["itemId"] = Property("string", "工坊条目 id（publishedFileId）。"),
                },
                "itemId")));

        tools.Add(Tool(
            "create_save_backup",
            "把某个存档文件备份到启动器的存档备份库。",
            Schema(
                new JsonObject
                {
                    ["gameId"] = Property("string", "游戏 id。"),
                    ["sourcePath"] = Property("string", "存档文件全路径。"),
                },
                "gameId", "sourcePath")));

        tools.Add(Tool(
            "restore_save_backup",
            "恢复一条存档备份；默认不覆盖同名存档。",
            Schema(
                new JsonObject
                {
                    ["backupPath"] = Property("string", "备份文件全路径或文件名，来自 get_save_backups。"),
                    ["overwrite"] = new JsonObject
                    {
                        ["type"] = "boolean",
                        ["description"] = "true = 先把现有存档移入回收站再写回原名；默认 false。",
                    },
                },
                "backupPath")));

        tools.Add(Tool(
            "delete_save_backup",
            "删除一条存档备份及其 sidecar（不可撤销）。",
            Schema(
                new JsonObject
                {
                    ["backupPath"] = Property("string", "备份文件全路径或文件名，来自 get_save_backups。"),
                },
                "backupPath")));

        return tools;
    }

    /// <summary>tools/call 的分发。</summary>
    public async Task<McpToolResult> CallAsync(
        string name,
        JsonObject arguments,
        CancellationToken cancellationToken)
    {
        try
        {
            var retired = string.Equals(name, "create_change_plan", StringComparison.Ordinal);
            if (!retired && !IsToolAllowed(name))
            {
                throw new McpToolException("工具 " + name + " 未在当前 MCP 密钥的权限中授权；可在设置 → MCP 里编辑密钥权限");
            }

            var result = name switch
            {
                "list_games" => await ListGamesAsync(cancellationToken).ConfigureAwait(false),
                "list_mods" => await ListModsAsync(arguments, cancellationToken).ConfigureAwait(false),
                "list_tags" => await ListTagsAsync(arguments, cancellationToken).ConfigureAwait(false),
                "get_upload_draft" => await GetUploadDraftAsync(arguments, cancellationToken).ConfigureAwait(false),
                "save_upload_draft" => await SaveUploadDraftAsync(arguments, cancellationToken).ConfigureAwait(false),
                "clear_upload_draft" => await ClearUploadDraftAsync(arguments, cancellationToken).ConfigureAwait(false),
                "mcp_describe_capabilities" => DescribeCapabilities(),
                "get_playsets_page" => await GetPlaysetsPage(arguments, cancellationToken).ConfigureAwait(false),
                "get_settings_page" => GetSettingsPage(arguments),
                "get_play_set_detail" => await GetPlaySetDetailAsync(arguments, cancellationToken).ConfigureAwait(false),
                "get_save_backups" => await GetSaveBackupsAsync(arguments, cancellationToken).ConfigureAwait(false),
                "get_workshop_subscription" => await ForwardAsync(name, arguments, cancellationToken).ConfigureAwait(false),
                "set_setting" or "create_play_set" or "rename_play_set" or "delete_play_set"
                    or "set_active_play_set" or "set_mod_enabled" or "set_mod_order" or "set_dlc_enabled"
                    or "subscribe_workshop_item" or "unsubscribe_workshop_item"
                    or "create_save_backup" or "restore_save_backup" or "delete_save_backup"
                    => await ForwardAsync(name, arguments, cancellationToken).ConfigureAwait(false),
                "create_change_plan" => throw new McpToolException(
                    "create_change_plan 已停用：PdxNext 不再走「提交计划 → 用户批准」流程，"
                    + "请直接调用对应的写入工具（如 set_setting、create_play_set）。"),
                _ => throw new McpToolException("未知工具：" + name),
            };

            return new McpToolResult(false, result.ToJsonString(PrettyJson));
        }
        catch (McpToolException exception)
        {
            return new McpToolResult(true, exception.Message);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            _logger.Error("MCP 工具 " + name + " 失败", exception);
            return new McpToolResult(true, "内部错误：" + exception.Message);
        }
    }

    /// <summary>
    /// 工具是否在当前密钥能力内。写入工具只认密钥能力，不再被全局开关二次压制；
    /// 兼容模式没有密钥，只放行 <see cref="McpLegacyAuthorization"/> 里的读取能力。
    /// </summary>
    private bool IsToolAllowed(string name)
    {
        var authorization = _authorizedKey ?? (_legacyReadOnly ? McpLegacyAuthorization.Instance : null);
        return authorization is null || authorization.Allows(name);
    }

    /// <summary>由协议层在密钥认证成功后设置，用于记录写命令的来源密钥。</summary>
    public void SetAuthorizedKey(McpAuthorizedKey? authorizedKey) => _authorizedKey = authorizedKey;

    private static JsonNode DescribeCapabilities()
    {
        var scopes = new JsonArray();
        foreach (var capability in McpCapabilityCatalog.All)
        {
            scopes.Add(capability);
        }

        return new JsonObject
        {
            ["schemaVersion"] = 2,
            ["capabilities"] = scopes,
            ["pages"] = new JsonObject
            {
                ["playsets"] = McpCapabilityCatalog.PlaySetsRead,
                ["settings"] = McpCapabilityCatalog.SettingsRead,
            },
            ["writeMode"] = "direct-write-via-running-app",
            ["note"] = "写入工具由运行中的 PdxNext 执行；启动器未运行时写工具会返回 APP_NOT_RUNNING。",
        };
    }

    private async Task<JsonNode> GetPlaysetsPage(JsonObject arguments, CancellationToken cancellationToken)
    {
        var gameId = ReadString(arguments, "gameId") ?? string.Empty;
        var offset = (int)ReadInt(arguments, "offset", 0);
        var limit = (int)ReadInt(arguments, "limit", McpPageSnapshotPaging.DefaultLimit);
        var games = await GetGamesAsync(cancellationToken).ConfigureAwait(false);
        var game = string.IsNullOrWhiteSpace(gameId)
            ? games.FirstOrDefault()
            : games.FirstOrDefault(candidate => string.Equals(candidate.GameId, gameId, StringComparison.OrdinalIgnoreCase));
        IReadOnlyList<PlaySet> sets = game is null
            ? []
            : await _playSetRouter.GetPlaySetsAsync(game, cancellationToken).ConfigureAwait(false);
        var rows = sets
            .OrderBy(set => set.Name, StringComparer.OrdinalIgnoreCase)
            .Select(set => new McpPageRow(
                set.Id.ToString("D"),
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["name"] = set.Name,
                    ["isActive"] = McpPageValueText.Bool(set.IsActive),
                }))
            .ToArray();
        return SnapshotJson(McpPageSnapshotPaging.Slice(
            "playsets",
            "播放集",
            game?.GameId ?? gameId,
            rows,
            offset,
            limit));
    }

    private JsonNode GetSettingsPage(JsonObject arguments)
    {
        var offset = (int)ReadInt(arguments, "offset", 0);
        var limit = (int)ReadInt(arguments, "limit", McpPageSnapshotPaging.DefaultLimit);
        return SnapshotJson(McpPageSnapshotSource.Settings(_settingsStore.Load(), offset, limit));
    }

    /// <summary>读取一个播放集的 Mod / DLC 行，写工具需要的 id 都从这里取。</summary>
    private async Task<JsonNode> GetPlaySetDetailAsync(JsonObject arguments, CancellationToken cancellationToken)
    {
        var gameId = ReadString(arguments, "gameId") ?? string.Empty;
        var playSetIdText = RequireString(arguments, "playSetId");
        if (!Guid.TryParse(playSetIdText, out var playSetId))
        {
            throw new McpToolException("playSetId 必须是 GUID。");
        }

        var games = await GetGamesAsync(cancellationToken).ConfigureAwait(false);
        var game = string.IsNullOrWhiteSpace(gameId)
            ? games.FirstOrDefault()
            : games.FirstOrDefault(candidate => string.Equals(candidate.GameId, gameId, StringComparison.OrdinalIgnoreCase));
        if (game is null)
        {
            throw new McpToolException("找不到该游戏：" + gameId);
        }

        var sets = await _playSetRouter.GetPlaySetsAsync(game, cancellationToken).ConfigureAwait(false);
        var set = sets.FirstOrDefault(candidate => candidate.Id == playSetId);
        if (set is null)
        {
            throw new McpToolException("找不到该播放集：" + playSetIdText);
        }

        var mods = await _playSetRouter
            .GetPlaySetModsAsync(game, playSetId, cancellationToken)
            .ConfigureAwait(false);
        var dlcs = await _playSetRouter
            .GetPlaySetDlcsAsync(game, playSetId, cancellationToken)
            .ConfigureAwait(false);

        var modArray = new JsonArray();
        foreach (var mod in mods.OrderBy(mod => mod.Position))
        {
            modArray.Add(new JsonObject
            {
                ["modId"] = mod.ModId.ToString("D"),
                ["name"] = mod.Name,
                ["enabled"] = McpPageValueText.Bool(mod.Enabled),
                ["position"] = mod.Position,
            });
        }

        var dlcArray = new JsonArray();
        foreach (var dlc in dlcs.OrderBy(dlc => dlc.DlcId, StringComparer.OrdinalIgnoreCase))
        {
            dlcArray.Add(new JsonObject
            {
                ["dlcId"] = dlc.DlcId,
                ["enabled"] = McpPageValueText.Bool(dlc.Enabled),
            });
        }

        return new JsonObject
        {
            ["gameId"] = game.GameId,
            ["playSetId"] = playSetIdText,
            ["name"] = set.Name,
            ["isActive"] = McpPageValueText.Bool(set.IsActive),
            ["mods"] = modArray,
            ["dlcs"] = dlcArray,
        };
    }

    /// <summary>列出存档备份，供恢复 / 删除工具取 backupPath。</summary>
    private async Task<JsonNode> GetSaveBackupsAsync(JsonObject arguments, CancellationToken cancellationToken)
    {
        var gameId = ReadString(arguments, "gameId") ?? string.Empty;
        var entries = await _backups.ListBackupsAsync(gameId, cancellationToken).ConfigureAwait(false);
        var array = new JsonArray();
        foreach (var entry in entries)
        {
            array.Add(new JsonObject
            {
                ["backupPath"] = entry.BackupPath,
                ["fileName"] = Path.GetFileName(entry.BackupPath),
                ["gameId"] = entry.GameId,
                ["originalFileName"] = entry.OriginalFileName,
                ["sizeBytes"] = entry.SizeBytes,
                ["sha256"] = entry.Sha256,
                ["createdUtc"] = entry.CreatedUtc.ToString("O", CultureInfo.InvariantCulture),
                ["degraded"] = McpPageValueText.Bool(entry.IsDegraded),
            });
        }

        return new JsonObject { ["gameId"] = gameId, ["backups"] = array };
    }

    /// <summary>
    /// 把命令转发给运行中的 App。App 会用原始 token 二次认证与复核能力，
    /// 所以这里只需要保证「调用方密钥本来就能调这个工具」。
    /// </summary>
    private async Task<JsonNode> ForwardAsync(
        string toolName,
        JsonObject arguments,
        CancellationToken cancellationToken)
    {
        var capability = McpCapabilityCatalog.CapabilityFor(toolName)
            ?? throw new McpToolException("工具没有对应的能力映射：" + toolName);
        var request = new McpCommandRequest(
            Guid.NewGuid().ToString("N"),
            toolName,
            capability,
            _accessToken ?? string.Empty,
            (JsonObject)arguments.DeepClone());

        var response = await _commandPipe.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (!response.Ok)
        {
            throw new McpToolException(
                "写操作未执行（" + response.ErrorCode + "）：" + response.Message);
        }

        return response.Data ?? new JsonObject { ["ok"] = true };
    }

    private static JsonObject SnapshotJson(McpPageSnapshot snapshot)
    {
        var rows = new JsonArray();
        foreach (var row in snapshot.Rows)
        {
            var values = new JsonObject();
            foreach (var pair in row.Values)
            {
                values[pair.Key] = pair.Value;
            }

            rows.Add(new JsonObject
            {
                ["id"] = row.Id,
                ["values"] = values,
            });
        }

        return new JsonObject
        {
            ["pageId"] = snapshot.PageId,
            ["displayName"] = snapshot.DisplayName,
            ["gameId"] = snapshot.GameId,
            ["rows"] = rows,
            ["totalCount"] = snapshot.TotalCount,
            ["offset"] = snapshot.Offset,
            ["hasMore"] = snapshot.HasMore,
            ["nextOffset"] = snapshot.NextOffset,
        };
    }

    private async Task<JsonNode> ListGamesAsync(CancellationToken cancellationToken)
    {
        var games = await GetGamesAsync(cancellationToken).ConfigureAwait(false);
        var array = new JsonArray();
        foreach (var game in games.OrderBy(static game => game.DisplayName, StringComparer.OrdinalIgnoreCase))
        {
            array.Add(new JsonObject
            {
                ["gameId"] = game.GameId,
                ["displayName"] = game.DisplayName,
                ["version"] = game.Version,
                ["installRoot"] = game.InstallRoot,
                ["steamAppId"] = game.SteamAppId is { } appId ? JsonValue.Create(appId) : null,
                ["canUpload"] = ModDescriptorRules.CanPublish(game.GameId),
            });
        }

        return new JsonObject { ["games"] = array };
    }

    private async Task<JsonNode> ListModsAsync(JsonObject arguments, CancellationToken cancellationToken)
    {
        var game = await FindGameAsync(RequireString(arguments, "gameId"), cancellationToken).ConfigureAwait(false);
        var mods = await GetModsAsync(game, cancellationToken).ConfigureAwait(false);
        var array = new JsonArray();
        foreach (var mod in mods)
        {
            array.Add(new JsonObject
            {
                ["modId"] = mod.Entry.ModId.ToString(),
                ["name"] = mod.Descriptor.Name,
                ["dirPath"] = NormalizePath(mod.Entry.DirPath),
                ["folderName"] = mod.Descriptor.FolderName,
                ["version"] = mod.Descriptor.Version,
                ["supportedVersion"] = mod.Descriptor.SupportedVersion,
                ["tags"] = StringArray(mod.Descriptor.Tags),
                ["descriptorFamily"] = mod.Descriptor.Family.ToString(),
                ["canUpload"] = true,
            });
        }

        return new JsonObject
        {
            ["gameId"] = game.GameId,
            ["mods"] = array,
        };
    }

    private async Task<JsonNode> ListTagsAsync(JsonObject arguments, CancellationToken cancellationToken)
    {
        var game = await FindGameAsync(RequireString(arguments, "gameId"), cancellationToken).ConfigureAwait(false);
        return new JsonObject
        {
            ["gameId"] = game.GameId,
            ["tags"] = StringArray(ModTagCatalog.For(game.GameId)),
            ["note"] = "这些是发给 Steam 的机器名；启动器界面会按当前语言显示译文。",
        };
    }

    private async Task<JsonNode> GetUploadDraftAsync(JsonObject arguments, CancellationToken cancellationToken)
    {
        var game = await FindGameAsync(RequireString(arguments, "gameId"), cancellationToken).ConfigureAwait(false);
        var mod = await ResolveModAsync(game, RequireString(arguments, "modPath"), cancellationToken)
            .ConfigureAwait(false);
        var path = NormalizePath(mod.Entry.DirPath);
        var draft = _drafts.TryGet(game.GameId, path);
        if (draft is not null)
        {
            return new JsonObject
            {
                ["exists"] = true,
                ["draft"] = DraftJson(draft),
            };
        }

        return new JsonObject
        {
            ["exists"] = false,
            ["defaults"] = DraftJson(BuildDefaults(game, mod)),
            ["note"] = "还没有草稿；defaults 是描述符里的默认值。",
        };
    }

    private async Task<JsonNode> SaveUploadDraftAsync(JsonObject arguments, CancellationToken cancellationToken)
    {
        var game = await FindGameAsync(RequireString(arguments, "gameId"), cancellationToken).ConfigureAwait(false);
        var mod = await ResolveModAsync(game, RequireString(arguments, "modPath"), cancellationToken)
            .ConfigureAwait(false);
        var path = NormalizePath(mod.Entry.DirPath);

        var existing = _drafts.TryGet(game.GameId, path);
        var baseDraft = existing ?? BuildDefaults(game, mod);

        var title = (OptionalString(arguments, "title", baseDraft.Title) ?? string.Empty).Trim();
        var description = OptionalString(arguments, "description", baseDraft.Description) ?? string.Empty;
        var changeNote = OptionalString(arguments, "changeNote", baseDraft.ChangeNote);
        var tags = OptionalTags(arguments, "tags", baseDraft.Tags);
        var visibility = OptionalVisibility(arguments, "visibility", baseDraft.Visibility);
        var descriptors = OptionalDescriptors(arguments, "contentDescriptors", baseDraft.ContentDescriptors);

        if (title.Length == 0)
        {
            throw new McpToolException("标题不能为空");
        }

        if (!ModPublishLimits.TryValidateTitle(title, out var titleError))
        {
            throw new McpToolException(titleError ?? "标题不合法");
        }

        if (!ModPublishLimits.TryValidateDescription(description, out var descriptionError))
        {
            throw new McpToolException(descriptionError ?? "描述不合法");
        }

        if (!ModPublishLimits.TryValidateChangeNote(changeNote, out var changeNoteError))
        {
            throw new McpToolException(changeNoteError ?? "更新说明不合法");
        }

        var allowedTags = AllowedTagMap(game, mod);
        var normalizedTags = new List<string>();
        foreach (var tag in tags)
        {
            if (!allowedTags.TryGetValue(tag, out var canonical))
            {
                throw new McpToolException(
                    "不支持的标签：" + tag + "；可用标签先用 list_tags 查看（gameId=" + game.GameId + "）。");
            }

            if (!normalizedTags.Contains(canonical, StringComparer.OrdinalIgnoreCase))
            {
                normalizedTags.Add(canonical);
            }
        }

        var draft = new ModUploadDraft(
            game.GameId,
            path,
            title,
            description,
            normalizedTags,
            visibility,
            string.IsNullOrWhiteSpace(changeNote) ? null : changeNote,
            descriptors,
            DateTimeOffset.UtcNow);

        if (!_drafts.Save(draft))
        {
            throw new McpToolException("写入草稿失败：" + _drafts.PathFor(game.GameId, path));
        }

        _logger.Info("MCP 已保存上传草稿：" + game.GameId + " / " + path);
        return new JsonObject
        {
            ["ok"] = true,
            ["path"] = _drafts.PathFor(game.GameId, path),
            ["draft"] = DraftJson(draft),
        };
    }

    private async Task<JsonNode> ClearUploadDraftAsync(JsonObject arguments, CancellationToken cancellationToken)
    {
        var game = await FindGameAsync(RequireString(arguments, "gameId"), cancellationToken).ConfigureAwait(false);
        var mod = await ResolveModAsync(game, RequireString(arguments, "modPath"), cancellationToken)
            .ConfigureAwait(false);
        var deleted = _drafts.Delete(game.GameId, NormalizePath(mod.Entry.DirPath));
        return new JsonObject
        {
            ["ok"] = true,
            ["deleted"] = deleted,
        };
    }

    private async Task<IReadOnlyList<GameInstallation>> GetGamesAsync(CancellationToken cancellationToken)
    {
        if (_gameCache is not null)
        {
            return _gameCache;
        }

        _gameCache = await _gameCatalog.DiscoverAsync(cancellationToken).ConfigureAwait(false);
        return _gameCache;
    }

    private async Task<GameInstallation> FindGameAsync(string gameId, CancellationToken cancellationToken)
    {
        var canonical = KnownGames.CanonicalizeGameId(gameId);
        var games = await GetGamesAsync(cancellationToken).ConfigureAwait(false);
        var game = games.FirstOrDefault(
            candidate => string.Equals(candidate.GameId, canonical, StringComparison.OrdinalIgnoreCase));
        if (game is null)
        {
            throw new McpToolException("没有找到已安装的游戏：" + gameId + "；先调用 list_games。");
        }

        if (!ModDescriptorRules.CanPublish(game.GameId))
        {
            throw new McpToolException("这款游戏不支持从本启动器上传到 Steam 创意工坊：" + game.GameId);
        }

        return game;
    }

    private async Task<IReadOnlyList<ModCandidate>> GetModsAsync(
        GameInstallation game,
        CancellationToken cancellationToken)
    {
        if (_modCache.TryGetValue(game.GameId, out var cached))
        {
            return cached;
        }

        var discovered = await _modCatalog.DiscoverAllAsync(game, cancellationToken).ConfigureAwait(false);
        var local = LocalModInventory.Merge(game, null, discovered, _fileSystem);
        var result = new List<ModCandidate>();
        foreach (var entry in local)
        {
            if (string.IsNullOrWhiteSpace(entry.DirPath) || !_fileSystem.DirectoryExists(entry.DirPath!))
            {
                continue;
            }

            if (!ModDescriptorReader.TryRead(game, entry.DirPath, entry.Name, _fileSystem, out var descriptor)
                || descriptor is not { IsReadable: true })
            {
                continue;
            }

            result.Add(new ModCandidate(entry, descriptor));
        }

        result.Sort(static (left, right) =>
            string.Compare(left.Descriptor.Name, right.Descriptor.Name, StringComparison.OrdinalIgnoreCase));
        _modCache[game.GameId] = result;
        return result;
    }

    private async Task<ModCandidate> ResolveModAsync(
        GameInstallation game,
        string modPath,
        CancellationToken cancellationToken)
    {
        var normalized = NormalizePath(modPath);
        var mods = await GetModsAsync(game, cancellationToken).ConfigureAwait(false);
        var match = mods.FirstOrDefault(
            candidate => string.Equals(
                NormalizePath(candidate.Entry.DirPath),
                normalized,
                StringComparison.OrdinalIgnoreCase));
        if (match is null)
        {
            throw new McpToolException(
                "找不到本地 mod：" + modPath + "；先调用 list_mods（gameId=" + game.GameId + "）。");
        }

        return match;
    }

    private static ModUploadDraft BuildDefaults(GameInstallation game, ModCandidate mod)
    {
        var allowed = AllowedTagMap(game, mod);
        var tags = new List<string>();
        foreach (var tag in mod.Descriptor.Tags)
        {
            if (string.IsNullOrWhiteSpace(tag) || !allowed.TryGetValue(tag.Trim(), out var canonical))
            {
                continue;
            }

            if (!tags.Contains(canonical, StringComparer.OrdinalIgnoreCase))
            {
                tags.Add(canonical);
            }
        }

        return new ModUploadDraft(
            game.GameId,
            NormalizePath(mod.Entry.DirPath),
            mod.Descriptor.Name,
            mod.Descriptor.Description ?? string.Empty,
            tags,
            SteamWorkshopVisibility.Public,
            null,
            Array.Empty<int>(),
            default);
    }

    private static Dictionary<string, string> AllowedTagMap(GameInstallation game, ModCandidate mod)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var tag in ModTagCatalog.For(game.GameId))
        {
            map[tag] = tag;
        }

        // 描述符里已有的标签也允许保留，避免 AI 只改描述时把旧标签判成非法。
        foreach (var tag in mod.Descriptor.Tags)
        {
            var trimmed = tag?.Trim();
            if (!string.IsNullOrEmpty(trimmed))
            {
                map.TryAdd(trimmed, trimmed);
            }
        }

        return map;
    }

    private static JsonObject DraftJson(ModUploadDraft draft)
    {
        return new JsonObject
        {
            ["schemaVersion"] = draft.SchemaVersion,
            ["gameId"] = draft.GameId,
            ["modPath"] = NormalizePath(draft.ModPath),
            ["title"] = draft.Title,
            ["description"] = draft.Description,
            ["tags"] = StringArray(draft.Tags),
            ["visibility"] = VisibilityName(draft.Visibility),
            ["changeNote"] = draft.ChangeNote is null ? null : JsonValue.Create(draft.ChangeNote),
            ["contentDescriptors"] = IntArray(draft.Descriptors),
            ["updatedAt"] = draft.UpdatedAt == default
                ? null
                : JsonValue.Create(draft.UpdatedAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)),
        };
    }

    private static string RequireString(JsonObject arguments, string name)
    {
        if (arguments[name] is not JsonValue value
            || !value.TryGetValue<string>(out var text)
            || string.IsNullOrWhiteSpace(text))
        {
            throw new McpToolException("缺少或无效的参数：" + name);
        }

        return text.Trim();
    }

    private static string? ReadString(JsonObject? arguments, string name) =>
        arguments?[name] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static long ReadInt(JsonObject arguments, string name, long fallback) =>
        arguments[name] is JsonValue value && value.TryGetValue<long>(out var number) ? number : fallback;

    private static string? OptionalString(JsonObject arguments, string name, string? fallback)
    {
        if (!arguments.TryGetPropertyValue(name, out var node))
        {
            return fallback;
        }

        if (node is null)
        {
            return null;
        }

        if (node is not JsonValue value || !value.TryGetValue<string>(out var text))
        {
            throw new McpToolException("参数 " + name + " 必须是字符串");
        }

        return text;
    }

    private static IReadOnlyList<string> OptionalTags(
        JsonObject arguments,
        string name,
        IReadOnlyList<string> fallback)
    {
        if (!arguments.TryGetPropertyValue(name, out var node))
        {
            return fallback;
        }

        if (node is null)
        {
            return Array.Empty<string>();
        }

        if (node is not JsonArray array)
        {
            throw new McpToolException("参数 " + name + " 必须是字符串数组");
        }

        var result = new List<string>();
        foreach (var item in array)
        {
            if (item is not JsonValue value
                || !value.TryGetValue<string>(out var text)
                || string.IsNullOrWhiteSpace(text))
            {
                throw new McpToolException("参数 " + name + " 里每一项都必须是非空字符串");
            }

            result.Add(text.Trim());
        }

        return result;
    }

    private static SteamWorkshopVisibility OptionalVisibility(
        JsonObject arguments,
        string name,
        SteamWorkshopVisibility fallback)
    {
        if (!arguments.TryGetPropertyValue(name, out var node))
        {
            return fallback;
        }

        if (node is not JsonValue value || !value.TryGetValue<string>(out var text))
        {
            throw new McpToolException("参数 " + name + " 必须是字符串");
        }

        return text.Trim().ToLowerInvariant() switch
        {
            "public" => SteamWorkshopVisibility.Public,
            "friends" or "friendsonly" => SteamWorkshopVisibility.FriendsOnly,
            "private" => SteamWorkshopVisibility.Private,
            "unlisted" => SteamWorkshopVisibility.Unlisted,
            _ => throw new McpToolException("可见性必须是 public / friends / private / unlisted"),
        };
    }

    private static IReadOnlyList<int>? OptionalDescriptors(
        JsonObject arguments,
        string name,
        IReadOnlyList<int>? fallback)
    {
        if (!arguments.TryGetPropertyValue(name, out var node))
        {
            return fallback;
        }

        if (node is null)
        {
            return null;
        }

        if (node is not JsonArray array)
        {
            throw new McpToolException("参数 " + name + " 必须是整数数组");
        }

        var result = new List<int>();
        foreach (var item in array)
        {
            if (item is not JsonValue value || !value.TryGetValue<int>(out var id) || id is < 1 or > 5)
            {
                throw new McpToolException("内容描述词 id 必须是 1-5");
            }

            if (!result.Contains(id))
            {
                result.Add(id);
            }
        }

        return result;
    }

    private static string VisibilityName(SteamWorkshopVisibility visibility) => visibility switch
    {
        SteamWorkshopVisibility.FriendsOnly => "friends",
        SteamWorkshopVisibility.Private => "private",
        SteamWorkshopVisibility.Unlisted => "unlisted",
        _ => "public",
    };

    private static string NormalizePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return string.Empty;
        }

        try
        {
            return Path.GetFullPath(path)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
    }

    private static JsonObject Tool(string name, string description, JsonObject inputSchema) => new()
    {
        ["name"] = name,
        ["description"] = description,
        ["inputSchema"] = inputSchema,
    };

    private static JsonObject Schema(JsonObject properties, params string[] required)
    {
        var schema = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = properties,
            ["additionalProperties"] = false,
        };

        if (required.Length > 0)
        {
            var array = new JsonArray();
            foreach (var name in required)
            {
                array.Add(name);
            }

            schema["required"] = array;
        }

        return schema;
    }

    private static JsonObject Property(string type, string description) => new()
    {
        ["type"] = type,
        ["description"] = description,
    };

    private static JsonArray StringArray(IEnumerable<string> values)
    {
        var array = new JsonArray();
        foreach (var value in values)
        {
            array.Add(JsonValue.Create(value));
        }

        return array;
    }

    private static JsonArray IntArray(IEnumerable<int> values)
    {
        var array = new JsonArray();
        foreach (var value in values)
        {
            array.Add(JsonValue.Create(value));
        }

        return array;
    }

    /// <summary>工具层可预期的失败：作为 isError=true 的文本返回给 AI，而不是 JSON-RPC 错误。</summary>
    private sealed class McpToolException : Exception
    {
        public McpToolException(string message)
            : base(message)
        {
        }
    }

    private sealed record ModCandidate(ModLibraryEntry Entry, ModDescriptorInfo Descriptor);
}
