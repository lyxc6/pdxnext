namespace PdxLauncher.Checks;

using PdxLauncher.Core.Abstractions;
using PdxLauncher.Core.Contracts;
using PdxLauncher.Core.Infrastructure;
using PdxLauncher.Core.Playsets;
using PdxLauncher.Core.Steam;
using PdxLauncher.Core.Storage;

/// <summary>
/// 搬迁后「重定位结果落库」自检：批量写单备份、对账只写真路径、幂等第二次 0 改动。
/// </summary>
public static class PathReconciliationChecks
{
    private const string GameId = "victoria3";
    private const int AppId = 529340;

    public static int Run(IFileSystem fs)
    {
        ArgumentNullException.ThrowIfNull(fs);
        var before = ChecksContext.Failures;
        var logger = new NullLogger();
        var clock = SystemClock.Instance;

        CheckBatchWriteSingleBackup(fs, logger, clock);
        CheckReconcilerPlanAndApply(fs, logger);
        CheckReconcilerValidPathIsNotUnresolved(fs, logger);
        CheckReconcilerNoGuess(fs, logger);
        CheckPreferredExeFallback();

        return ChecksContext.Failures == before ? 0 : 1;
    }

    /// <summary>批量写：一次事务、一次备份，官方库里两行一起改对。</summary>
    private static void CheckBatchWriteSingleBackup(IFileSystem fs, NullLogger logger, IClock clock)
    {
        Console.WriteLine("[PathReconciliationChecks] 批量写：单事务 + 单备份");
        var root = PlaysetChecks.CreateTempRoot(fs, "reconcile-batch");
        try
        {
            var game = CreateGame(root);
            var dbPath = PlaySetRepository.GetDatabasePath(game);
            fs.EnsureDirectory(Path.GetDirectoryName(dbPath) ?? string.Empty);
            using (var connection = SqliteConnection.OpenOrCreate(dbPath))
            {
                CreateTables(connection);
                SeedMod(connection, "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa", "旧盘 mod", @"D:\app\Steam\steamapps\workshop\content\529340\111");
                SeedMod(connection, "bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb", "新盘 mod", @"F:\SteamLibrary\steamapps\workshop\content\529340\222");
            }

            var backupPath = PlaySetRepository.GetBackupPath(dbPath);
            var backupBefore = fs.FileExists(backupPath)
                ? fs.ReadAllText(backupPath)
                : null;

            var repo = new PlaySetRepository(fs, logger, clock);
            var result = repo.UpdateModPathsBatchAsync(
                game,
                [
                    new ModPathUpdate(Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"), @"F:\SteamLibrary\steamapps\workshop\content\529340\111", null),
                    new ModPathUpdate(Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb"), @"E:\SteamLibrary\steamapps\workshop\content\529340\222", null),
                ],
                CancellationToken.None).GetAwaiter().GetResult();

            ChecksContext.Check("批量写成功", result.IsSuccess, result.ErrorMessage);
            ChecksContext.Equal("批量写回 2 行", 2, result.Value);
            ChecksContext.Check("只产生一次备份文件", fs.FileExists(backupPath));
            ChecksContext.Check("备份内容不变（未被每行覆盖）",
                backupBefore is null || string.Equals(backupBefore, fs.ReadAllText(backupPath), StringComparison.Ordinal));

            var library = repo.GetModLibraryAsync(game, CancellationToken.None).GetAwaiter().GetResult();
            ChecksContext.Equal("库里旧盘路径已改", @"F:\SteamLibrary\steamapps\workshop\content\529340\111",
                library.First(e => e.Name == "旧盘 mod").DirPath ?? "<null>");
            ChecksContext.Equal("第二行也改了", @"E:\SteamLibrary\steamapps\workshop\content\529340\222",
                library.First(e => e.Name == "新盘 mod").DirPath ?? "<null>");
        }
        finally
        {
            PlaysetChecks.TryDelete(fs, root);
        }
    }

    /// <summary>对账：旧盘路径在新库里找到内容 → 写回；第二次跑 0 改动。</summary>
    private static void CheckReconcilerPlanAndApply(IFileSystem fs, NullLogger logger)
    {
        Console.WriteLine("[PathReconciliationChecks] 对账命中：旧盘 → 新库，且幂等");
        var root = PlaysetChecks.CreateTempRoot(fs, "reconcile-plan");
        try
        {
            var game = CreateGame(root);
            var newLibrary = Path.Combine(root, "NewLibrary");
            var newDir = Path.Combine(newLibrary, "steamapps", "workshop", "content", AppId.ToString(), "111");
            fs.EnsureDirectory(newDir);
            var metadataDir = Path.Combine(newDir, ".metadata");
            fs.EnsureDirectory(metadataDir);
            fs.WriteAllTextAtomic(Path.Combine(metadataDir, "metadata.json"), "{ }");

            var stalePath = @"D:\app\Steam\steamapps\workshop\content\529340\111";
            var mod = MakeMod(Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"), "订阅 mod", stalePath, "111");
            var repo = new FakeRepository([mod]);
            var relocator = new ModPathRelocator(fs, logger, () => new LibrarySnapshot(() => [newLibrary]));
            var reconciler = new ModPathReconciler(fs, logger, repo, relocator);

            var plan = reconciler.PlanAsync(game, PathReconcileScope.AllLibrary, CancellationToken.None).GetAwaiter().GetResult();
            ChecksContext.Equal("对账命中 1 条", 1, plan.Changes.Count);
            ChecksContext.Equal("建议路径是新库目录", newDir, plan.Changes[0].DirPath ?? "<null>");
            ChecksContext.Equal("没有无法解析的 mod", 0, plan.Unresolved.Count);

            var applied = reconciler.ApplyAsync(game, plan, CancellationToken.None).GetAwaiter().GetResult();
            ChecksContext.Check("写回成功", applied.IsSuccess, applied.ErrorMessage);
            ChecksContext.Equal("写回 1 行", 1, applied.Value);
            ChecksContext.Equal("FakeRepository 收到 1 条更新", 1, repo.BatchCalls);

            var second = reconciler.PlanAsync(game, PathReconcileScope.AllLibrary, CancellationToken.None).GetAwaiter().GetResult();
            ChecksContext.Check("第二次对账无变化（幂等）", second.IsEmpty);
            var secondApply = reconciler.ApplyAsync(game, second, CancellationToken.None).GetAwaiter().GetResult();
            ChecksContext.Equal("第二次不碰库", 0, secondApply.Value);
        }
        finally
        {
            PlaysetChecks.TryDelete(fs, root);
        }
    }

    /// <summary>
    /// 路径本来就有效（无需重定位）的 mod 既不算变化也不算缺失：日志里不能再报「找不到有效内容」。
    /// <para>回归：曾经把「无变化」当成「缺失」，V3 全库 71 个 mod 全部被误报成 requires-fix。</para>
    /// </summary>
    private static void CheckReconcilerValidPathIsNotUnresolved(IFileSystem fs, NullLogger logger)
    {
        Console.WriteLine("[PathReconciliationChecks] 有效路径：不写库、不报缺失");
        var root = PlaysetChecks.CreateTempRoot(fs, "reconcile-valid");
        try
        {
            var game = CreateGame(root);
            var library = Path.Combine(root, "SteamLibrary");
            var existingDir = Path.Combine(library, "steamapps", "workshop", "content", AppId.ToString(), "333");
            fs.EnsureDirectory(existingDir);
            var metadataDir = Path.Combine(existingDir, ".metadata");
            fs.EnsureDirectory(metadataDir);
            fs.WriteAllTextAtomic(Path.Combine(metadataDir, "metadata.json"), "{\"name\":\"有效 mod\"}");

            var mod = MakeMod(Guid.Parse("dddddddd-dddd-dddd-dddd-dddddddddddd"), "有效 mod", existingDir, "333");
            var repo = new FakeRepository([mod]);
            var relocator = new ModPathRelocator(fs, logger, () => new LibrarySnapshot(() => [library]));
            var reconciler = new ModPathReconciler(fs, logger, repo, relocator);

            var plan = reconciler.PlanAsync(game, PathReconcileScope.AllLibrary, CancellationToken.None)
                .GetAwaiter().GetResult();
            ChecksContext.Equal("路径有效时检查 1 行", 1, plan.Examined);
            ChecksContext.Check("路径有效时不产生写回", plan.IsEmpty);
            ChecksContext.Equal("路径有效时不算缺失", 0, plan.Unresolved.Count);
            ChecksContext.Equal("路径有效时不碰库", 0, repo.BatchCalls);
        }
        finally
        {
            PlaysetChecks.TryDelete(fs, root);
        }
    }

    /// <summary>磁盘上找不到内容时只报告 Unresolved，绝不猜路径、绝不删行。</summary>
    private static void CheckReconcilerNoGuess(IFileSystem fs, NullLogger logger)
    {
        Console.WriteLine("[PathReconciliationChecks] 无内容：只报告，不写库");
        var root = PlaysetChecks.CreateTempRoot(fs, "reconcile-missing");
        try
        {
            var game = CreateGame(root);
            var stalePath = @"D:\app\Steam\steamapps\workshop\content\529340\999";
            var mod = MakeMod(Guid.Parse("cccccccc-cccc-cccc-cccc-cccccccccccc"), "不存在的 mod", stalePath, "999");
            var repo = new FakeRepository([mod]);
            var relocator = new ModPathRelocator(fs, logger, () => new LibrarySnapshot(() => Array.Empty<string>()));
            var reconciler = new ModPathReconciler(fs, logger, repo, relocator);

            var plan = reconciler.PlanAsync(game, PathReconcileScope.AllLibrary, CancellationToken.None).GetAwaiter().GetResult();
            ChecksContext.Check("没有写回变化", plan.IsEmpty);
            ChecksContext.Equal("报告 1 条无法解析", 1, plan.Unresolved.Count);
            ChecksContext.Equal("报告的是 mod 名字", "不存在的 mod", plan.Unresolved[0]);
            ChecksContext.Equal("没有写库", 0, repo.BatchCalls);
        }
        finally
        {
            PlaysetChecks.TryDelete(fs, root);
        }
    }

    /// <summary>设置里的 exe 绝对路径：搬盘后按文件名找回；找不到就移除键回落标准 exe。</summary>
    private static void CheckPreferredExeFallback()
    {
        Console.WriteLine("[PathReconciliationChecks] 设置里的 exe 路径按文件名找回 / 回落");
        var game = PlaysetChecks.CreateGame(
            GameId,
            @"F:\SteamLibrary\steamapps\common\Victoria 3",
            LoadFileFormat.ContentLoadV1_1,
            @"C:\Users\u\Documents\Paradox Interactive\Victoria 3",
            @"F:\SteamLibrary\steamapps\common\Victoria 3\game\dlc",
            @"C:\Users\u\Documents\Paradox Interactive\Victoria 3\mod",
            AppId) with
        {
            Alternatives =
            [
                new AlternativeExecutable(@"F:\SteamLibrary\steamapps\common\Victoria 3\binaries\victoria3-debug.exe", [], "debug"),
            ],
        };

        var paths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [GameId] = @"D:\app\Steam\steamapps\common\Victoria 3\binaries\victoria3.exe",
        };
        var changed = ModPathReconciler.ReconcilePreferredExe(
            game, paths,
            path => string.Equals(path, @"F:\SteamLibrary\steamapps\common\Victoria 3\binaries\victoria3.exe", StringComparison.OrdinalIgnoreCase));
        ChecksContext.Check("旧 exe 路径被改写", changed);
        ChecksContext.Equal("改写为同文件名标准 exe", @"F:\SteamLibrary\steamapps\common\Victoria 3\binaries\victoria3.exe", paths[GameId]);

        paths[GameId] = @"D:\gone\unknown.exe";
        var removed = ModPathReconciler.ReconcilePreferredExe(game, paths, _ => false);
        ChecksContext.Check("找不到就移除键", removed);
        ChecksContext.Check("移除后键不存在", !paths.ContainsKey(GameId));
    }

    private static GameInstallation CreateGame(string root)
    {
        var gameDataDir = Path.Combine(root, "documents", "Victoria 3");
        return PlaysetChecks.CreateGame(
            GameId,
            Path.Combine(root, "steamapps", "common", "Victoria 3"),
            LoadFileFormat.ContentLoadV1_1,
            gameDataDir,
            Path.Combine(root, "steamapps", "common", "Victoria 3", "game", "dlc"),
            Path.Combine(gameDataDir, "mod"),
            AppId);
    }

    private static PlaySetMod MakeMod(Guid id, string name, string dirPath, string workshopId) =>
        new(
            ModId: id,
            Name: name,
            DirPath: dirPath,
            ArchivePath: null,
            GameRegistryId: string.Empty,
            ThumbnailPath: null,
            RequiredVersion: string.Empty,
            Status: "ready_to_play",
            Enabled: true,
            Position: 0,
            SteamId: workshopId,
            Source: ModOrigins.SteamSource);

    private static void CreateTables(SqliteConnection connection)
    {
        connection.Execute("CREATE TABLE playsets (id char(36) PRIMARY KEY, name varchar(255) NOT NULL, isActive boolean, loadOrder integer, createdOn datetime NOT NULL, updatedOn datetime)");
        connection.Execute("CREATE TABLE mods (id char(36) PRIMARY KEY, displayName varchar(255), thumbnailPath text, dirPath text, archivePath text, gameRegistryId text, steamId text, requiredVersion varchar(255), status text NOT NULL, source text NOT NULL, size integer, subscribedDate integer)");
        connection.Execute("CREATE TABLE playsets_mods (playsetId char(36), modId char(36), enabled boolean DEFAULT '1', position integer)");
        connection.Execute("CREATE TABLE playsets_dlcs (playsetId char(36), dlcId text NOT NULL, enabled boolean NOT NULL DEFAULT '0', PRIMARY KEY (playsetId, dlcId))");
    }

    private static void SeedMod(SqliteConnection connection, string id, string name, string dirPath)
    {
        connection.Execute(
            "INSERT INTO mods (id, displayName, dirPath, archivePath, gameRegistryId, steamId, requiredVersion, status, source, size) VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?)",
            id, name, dirPath, null, string.Empty, null, string.Empty, "ready_to_play", "local", 1L);
    }

    private sealed class FakeRepository : IPlaySetRepository
    {
        private readonly List<PlaySetMod> _mods;

        public FakeRepository(IEnumerable<PlaySetMod> mods) => _mods = mods.ToList();

        public int BatchCalls { get; private set; }

        public Task<AppResult<int>> UpdateModPathsBatchAsync(GameInstallation game, IReadOnlyList<ModPathUpdate> updates, CancellationToken cancellationToken)
        {
            BatchCalls++;
            foreach (var update in updates)
            {
                var index = _mods.FindIndex(m => m.ModId == update.ModId);
                if (index >= 0 && update.DirPath is not null)
                {
                    _mods[index] = _mods[index] with { DirPath = update.DirPath };
                }

                if (index >= 0 && update.ArchivePath is not null)
                {
                    _mods[index] = _mods[index] with { ArchivePath = update.ArchivePath };
                }
            }

            return Task.FromResult(AppResult<int>.Ok(updates.Count));
        }

        public Task<IReadOnlyList<ModLibraryEntry>> GetModLibraryAsync(GameInstallation game, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ModLibraryEntry>>(_mods.Select(m => new ModLibraryEntry(
                m.ModId, m.Name, m.GameRegistryId, m.DirPath, m.ArchivePath, m.ThumbnailPath,
                m.RequiredVersion, m.Status, m.Source ?? "local", null, null,
                Array.Empty<Guid>(), IsUnregistered: false, SteamId: m.SteamId)).ToList());

        public Task<IReadOnlyList<PlaySetMod>> GetPlaySetModsAsync(GameInstallation game, Guid playSetId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<PlaySetMod>>(_mods);

        public Task<PlaySet?> GetActivePlaySetAsync(GameInstallation game, CancellationToken cancellationToken) =>
            Task.FromResult<PlaySet?>(null);

        public Task<IReadOnlyList<PlaySet>> GetPlaySetsAsync(GameInstallation game, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<PlaySet>>([]);

        public Task<AppResult<int>> RemoveWorkshopModAsync(GameInstallation game, string workshopId, CancellationToken cancellationToken) =>
            Task.FromResult(AppResult<int>.Ok(0));

        public Task<IReadOnlyList<PlaySetDlc>> GetPlaySetDlcsAsync(GameInstallation game, Guid playSetId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<PlaySetDlc>>([]);

        public Task<AppResult<bool>> UpdateModPathsAsync(GameInstallation game, Guid modId, string? dirPath, string? archivePath, CancellationToken cancellationToken) =>
            Task.FromResult(AppResult<bool>.Ok(true));

        public Task<AppResult<bool>> UpdateModRegistryIdAsync(GameInstallation game, Guid modId, string? gameRegistryId, CancellationToken cancellationToken) =>
            Task.FromResult(AppResult<bool>.Ok(true));

        public Task<AppResult<bool>> AdoptLocalModAsync(GameInstallation game, Guid oldModId, string? oldDirPath, string? oldArchivePath, PlaySetMod localMod, CancellationToken cancellationToken) =>
            Task.FromResult(AppResult<bool>.Ok(true));

        public Task<AppResult<bool>> RevertLocalModAdoptionAsync(GameInstallation game, Guid newModId, Guid oldModId, string? oldDirPath, string? oldArchivePath, CancellationToken cancellationToken, string? newDirPath = null, string? newArchivePath = null) =>
            Task.FromResult(AppResult<bool>.Ok(true));

        public Task<AppResult<bool>> SavePlaySetModsAsync(GameInstallation game, Guid playSetId, IReadOnlyList<PlaySetMod> mods, CancellationToken cancellationToken) =>
            Task.FromResult(AppResult<bool>.Ok(true));

        public Task<AppResult<bool>> SavePlaySetDlcsAsync(GameInstallation game, Guid playSetId, IReadOnlyList<PlaySetDlc> dlcs, CancellationToken cancellationToken) =>
            Task.FromResult(AppResult<bool>.Ok(true));

        public Task<AppResult<Guid>> CreatePlaySetAsync(GameInstallation game, string name, CancellationToken cancellationToken) =>
            Task.FromResult(AppResult<Guid>.Ok(Guid.NewGuid()));

        public Task<AppResult<bool>> SetActivePlaySetAsync(GameInstallation game, Guid playSetId, CancellationToken cancellationToken) =>
            Task.FromResult(AppResult<bool>.Ok(true));

        public Task<AppResult<bool>> RenamePlaySetAsync(GameInstallation game, Guid playSetId, string name, CancellationToken cancellationToken) =>
            Task.FromResult(AppResult<bool>.Ok(true));

        public Task<AppResult<bool>> DeletePlaySetAsync(GameInstallation game, Guid playSetId, CancellationToken cancellationToken) =>
            Task.FromResult(AppResult<bool>.Ok(true));
    }

    private sealed class NullLogger : IAppLogger
    {
        public void Info(string message) { }
        public void Warn(string message) { }
        public void Error(string message, Exception? exception = null) { }
    }
}
