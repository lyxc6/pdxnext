namespace PdxLauncher.Core.Playsets;

using PdxLauncher.Core.Abstractions;
using PdxLauncher.Core.Contracts;
using PdxLauncher.Core.Steam;

/// <summary>一次路径对账覆盖的范围。</summary>
public enum PathReconcileScope
{
    /// <summary>只处理当前激活播放集（启动前快路径）。</summary>
    ActivePlaySet,

    /// <summary>处理整个 Mod 库（启动后台 / 手动刷新）。</summary>
    AllLibrary,
}

/// <summary>对账结果：只列出真正需要写回的路径变化与无法找回的路径。</summary>
/// <param name="Examined">检查过的 mod 行数。</param>
/// <param name="Changes">磁盘上找到了有效新路径、且与原值不同的行。</param>
/// <param name="Unresolved">路径失效且磁盘上找不到有效内容的 mod 名字。</param>
public sealed record PathReconcileReport(
    int Examined,
    IReadOnlyList<ModPathUpdate> Changes,
    IReadOnlyList<string> Unresolved)
{
    /// <summary>没有需要写回的变化。</summary>
    public bool IsEmpty => Changes.Count == 0;
}

/// <summary>
/// 把 <see cref="ModPathRelocator"/> 「读时换算」的结果落成库里的真路径。
/// <para>
/// 1.4.8 之后重定位只在读边界与写加载文件时生效，库里的绝对路径仍旧是搬迁前的旧盘；
/// 官方启动器下次据此重写 content_load.json，游戏又只挂到空目录里的少数 mod。
/// 本类把「能找回的新路径」一次性批量写回官方 / 自有库；找不到内容的只报告、绝不猜路径、
/// 绝不删行、绝不 MoveDirectory。
/// </para>
/// </summary>
public sealed class ModPathReconciler
{
    private readonly IFileSystem _fileSystem;
    private readonly IAppLogger _logger;
    private readonly IPlaySetRepository _playSets;
    private readonly Func<GameInstallation, IPlaySetRepository> _rawRead;
    private readonly ModPathRelocator _relocator;

    /// <param name="playSets">写回用的仓储（通常是带投影的路由）。</param>
    /// <param name="rawRead">
    /// 规划用的<b>未重定位</b>仓储。必须是原始 sqlite 实现，不能传 Router：
    /// Router 的读边界会把旧盘路径直接换成新路径，对账器就看不到需要写回的变化。
    /// null 时退化为 <paramref name="playSets"/>（自检里的简单假仓储）。
    /// </param>
    public ModPathReconciler(
        IFileSystem fileSystem,
        IAppLogger logger,
        IPlaySetRepository playSets,
        ModPathRelocator relocator,
        Func<GameInstallation, IPlaySetRepository>? rawRead = null)
    {
        _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _playSets = playSets ?? throw new ArgumentNullException(nameof(playSets));
        _relocator = relocator ?? throw new ArgumentNullException(nameof(relocator));
        _rawRead = rawRead ?? (_ => playSets);
    }

    /// <summary>扫出要写回的路径变化；不写盘。</summary>
    public async Task<PathReconcileReport> PlanAsync(
        GameInstallation game,
        PathReconcileScope scope,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(game);

        // EU5 playsets.json / CS2 playset_config.json 的路径由文档自身表达（读边界已解析），
        // 它们没有可单独修的 mods.dirPath 列，别浪费一次全库扫描。
        if (game.Format is LoadFileFormat.PlaysetsJsonV1 or LoadFileFormat.PlaysetConfigV1)
        {
            return new PathReconcileReport(0, Array.Empty<ModPathUpdate>(), Array.Empty<string>());
        }

        IReadOnlyList<PlaySetMod> mods;
        if (scope == PathReconcileScope.ActivePlaySet)
        {
            var raw = _rawRead(game);
            var active = await raw.GetActivePlaySetAsync(game, cancellationToken).ConfigureAwait(false);
            mods = active is null
                ? Array.Empty<PlaySetMod>()
                : await raw.GetPlaySetModsAsync(game, active.Id, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            var library = await _rawRead(game).GetModLibraryAsync(game, cancellationToken).ConfigureAwait(false);
            mods = library.Select(entry => new PlaySetMod(
                entry.ModId,
                entry.Name,
                entry.DirPath ?? string.Empty,
                entry.ArchivePath,
                entry.GameRegistryId,
                entry.ThumbnailPath,
                entry.RequiredVersion,
                entry.Status,
                Enabled: false,
                Position: 0,
                entry.SteamId,
                entry.Source)).ToList();
        }

        var roots = new RelocationRoots(Array.Empty<string>(), game.InstallRoot, game.GameDataDir, game.ModDir);
        var changes = new List<ModPathUpdate>();
        var unresolved = new List<string>();

        foreach (var mod in mods)
        {
            cancellationToken.ThrowIfCancellationRequested();

            string? newDir = null;
            string? newArchive = null;
            var missingDir = false;
            var missingArchive = false;

            if (!string.IsNullOrWhiteSpace(mod.DirPath))
            {
                var result = Relocate(game, roots, mod, mod.DirPath, ModContentKind.Directory);
                if (result.Path is not null)
                {
                    newDir = result.Path;
                }
                else
                {
                    missingDir = true;
                }
            }

            if (!string.IsNullOrWhiteSpace(mod.ArchivePath))
            {
                var result = Relocate(game, roots, mod, mod.ArchivePath, ModContentKind.Archive);
                if (result.Path is not null)
                {
                    newArchive = result.Path;
                }
                else
                {
                    missingArchive = true;
                }
            }

            if (newDir is not null || newArchive is not null)
            {
                changes.Add(new ModPathUpdate(mod.ModId, newDir, newArchive));
            }
            else if (missingDir || missingArchive)
            {
                unresolved.Add(mod.Name);
            }
        }

        return new PathReconcileReport(mods.Count, changes, unresolved);
    }

    /// <summary>把对账计划写回库；只有真正有变化时才会碰库（也不产生备份）。</summary>
    public async Task<AppResult<int>> ApplyAsync(
        GameInstallation game,
        PathReconcileReport report,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(game);
        ArgumentNullException.ThrowIfNull(report);

        if (report.IsEmpty)
        {
            return AppResult<int>.Ok(0);
        }

        var result = await _playSets
            .UpdateModPathsBatchAsync(game, report.Changes, cancellationToken)
            .ConfigureAwait(false);
        if (result.IsSuccess)
        {
            _logger.Info("路径对账写回 " + result.Value + " 行（gameId=" + game.GameId + "）");
        }

        return result;
    }

    /// <summary>一次对账并写回；返回写回行数（失败时返回 0，失败原因已在日志里）。</summary>
    public async Task<int> RunAsync(
        GameInstallation game,
        PathReconcileScope scope,
        CancellationToken cancellationToken)
    {
        try
        {
            var report = await PlanAsync(game, scope, cancellationToken).ConfigureAwait(false);
            if (report.Unresolved.Count > 0)
            {
                _logger.Warn("路径对账有 " + report.Unresolved.Count + " 个 mod 找不到有效内容："
                    + string.Join(", ", report.Unresolved));
            }

            var applied = await ApplyAsync(game, report, cancellationToken).ConfigureAwait(false);
            return applied.IsSuccess ? applied.Value : 0;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.Warn("路径对账失败（gameId=" + game.GameId + "）：" + ex.Message);
            return 0;
        }
    }

    private (string? Path, bool WasMissing) Relocate(
        GameInstallation game,
        RelocationRoots roots,
        PlaySetMod mod,
        string path,
        ModContentKind kind)
    {
        var exists = kind == ModContentKind.Archive
            ? _fileSystem.FileExists(path)
            : _fileSystem.DirectoryExists(path);
        var workshopId = SteamWorkshop.GetWorkshopId(mod.SteamId, mod.GameRegistryId);
        var result = _relocator.TryRelocate(path, roots, game.SteamAppId, workshopId, kind);
        if (result.IsValid && !string.IsNullOrWhiteSpace(result.Path)
            && !string.Equals(result.Path, path, StringComparison.OrdinalIgnoreCase))
        {
            return (result.Path, false);
        }

        return (null, !exists);
    }

    /// <summary>
    /// 修正一条设置里的「其它可执行文件」绝对路径：游戏搬盘后旧路径失效，
    /// 先在标准 exe 与 alternatives 里按文件名找替代，命中就改写，否则移除键回落标准 exe。
    /// <para>返回是否改了字典；调用方负责保存与记日志。</para>
    /// </summary>
    public static bool ReconcilePreferredExe(
        GameInstallation game,
        IDictionary<string, string> preferredPaths,
        Func<string, bool> fileExists)
    {
        ArgumentNullException.ThrowIfNull(game);
        ArgumentNullException.ThrowIfNull(preferredPaths);
        ArgumentNullException.ThrowIfNull(fileExists);

        if (!preferredPaths.TryGetValue(game.GameId, out var preferred)
            || string.IsNullOrWhiteSpace(preferred)
            || fileExists(preferred))
        {
            return false;
        }

        var leaf = Path.GetFileName(preferred);
        if (!string.IsNullOrWhiteSpace(leaf))
        {
            var candidates = new List<string>();
            if (!string.IsNullOrWhiteSpace(game.ExePath))
            {
                candidates.Add(game.ExePath);
            }
            candidates.AddRange(game.Alternatives.Select(static item => item.ExePath));

            foreach (var candidate in candidates)
            {
                if (string.Equals(Path.GetFileName(candidate), leaf, StringComparison.OrdinalIgnoreCase)
                    && fileExists(candidate))
                {
                    preferredPaths[game.GameId] = candidate;
                    return true;
                }
            }
        }

        preferredPaths.Remove(game.GameId);
        return true;
    }
}
