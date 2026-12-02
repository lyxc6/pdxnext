using PdxLauncher.Core.Abstractions;
using PdxLauncher.Core.Contracts;
using PdxLauncher.Core.Games;
using PdxLauncher.Core.LoadFiles;
using PdxLauncher.Core.Steam;

namespace PdxLauncher.Core.Playsets;

/// <summary>一条路径修复要做的事。</summary>
public enum ModPathRepairKind
{
    /// <summary>库里这一行完全没有路径，但磁盘上找得到对应目录，把路径补回去。</summary>
    FillFromDisk,

    /// <summary>目录名含非 ASCII，而游戏不吃这类路径，把目录改成 ASCII 名（路径跟着改）。</summary>
    RenameDirectory,

    /// <summary>V0 的注册 ID 为空，生成指针文件并回填 <c>gameRegistryId</c>。</summary>
    FillRegistryId,

    /// <summary>库里的绝对路径因库搬迁 / 移动硬盘失效，但能在新库里按工坊 id / 相对尾巴找回，把库里的路径改成新路径。</summary>
    Relocate,
}

/// <summary>一条待确认的 Mod 修复建议。</summary>
/// <param name="ModId">官方库 <c>mods.id</c>。</param>
/// <param name="Name">展示用名字。</param>
/// <param name="Kind">修复类型。</param>
/// <param name="CurrentPath">当前路径（可能为空）。</param>
/// <param name="SuggestedPath">建议改成什么；<c>null</c> 表示只提示、无法自动做。</param>
/// <param name="ReasonKey">提示文案键；<c>null</c> 表示没触犯任何规则。</param>
/// <param name="CurrentRegistryId">当前注册 ID；只有补注册 ID 类修复使用。</param>
/// <param name="SuggestedRegistryId">建议注册 ID；只有补注册 ID 类修复使用。</param>
public sealed record ModPathRepair(
    Guid ModId,
    string Name,
    ModPathRepairKind Kind,
    string? CurrentPath,
    string? SuggestedPath,
    string? ReasonKey,
    string? CurrentRegistryId = null,
    string? SuggestedRegistryId = null);

/// <summary>
/// 找出并修正「加载文件里写不出／游戏读不到」的 mod 路径。
/// </summary>
/// <remarks>
/// 两类真机问题各对应一种修复：
/// <list type="bullet">
/// <item>
/// 官方库里有行、但 <c>dirPath</c> / <c>archivePath</c> 都是 NULL（订阅时没落盘、或官方启动器自己丢了路径）：
/// 加载文件里直接少一行 ⇒ 游戏里等于没启用。修复 = 按工坊 id / 名字在磁盘上找到目录并补进库。
/// </item>
/// <item>
/// Victoria 3 不加载非 ASCII 路径的 mod（真机：<c>...\mod\更改虚空造物</c> 写进了
/// <c>content_load.json</c>，游戏就是不认）：修复 = 把目录改成 <c>mod_&lt;id 前 8 位&gt;</c> 这类 ASCII 名，
/// 再把库里的 <c>dirPath</c> 跟着改。
/// </item>
/// </list>
/// 上层目录非 ASCII（例如 Windows 用户名是中文）没法替用户改名，只出提示、不给建议值。
/// </remarks>
public sealed class ModPathRepairer
{
    private const int ShortIdLength = 8;
    private const int MaxRenameAttempts = 99;

    private readonly IFileSystem _fileSystem;
    private readonly IPlaySetRepository _playSets;
    private readonly IModCatalog _catalog;
    private readonly IAppLogger _logger;
    private readonly ModPathRelocator _pathRelocator;

    public ModPathRepairer(
        IFileSystem fileSystem,
        IPlaySetRepository playSets,
        IModCatalog catalog,
        IAppLogger logger,
        ModPathRelocator? pathRelocator = null)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);
        ArgumentNullException.ThrowIfNull(playSets);
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(logger);
        _fileSystem = fileSystem;
        _playSets = playSets;
        _catalog = catalog;
        _logger = logger;
        _pathRelocator = pathRelocator
            ?? new ModPathRelocator(
                fileSystem,
                logger,
                () => new LibrarySnapshot(() => new SteamLibraryLocator(fileSystem, logger).FindLibraries()));
    }

    /// <summary>找出当前游戏下所有值得修的路径问题。</summary>
    public async Task<IReadOnlyList<ModPathRepair>> FindAsync(
        GameInstallation game,
        CancellationToken cancellationToken)
        => await FindAsync(game, [], cancellationToken).ConfigureAwait(false);

    /// <summary>找出当前游戏下所有值得修的路径与注册 ID 问题。</summary>
    public async Task<IReadOnlyList<ModPathRepair>> FindAsync(
        GameInstallation game,
        IReadOnlyList<PlaySetMod> activeMods,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(game);
        ArgumentNullException.ThrowIfNull(activeMods);

        // EU5 playsets.json / CS2 playset_config.json 的 mod 不是「有路径的行」，没有这类问题。
        if (game.Format is LoadFileFormat.PlaysetsJsonV1 or LoadFileFormat.PlaysetConfigV1)
        {
            return Array.Empty<ModPathRepair>();
        }

        IReadOnlyList<PlaySetMod> scanned;
        try
        {
            scanned = await _catalog.DiscoverAllAsync(game, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // 扫描失败不该让「修复」入口报错，顶多少几条建议。
            _logger.Warn("修复 mod 路径：磁盘扫描失败，只能按库里的信息判断：" + ex.Message);
            scanned = Array.Empty<PlaySetMod>();
        }

        var repairs = new List<ModPathRepair>();
        var requiresAscii = GamePathRules.RequiresAsciiPaths(game.GameId);

        foreach (var mod in activeMods)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (game.Format != LoadFileFormat.DlcLoadV0
                || !mod.Enabled
                || !string.IsNullOrWhiteSpace(mod.GameRegistryId)
                || !SteamWorkshop.IsAllDigits(mod.SteamId?.Trim())
                || string.IsNullOrWhiteSpace(mod.DirPath)
                || !_fileSystem.DirectoryExists(mod.DirPath))
            {
                continue;
            }

            var workshopId = mod.SteamId!.Trim();
            var descriptor = Combine(mod.DirPath, "descriptor.mod");
            var pointer = Combine(game.ModDir, "ugc_" + workshopId + ".mod");
            if (!_fileSystem.FileExists(descriptor) || _fileSystem.FileExists(pointer))
            {
                continue;
            }

            repairs.Add(new ModPathRepair(
                mod.ModId,
                mod.Name,
                ModPathRepairKind.FillRegistryId,
                mod.DirPath,
                pointer,
                ModLoadRules.WarnNoRegistryId,
                string.Empty,
                "mod/ugc_" + workshopId + ".mod"));
        }

        var library = await _playSets.GetModLibraryAsync(game, cancellationToken).ConfigureAwait(false);
        if (library.Count == 0)
        {
            return repairs;
        }

        foreach (var entry in library)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var hasDir = !string.IsNullOrWhiteSpace(entry.DirPath);
            var hasArchive = !string.IsNullOrWhiteSpace(entry.ArchivePath);

            if (!hasDir && !hasArchive)
            {
                var workshopDir = FindScannedDir(scanned, entry);
                repairs.Add(new ModPathRepair(
                    entry.ModId,
                    entry.Name,
                    ModPathRepairKind.FillFromDisk,
                    null,
                    workshopDir,
                    workshopDir is null ? ModLoadRules.WarnNoPath : null));
                continue;
            }

            // 路径存在但磁盘上找不到（库搬迁 / 移动硬盘 / 换盘）：按工坊 id / 相对尾巴在新库找回。
            // 订阅与本地都处理，但 Relocate 只改库里的路径、绝不 MoveDirectory（订阅内容是 Steam 管的，#20）。
            // 只处理目录型（压缩包型的重定位在读取与保存写盘侧已完成，这里避免误清 archivePath）。
            var stalePath = entry.DirPath;
            if (hasDir && !string.IsNullOrWhiteSpace(stalePath)
                && !_fileSystem.DirectoryExists(stalePath))
            {
                var relocated = TryRelocatePath(game, stalePath!, entry.SteamId, entry.GameRegistryId);
                repairs.Add(new ModPathRepair(
                    entry.ModId,
                    entry.Name,
                    ModPathRepairKind.Relocate,
                    stalePath,
                    relocated,
                    relocated is null ? ModLoadRules.WarnMissingPath : null));
                continue;
            }

            if (!requiresAscii || entry.Origin != ModOrigin.Local || !hasDir)
            {
                continue;
            }

            var dirPath = entry.DirPath!;
            if (!ModLoadRules.ContainsNonAscii(ModLoadRules.LeafOf(dirPath)))
            {
                // 目录名本身没问题：要么完全没事，要么是上层目录（用户名）带非 ASCII，只能提示。
                if (ModLoadRules.ContainsNonAscii(ModLoadRules.ParentOf(dirPath)))
                {
                    repairs.Add(new ModPathRepair(
                        entry.ModId,
                        entry.Name,
                        ModPathRepairKind.RenameDirectory,
                        dirPath,
                        null,
                        ModLoadRules.WarnNonAsciiParent));
                }

                continue;
            }

            if (ModLoadRules.ContainsNonAscii(ModLoadRules.ParentOf(dirPath)))
            {
                // 父目录也脏：改名救不了，仍然只提示。
                repairs.Add(new ModPathRepair(
                    entry.ModId,
                    entry.Name,
                    ModPathRepairKind.RenameDirectory,
                    dirPath,
                    null,
                    ModLoadRules.WarnNonAsciiParent));
                continue;
            }

            if (!_fileSystem.DirectoryExists(dirPath))
            {
                repairs.Add(new ModPathRepair(
                    entry.ModId,
                    entry.Name,
                    ModPathRepairKind.RenameDirectory,
                    dirPath,
                    null,
                    ModLoadRules.WarnMissingPath));
                continue;
            }

            repairs.Add(new ModPathRepair(
                entry.ModId,
                entry.Name,
                ModPathRepairKind.RenameDirectory,
                dirPath,
                ChooseAsciiName(dirPath, entry.ModId),
                ModLoadRules.WarnNonAsciiPath));
        }

        return repairs;
    }

    /// <summary>
    /// 应用修复：先改名，再写库；写库失败尽力把目录移回去。
    /// </summary>
    /// <returns>实际修复的条数。</returns>
    public async Task<AppResult<int>> ApplyAsync(
        GameInstallation game,
        IReadOnlyList<ModPathRepair> repairs,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(game);
        ArgumentNullException.ThrowIfNull(repairs);

        var actionable = repairs
            .Where(static repair => repair.Kind == ModPathRepairKind.FillRegistryId
                || !string.IsNullOrWhiteSpace(repair.SuggestedPath))
            .ToList();
        if (actionable.Count == 0)
        {
            return AppResult<int>.Ok(0);
        }

        // 第一步：目录改名 / 生成注册指针。先做完磁盘动作再写库，避免库指向不存在的目标。
        var moved = new List<(string From, string To)>();
        var createdPointers = new List<string>();
        foreach (var repair in actionable)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (repair.Kind != ModPathRepairKind.RenameDirectory)
            {
                continue;
            }

            var from = repair.CurrentPath;
            var to = repair.SuggestedPath!;
            if (string.IsNullOrWhiteSpace(from) || string.Equals(from, to, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!_fileSystem.DirectoryExists(from))
            {
                continue;
            }

            try
            {
                _fileSystem.MoveDirectory(from, to);
                moved.Add((from, to));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                await RollbackAsync(game, [], moved, []).ConfigureAwait(false);
                return AppResult<int>.Fail(ErrorKind.Io, "rename:" + from + " -> " + to + ":" + ex.Message);
            }
        }

        foreach (var repair in actionable.Where(static repair => repair.Kind == ModPathRepairKind.FillRegistryId))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var pointer = repair.SuggestedPath!;
            var descriptor = Combine(repair.CurrentPath ?? string.Empty, "descriptor.mod");
            if (_fileSystem.FileExists(pointer) || !_fileSystem.FileExists(descriptor))
            {
                continue;
            }

            var text = BuildRegistryPointer(repair, descriptor);
            try
            {
                _fileSystem.WriteAllTextAtomic(pointer, text);
                createdPointers.Add(pointer);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                await RollbackAsync(game, createdPointers, moved, []).ConfigureAwait(false);
                return AppResult<int>.Fail(ErrorKind.Io, "pointer:" + pointer + ":" + ex.Message);
            }
        }

        // 第二步：把新路径 / 注册 ID 写进库（官方库在就写官方库，不在就写自有库，由仓储路由器决定）。
        var registryUpdates = new List<ModPathRepair>();
        var fixedCount = 0;
        foreach (var repair in actionable)
        {
            cancellationToken.ThrowIfCancellationRequested();
            AppResult<bool> result;
            if (repair.Kind == ModPathRepairKind.FillRegistryId)
            {
                result = await _playSets
                    .UpdateModRegistryIdAsync(game, repair.ModId, repair.SuggestedRegistryId, cancellationToken)
                    .ConfigureAwait(false);
                if (result.IsSuccess)
                {
                    registryUpdates.Add(repair);
                }
            }
            else
            {
                result = await _playSets
                    .UpdateModPathsAsync(game, repair.ModId, repair.SuggestedPath, null, cancellationToken)
                    .ConfigureAwait(false);
            }

            if (!result.IsSuccess)
            {
                await RollbackAsync(game, createdPointers, moved, registryUpdates).ConfigureAwait(false);
                _logger.Error("修复 mod 失败（modId=" + repair.ModId.ToString("N") + "）：" + result.ErrorMessage);
                return AppResult<int>.Fail(result.Kind, "update:" + repair.ModId.ToString("N") + ":" + result.ErrorMessage);
            }

            fixedCount++;
        }

        // 第三步（仅 V0）：库里的路径与磁盘 <c>ugc_*.mod</c> 指针里的 path= 是两份数据，
        // 只改库不改指针，游戏仍然读旧盘路径。把指向已失效旧路径的指针一并改写成新路径。
        if (game.Format == LoadFileFormat.DlcLoadV0)
        {
            foreach (var repair in actionable)
            {
                if (repair.Kind == ModPathRepairKind.Relocate
                    && !string.IsNullOrWhiteSpace(repair.SuggestedPath))
                {
                    RewritePointerPaths(game, repair.CurrentPath, repair.SuggestedPath!);
                }
            }
        }

        if (_catalog is IScanCacheInvalidator invalidator)
        {
            // 目录改名后扫描缓存里的路径全过期了，不清掉会在页面上看到旧路径。
            invalidator.InvalidateCache(game);
        }

        _logger.Info("修复 " + fixedCount + " 个 mod（gameId=" + game.GameId + "）");
        return AppResult<int>.Ok(fixedCount);
    }

    private async Task RollbackAsync(
        GameInstallation game,
        IReadOnlyList<string> createdPointers,
        IReadOnlyList<(string From, string To)> moved,
        IReadOnlyList<ModPathRepair> registryUpdates)
    {
        for (var i = createdPointers.Count - 1; i >= 0; i--)
        {
            var pointer = createdPointers[i];
            try
            {
                if (_fileSystem.FileExists(pointer))
                {
                    _fileSystem.Delete(pointer);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.Error("回滚注册指针失败：" + pointer, ex);
            }
        }

        foreach (var repair in registryUpdates)
        {
            var rollback = await _playSets
                .UpdateModRegistryIdAsync(game, repair.ModId, repair.CurrentRegistryId ?? string.Empty, CancellationToken.None)
                .ConfigureAwait(false);
            if (!rollback.IsSuccess)
            {
                _logger.Error("回滚 mod 注册 ID 失败（modId=" + repair.ModId.ToString("N") + "）：" + rollback.ErrorMessage);
            }
        }

        for (var i = moved.Count - 1; i >= 0; i--)
        {
            var (from, to) = moved[i];
            try
            {
                if (_fileSystem.DirectoryExists(to) && !_fileSystem.DirectoryExists(from))
                {
                    _fileSystem.MoveDirectory(to, from);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 回滚失败只能记下来人工处理：库没写成，目录却停在新名字上。
                _logger.Error("回滚 mod 目录改名失败：" + to + " -> " + from, ex);
            }
        }
    }

    /// <summary>把失效的旧目录路径按工坊 id / 相对尾巴重定位到新库；找到返回新路径，找不到返回 null。</summary>
    private string? TryRelocatePath(GameInstallation game, string stalePath, string? steamId, string? registryId)
    {
        var roots = new RelocationRoots(Array.Empty<string>(), game.InstallRoot, game.GameDataDir, game.ModDir);
        var workshopId = SteamWorkshop.GetWorkshopId(steamId, registryId);
        var result = _pathRelocator.TryRelocate(stalePath, roots, game.SteamAppId, workshopId, ModContentKind.Directory);
        return result.IsValid ? result.Path : null;
    }

    /// <summary>
    /// 把 gameDataDir\mod 下 path= 指向 <paramref name="stalePath"/> 的指针文件改写成 <paramref name="newPath"/>。
    /// 只动 path= 一行，保留其它键；写失败只记 Warn（库已经更新，游戏下次扫描也能靠库里的新路径）。
    /// </summary>
    private void RewritePointerPaths(GameInstallation game, string? stalePath, string newPath)
    {
        if (string.IsNullOrWhiteSpace(stalePath) || string.IsNullOrWhiteSpace(game.ModDir))
        {
            return;
        }

        var modDir = game.ModDir;
        if (!_fileSystem.DirectoryExists(modDir))
        {
            return;
        }

        IEnumerable<string> pointers;
        try
        {
            pointers = _fileSystem.EnumerateFiles(modDir, "*.mod", recursive: false).ToArray();
        }
        catch (IOException)
        {
            return;
        }
        catch (UnauthorizedAccessException)
        {
            return;
        }

        var normalizedStale = stalePath.Replace('/', '\\').TrimEnd('\\');
        foreach (var pointer in pointers)
        {
            try
            {
                var text = _fileSystem.ReadAllText(pointer);
                var replaced = ReplacePointerPath(text, normalizedStale, newPath);
                if (replaced is not null)
                {
                    _fileSystem.WriteAllTextAtomic(pointer, replaced);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.Warn("改写 .mod 指针 path= 失败：" + pointer + "：" + ex.Message);
            }
        }
    }

    private static string? ReplacePointerPath(string text, string normalizedStale, string newPath)
    {
        var changed = false;
        var lines = text.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            var trimmed = line.TrimStart();
            if (!trimmed.StartsWith("path=", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var value = trimmed["path=".Length..].Trim().Trim('"').Replace('/', '\\').TrimEnd('\\');
            if (!string.Equals(value, normalizedStale, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var prefix = line[..(line.Length - line.TrimStart().Length)];
            lines[i] = prefix + "path=\"" + newPath.Replace('\\', '/') + "\"";
            changed = true;
        }

        return changed ? string.Join('\n', lines) : null;
    }

    private string? FindScannedDir(IReadOnlyList<PlaySetMod> scanned, ModLibraryEntry entry)
    {
        var workshopId = SteamWorkshop.GetWorkshopId(entry.SteamId, entry.GameRegistryId);
        if (!string.IsNullOrWhiteSpace(workshopId))
        {
            foreach (var candidate in scanned)
            {
                if (candidate.DirPath is null)
                {
                    continue;
                }

                var candidateId = SteamWorkshop.GetWorkshopId(candidate.SteamId, candidate.GameRegistryId);
                if (string.Equals(candidateId, workshopId, StringComparison.Ordinal))
                {
                    return _fileSystem.DirectoryExists(candidate.DirPath) ? candidate.DirPath : null;
                }
            }
        }

        // 没有工坊 id（或扫描里没对上）：退回按名字找本地目录。
        foreach (var candidate in scanned)
        {
            if (candidate.DirPath is null)
            {
                continue;
            }

            if (string.Equals(candidate.Name, entry.Name, StringComparison.OrdinalIgnoreCase)
                && _fileSystem.DirectoryExists(candidate.DirPath))
            {
                return candidate.DirPath;
            }
        }

        return null;
    }

    /// <summary>在同一个父目录下挑一个不撞名的 ASCII 目录名。</summary>
    private string ChooseAsciiName(string dirPath, Guid modId)
    {
        var parent = ModLoadRules.ParentOf(dirPath);
        var baseName = "mod_" + modId.ToString("N")[..ShortIdLength];
        var candidate = Combine(parent, baseName);
        if (!_fileSystem.DirectoryExists(candidate))
        {
            return candidate;
        }

        for (var i = 2; i <= MaxRenameAttempts; i++)
        {
            candidate = Combine(parent, baseName + "_" + i);
            if (!_fileSystem.DirectoryExists(candidate))
            {
                return candidate;
            }
        }

        // 极端情况：同名目录太多，退回带完整 id 的名字（几乎不可能撞）。
        return Combine(parent, "mod_" + modId.ToString("N"));
    }

    private string Combine(string parent, string name) =>
        string.IsNullOrEmpty(parent) ? name : _fileSystem.Combine(parent, name);

    /// <summary>
    /// 用原描述符的非空键生成规范指针；丢弃旧的 path / remote_file_id，避免两处路径打架。
    /// </summary>
    private string BuildRegistryPointer(ModPathRepair repair, string descriptorPath)
    {
        var kept = new List<string>();
        foreach (var line in _fileSystem.ReadAllText(descriptorPath).Split('\n'))
        {
            var text = line.Trim('\r');
            var trimmed = text.TrimStart();
            if (trimmed.StartsWith("path=", StringComparison.OrdinalIgnoreCase)
                || trimmed.StartsWith("remote_file_id=", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            kept.Add(text);
        }

        var workshopId = SteamWorkshop.GetWorkshopId(null, repair.SuggestedRegistryId);
        // FillRegistryId 的 CurrentPath 是 mod 目录，SuggestedPath 是「要生成的指针文件路径」，
        // 所以指针里的 path= 必须指向 CurrentPath（目录），不能指向 SuggestedPath（否则指到 .mod 文件本身）。
        // Relocate 场景改写「已存在」指针的 path= 由 RewritePointerPaths 负责。
        var path = (repair.CurrentPath ?? string.Empty).Replace('\\', '/');
        kept.Add("path=\"" + path + "\"");
        if (!string.IsNullOrWhiteSpace(workshopId))
        {
            kept.Add("remote_file_id=\"" + workshopId + "\"");
        }

        return string.Join("\n", kept) + "\n";
    }
}
