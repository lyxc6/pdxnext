namespace PdxLauncher.App.Services;

using PdxLauncher.Core.Abstractions;

/// <summary>
/// 工坊封面/截图目录的磁盘配额：总量超过 200 MB 时，从最久没写过的孤儿文件开始删，删到 180 MB 为止。
/// <para>
/// 原先 100/90 MB 会在真机上反复触发「已清理 99–125 个文件、释放 29–38 MB」——刚补齐的封面
/// 被删掉、DB 记账随之清空，下次进页面又要重下，后台补齐等于白做。上限提到 200 MB，
/// 并引入「仍被记账引用」的保护集：引用中的封面一律不删，只清理孤儿文件。
/// </para>
/// <para>
/// 刚下载完的文件（10 分钟内写过）不删：它们可能正被当前页面引用，删掉会变成「图刚出来又没了」。
/// 删除失败只记日志，不阻断别的文件。
/// </para>
/// </summary>
public sealed class CoverDiskQuota
{
    /// <summary>超过这个总量就开始清理。</summary>
    public const long MaxBytes = 200L * 1024 * 1024;

    /// <summary>清理的目标总量（留一点余量，避免每次下载都触发一轮）。</summary>
    public const long TargetBytes = 180L * 1024 * 1024;

    /// <summary>最近写过的文件不参与清理。</summary>
    public static readonly TimeSpan MinAge = TimeSpan.FromMinutes(10);

    /// <summary>连续下载时把清理合并成一轮（下载完成后 60 秒再扫）。</summary>
    private static readonly TimeSpan SweepDelay = TimeSpan.FromSeconds(60);

    private readonly IFileSystem _files;
    private readonly IAppLogger _logger;
    private readonly IClock _clock;
    private readonly string _root;
    private readonly long _maxBytes;
    private readonly long _targetBytes;
    private readonly Action<string>? _onFileDeleted;

    /// <summary>仍被记账引用的封面相对文件名提供者；null 表示不做引用保护（自检用的纯配额模式）。</summary>
    private readonly Func<IReadOnlyCollection<string>>? _protectedFiles;

    private readonly object _sync = new();

    private Timer? _timer;
    private bool _sweeping;

    /// <summary>绑定封面根目录（<see cref="WorkshopInfoCache.CoverRoot"/> 那一层）。</summary>
    /// <param name="maxBytes">超过这个总量开始清理；默认 <see cref="MaxBytes"/>。</param>
    /// <param name="targetBytes">清理到不超过这个总量；默认 <see cref="TargetBytes"/>。</param>
    /// <param name="onFileDeleted">文件确实删除后的回调；参数为绝对路径。</param>
    /// <param name="protectedFiles">
    /// 仍被记账引用的封面相对文件名（每次清理时重新取，随入库变化）；
    /// null 表示所有文件都可清理。
    /// </param>
    public CoverDiskQuota(
        IFileSystem files,
        IAppLogger logger,
        IClock clock,
        string root,
        long maxBytes = MaxBytes,
        long targetBytes = TargetBytes,
        Action<string>? onFileDeleted = null,
        Func<IReadOnlyCollection<string>>? protectedFiles = null)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentException.ThrowIfNullOrWhiteSpace(root);

        if (targetBytes < 0 || maxBytes < targetBytes)
        {
            throw new ArgumentOutOfRangeException(nameof(targetBytes), "目标总量不能为负，也不能大于上限。");
        }

        _files = files;
        _logger = logger;
        _clock = clock;
        _root = root;
        _maxBytes = maxBytes;
        _targetBytes = targetBytes;
        _onFileDeleted = onFileDeleted;
        _protectedFiles = protectedFiles;
    }

    /// <summary>目录当前占用的字节数（不存在按 0）。</summary>
    public long Measure()
    {
        long total = 0;
        foreach (var path in EnumerateFiles())
        {
            total += _files.GetFileSize(path);
        }

        return total;
    }

    /// <summary>按配额扫一轮；返回删了多少、剩下多少。失败只记日志。</summary>
    public CoverQuotaResult Enforce()
    {
        lock (_sync)
        {
            if (_sweeping)
            {
                return new CoverQuotaResult(0, 0, Measure());
            }

            _sweeping = true;
        }

        try
        {
            var now = _clock.UtcNow;
            var files = new List<CoverFile>();
            long total = 0;

            foreach (var path in EnumerateFiles())
            {
                var bytes = _files.GetFileSize(path);
                if (bytes <= 0)
                {
                    continue;
                }

                files.Add(new CoverFile(path, bytes, LastWriteUtc(path)));
                total += bytes;
            }

            if (total <= _maxBytes)
            {
                return new CoverQuotaResult(0, 0, total);
            }

            // 引用集每轮重新取：入库/清缓存都要立刻反映到这一轮的判定。
            var protectedFiles = ReadProtectedFiles();
            var victims = SelectVictims(files, total, _targetBytes, now, MinAge, protectedFiles, _root);
            var deleted = 0;
            long freed = 0;

            foreach (var victim in victims)
            {
                try
                {
                    _files.Delete(victim.Path);
                    deleted++;
                    freed += victim.Bytes;
                    _onFileDeleted?.Invoke(victim.Path);
                }
                catch (Exception ex)
                {
                    _logger.Warn("清理工坊封面失败（" + victim.Path + "）：" + ex.Message);
                }
            }

            if (deleted > 0)
            {
                _logger.Info("工坊封面目录超配额，已清理 " + deleted + " 个文件、释放 " + (freed / 1024) + " KB");
            }

            return new CoverQuotaResult(deleted, freed, total - freed);
        }
        catch (Exception ex)
        {
            _logger.Warn("扫描工坊封面目录失败：" + ex.Message);
            return new CoverQuotaResult(0, 0, 0);
        }
        finally
        {
            lock (_sync)
            {
                _sweeping = false;
            }
        }
    }

    /// <summary>启动时在后台扫一次，不阻塞首屏。</summary>
    public void SweepInBackground()
    {
        _ = Task.Run(() =>
        {
            try
            {
                Enforce();
            }
            catch (Exception ex)
            {
                _logger.Warn("启动清理工坊封面失败：" + ex.Message);
            }
        });
    }

    /// <summary>下载完一张图后调用：60 秒内只安排一轮清理。</summary>
    public void RequestSweep()
    {
        lock (_sync)
        {
            _timer ??= new Timer(OnTimer, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            _timer.Change(SweepDelay, Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>
    /// 选出要删的文件：最久没写过的孤儿文件优先，最近 10 分钟写过的一律跳过；
    /// 仍被记账引用的封面不参与；删到剩余量不超过 <paramref name="targetBytes"/> 就停。
    /// </summary>
    /// <param name="files">目录里所有文件。</param>
    /// <param name="totalBytes">当前总量。</param>
    /// <param name="targetBytes">清理目标。</param>
    /// <param name="now">当前时刻。</param>
    /// <param name="minAge">刚写过多久之内的文件不删。</param>
    /// <param name="protectedFiles">仍被引用���封面相对文件名（<c>steam/&lt;id&gt;.png</c> 这种）；null 表示不保护。</param>
    /// <param name="root">封面根目录；null 表示 <paramref name="protectedFiles"/> 里直接给绝对路径做精确比对。</param>
    public static IReadOnlyList<CoverFile> SelectVictims(
        IEnumerable<CoverFile> files,
        long totalBytes,
        long targetBytes,
        DateTimeOffset now,
        TimeSpan minAge,
        IReadOnlyCollection<string>? protectedFiles = null,
        string? root = null)
    {
        ArgumentNullException.ThrowIfNull(files);

        if (totalBytes <= targetBytes)
        {
            return Array.Empty<CoverFile>();
        }

        var candidates = files
            .Where(file => file.Bytes > 0)
            .Where(file => now - file.LastWriteUtc >= minAge)
            .Where(file => !IsProtected(file.Path, root, protectedFiles))
            .OrderBy(file => file.LastWriteUtc)
            .ToList();
        var victims = new List<CoverFile>();
        long remaining = totalBytes;

        foreach (var file in candidates)
        {
            if (remaining <= targetBytes)
            {
                break;
            }

            victims.Add(file);
            remaining -= file.Bytes;
        }

        return victims;
    }

    private IEnumerable<string> EnumerateFiles()
    {
        if (!_files.DirectoryExists(_root))
        {
            return Array.Empty<string>();
        }

        return _files.EnumerateFiles(_root, "*", recursive: true);
    }

    /// <summary>取本轮的引用保护集；取失败按「没有保护」处理并记 Warn，绝不能挡住清理本身。</summary>
    private IReadOnlyCollection<string>? ReadProtectedFiles()
    {
        if (_protectedFiles is null)
        {
            return null;
        }

        try
        {
            return _protectedFiles();
        }
        catch (Exception ex)
        {
            _logger.Warn("读取工坊封面引用集失败，本轮不做引用保护：" + ex.Message);
            return null;
        }
    }

    /// <summary>
    /// 绝对路径是否落在保护集里（按根目录换算成相对名再比较，大小写不敏感）。
    /// <para>
    /// 除原图本身外，它的 96/256 变体（<c>steam/123.jpg</c> → <c>steam/123.96.png</c>）
    /// 也一并保护：变体删了不影响原图，但会让列表每次重新缩一遍，等于把「补齐」白做一半。
    /// </para>
    /// <para>
    /// 静态是为了让 <see cref="SelectVictims"/> 能单独自检；<paramref name="root"/> 为 null 时
    /// 保护集里的条目按绝对路径精确比对。
    /// </para>
    /// </summary>
    private static bool IsProtected(string fullPath, string? root, IReadOnlyCollection<string>? protectedFiles)
    {
        if (protectedFiles is null || protectedFiles.Count == 0)
        {
            return false;
        }

        var relative = root is null
            ? fullPath
            : Path.GetRelativePath(root, fullPath);
        relative = relative.Replace(Path.DirectorySeparatorChar, '/').Replace(Path.AltDirectorySeparatorChar, '/');

        // 变体文件名是「原文件名去掉扩展名 + .96.png / .256.png」，先还原成原图的无扩展名主干。
        var stem = relative;
        foreach (var variant in new[] { ".96.png", ".256.png" })
        {
            if (stem.EndsWith(variant, StringComparison.OrdinalIgnoreCase))
            {
                stem = stem[..^variant.Length];
                break;
            }
        }

        var stemWithoutExtension = stem;
        var dot = stemWithoutExtension.LastIndexOf('.');
        var slash = stemWithoutExtension.LastIndexOf('/');
        if (dot > slash)
        {
            stemWithoutExtension = stemWithoutExtension[..dot];
        }

        foreach (var candidate in protectedFiles)
        {
            var normalized = candidate.Replace('\\', '/');
            if (string.Equals(normalized, relative, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            var candidateDot = normalized.LastIndexOf('.');
            var candidateSlash = normalized.LastIndexOf('/');
            var candidateStem = candidateDot > candidateSlash ? normalized[..candidateDot] : normalized;
            if (string.Equals(candidateStem, stemWithoutExtension, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private DateTimeOffset LastWriteUtc(string path)
    {
        try
        {
            return new DateTimeOffset(File.GetLastWriteTimeUtc(path), TimeSpan.Zero);
        }
        catch (Exception)
        {
            // 读不到时间就当「很旧」，让配额能删掉它；真删不掉会在 Delete 那一步记日志。
            return DateTimeOffset.UnixEpoch;
        }
    }

    private void OnTimer(object? state)
    {
        _ = Task.Run(() =>
        {
            try
            {
                Enforce();
            }
            catch (Exception ex)
            {
                _logger.Warn("后台清理工坊封面失败：" + ex.Message);
            }
        });
    }
}

/// <summary>一个待清理的封面/截图文件。</summary>
/// <param name="Path">绝对路径。</param>
/// <param name="Bytes">文件字节数。</param>
/// <param name="LastWriteUtc">最后写入时间（UTC）。</param>
public sealed record CoverFile(string Path, long Bytes, DateTimeOffset LastWriteUtc);

/// <summary>一轮清理的结果。</summary>
/// <param name="DeletedFiles">删掉的文件数。</param>
/// <param name="DeletedBytes">释放的字节数。</param>
/// <param name="TotalBytes">清理后的目录总量。</param>
public sealed record CoverQuotaResult(int DeletedFiles, long DeletedBytes, long TotalBytes);
