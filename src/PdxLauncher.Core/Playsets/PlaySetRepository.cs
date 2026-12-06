namespace PdxLauncher.Core.Playsets;

using System.Globalization;
using PdxLauncher.Core.Abstractions;
using PdxLauncher.Core.Contracts;
using PdxLauncher.Core.Mods.Sorting;

/// <summary>
/// <see cref="IPlaySetRepository"/> 的 SQLite 实现（winsqlite3.dll）。
/// <para>读取一律以 SQLITE_OPEN_READONLY 打开，绝不因为读而锁库；写入一律先备份再 BEGIN IMMEDIATE 事务提交，失败回滚。</para>
/// <para>所有 SQL 参数都走 sqlite3_bind_text 参数化绑定，绝不拼接字符串。</para>
/// </summary>
public sealed class PlaySetRepository : IPlaySetRepository
{
    /// <summary>写前备份文件的后缀（备份到 &lt;launcher-v2.sqlite&gt; + 此后缀，覆盖上一份）。</summary>
    public const string BackupSuffix = ".pdxnext.bak";

    /// <summary>SQLite 数据库文件名。</summary>
    public const string DatabaseFileName = "launcher-v2.sqlite";

    // 同一路径的写操作必须串行化；按规范化路径共享信号量，避免多个实例并发写同一个库。
    private static readonly Dictionary<string, SemaphoreSlim> WriteGates = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object GateLock = new();

    /// <summary>写成功的公共结果，避免每次分配。</summary>
    private static readonly AppResult<bool> OkBool = AppResult<bool>.Ok(true);

    private readonly IFileSystem _fileSystem;
    private readonly IAppLogger _logger;
    private readonly IClock _clock;
    private readonly ModThumbnailResolver _thumbnails;

    /// <summary>创建仓库。</summary>
    /// <param name="fileSystem">文件系统抽象。</param>
    /// <param name="logger">日志。</param>
    /// <param name="clock">时钟。</param>
    /// <param name="thumbnails">缩略图解析器；为 null 时自行创建（Steam 库列表延迟读取）。</param>
    public PlaySetRepository(
        IFileSystem fileSystem,
        IAppLogger logger,
        IClock clock,
        ModThumbnailResolver? thumbnails = null)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(clock);
        _fileSystem = fileSystem;
        _logger = logger;
        _clock = clock;
        _thumbnails = thumbnails ?? new ModThumbnailResolver(fileSystem, logger);
    }

    /// <summary>计算数据库文件的绝对路径：&lt;gameDataDir&gt;\launcher-v2.sqlite。</summary>
    public static string GetDatabasePath(GameInstallation game)
    {
        ArgumentNullException.ThrowIfNull(game);
        return Path.Combine(game.GameDataDir, DatabaseFileName);
    }

    /// <summary>计算写前备份文件的路径。</summary>
    public static string GetBackupPath(string databasePath) => databasePath + BackupSuffix;

    /// <summary>
    /// 读取 mods_dependencies 表（官方声明依赖），映射为自动排序的硬边：
    /// modId 依赖 dependencyId，则 dependencyId 必须先于 modId 加载（Before=dependencyId，After=modId）。
    /// <para>列名容错：缺列的行整行跳过（不同游戏版本列不齐时不炸）；库不存在 / 无表 / 读失败一律降级为空结果并记日志，绝不抛给调用方。</para>
    /// <para>静态入口、只读打开，不动 <see cref="IPlaySetRepository"/> 接口。</para>
    /// </summary>
    public static IReadOnlyList<SortEdge> ReadModDependencyEdges(GameInstallation game, IFileSystem fileSystem, IAppLogger logger)
    {
        ArgumentNullException.ThrowIfNull(game);
        ArgumentNullException.ThrowIfNull(fileSystem);
        ArgumentNullException.ThrowIfNull(logger);

        var databasePath = GetDatabasePath(game);
        try
        {
            if (!fileSystem.FileExists(databasePath))
            {
                logger.Warn("读取 mods_dependencies：数据库不存在，按空结果处理：" + databasePath);
                return Array.Empty<SortEdge>();
            }

            using var connection = SqliteConnection.OpenReadOnly(databasePath);
            if (!connection.TableExists("mods_dependencies"))
            {
                return Array.Empty<SortEdge>();
            }

            var rows = connection.Query("SELECT * FROM mods_dependencies");
            var edges = new List<SortEdge>(rows.Count);
            foreach (var row in rows)
            {
                var modIdText = ReadNullableString(row, "modId");
                var dependencyIdText = ReadNullableString(row, "dependencyId");
                if (string.IsNullOrEmpty(modIdText) || string.IsNullOrEmpty(dependencyIdText))
                {
                    continue;
                }

                if (!Guid.TryParse(modIdText, out var modId) || !Guid.TryParse(dependencyIdText, out var dependencyId))
                {
                    logger.Warn("表 mods_dependencies 的 modId/dependencyId 不是合法 GUID，已跳过该行：" + modIdText + " → " + dependencyIdText);
                    continue;
                }

                if (modId == dependencyId)
                {
                    continue;
                }

                var detail = ReadNullableString(row, "dependencyName") ?? ReadNullableString(row, "dependencyType");
                edges.Add(new SortEdge(dependencyId, modId, SortEdgeKind.DeclaredDependency, detail));
            }

            return edges;
        }
        catch (SqliteException exception)
        {
            logger.Warn("读取 mods_dependencies 失败（" + databasePath + "）：" + exception.Message);
            return Array.Empty<SortEdge>();
        }
        catch (IOException exception)
        {
            logger.Warn("读取 mods_dependencies 读取失败（" + databasePath + "）：" + exception.Message);
            return Array.Empty<SortEdge>();
        }
        catch (UnauthorizedAccessException exception)
        {
            logger.Warn("读取 mods_dependencies 无权限（" + databasePath + "）：" + exception.Message);
            return Array.Empty<SortEdge>();
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<PlaySet>> GetPlaySetsAsync(GameInstallation game, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(game);
        return ReadAsync(
            game,
            "读取播放集列表",
            (connection, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                var rows = connection.Query("SELECT id, name, isActive FROM playsets ORDER BY createdOn ASC");
                var result = new List<PlaySet>(rows.Count);
                foreach (var row in rows)
                {
                    ct.ThrowIfCancellationRequested();
                    var id = ParseGuid(row, "id", "playsets");
                    if (id is null)
                    {
                        continue;
                    }

                    result.Add(new PlaySet(id.Value, ReadString(row, "name"), ReadBoolean(row, "isActive")));
                }

                return (IReadOnlyList<PlaySet>)result;
            },
            (IReadOnlyList<PlaySet>)Array.Empty<PlaySet>(),
            cancellationToken);
    }

    /// <inheritdoc />
    public Task<PlaySet?> GetActivePlaySetAsync(GameInstallation game, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(game);
        return ReadAsync(
            game,
            "读取激活播放集",
            (connection, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                var rows = connection.Query(
                    "SELECT id, name, isActive FROM playsets WHERE isActive = 1 ORDER BY createdOn DESC LIMIT 1");
                if (rows.Count == 0)
                {
                    return (PlaySet?)null;
                }

                var id = ParseGuid(rows[0], "id", "playsets");
                return id is null
                    ? null
                    : new PlaySet(id.Value, ReadString(rows[0], "name"), ReadBoolean(rows[0], "isActive"));
            },
            (PlaySet?)null,
            cancellationToken);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<PlaySetMod>> GetPlaySetModsAsync(
        GameInstallation game,
        Guid playSetId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(game);
        return ReadAsync(
            game,
            "读取播放集 mod 行",
            (connection, ct) =>
            {
                ct.ThrowIfCancellationRequested();

                // source / steamId 是「本地还是订阅」的唯一依据，必须一起读出来；老库没有这两列时
                // 只能退回 SELECT 里的其余列（缺列时 SqliteConnection 直接报错，不能硬写）。
                // pdxId / version / keepLatest 只在较新的官方库里存在，用来还原「分享播放集」里的
                // pdxId 与锁定版本；老库缺列时对应字段留空。
                var columns = ReadTableColumns(connection, "mods");
                var extras = string.Empty;
                if (columns.Contains("steamId"))
                {
                    extras += ", m.steamId";
                }

                if (columns.Contains("source"))
                {
                    extras += ", m.source";
                }

                if (columns.Contains("pdxId"))
                {
                    extras += ", m.pdxId";
                }

                var hasKeepLatest = columns.Contains("keepLatest");
                var hasVersion = columns.Contains("version");
                if (hasVersion)
                {
                    extras += ", m.version";
                }

                if (hasKeepLatest)
                {
                    extras += ", m.keepLatest";
                }

                var rows = connection.Query(
                    "SELECT pm.position, pm.enabled, m.id, m.displayName, m.dirPath, m.archivePath, " +
                    "m.gameRegistryId, m.thumbnailPath, m.requiredVersion, m.status" + extras + " FROM playsets_mods pm " +
                    "JOIN mods m ON m.id = pm.modId WHERE pm.playSetId = ? ORDER BY pm.position ASC",
                    playSetId.ToString("D"));

                var result = new List<PlaySetMod>(rows.Count);
                foreach (var row in rows)
                {
                    ct.ThrowIfCancellationRequested();
                    var modId = ParseGuid(row, "id", "mods");
                    if (modId is null)
                    {
                        continue;
                    }

                    result.Add(new PlaySetMod(
                        modId.Value,
                        ReadString(row, "displayName"),
                        ReadString(row, "dirPath"),
                        ReadNullableString(row, "archivePath"),
                        ReadString(row, "gameRegistryId"),
                        ResolveModThumbnail(game, row, modId.Value),
                        ReadString(row, "requiredVersion"),
                        ReadString(row, "status"),
                        ReadBoolean(row, "enabled"),
                        ReadInt32(row, "position"),
                        ReadNullableString(row, "steamId"),
                        ReadNullableString(row, "source"),
                        // 官方库的 pdxId 列优先；老库没有该列时退回 gameRegistryId 里的 "pdx:<id>"。
                        PdxId: PdxModIds.Normalize(ReadNullableString(row, "pdxId"))
                            ?? PdxModIds.FromRegistryId(ReadNullableString(row, "gameRegistryId")),
                        // 只有官方库明确 keepLatest=0 时才有锁定版本；缺列一律按「跟随最新」。
                        PdxVersion: hasKeepLatest && !ReadBoolean(row, "keepLatest")
                            ? PdxModIds.Normalize(ReadNullableString(row, "version"))
                            : null));
                }

                return (IReadOnlyList<PlaySetMod>)result;
            },
            (IReadOnlyList<PlaySetMod>)Array.Empty<PlaySetMod>(),
            cancellationToken);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<ModLibraryEntry>> GetModLibraryAsync(
        GameInstallation game,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(game);
        return ReadAsync(
            game,
            "读取 Mod 库",
            (connection, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                // 用 SELECT *：不同游戏/版本的 mods 表列不完全一致（部分库没有 name/size/subscribedDate），
                // 缺列时按 null 处理，不让整个 Mod 库因为一个缺列变成空白。
                var rows = connection.Query("SELECT * FROM mods ORDER BY displayName COLLATE NOCASE ASC");
                if (rows.Count == 0)
                {
                    return (IReadOnlyList<ModLibraryEntry>)Array.Empty<ModLibraryEntry>();
                }

                // 归属关系必须单独查一次：mods 表本身不记录「属于哪些播放集」。
                var memberships = ReadPlaySetMemberships(connection, ct);
                var result = new List<ModLibraryEntry>(rows.Count);
                foreach (var row in rows)
                {
                    ct.ThrowIfCancellationRequested();
                    var modId = ParseGuid(row, "id", "mods");
                    if (modId is null)
                    {
                        continue;
                    }

                    var playSetIds = memberships.TryGetValue(modId.Value, out var known)
                        ? known
                        : (IReadOnlyList<Guid>)Array.Empty<Guid>();

                    result.Add(new ModLibraryEntry(
                        modId.Value,
                        ReadModDisplayName(row),
                        ReadString(row, "gameRegistryId"),
                        ReadNullableString(row, "dirPath"),
                        ReadNullableString(row, "archivePath"),
                        ResolveModThumbnail(game, row, modId.Value),
                        ReadString(row, "requiredVersion"),
                        ReadString(row, "status"),
                        ReadString(row, "source"),
                        ReadNullableInt64(row, "size"),
                        ReadNullableTimestamp(row, "subscribedDate"),
                        playSetIds,
                        // steamId 是较新的列：老库缺失时 ReadNullableString 返回 null，
                        // 与「这个 mod 没有创意工坊地址」是同一种展示结果。
                        SteamId: ReadNullableString(row, "steamId"),
                        ThumbnailUrl: ReadNullableString(row, "thumbnailUrl"),
                        // mod 作者版本：官方启动器从 metadata.json 的 version 抄进 metadataVersion；
                        // 更老的库可能只有 version 列，依次兜底。两列都缺（老库）时按未声明处理。
                        ModVersion: NullIfBlank(ReadNullableString(row, "metadataVersion"))
                            ?? NullIfBlank(ReadNullableString(row, "version")),
                        // 分享播放集导入时按 pdxId 对齐；老库没有 pdxId 列时退回 registryId。
                        PdxId: PdxModIds.Normalize(ReadNullableString(row, "pdxId"))
                            ?? PdxModIds.FromRegistryId(ReadString(row, "gameRegistryId"))));
                }

                // SQLite 的 COLLATE NOCASE 只折叠 ASCII，中文/符号排序和 .NET 不一致；
                // 统一在托管层按 OrdinalIgnoreCase 排序，保证仓库与 UI 看到的顺序完全相同。
                result.Sort(static (left, right) =>
                {
                    var byName = string.Compare(left.Name, right.Name, StringComparison.OrdinalIgnoreCase);
                    return byName != 0 ? byName : left.ModId.CompareTo(right.ModId);
                });

                return (IReadOnlyList<ModLibraryEntry>)result;
            },
            (IReadOnlyList<ModLibraryEntry>)Array.Empty<ModLibraryEntry>(),
            cancellationToken);
    }

    /// <inheritdoc />
    public Task<AppResult<int>> RemoveWorkshopModAsync(
        GameInstallation game,
        string workshopId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(game);
        if (!SteamWorkshop.IsAllDigits(workshopId?.Trim()))
        {
            return Task.FromResult(AppResult<int>.Fail(ErrorKind.Invalid, "workshop-id-invalid"));
        }

        var id = workshopId!.Trim();
        return WriteAsync<int>(
            game,
            "删除已退订的工坊 mod",
            (connection, ct) =>
            {
                if (!connection.TableExists("mods"))
                {
                    return AppResult<int>.Fail(ErrorKind.NotFound, "table-not-found:mods");
                }

                var keys = new List<string> { id };
                var registry = "mod/ugc_" + id + ".mod";
                if (!keys.Contains(registry, StringComparer.OrdinalIgnoreCase))
                {
                    keys.Add(registry);
                }

                var placeholders = string.Join(", ", keys.Select(_ => "?"));
                var where = "steamId IN (" + placeholders + ") OR lower(gameRegistryId) IN ("
                    + string.Join(", ", keys.Select(_ => "lower(?)")) + ")";
                var parameters = new List<object?>(keys.Count * 2);
                parameters.AddRange(keys);
                parameters.AddRange(keys);

                var matches = connection.Query(
                    "SELECT id FROM mods WHERE " + where,
                    parameters.ToArray());
                if (matches.Count == 0)
                {
                    return AppResult<int>.Ok(0);
                }

                var modIds = matches
                    .Select(row => ParseGuid(row, "id", "mods"))
                    .Where(value => value.HasValue)
                    .Select(value => value!.Value.ToString("D"))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
                if (modIds.Length == 0)
                {
                    return AppResult<int>.Ok(0);
                }

                if (connection.TableExists("playsets_mods"))
                {
                    var modPlaceholders = string.Join(", ", modIds.Select(_ => "?"));
                    var referenceParameters = new List<object?>(modIds.Length);
                    referenceParameters.AddRange(modIds);
                    connection.Execute(
                        "DELETE FROM playsets_mods WHERE modId IN (" + modPlaceholders + ")",
                        referenceParameters.ToArray());
                }

                var deleteParameters = new List<object?>(modIds.Length);
                deleteParameters.AddRange(modIds);
                var deleted = connection.Execute(
                    "DELETE FROM mods WHERE id IN (" + string.Join(", ", modIds.Select(_ => "?")) + ")",
                    deleteParameters.ToArray());

                _logger.Info(
                    "删除已退订工坊 mod：workshopId=" + id
                    + "，mod 行 " + deleted.ToString(System.Globalization.CultureInfo.InvariantCulture) + " 条"
                    + "（" + game.GameId + "）");
                return AppResult<int>.Ok(deleted);
            },
            cancellationToken);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<PlaySetDlc>> GetPlaySetDlcsAsync(
        GameInstallation game,
        Guid playSetId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(game);
        return ReadAsync(
            game,
            "读取播放集 DLC 行",
            (connection, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                // Stellaris 的库里没有 playsets_dlcs 表，必须先探测再查，否则会抛 no such table。
                if (!connection.TableExists("playsets_dlcs"))
                {
                    return (IReadOnlyList<PlaySetDlc>)Array.Empty<PlaySetDlc>();
                }

                var rows = connection.Query(
                    "SELECT dlcId, enabled FROM playsets_dlcs WHERE playsetId = ? ORDER BY dlcId ASC",
                    playSetId.ToString("D"));

                var result = new List<PlaySetDlc>(rows.Count);
                foreach (var row in rows)
                {
                    ct.ThrowIfCancellationRequested();
                    var dlcId = ReadString(row, "dlcId");
                    if (string.IsNullOrEmpty(dlcId))
                    {
                        continue;
                    }

                    result.Add(new PlaySetDlc(dlcId, ReadBoolean(row, "enabled")));
                }

                return (IReadOnlyList<PlaySetDlc>)result;
            },
            (IReadOnlyList<PlaySetDlc>)Array.Empty<PlaySetDlc>(),
            cancellationToken);
    }

    /// <inheritdoc />
    public Task<AppResult<bool>> SavePlaySetModsAsync(
        GameInstallation game,
        Guid playSetId,
        IReadOnlyList<PlaySetMod> mods,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(game);
        ArgumentNullException.ThrowIfNull(mods);
        return WriteAsync(
            game,
            "保存播放集 mod 行",
            (connection, ct) =>
            {
                ct.ThrowIfCancellationRequested();

                // 刚订阅、官方启动器还没扫描到的工坊 mod（以及手放进 mod 目录的本地 mod）在 mods 表里没有行。
                // 不补登记就写 playsets_mods，等于插一条悬空外键：游戏与官方启动器都认不出这个 mod。
                // 补登记与播放集写入放在同一个事务里，共享这一次 .pdxnext.bak 备份，失败一起回滚。
                EnsureModsRegistered(connection, mods);

                connection.Execute("DELETE FROM playsets_mods WHERE playsetId = ?", playSetId.ToString("D"));
                var position = 0;
                foreach (var mod in mods)
                {
                    ct.ThrowIfCancellationRequested();
                    ArgumentNullException.ThrowIfNull(mod);
                    connection.Execute(
                        "INSERT INTO playsets_mods (playsetId, modId, enabled, position) VALUES (?, ?, ?, ?)",
                        playSetId.ToString("D"),
                        mod.ModId.ToString("D"),
                        mod.Enabled ? 1 : 0,
                        mod.Position >= 0 ? mod.Position : position);
                    position++;
                }

                return OkBool;
            },
            cancellationToken);
    }

    /// <summary>
    /// 给 <c>mods</c> 表里还没有行的 mod 补登记：只补缺的 id、只补磁盘上确实有内容的、幂等。
    /// <para>
    /// 官方启动器只登记它自己扫描到的 mod，刚订阅的工坊 mod 与手动放进 mod 目录的本地 mod 在 <c>mods</c>
    /// 里都没有行。直接写 <c>playsets_mods</c> 会留下悬空外键，游戏读不出这个 mod，所以先补登记。
    /// 各游戏、各版本的 <c>mods</c> 表列不一样（老库与本工程的窄表夹具都是如此），因此按实际表结构取交集。
    /// </para>
    /// </summary>
    private void EnsureModsRegistered(SqliteConnection connection, IReadOnlyList<PlaySetMod> mods)
    {
        if (mods.Count == 0 || !connection.TableExists("mods"))
        {
            return;
        }

        var columns = ReadTableColumns(connection, "mods");
        if (columns.Count == 0 || !columns.Contains("id"))
        {
            return;
        }

        var knownIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in connection.Query("SELECT id FROM mods"))
        {
            var id = ReadNullableString(row, "id");
            if (!string.IsNullOrEmpty(id))
            {
                knownIds.Add(id);
            }
        }

        var registered = 0;
        foreach (var mod in mods)
        {
            // 已经在库里的 mod（knownIds.Add 返回 false）什么都不用做。
            if (mod.ModId == Guid.Empty || !knownIds.Add(mod.ModId.ToString("D")))
            {
                continue;
            }

            // 磁盘上已经没有内容的行不登记：那种 mod 本来也启用不了，别往官方库里塞脏行。
            if (!HasRegisteredContent(mod))
            {
                continue;
            }

            if (InsertModRow(connection, columns, mod))
            {
                registered++;
            }
        }

        if (registered > 0)
        {
            _logger.Info("补登记 " + registered.ToString(CultureInfo.InvariantCulture) + " 个未在官方 mod 库登记的 mod");
        }
    }

    /// <summary>插入一行 <c>mods</c>；表结构里没有对应列时自动跳过该列，插入失败只记 Warn，不打断保存。</summary>
    /// <param name="forceLocal">
    /// true：显式写 <c>steamId=NULL</c> / <c>source='local'</c>，不按 workshopId 推导
    /// （工坊转本地时用，见 <see cref="AdoptLocalModAsync"/>）；false 保持原有按工坊 id 判定来源的行为。
    /// </param>
    private bool InsertModRow(SqliteConnection connection, HashSet<string> columns, PlaySetMod mod, bool forceLocal = false)
    {
        // 转本地时不复用 :520 的 workshopId 推导：即使老 GameRegistryId 带 ugc_ 也不能带进新行。
        var workshopId = forceLocal ? null : SteamWorkshop.GetWorkshopId(mod.SteamId, mod.GameRegistryId);

        // status 是 NOT NULL：磁盘上内容在、但库里记着 missing 的行要按可用状态写。
        var status = string.IsNullOrWhiteSpace(mod.Status) || string.Equals(mod.Status, "missing", StringComparison.OrdinalIgnoreCase)
            ? "ready_to_play"
            : mod.Status;

        var values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["id"] = mod.ModId.ToString("D"),
            ["steamId"] = workshopId,
            ["gameRegistryId"] = mod.GameRegistryId ?? string.Empty,
            ["displayName"] = mod.Name,
            ["dirPath"] = NullIfBlank(mod.DirPath),
            ["archivePath"] = NullIfBlank(mod.ArchivePath),
            ["requiredVersion"] = NullIfBlank(mod.RequiredVersion),
            ["status"] = status,
            // 官方启动器的 source 就这两个取值：创意工坊订阅 vs 本地 mod 目录。
            ["source"] = forceLocal ? ModOrigins.LocalSource : (workshopId is null ? "local" : "steam"),
        };

        var names = new List<string>(values.Count);
        var placeholders = new List<string>(values.Count);
        var parameters = new List<object?>(values.Count);
        foreach (var pair in values)
        {
            if (!columns.Contains(pair.Key))
            {
                continue;
            }

            names.Add(pair.Key);
            placeholders.Add("?");
            parameters.Add(pair.Value);
        }

        if (names.Count == 0)
        {
            return false;
        }

        var sql = "INSERT OR IGNORE INTO mods (" + string.Join(", ", names) + ") VALUES (" +
                  string.Join(", ", placeholders) + ")";
        try
        {
            connection.Execute(sql, parameters.ToArray());
            return true;
        }
        catch (SqliteException exception)
        {
            // 某个游戏的 mods 表可能有我们没覆盖的 NOT NULL 列：登记失败不该让整次保存失败，
            // 退回旧行为（只写 playsets_mods）并留下日志。
            _logger.Warn("补登记 mod 失败（" + mod.Name + "）：" + exception.Message);
            return false;
        }
    }

    /// <summary>读表的实际列名。<paramref name="tableName"/> 是内部常量，不拼接外部输入。</summary>
    private static HashSet<string> ReadTableColumns(SqliteConnection connection, string tableName)
    {
        var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in connection.Query("PRAGMA table_info(" + tableName + ")"))
        {
            if (row.TryGetValue("name", out var value) && value is string name && name.Length > 0)
            {
                columns.Add(name);
            }
        }

        return columns;
    }

    /// <summary>磁盘上是否真的有这个 mod 的内容（目录或归档文件）；没有就不值得登记。</summary>
    private bool HasRegisteredContent(PlaySetMod mod)
    {
        if (!string.IsNullOrWhiteSpace(mod.DirPath) && _fileSystem.DirectoryExists(mod.DirPath))
        {
            return true;
        }

        return !string.IsNullOrWhiteSpace(mod.ArchivePath) && _fileSystem.FileExists(mod.ArchivePath);
    }

    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    /// <inheritdoc />
    public Task<AppResult<bool>> SavePlaySetDlcsAsync(
        GameInstallation game,
        Guid playSetId,
        IReadOnlyList<PlaySetDlc> dlcs,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(game);
        ArgumentNullException.ThrowIfNull(dlcs);
        return WriteAsync(
            game,
            "保存播放集 DLC 行",
            (connection, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                if (!connection.TableExists("playsets_dlcs"))
                {
                    // 该游戏（Stellaris）官方就没有 DLC 开关表，静默跳过是正确行为。
                    _logger.Warn("游戏 " + game.GameId + " 的 launcher-v2.sqlite 没有 playsets_dlcs 表，已跳过 DLC 保存。");
                    return OkBool;
                }

                connection.Execute("DELETE FROM playsets_dlcs WHERE playsetId = ?", playSetId.ToString("D"));
                foreach (var dlc in dlcs)
                {
                    ct.ThrowIfCancellationRequested();
                    ArgumentNullException.ThrowIfNull(dlc);
                    if (string.IsNullOrEmpty(dlc.DlcId))
                    {
                        continue;
                    }

                    connection.Execute(
                        "INSERT INTO playsets_dlcs (playsetId, dlcId, enabled) VALUES (?, ?, ?)",
                        playSetId.ToString("D"),
                        dlc.DlcId,
                        dlc.Enabled ? 1 : 0);
                }

                return OkBool;
            },
            cancellationToken);
    }

    /// <inheritdoc />
    public Task<AppResult<Guid>> CreatePlaySetAsync(
        GameInstallation game,
        string name,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(game);
        var playSetName = string.IsNullOrWhiteSpace(name) ? "New Playset" : name.Trim();
        var id = Guid.NewGuid();
        var createdOn = _clock.UtcNow.ToUnixTimeMilliseconds();
        return WriteAsync<Guid>(
            game,
            "创建播放集",
            (connection, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                connection.Execute(
                    "INSERT INTO playsets (id, name, isActive, createdOn) VALUES (?, ?, 0, ?)",
                    id.ToString("D"),
                    playSetName,
                    createdOn);
                return AppResult<Guid>.Ok(id);
            },
            cancellationToken);
    }

    /// <inheritdoc />
    public Task<AppResult<bool>> SetActivePlaySetAsync(
        GameInstallation game,
        Guid playSetId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(game);
        var id = playSetId.ToString("D");
        return WriteAsync(
            game,
            "设置激活播放集",
            (connection, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                connection.Execute("UPDATE playsets SET isActive = 0 WHERE isActive = 1");
                var changed = connection.Execute("UPDATE playsets SET isActive = 1 WHERE id = ?", id);
                return changed == 0
                    ? AppResult<bool>.Fail(ErrorKind.NotFound, "playSet-not-found:" + id)
                    : OkBool;
            },
            cancellationToken);
    }

    /// <inheritdoc />
    public Task<AppResult<bool>> RenamePlaySetAsync(
        GameInstallation game,
        Guid playSetId,
        string newName,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(game);
        if (string.IsNullOrWhiteSpace(newName))
        {
            return Task.FromResult(AppResult<bool>.Fail(ErrorKind.Invalid, "playSet-name-empty"));
        }

        var trimmed = newName.Trim();
        var updatedOn = _clock.UtcNow.ToUnixTimeMilliseconds();
        var id = playSetId.ToString("D");
        return WriteAsync(
            game,
            "重命名播放集",
            (connection, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                var changed = connection.Execute(
                    "UPDATE playsets SET name = ?, updatedOn = ? WHERE id = ?",
                    trimmed,
                    updatedOn,
                    id);
                return changed == 0
                    ? AppResult<bool>.Fail(ErrorKind.NotFound, "playSet-not-found:" + id)
                    : OkBool;
            },
            cancellationToken);
    }

    /// <inheritdoc />
    public Task<AppResult<bool>> DeletePlaySetAsync(
        GameInstallation game,
        Guid playSetId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(game);
        var id = playSetId.ToString("D");
        return WriteAsync(
            game,
            "删除播放集",
            (connection, ct) =>
            {
                ct.ThrowIfCancellationRequested();

                // 活动播放集不允许删除。
                var active = connection.ExecuteScalar("SELECT isActive FROM playsets WHERE id = ?", id);
                if (active is null)
                {
                    return AppResult<bool>.Fail(ErrorKind.NotFound, "playSet-not-found:" + id);
                }

                if (ToBoolean(active))
                {
                    _logger.Warn("播放集 " + id + " 处于激活状态，拒绝删除。");
                    return AppResult<bool>.Fail(ErrorKind.Conflict, "playSet-is-active:" + id);
                }

                connection.Execute("DELETE FROM playsets_mods WHERE playsetId = ?", id);
                if (connection.TableExists("playsets_dlcs"))
                {
                    connection.Execute("DELETE FROM playsets_dlcs WHERE playsetId = ?", id);
                }

                return connection.Execute("DELETE FROM playsets WHERE id = ?", id) > 0
                    ? OkBool
                    : AppResult<bool>.Fail(ErrorKind.NotFound, "playSet-not-found:" + id);
            },
            cancellationToken);
    }

    /// <summary>
    /// 改写官方库里已存在的 <c>mods</c> 行（自有库往官方库投射时用）。
    /// <para>
    /// 与 <see cref="EnsureModsRegistered"/> 互补：那个只补缺行、从不改旧行，所以官方库把
    /// <c>dirPath</c> 写成 NULL 之后永远修不回来；这个专门修旧行，且只改「我们有值」的列
    /// （<c>COALESCE(新值, 旧值)</c>），不会用空值覆盖官方已有的正确数据。
    /// </para>
    /// </summary>
    /// <inheritdoc />
    public Task<AppResult<bool>> UpdateModPathsAsync(
        GameInstallation game,
        Guid modId,
        string? dirPath,
        string? archivePath,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(game);

        if (modId == Guid.Empty)
        {
            return Task.FromResult(AppResult<bool>.Fail(ErrorKind.Invalid, "mod-id-empty"));
        }

        return WriteAsync<bool>(
            game,
            "修正 mod 路径",
            (connection, ct) =>
            {
                if (!connection.TableExists("mods"))
                {
                    return AppResult<bool>.Fail(ErrorKind.NotFound, "table-not-found:mods");
                }

                var columns = ReadTableColumns(connection, "mods");
                var sets = new List<string>(2);
                var parameters = new List<object?>(3);

                // 只写非空的入参：拿不到新值的那一列保持官方原样（COALESCE 语义由这里保证）。
                if (!string.IsNullOrWhiteSpace(dirPath) && columns.Contains("dirPath"))
                {
                    sets.Add("dirPath = ?");
                    parameters.Add(dirPath);
                }

                if (!string.IsNullOrWhiteSpace(archivePath) && columns.Contains("archivePath"))
                {
                    sets.Add("archivePath = ?");
                    parameters.Add(archivePath);
                }

                if (sets.Count == 0)
                {
                    return AppResult<bool>.Ok(false);
                }

                ct.ThrowIfCancellationRequested();
                parameters.Add(modId.ToString("D"));
                var affected = connection.Execute(
                    "UPDATE mods SET " + string.Join(", ", sets) + " WHERE id = ?",
                    parameters.ToArray());

                if (affected > 0)
                {
                    _logger.Info("修正官方 mod 库路径（gameId=" + game.GameId + "，modId=" + modId.ToString("N") + "）");
                }

                return AppResult<bool>.Ok(affected > 0);
            },
            cancellationToken);
    }

    /// <inheritdoc />
    public Task<AppResult<int>> UpdateModPathsBatchAsync(
        GameInstallation game,
        IReadOnlyList<ModPathUpdate> updates,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(game);
        ArgumentNullException.ThrowIfNull(updates);

        // 单事务 + 单次备份：搬盘后几十条路径一起改，绝不能一条一次全库镜像。
        return WriteAsync<int>(
            game,
            "批量对齐 mod 路径",
            (connection, ct) =>
            {
                if (updates.Count == 0 || !connection.TableExists("mods"))
                {
                    return AppResult<int>.Ok(0);
                }

                var columns = ReadTableColumns(connection, "mods");
                if (columns.Count == 0 || !columns.Contains("id"))
                {
                    return AppResult<int>.Ok(0);
                }

                var updated = 0;
                foreach (var update in updates)
                {
                    ct.ThrowIfCancellationRequested();
                    if (update.ModId == Guid.Empty)
                    {
                        continue;
                    }

                    var sets = new List<string>(2);
                    var parameters = new List<object?>(3);
                    // 复用 AddSet：只写非空列，空值保持原样（COALESCE 语义）。
                    AddSet(sets, parameters, columns, "dirPath", NullIfBlank(update.DirPath));
                    AddSet(sets, parameters, columns, "archivePath", NullIfBlank(update.ArchivePath));
                    if (sets.Count == 0)
                    {
                        continue;
                    }

                    parameters.Add(update.ModId.ToString("D"));
                    updated += connection.Execute(
                        "UPDATE mods SET " + string.Join(", ", sets) + " WHERE id = ?",
                        parameters.ToArray());
                }

                if (updated > 0)
                {
                    _logger.Info("批量对齐官方 mod 库路径 " + updated + " 行（gameId=" + game.GameId + "）");
                }

                return AppResult<int>.Ok(updated);
            },
            cancellationToken);
    }

    /// <inheritdoc />
    public Task<AppResult<bool>> UpdateModRegistryIdAsync(
        GameInstallation game,
        Guid modId,
        string? gameRegistryId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(game);

        if (modId == Guid.Empty)
        {
            return Task.FromResult(AppResult<bool>.Fail(ErrorKind.Invalid, "mod-id-empty"));
        }

        return WriteAsync<bool>(
            game,
            "修正 mod 注册 ID",
            (connection, ct) =>
            {
                if (!connection.TableExists("mods") || !ReadTableColumns(connection, "mods").Contains("gameRegistryId"))
                {
                    return AppResult<bool>.Fail(ErrorKind.NotFound, "column-not-found:gameRegistryId");
                }

                ct.ThrowIfCancellationRequested();
                var affected = connection.Execute(
                    "UPDATE mods SET gameRegistryId = ? WHERE id = ?",
                    gameRegistryId ?? string.Empty,
                    modId.ToString("D"));
                if (affected > 0)
                {
                    _logger.Info("修正官方 mod 库注册 ID（gameId=" + game.GameId + "，modId=" + modId.ToString("N") + "）");
                }

                return AppResult<bool>.Ok(affected > 0);
            },
            cancellationToken);
    }

    /// <inheritdoc />
    public Task<AppResult<bool>> AdoptLocalModAsync(
        GameInstallation game,
        Guid oldModId,
        string? oldDirPath,
        string? oldArchivePath,
        PlaySetMod localMod,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(game);
        ArgumentNullException.ThrowIfNull(localMod);

        if (oldModId == Guid.Empty || localMod.ModId == Guid.Empty || oldModId == localMod.ModId)
        {
            return Task.FromResult(AppResult<bool>.Fail(ErrorKind.Invalid, "mod-id-invalid"));
        }

        return WriteAsync<bool>(
            game,
            "工坊转本地（插入本地行并替换播放集引用）",
            (connection, ct) =>
            {
                if (!connection.TableExists("mods") || !connection.TableExists("playsets_mods"))
                {
                    return AppResult<bool>.Fail(ErrorKind.NotFound, "table-not-found:mods-or-playsets_mods");
                }

                // 列交集 + 全 ? 绑定走已有的 InsertModRow；forceLocal=true 显式写 source=local/steamId=NULL，
                // 不复用按 workshopId 推导来源的分支（Upsert 的 COALESCE 也清不掉旧 steamId）。
                var columns = ReadTableColumns(connection, "mods");
                if (!InsertModRow(connection, columns, localMod, forceLocal: true))
                {
                    return AppResult<bool>.Fail(ErrorKind.Io, "local-mod-row-insert-failed");
                }

                ct.ThrowIfCancellationRequested();

                // 只换 modId：enabled / position 原样保留，用户播放集的启停与顺序不能被动。
                var changed = connection.Execute(
                    "UPDATE playsets_mods SET modId = ? WHERE modId = ?",
                    localMod.ModId.ToString("D"),
                    oldModId.ToString("D"));

                _logger.Info(
                    "工坊转本地：已插入本地行 " + localMod.ModId.ToString("N") +
                    "，替换播放集引用 " + oldModId.ToString("N") +
                    "（" + changed.ToString(System.Globalization.CultureInfo.InvariantCulture) + " 处，gameId=" + game.GameId + "）");
                return AppResult<bool>.Ok(true);
            },
            cancellationToken);
    }

    /// <inheritdoc />
    public Task<AppResult<bool>> RevertLocalModAdoptionAsync(
        GameInstallation game,
        Guid newModId,
        Guid oldModId,
        string? oldDirPath,
        string? oldArchivePath,
        CancellationToken cancellationToken,
        string? newDirPath = null,
        string? newArchivePath = null)
    {
        ArgumentNullException.ThrowIfNull(game);

        if (newModId == Guid.Empty || oldModId == Guid.Empty || newModId == oldModId)
        {
            return Task.FromResult(AppResult<bool>.Fail(ErrorKind.Invalid, "mod-id-invalid"));
        }

        return WriteAsync<bool>(
            game,
            "工坊转本地回滚（先恢复引用再删新行）",
            (connection, ct) =>
            {
                // 顺序不可颠倒：先把所有引用 new 的播放集行改回 old，确认引用恢复后再删新 mods 行。
                // 绝不能先删 mods 行（会留下悬空 modId）或调用会删 playsets_mods 的 DeleteMods。
                var restored = connection.Execute(
                    "UPDATE playsets_mods SET modId = ? WHERE modId = ?",
                    oldModId.ToString("D"),
                    newModId.ToString("D"));

                ct.ThrowIfCancellationRequested();

                connection.Execute("DELETE FROM mods WHERE id = ?", newModId.ToString("D"));

                _logger.Info(
                    "工坊转本地回滚：引用 new→old " +
                    restored.ToString(System.Globalization.CultureInfo.InvariantCulture) +
                    " 处，已删本地行 " + newModId.ToString("N") + "（gameId=" + game.GameId + "）");
                return AppResult<bool>.Ok(true);
            },
            cancellationToken);
    }

    public Task<AppResult<int>> UpdateModRowsAsync(
        GameInstallation game,
        IReadOnlyList<PlaySetMod> mods,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(game);
        ArgumentNullException.ThrowIfNull(mods);
        return WriteAsync<int>(
            game,
            "回写 mod 行",
            (connection, ct) =>
            {
                if (mods.Count == 0 || !connection.TableExists("mods"))
                {
                    return AppResult<int>.Ok(0);
                }

                var columns = ReadTableColumns(connection, "mods");
                if (columns.Count == 0 || !columns.Contains("id"))
                {
                    return AppResult<int>.Ok(0);
                }

                var updated = 0;
                foreach (var mod in mods)
                {
                    ct.ThrowIfCancellationRequested();
                    if (mod.ModId == Guid.Empty)
                    {
                        continue;
                    }

                    var sets = new List<string>(8);
                    var parameters = new List<object?>(9);
                    AddSet(sets, parameters, columns, "displayName", mod.Name);
                    AddSet(sets, parameters, columns, "dirPath", NullIfBlank(mod.DirPath));
                    AddSet(sets, parameters, columns, "archivePath", NullIfBlank(mod.ArchivePath));
                    AddSet(sets, parameters, columns, "gameRegistryId", NullIfBlank(mod.GameRegistryId));
                    AddSet(sets, parameters, columns, "requiredVersion", NullIfBlank(mod.RequiredVersion));
                    AddSet(sets, parameters, columns, "steamId", SteamWorkshop.GetWorkshopId(mod.SteamId, mod.GameRegistryId));
                    if (!string.IsNullOrWhiteSpace(mod.Status))
                    {
                        AddSet(sets, parameters, columns, "status", mod.Status);
                    }

                    // source 只在「我们确定它是订阅」时才写：本地判定不许把官方的 steam 行改成 local。
                    var workshopId = SteamWorkshop.GetWorkshopId(mod.SteamId, mod.GameRegistryId);
                    if (workshopId is not null)
                    {
                        AddSet(sets, parameters, columns, "source", "steam");
                    }

                    if (sets.Count == 0)
                    {
                        continue;
                    }

                    parameters.Add(mod.ModId.ToString("D"));
                    updated += connection.Execute(
                        "UPDATE mods SET " + string.Join(", ", sets) + " WHERE id = ?",
                        parameters.ToArray());
                }

                if (updated > 0)
                {
                    _logger.Info("回写官方 mod 库 " + updated.ToString(CultureInfo.InvariantCulture) + " 行（" + game.GameId + "）");
                }

                return AppResult<int>.Ok(updated);
            },
            cancellationToken);
    }

    /// <summary>
    /// 把播放集名单补进官方库：缺的插、有的改名字、活动标记按名单对齐。
    /// 不改动 <c>playsets_mods</c> / <c>playsets_dlcs</c>（那两张表由各自的保存方法负责）。
    /// </summary>
    public Task<AppResult<int>> UpsertPlaySetsAsync(
        GameInstallation game,
        IReadOnlyList<PlaySet> playSets,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(game);
        ArgumentNullException.ThrowIfNull(playSets);
        return WriteAsync<int>(
            game,
            "回写播放集名单",
            (connection, ct) =>
            {
                if (playSets.Count == 0 || !connection.TableExists("playsets"))
                {
                    return AppResult<int>.Ok(0);
                }

                var columns = ReadTableColumns(connection, "playsets");
                if (columns.Count == 0 || !columns.Contains("id"))
                {
                    return AppResult<int>.Ok(0);
                }

                var createdOn = _clock.UtcNow.ToUnixTimeMilliseconds();
                var inserted = 0;
                Guid? activeId = null;
                foreach (var playSet in playSets)
                {
                    ct.ThrowIfCancellationRequested();
                    if (playSet.Id == Guid.Empty)
                    {
                        continue;
                    }

                    var id = playSet.Id.ToString("D");
                    if (playSet.IsActive)
                    {
                        activeId = playSet.Id;
                    }

                    var changed = connection.Execute("UPDATE playsets SET name = ? WHERE id = ?", playSet.Name, id);
                    if (changed > 0)
                    {
                        continue;
                    }

                    var names = new List<string> { "id", "name", "isActive", "createdOn" };
                    var values = new List<object?> { id, playSet.Name, 0, createdOn };
                    var filteredNames = new List<string>(names.Count);
                    var filteredValues = new List<object?>(names.Count);
                    for (var index = 0; index < names.Count; index++)
                    {
                        if (!columns.Contains(names[index]))
                        {
                            continue;
                        }

                        filteredNames.Add(names[index]);
                        filteredValues.Add(values[index]);
                    }

                    try
                    {
                        connection.Execute(
                            "INSERT INTO playsets (" + string.Join(", ", filteredNames) + ") VALUES (" +
                            string.Join(", ", filteredNames.Select(_ => "?")) + ")",
                            filteredValues.ToArray());
                        inserted++;
                    }
                    catch (SqliteException exception)
                    {
                        // 老库的 playsets 可能有我们没覆盖的 NOT NULL 列：插不进去只 Warn，不让整次投射失败。
                        _logger.Warn("补登记播放集失败（" + playSet.Name + "）：" + exception.Message);
                    }
                }

                if (activeId is not null && columns.Contains("isActive"))
                {
                    connection.Execute("UPDATE playsets SET isActive = 0 WHERE isActive = 1");
                    connection.Execute("UPDATE playsets SET isActive = 1 WHERE id = ?", activeId.Value.ToString("D"));
                }

                if (inserted > 0)
                {
                    _logger.Info("补登记播放集 " + inserted.ToString(CultureInfo.InvariantCulture) + " 个（" + game.GameId + "）");
                }

                return AppResult<int>.Ok(inserted);
            },
            cancellationToken);
    }

    /// <summary>拼一段 <c>列 = COALESCE(?, 列)</c>（有新值才写，空值保留旧值）。</summary>
    private static void AddSet(
        List<string> sets,
        List<object?> parameters,
        HashSet<string> columns,
        string column,
        object? value)
    {
        if (!columns.Contains(column))
        {
            return;
        }

        sets.Add(value is null ? column + " = COALESCE(?, " + column + ")" : column + " = ?");
        parameters.Add(value);
    }

    private Task<T> ReadAsync<T>(
        GameInstallation game,
        string action,
        Func<SqliteConnection, CancellationToken, T> body,
        T fallback,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(body);
        return Task.Run(
            () =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                var databasePath = GetDatabasePath(game);
                if (!_fileSystem.FileExists(databasePath))
                {
                    _logger.Warn(action + "：数据库不存在，按空结果处理：" + databasePath);
                    return fallback;
                }

                try
                {
                    // 读取必须只读打开：绝不因为读而锁库，影响官方启动器写入。
                    using var connection = SqliteConnection.OpenReadOnly(databasePath);
                    return body(connection, cancellationToken);
                }
                catch (SqliteException exception)
                {
                    // 解析失败不抛给 UI：记 Warn 后返回默认值。
                    _logger.Warn(action + " 失败（" + databasePath + "）：" + exception.Message);
                    return fallback;
                }
                catch (IOException exception)
                {
                    _logger.Warn(action + " 读取失败（" + databasePath + "）：" + exception.Message);
                    return fallback;
                }
                catch (UnauthorizedAccessException exception)
                {
                    _logger.Warn(action + " 无权限（" + databasePath + "）：" + exception.Message);
                    return fallback;
                }
            },
            cancellationToken);
    }

    /// <summary>无返回值的写操作：成功后统一返回 <c>Ok(true)</c>。</summary>
    private Task<AppResult<bool>> WriteAsync(
        GameInstallation game,
        string action,
        Action<SqliteConnection, CancellationToken> body,
        CancellationToken cancellationToken)
        => WriteAsync(
            game,
            action,
            (connection, ct) =>
            {
                body(connection, ct);
                return OkBool;
            },
            cancellationToken);

    /// <summary>
    /// 写库统一入口。<b>不再有 fallback</b>：数据库缺失、备份失败、SQLite 异常一律返回失败结果，
    /// 绝不把「没写成功」伪装成成功值（这是旧版 P0-1 数据静默丢失的根因）。
    /// </summary>
    private async Task<AppResult<T>> WriteAsync<T>(
        GameInstallation game,
        string action,
        Func<SqliteConnection, CancellationToken, AppResult<T>> body,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(body);
        var databasePath = GetDatabasePath(game);
        var gate = GetWriteGate(databasePath);

        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await Task.Run(
                () =>
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!_fileSystem.FileExists(databasePath))
                    {
                        _logger.Warn(action + "：数据库不存在：" + databasePath);
                        return AppResult<T>.Fail(ErrorKind.NotFound, "database-not-found:" + databasePath);
                    }

                    var backup = BackupDatabase(databasePath, action);
                    if (!backup.IsSuccess)
                    {
                        // 备份失败就中止：备份的意义是能回退，备份不成就没有回退点。
                        return AppResult<T>.Fail(ErrorKind.Io, backup.ErrorMessage!);
                    }

                    try
                    {
                        using var connection = SqliteConnection.OpenReadWrite(databasePath);
                        connection.BeginImmediate();
                        try
                        {
                            var result = body(connection, cancellationToken);
                            if (!result.IsSuccess)
                            {
                                connection.Rollback();
                                return result;
                            }

                            connection.Commit();
                            return result;
                        }
                        catch
                        {
                            connection.Rollback();
                            throw;
                        }
                    }
                    catch (SqliteException exception)
                    {
                        _logger.Error(action + " 失败（" + databasePath + "）", exception);
                        return AppResult<T>.Fail(ErrorKind.Io, action + ":" + exception.Message);
                    }
                    catch (IOException exception)
                    {
                        _logger.Error(action + " 失败（" + databasePath + "）", exception);
                        return AppResult<T>.Fail(ErrorKind.Io, action + ":" + exception.Message);
                    }
                    catch (UnauthorizedAccessException exception)
                    {
                        _logger.Error(action + " 无权限（" + databasePath + "）", exception);
                        return AppResult<T>.Fail(ErrorKind.Io, action + ":" + exception.Message);
                    }
                },
                cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>写前备份。<b>失败即中止写入</b>（P0-2）：返回失败结果，调用方不再继续。</summary>
    private AppResult<bool> BackupDatabase(string databasePath, string action)
    {
        try
        {
            var backupPath = GetBackupPath(databasePath);
            _fileSystem.Copy(databasePath, backupPath, overwrite: true);
            _logger.Info(action + "：已备份数据库到 " + backupPath);
            return OkBool;
        }
        catch (IOException exception)
        {
            _logger.Error(action + "：备份数据库失败，已中止写入（" + databasePath + "）", exception);
            return AppResult<bool>.Fail(ErrorKind.Io, "backup:" + exception.Message);
        }
        catch (UnauthorizedAccessException exception)
        {
            _logger.Error(action + "：备份数据库无权限，已中止写入（" + databasePath + "）", exception);
            return AppResult<bool>.Fail(ErrorKind.Io, "backup:" + exception.Message);
        }
    }

    private static SemaphoreSlim GetWriteGate(string databasePath)
    {
        var key = Path.GetFullPath(databasePath);
        lock (GateLock)
        {
            if (!WriteGates.TryGetValue(key, out var gate))
            {
                gate = new SemaphoreSlim(1, 1);
                WriteGates[key] = gate;
            }

            return gate;
        }
    }

    /// <summary>
    /// 解析一行 mod 的缩略图：交给 <see cref="ModThumbnailResolver"/>，
    /// 由它处理「库搬迁后 dirPath 失效」与「只认 thumbnail.png」两个历史问题。
    /// </summary>
    private string? ResolveModThumbnail(GameInstallation game, IReadOnlyDictionary<string, object?> row, Guid modId)
        => _thumbnails.Resolve(
            game,
            dirPath: ReadNullableString(row, "dirPath"),
            archivePath: ReadNullableString(row, "archivePath"),
            // steamId / gameRegistryId 都可能缺列（固定列 SQL 不含 steamId）：
            // ReadNullableString 对缺列安全返回 null，gameRegistryId（mod/ugc_<id>.mod）足以反解创意工坊 id。
            steamId: ReadNullableString(row, "steamId"),
            gameRegistryId: ReadNullableString(row, "gameRegistryId"),
            cachedThumbnailPath: ReadNullableString(row, "thumbnailPath"),
            modId: modId);

    /// <summary>读取 modId → 播放集 Id 列表（按播放集创建时间升序）。</summary>
    private static Dictionary<Guid, IReadOnlyList<Guid>> ReadPlaySetMemberships(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        var result = new Dictionary<Guid, IReadOnlyList<Guid>>();
        if (!connection.TableExists("playsets_mods"))
        {
            return result;
        }

        var rows = connection.Query(
            "SELECT pm.modId, pm.playsetId FROM playsets_mods pm " +
            "JOIN playsets p ON p.id = pm.playsetId ORDER BY p.createdOn ASC");

        var builder = new Dictionary<Guid, List<Guid>>();
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Guid.TryParse(ReadNullableString(row, "modId"), out var modId))
            {
                continue;
            }

            if (!Guid.TryParse(ReadNullableString(row, "playsetId"), out var playSetId))
            {
                continue;
            }

            if (!builder.TryGetValue(modId, out var playSetIds))
            {
                playSetIds = new List<Guid>();
                builder[modId] = playSetIds;
            }

            if (!playSetIds.Contains(playSetId))
            {
                playSetIds.Add(playSetId);
            }
        }

        foreach (var pair in builder)
        {
            result[pair.Key] = pair.Value;
        }

        return result;
    }

    /// <summary>展示名回退链：displayName → name → 目录名 → Unknown Mod（与 ModCatalog 保持一致）。</summary>
    private static string ReadModDisplayName(IReadOnlyDictionary<string, object?> row)
    {
        var displayName = ReadNullableString(row, "displayName");
        if (!string.IsNullOrWhiteSpace(displayName))
        {
            return displayName.Trim();
        }

        var name = ReadNullableString(row, "name");
        if (!string.IsNullOrWhiteSpace(name))
        {
            return name.Trim();
        }

        var dirPath = ReadNullableString(row, "dirPath");
        if (!string.IsNullOrEmpty(dirPath))
        {
            var directoryName = Path.GetFileName(dirPath.TrimEnd('\\', '/'));
            if (!string.IsNullOrEmpty(directoryName))
            {
                return directoryName;
            }
        }

        return "Unknown Mod";
    }

    private Guid? ParseGuid(IReadOnlyDictionary<string, object?> row, string column, string table)
    {
        var text = ReadNullableString(row, column);
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        if (Guid.TryParse(text, out var id))
        {
            return id;
        }

        _logger.Warn("表 " + table + " 的 " + column + " 不是合法 GUID，已跳过该行：" + text);
        return null;
    }

    internal static string ReadString(IReadOnlyDictionary<string, object?> row, string column)
        => ReadNullableString(row, column) ?? string.Empty;

    internal static string? ReadNullableString(IReadOnlyDictionary<string, object?> row, string column)
    {
        if (!row.TryGetValue(column, out var value) || value is null || value is DBNull)
        {
            return null;
        }

        return value switch
        {
            string text => text,
            byte[] bytes => Encoding.UTF8.GetString(bytes),
            _ => Convert.ToString(value, CultureInfo.InvariantCulture),
        };
    }

    internal static bool ReadBoolean(IReadOnlyDictionary<string, object?> row, string column)
    {
        if (!row.TryGetValue(column, out var value))
        {
            return false;
        }

        return ToBoolean(value);
    }

    internal static bool ToBoolean(object? value)
    {
        return value switch
        {
            null => false,
            DBNull => false,
            bool flag => flag,
            string text => text is "1" or "true" or "TRUE" or "True" || (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) && parsed != 0),
            _ => Convert.ToInt64(value, CultureInfo.InvariantCulture) != 0,
        };
    }

    internal static long? ReadNullableInt64(IReadOnlyDictionary<string, object?> row, string column)
    {
        if (!row.TryGetValue(column, out var value) || value is null || value is DBNull)
        {
            return null;
        }

        return value switch
        {
            long number => number,
            int number => number,
            double number => (long)Math.Round(number),
            string text when long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) => parsed,
            _ => null,
        };
    }

    /// <summary>解析 SUBSCRIBEDDATE 一类的 SQLite 时间列：优先 Unix 秒/毫秒，退化为 ISO 文本。</summary>
    internal static DateTimeOffset? ReadNullableTimestamp(IReadOnlyDictionary<string, object?> row, string column)
    {
        if (!row.TryGetValue(column, out var value) || value is null || value is DBNull)
        {
            return null;
        }

        switch (value)
        {
            case long seconds:
                return FromUnixTimestamp(seconds);
            case int seconds:
                return FromUnixTimestamp(seconds);
            case double seconds:
                return FromUnixTimestamp((long)seconds);
            case string text when string.IsNullOrWhiteSpace(text) is false:
                if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
                {
                    return FromUnixTimestamp(parsed);
                }

                return DateTimeOffset.TryParse(
                    text,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                    out var parsedDate)
                    ? parsedDate
                    : null;
            default:
                return null;
        }
    }

    private static DateTimeOffset? FromUnixTimestamp(long value)
    {
        if (value <= 0)
        {
            return null;
        }

        // 官方启动器多数库里是秒，个别版本会写毫秒，按量级自动判别。
        return value > 100_000_000_000
            ? DateTimeOffset.FromUnixTimeMilliseconds(value)
            : DateTimeOffset.FromUnixTimeSeconds(value);
    }

    internal static int ReadInt32(IReadOnlyDictionary<string, object?> row, string column)
    {
        if (!row.TryGetValue(column, out var value) || value is null || value is DBNull)
        {
            return 0;
        }

        return value switch
        {
            long number => checked((int)number),
            int number => number,
            double number => (int)number,
            string text when int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) => parsed,
            _ => Convert.ToInt32(value, CultureInfo.InvariantCulture),
        };
    }
}
