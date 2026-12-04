namespace PdxLauncher.Core.Storage;

using System.Globalization;
using PdxLauncher.Core.Abstractions;
using PdxLauncher.Core.Configuration;
using PdxLauncher.Core.Online;
using PdxLauncher.Core.Playsets;

/// <summary>
/// 本启动器自己的 SQLite 库（<c>data\pdxnext.sqlite</c>），是这个软件唯一的事实源。
/// <para>
/// 官方启动器的 <c>launcher-v2.sqlite</c> 只提供「它认识什么」；用户没装官方启动器时整库缺席，
/// 那时全部数据只能来自这里，所以播放集、Mod 库、设置、登录态、各缓存索引都落在这一个文件里。
/// </para>
/// <para>
/// 约定：每次操作现开现关（SQLite 打开成本极低，省掉长连接跨线程的麻烦）；写操作走
/// <see cref="Write{T}"/>：进程内按库路径串行 + <c>BEGIN IMMEDIATE</c> + 失败整事务回滚。
/// 建表与迁移幂等，只有 schema 版本要升时才复制一份 <c>pdxnext.sqlite.bak</c>。
/// </para>
/// </summary>
public sealed class PdxDatabase
{
    /// <summary>库文件名（放在 <see cref="PdxDataRoot.Directory"/> 下）。</summary>
    public const string FileName = "pdxnext.sqlite";

    /// <summary>当前 schema 版本；加表/加列时递增，并在 <see cref="Migrate"/> 里补一段迁移。</summary>
    public const int SchemaVersion = 6;

    /// <summary>schema 版本号所在的 meta 键。</summary>
    public const string SchemaVersionKey = "schema_version";

    /// <summary>v3 迁移：给工坊条目表补合集标记。</summary>
    private const string AddCollectionColumnSql =
        "ALTER TABLE workshop_items ADD COLUMN is_collection INTEGER NOT NULL DEFAULT 0";

    /// <summary>v3 迁移：子项封面独立表，避免无名字的封面行占用条目配额。</summary>
    private const string CreateWorkshopCoversSql =
        """
        CREATE TABLE IF NOT EXISTS workshop_covers (
            source TEXT NOT NULL, id TEXT NOT NULL, cover_file TEXT, cover_url TEXT,
            cover_fetched_utc INTEGER, fetched_utc INTEGER NOT NULL,
            PRIMARY KEY (source, id))
        """;

    /// <summary>v3 迁移：把旧的无名字封面行搬到独立表。</summary>
    private const string MoveCoverOnlyRowsSql =
        """
        INSERT OR IGNORE INTO workshop_covers
            (source, id, cover_file, cover_url, cover_fetched_utc, fetched_utc)
        SELECT source, id, cover_file, cover_url, cover_fetched_utc, fetched_utc
        FROM workshop_items
        WHERE cover_file IS NOT NULL AND game_id IS NULL AND name IS NULL
        """;

    /// <summary>v3 迁移：搬完后从条目表删除无名字封面行。</summary>
    private const string DeleteCoverOnlyRowsSql =
        """
        DELETE FROM workshop_items
        WHERE cover_file IS NOT NULL AND game_id IS NULL AND name IS NULL
        """;

    /// <summary>v4 迁移：MCP 工具调用历史表。</summary>
    private const string CreateMcpCallsSql =
        """
        CREATE TABLE IF NOT EXISTS mcp_calls (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            started_utc INTEGER NOT NULL,
            duration_ms INTEGER NOT NULL,
            tool_name TEXT NOT NULL,
            outcome TEXT NOT NULL,
            error_code TEXT,
            permission_mode TEXT NOT NULL)
        """;

    private const string CreateMcpCallsIndexSql =
        "CREATE INDEX IF NOT EXISTS ix_mcp_calls_started ON mcp_calls (started_utc DESC)";

    /// <summary>v5 迁移：MCP 访问密钥。</summary>
    private const string CreateMcpAccessKeysSql =
        """
        CREATE TABLE IF NOT EXISTS mcp_access_keys (
            id TEXT PRIMARY KEY,
            display_name TEXT NOT NULL,
            key_hash TEXT NOT NULL,
            key_prefix TEXT NOT NULL,
            enabled INTEGER NOT NULL DEFAULT 1,
            allowed_tools TEXT NOT NULL DEFAULT '*',
            expires_utc INTEGER,
            created_utc INTEGER NOT NULL,
            last_used_utc INTEGER)
        """;

    private const string AddMcpCallsKeyIdSql =
        "ALTER TABLE mcp_calls ADD COLUMN key_id TEXT";

    /// <summary>
    /// v6 建的变更计划表。<b>已停用</b>（1.4.10 起 MCP 改为直接写，不再有「提议 → 批准」流程），
    /// 但表结构保留：不 DROP、不 bump schema，否则老版本读到更高版本号会跳过建表。
    /// </summary>
    private const string CreateMcpChangePlansSql =
        """
        CREATE TABLE IF NOT EXISTS mcp_change_plans (
            id TEXT PRIMARY KEY,
            domain TEXT NOT NULL,
            operation TEXT NOT NULL,
            game_id TEXT NOT NULL,
            target_id TEXT NOT NULL,
            patch_json TEXT NOT NULL,
            expected_hash TEXT NOT NULL,
            key_id TEXT,
            status TEXT NOT NULL,
            approved_by TEXT,
            created_utc INTEGER NOT NULL,
            updated_utc INTEGER NOT NULL)
        """;

    private const string CreateMcpChangePlansIndexSql =
        "CREATE INDEX IF NOT EXISTS ix_mcp_change_plans_created ON mcp_change_plans (created_utc DESC)";

    private const string McpCallColumnsSql = "PRAGMA table_info(mcp_calls)";

    /// <summary>读 workshop_items 表结构；表名固定，不拼接外部输入。</summary>
    private const string WorkshopItemColumnsSql = "PRAGMA table_info(workshop_items)";

    private static readonly object GateLock = new();
    private static readonly Dictionary<string, SemaphoreSlim> WriteGates = new(StringComparer.OrdinalIgnoreCase);

    private readonly IFileSystem _fileSystem;
    private readonly IAppLogger _logger;
    private readonly SemaphoreSlim _gate;

    /// <summary>
    /// 建表/迁移是否已完成。每次 <see cref="Open"/> 都重跑 <c>CREATE TABLE IF NOT EXISTS</c>
    /// 是一串同步 SQLite 调用，挡在 UI 线程上时每开一次连接就要几毫秒；同一个库对象初始化一次足矣。
    /// 库文件被换掉（损坏重建、外部替换）时置回 false。
    /// </summary>
    private volatile bool _schemaReady;

    /// <summary>创建一个指向 <paramref name="path"/> 的库对象；文件本身在首次访问时才创建。</summary>
    /// <param name="fileSystem">文件系统抽象。</param>
    /// <param name="logger">日志。</param>
    /// <param name="path">库文件路径；为空时用 <see cref="GetDefaultPath"/>。</param>
    public PdxDatabase(IFileSystem fileSystem, IAppLogger logger, string? path = null)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);
        ArgumentNullException.ThrowIfNull(logger);
        _fileSystem = fileSystem;
        _logger = logger;
        Path = string.IsNullOrWhiteSpace(path) ? GetDefaultPath() : fileSystem.GetFullPath(path);
        _gate = GetGate(Path);
    }

    /// <summary>库文件绝对路径。</summary>
    public string Path { get; }

    /// <summary><c>&lt;data&gt;\pdxnext.sqlite</c>。</summary>
    public static string GetDefaultPath() => System.IO.Path.Combine(PdxDataRoot.Directory, FileName);

    /// <summary>迁移前的备份路径（<c>pdxnext.sqlite.bak</c>）。</summary>
    public static string GetBackupPath(string databasePath) => databasePath + ".bak";

    /// <summary>损坏库的留档路径（<c>pdxnext.sqlite.corrupt-&lt;时间戳&gt;</c>）。</summary>
    public static string GetCorruptPath(string databasePath, DateTimeOffset stamp) =>
        databasePath + ".corrupt-" + stamp.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// 打开（必要时创建）库并做一次建表/迁移。
    /// <para>库文件损坏时改名留档、重建空库并记 Warn：宁可让用户丢缓存，也不能让启动器起不来。</para>
    /// </summary>
    public SqliteConnection Open()
    {
        _fileSystem.EnsureDirectory(System.IO.Path.GetDirectoryName(Path) ?? PdxDataRoot.Directory);
        var connection = TryOpen();
        if (connection is null)
        {
            RecoverCorrupt();
            connection = TryOpen() ?? throw new InvalidOperationException("无法创建自有库：" + Path);
        }

        try
        {
            ApplyPragmas(connection);
            if (!_schemaReady)
            {
                EnsureSchema(connection);
                _schemaReady = true;
            }
        }
        catch (SqliteException exception)
        {
            // 建表都失败说明文件已损坏（不是缺表）：留档重建，再试一次。
            connection.Dispose();
            _logger.Warn("自有库建表失败，按损坏处理：" + exception.Message);
            RecoverCorrupt();
            var rebuilt = TryOpen();
            if (rebuilt is null)
            {
                throw;
            }

            connection = rebuilt;
            ApplyPragmas(connection);
            EnsureSchema(connection);
            _schemaReady = true;
        }

        return connection;
    }

    /// <summary>
    /// 在写锁内执行 <paramref name="body"/>：进程内串行 + <c>BEGIN IMMEDIATE</c>；抛异常则整事务回滚再抛。
    /// </summary>
    public T Write<T>(Func<SqliteConnection, T> body)
    {
        ArgumentNullException.ThrowIfNull(body);
        _gate.Wait();
        try
        {
            using var connection = Open();
            connection.BeginImmediate();
            try
            {
                var result = body(connection);
                connection.Commit();
                return result;
            }
            catch
            {
                connection.Rollback();
                throw;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>写操作的 <c>void</c> 版本。</summary>
    public void Write(Action<SqliteConnection> body)
    {
        ArgumentNullException.ThrowIfNull(body);
        Write<bool>(connection =>
        {
            body(connection);
            return true;
        });
    }

    /// <summary>读 <c>meta</c> 表；不存在返回 <c>null</c>，读失败只 Warn。</summary>
    public string? ReadMeta(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        try
        {
            using var connection = Open();
            return connection.ExecuteScalar("SELECT value FROM meta WHERE key = ?", key) as string;
        }
        catch (SqliteException exception)
        {
            _logger.Warn("读 meta 失败（" + key + "）：" + exception.Message);
            return null;
        }
    }

    /// <summary>写 <c>meta</c> 表（覆盖）；失败只 Warn。</summary>
    public void WriteMeta(string key, string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(value);
        try
        {
            Write(connection => connection.Execute(
                "INSERT INTO meta (key, value) VALUES (?, ?) ON CONFLICT(key) DO UPDATE SET value = excluded.value",
                key,
                value));
        }
        catch (SqliteException exception)
        {
            _logger.Warn("写 meta 失败（" + key + "）：" + exception.Message);
        }
    }

    /// <summary>meta 键是否存在。</summary>
    public bool HasMeta(string key) => ReadMeta(key) is not null;

    /// <summary>删一条 meta 键（没有这条键也算成功）。</summary>
    public bool DeleteMeta(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        try
        {
            Write(connection => connection.Execute("DELETE FROM meta WHERE key = ?", key));
            return true;
        }
        catch (SqliteException exception)
        {
            _logger.Warn("自有库删 meta 失败（" + key + "）：" + exception.Message);
            return false;
        }
    }

    private SqliteConnection? TryOpen()
    {
        try
        {
            return SqliteConnection.OpenOrCreate(Path);
        }
        catch (SqliteException exception)
        {
            _logger.Warn("打开自有库失败：" + exception.Message);
            return null;
        }
    }

    private static void ApplyPragmas(SqliteConnection connection)
    {
        // DELETE 日志模式：不留 -wal/-shm 两个尾巴文件，用户备份/迁移只要拷一个文件。
        connection.ExecuteScalar("PRAGMA journal_mode=DELETE");
        // 不开外键：官方库的窄表（老版本）没有外键，两边行为要一致，级联由代码显式做。
        connection.Execute("PRAGMA foreign_keys=OFF");
        // 忙等 5 秒（SqliteConnection 打开时已设，这里兜底：连接被外部复用的情况）。
        connection.Execute("PRAGMA busy_timeout=5000");
    }

    private void EnsureSchema(SqliteConnection connection)
    {
        var current = ReadSchemaVersion(connection);
        if (current < SchemaVersion)
        {
            if (current > 0)
            {
                // 只在真的要改结构时备份：旧版本数据不能因为一次升级就没救。
                BackupBeforeMigration();
            }

            Migrate(connection, current);
            connection.Execute(
                "INSERT INTO meta (key, value) VALUES (?, ?) ON CONFLICT(key) DO UPDATE SET value = excluded.value",
                SchemaVersionKey,
                SchemaVersion.ToString(CultureInfo.InvariantCulture));
            _logger.Info("自有库 schema 就绪：v" + SchemaVersion.ToString(CultureInfo.InvariantCulture) + "（" + Path + "）");
        }

        // 每次打开都查一次闸门（只读一行 meta）：上次迁移中途失败时下次启动会接着导。
        EnsureWorkshopImport(connection);
    }

    /// <summary>
    /// v2 的一次性数据搬迁：把 <c>documents</c> 里两段工坊缓存 JSON 倒进 <c>workshop_items</c> /
    /// <c>workshop_pages</c>，成功后删旧行并写 meta 闸门。
    /// <para>
    /// 幂等靠 meta 键 <c>workshop-import-v2</c>；任一段解析失败就整体保留旧行，下次启动重试，
    /// 绝不因为缓存搬家把用户数据删掉。
    /// </para>
    /// </summary>
    private void EnsureWorkshopImport(SqliteConnection connection)
    {
        const string importKey = "workshop-import-v2";
        var marker = connection.ExecuteScalar("SELECT value FROM meta WHERE key = ?", importKey) as string;
        if (string.Equals(marker, "done", StringComparison.Ordinal))
        {
            return;
        }

        var infoJson = ReadDocument(connection, JsonDocumentKeys.WorkshopInfo);
        var pagesJson = ReadDocument(connection, JsonDocumentKeys.WorkshopPages);
        if (infoJson is null && pagesJson is null)
        {
            WriteMeta(connection, importKey, "done");
            return;
        }

        if (infoJson is not null)
        {
            var items = new SqliteWorkshopItemStore(this, _logger);
            if (!items.Import(connection, infoJson, WorkshopInfoCache.MaxEntries))
            {
                _logger.Warn("工坊条目缓存迁移未完成，保留旧数据下次重试。");
                return;
            }
        }

        if (pagesJson is not null)
        {
            var pages = new SqliteWorkshopPageStore(this, _logger);
            if (!pages.Import(connection, pagesJson, SteamItemPageCache.MaxEntries))
            {
                _logger.Warn("工坊分页缓存迁移未完成，保留旧数据下次重试。");
                return;
            }
        }

        if (infoJson is not null)
        {
            DeleteDocument(connection, JsonDocumentKeys.WorkshopInfo);
        }

        if (pagesJson is not null)
        {
            DeleteDocument(connection, JsonDocumentKeys.WorkshopPages);
        }

        WriteMeta(connection, importKey, "done");
        _logger.Info("工坊缓存已迁移到真表（workshop_items / workshop_pages）。");
    }

    private static string? ReadDocument(SqliteConnection connection, string key) =>
        connection.ExecuteScalar("SELECT json FROM documents WHERE key = ?", key) as string;

    private static void DeleteDocument(SqliteConnection connection, string key) =>
        connection.Execute("DELETE FROM documents WHERE key = ?", key);

    private static void WriteMeta(SqliteConnection connection, string key, string value) =>
        connection.Execute(
            "INSERT INTO meta (key, value) VALUES (?, ?) ON CONFLICT(key) DO UPDATE SET value = excluded.value",
            key,
            value);

    private static int ReadSchemaVersion(SqliteConnection connection)
    {
        // 先建 meta，否则空库上读版本会报「no such table」。
        connection.Execute("CREATE TABLE IF NOT EXISTS meta (key TEXT PRIMARY KEY, value TEXT NOT NULL)");
        var value = connection.ExecuteScalar("SELECT value FROM meta WHERE key = ?", SchemaVersionKey) as string;
        return int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed : 0;
    }

    private void BackupBeforeMigration()
    {
        var backupPath = GetBackupPath(Path);
        try
        {
            _fileSystem.Copy(Path, backupPath, overwrite: true);
            _logger.Info("迁移前已备份自有库：" + backupPath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // 备份失败不阻断：迁移本身是幂等的 CREATE/ALTER，宁可继续也别让应用起不来。
            _logger.Warn("备份自有库失败（继续迁移）：" + exception.Message);
        }
    }

    private void Migrate(SqliteConnection connection, int fromVersion)
    {
        // v1：初始结构。
        connection.Execute(
            "CREATE TABLE IF NOT EXISTS settings (" +
            "id INTEGER PRIMARY KEY CHECK (id = 1), json TEXT NOT NULL, updatedAt INTEGER NOT NULL)");
        connection.Execute(
            "CREATE TABLE IF NOT EXISTS session (" +
            "id INTEGER PRIMARY KEY CHECK (id = 1), json TEXT NOT NULL, updatedAt INTEGER NOT NULL)");
        connection.Execute(
            "CREATE TABLE IF NOT EXISTS documents (" +
            "key TEXT PRIMARY KEY, json TEXT NOT NULL, updatedAt INTEGER NOT NULL)");
        connection.Execute(
            "CREATE TABLE IF NOT EXISTS mods (" +
            "gameId TEXT NOT NULL, id TEXT NOT NULL, displayName TEXT NOT NULL DEFAULT '', " +
            "dirPath TEXT, archivePath TEXT, gameRegistryId TEXT, steamId TEXT, " +
            "source TEXT NOT NULL DEFAULT 'local', requiredVersion TEXT, " +
            "status TEXT NOT NULL DEFAULT 'ready_to_play', size INTEGER, subscribedDate INTEGER, " +
            "thumbnailUrl TEXT, thumbnailPath TEXT, tags TEXT, updatedAt INTEGER NOT NULL DEFAULT 0, " +
            "PRIMARY KEY (gameId, id))");
        connection.Execute(
            "CREATE TABLE IF NOT EXISTS playsets (" +
            "gameId TEXT NOT NULL, id TEXT NOT NULL, name TEXT NOT NULL, " +
            "isActive INTEGER NOT NULL DEFAULT 0, loadOrder INTEGER NOT NULL DEFAULT 0, " +
            "createdOn INTEGER, updatedOn INTEGER, PRIMARY KEY (gameId, id))");
        connection.Execute(
            "CREATE TABLE IF NOT EXISTS playsets_mods (" +
            "gameId TEXT NOT NULL, playsetId TEXT NOT NULL, modId TEXT NOT NULL, " +
            "enabled INTEGER NOT NULL DEFAULT 1, position INTEGER NOT NULL DEFAULT 0)");
        connection.Execute(
            "CREATE TABLE IF NOT EXISTS playsets_dlcs (" +
            "gameId TEXT NOT NULL, playsetId TEXT NOT NULL, dlcId TEXT NOT NULL, " +
            "enabled INTEGER NOT NULL DEFAULT 1)");
        connection.Execute("CREATE INDEX IF NOT EXISTS ix_mods_game ON mods (gameId)");
        connection.Execute("CREATE INDEX IF NOT EXISTS ix_playsets_mods ON playsets_mods (gameId, playsetId, position)");
        connection.Execute("CREATE INDEX IF NOT EXISTS ix_playsets_dlcs ON playsets_dlcs (gameId, playsetId)");

        // v2：工坊缓存从「一整段 JSON」改成一览表 + 分页表。
        connection.Execute(
            "CREATE TABLE IF NOT EXISTS workshop_items (" +
            "source TEXT NOT NULL, id TEXT NOT NULL, game_id TEXT, name TEXT, author TEXT, " +
            "rating REAL, ratings_total INTEGER, subscriptions INTEGER, updated_utc INTEGER, " +
            "size_bytes INTEGER, cover_url TEXT, cover_file TEXT, cover_fetched_utc INTEGER, " +
            "detail_text TEXT, detail_screenshots TEXT, detail_fetched_utc INTEGER, " +
            "fetched_utc INTEGER NOT NULL, creator_steam_id TEXT, tags TEXT, " +
            "views INTEGER, lifetime_subscriptions INTEGER, " +
            "is_collection INTEGER NOT NULL DEFAULT 0, PRIMARY KEY (source, id))");
        connection.Execute(
            "CREATE TABLE IF NOT EXISTS workshop_pages (" +
            "published_file_id TEXT PRIMARY KEY, fetched_utc INTEGER NOT NULL, payload TEXT NOT NULL)");
        connection.Execute(
            "CREATE INDEX IF NOT EXISTS ix_workshop_items_game ON workshop_items (game_id, fetched_utc)");
        connection.Execute(
            "CREATE INDEX IF NOT EXISTS ix_workshop_items_fetched ON workshop_items (fetched_utc)");

        // v3：合集标记 + 子项封面独立表。
        if (fromVersion < 3)
        {
            var columns = ReadWorkshopItemColumns(connection);
            if (!columns.Contains("is_collection"))
            {
                connection.Execute(AddCollectionColumnSql);
            }

            connection.Execute(CreateWorkshopCoversSql);
            connection.Execute(MoveCoverOnlyRowsSql);
            connection.Execute(DeleteCoverOnlyRowsSql);
        }

        // v4：MCP 调用历史。只记录元数据，不记录参数、路径或表单内容。
        if (fromVersion < 4)
        {
            connection.Execute(CreateMcpCallsSql);
            connection.Execute(CreateMcpCallsIndexSql);
        }

        // v5：访问密钥 + 调用记录关联到密钥。
        if (fromVersion < 5)
        {
            connection.Execute(CreateMcpAccessKeysSql);
            if (!ReadColumnNames(connection, McpCallColumnsSql).Contains("key_id"))
            {
                connection.Execute(AddMcpCallsKeyIdSql);
            }

            connection.Execute("CREATE INDEX IF NOT EXISTS ix_mcp_access_keys_prefix ON mcp_access_keys (key_prefix)");
            connection.Execute("CREATE INDEX IF NOT EXISTS ix_mcp_calls_key ON mcp_calls (key_id, started_utc DESC)");
        }

        // v6：变更计划表。1.4.10 起 MCP 改为直接写、不再用这张表，但建表保持不变
        // （不 DROP、不 bump schema，见 CreateMcpChangePlansSql 的注释）。
        if (fromVersion < 6)
        {
            connection.Execute(CreateMcpChangePlansSql);
            connection.Execute(CreateMcpChangePlansIndexSql);
        }
    }

    /// <summary>读 workshop_items 的实际列名（表名固定）。</summary>
    private static HashSet<string> ReadWorkshopItemColumns(SqliteConnection connection)
    {
        return ReadColumnNames(connection, WorkshopItemColumnsSql);
    }

    private static HashSet<string> ReadColumnNames(SqliteConnection connection, string sql)
    {
        var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in connection.Query(sql))
        {
            if (row.TryGetValue("name", out var value) && value is string name && name.Length > 0)
            {
                columns.Add(name);
            }
        }

        return columns;
    }

    private void RecoverCorrupt()
    {
        // 文件要换掉了：下一次 Open 必须重新建表/迁移，不能沿用上一个实例的「已就绪」。
        _schemaReady = false;

        if (!_fileSystem.FileExists(Path))
        {
            return;
        }

        var corruptPath = GetCorruptPath(Path, DateTimeOffset.UtcNow);
        try
        {
            _fileSystem.Move(Path, corruptPath, overwrite: true);
            _logger.Warn("自有库疑似损坏，已改名留档：" + corruptPath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // 连改名都失败时只能就地覆盖：先删掉，让 OpenOrCreate 重建。
            _logger.Error("自有库损坏且无法改名，就地删除重建：" + Path, exception);
            try
            {
                _fileSystem.Delete(Path);
            }
            catch (Exception deleteException) when (deleteException is IOException or UnauthorizedAccessException)
            {
                _logger.Error("删除损坏的自有库也失败：" + Path, deleteException);
            }
        }
    }

    private static SemaphoreSlim GetGate(string path)
    {
        lock (GateLock)
        {
            if (!WriteGates.TryGetValue(path, out var gate))
            {
                gate = new SemaphoreSlim(1, 1);
                WriteGates[path] = gate;
            }

            return gate;
        }
    }
}
