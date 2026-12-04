namespace PdxLauncher.App.Services;

using PdxLauncher.Core.Abstractions;
using PdxLauncher.Core.Contracts;
using PdxLauncher.Core.Online;

/// <summary>
/// 创意工坊封面的后台补齐队列。
/// <para>
/// 列表页只补「当前这一页」的封面：<c>WorkshopViewModel.FillCoversAsync</c> 在翻页时整体取消，
/// 被取消的下载不会续传，所以翻过的页里没下完的封面会长期空着 —— 真机上自有库 762 条工坊条目、
/// 磁盘只有 185 张封面。本服务接管这部分：按「当前游戏 → 最近看过的 → 历史条目」的优先级，
/// 用低速率把缺失封面一张张补齐，落盘后与列表页共用同一份 <see cref="WorkshopInfoCache"/> 记账。
/// </para>
/// <para>
/// 设计约束：
/// <list type="bullet">
/// <item>只处理当前游戏的条目（换游戏即取消并重建队列），不扫其它游戏；</item>
/// <item>并发不在这里叠加 —— 走 <see cref="WorkshopImageCache.EnsureCoverAsync"/>，
/// 它自带单飞合并，<c>AssetDownloader</c> 内部 2 并发，host 闸门另有 4 并发/100ms；</item>
/// <item>速率靠「每张之间的 <see cref="BackfillInterval"/>」控制，不用高并发抢占用户正在看的页；</item>
/// <item>单条失败进内存退避，连续失败到阈值时整轮暂停，避免断网时空转；</item>
/// <item>纯增强：任何异常都只记日志，绝不影响页面本身。</item>
/// </list>
/// </para>
/// </summary>
public sealed class WorkshopCoverBackfillService : IDisposable
{
    /// <summary>每张封面之间的最小间隔：列表页一次要 6 并发，后台只当「涓流」，不能抢带宽。</summary>
    public static readonly TimeSpan DefaultInterval = TimeSpan.FromMilliseconds(150);

    /// <summary>单轮最多补多少张；跑完再从库里重新取一批，不会一次性把上千条全塞进队列。</summary>
    public const int MaxPerRound = 40;

    /// <summary>同一张封面失败后的退避时长（内存态，进程重启即清空）。</summary>
    public static readonly TimeSpan FailureBackoff = TimeSpan.FromHours(6);

    /// <summary>连续失败到多少张时暂停整轮（断网 / 被墙时不要空转上千次）。</summary>
    public const int MaxConsecutiveFailures = 3;

    /// <summary>暂停时长。</summary>
    public static readonly TimeSpan PauseAfterFailures = TimeSpan.FromMinutes(10);

    private readonly WorkshopInfoCache _info;
    private readonly WorkshopImageCache _images;
    private readonly IAppLogger _logger;
    private readonly IClock _clock;
    private readonly TimeSpan _interval;

    /// <summary>失败退避表：缓存键 → 退避到什么时候。</summary>
    private readonly Dictionary<string, DateTimeOffset> _backoff = new(StringComparer.Ordinal);

    /// <summary>最近一次「页面优先」的条目 id（按来源 + id），先于历史条目补。</summary>
    private readonly HashSet<string> _priority = new(StringComparer.Ordinal);

    private readonly object _gate = new();

    /// <summary>当前一轮的执行令牌；<see cref="Start"/> / <see cref="Clear"/> 会取消它。</summary>
    private CancellationTokenSource? _lifetime;

    /// <summary>当前补齐的目标游戏；null 表示没有在跑。</summary>
    private string? _gameId;

    /// <summary>本轮内是否已在跑（单飞，避免每次翻页都起一条新循环）。</summary>
    private bool _running;

    /// <summary>暂停到什么时候（连续失败触发）。</summary>
    private DateTimeOffset _pausedUntilUtc = DateTimeOffset.MinValue;

    /// <summary>构造。</summary>
    /// <param name="info">工坊信息缓存（取条目快照与封面根）。</param>
    /// <param name="images">封面落地（与详情页共用同一套单飞与记账）。</param>
    /// <param name="logger">日志。</param>
    /// <param name="clock">时钟（退避判定用；自检注入 FixedClock）。</param>
    /// <param name="interval">每张封面之间的间隔；null 用 <see cref="DefaultInterval"/>（自检注入零延迟）。</param>
    public WorkshopCoverBackfillService(
        WorkshopInfoCache info,
        WorkshopImageCache images,
        IAppLogger logger,
        IClock clock,
        TimeSpan? interval = null)
    {
        ArgumentNullException.ThrowIfNull(info);
        ArgumentNullException.ThrowIfNull(images);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(clock);

        _info = info;
        _images = images;
        _logger = logger;
        _clock = clock;
        _interval = interval ?? DefaultInterval;
    }

    /// <summary>本轮是否正在补齐（状态栏「正在后台补封面」用）。</summary>
    public bool IsRunning
    {
        get
        {
            lock (_gate)
            {
                return _running;
            }
        }
    }

    /// <summary>
    /// 页面铺完一页后调用：把这一页还没封面的条目提到队首，保证用户正在看的图先出来。
    /// <para>只重排队列，不新起并发；页面令牌被取消也不会中断后台补齐。</para>
    /// </summary>
    /// <param name="source">来源。</param>
    /// <param name="ids">该页条目 id（Steam 的 publishedfileid / PDX 的 modId）。</param>
    public void RequestPriority(WorkshopSource source, IEnumerable<string>? ids)
    {
        if (ids is null)
        {
            return;
        }

        var tag = WorkshopInfoCache.SourceTag(source);
        lock (_gate)
        {
            foreach (var id in ids)
            {
                if (!string.IsNullOrWhiteSpace(id))
                {
                    _priority.Add(tag + ":" + id.Trim());
                }
            }
        }
    }

    /// <summary>
    /// 启动补齐：目标游戏变了或没有在跑时才起一轮；同一游戏重复调用是无操作。
    /// </summary>
    /// <param name="game">当前游戏；null 表示没有选中游戏。</param>
    /// <param name="cancellationToken">页面生命周期令牌（连同内部令牌一起取消即可，不强制）。</param>
    public void Start(GameInstallation? game, CancellationToken cancellationToken = default)
    {
        var gameId = game?.GameId;
        if (string.IsNullOrWhiteSpace(gameId) || game?.SupportsContentManagement != true)
        {
            Clear();
            return;
        }

        lock (_gate)
        {
            if (_running && string.Equals(_gameId, gameId, StringComparison.Ordinal))
            {
                return;
            }
        }

        Clear();

        var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        lock (_gate)
        {
            _lifetime = lifetime;
            _gameId = gameId;
            _running = true;
        }

        _ = Task.Run(() => RunAsync(game!, lifetime));
    }

    /// <summary>停止补齐并清空队列（换游戏 / 页面卸载 / 清缓存时调用）。</summary>
    public void Clear()
    {
        CancellationTokenSource? lifetime;
        lock (_gate)
        {
            lifetime = _lifetime;
            _lifetime = null;
            _running = false;
            _gameId = null;
            _priority.Clear();
            _backoff.Clear();
            _pausedUntilUtc = DateTimeOffset.MinValue;
        }

        if (lifetime is null)
        {
            return;
        }

        try
        {
            lifetime.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // 上一轮刚好自己收尾，忽略。
        }

        lifetime.Dispose();
    }

    /// <summary>单条封面失败：记退避，连续失败由调用方计数。</summary>
    /// <param name="source">来源。</param>
    /// <param name="id">条目 id。</param>
    public void RecordFailure(WorkshopSource source, string id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return;
        }

        lock (_gate)
        {
            _backoff[WorkshopInfoCache.Key(source, id)] = _clock.UtcNow + FailureBackoff;
        }
    }

    /// <summary>该条目是否还在退避期。</summary>
    /// <param name="key">缓存键（<see cref="WorkshopInfoCache.Key"/>）。</param>
    public bool IsInBackoff(string key)
    {
        lock (_gate)
        {
            if (!_backoff.TryGetValue(key, out var until))
            {
                if (_backoff.Count > 0)
                {
                    PruneBackoffLocked();
                }

                return false;
            }

            if (until <= _clock.UtcNow)
            {
                _backoff.Remove(key);
                return false;
            }

            return true;
        }
    }

    /// <summary>跑若干轮，直到没有可补的条目、被取消或连续失败暂停。</summary>
    private async Task RunAsync(GameInstallation game, CancellationTokenSource lifetime)
    {
        var token = lifetime.Token;
        var consecutiveFailures = 0;
        var attemptedThisRun = 0;

        try
        {
            while (!token.IsCancellationRequested)
            {
                if (IsPaused())
                {
                    _logger.Info("工坊封面后台补齐：暂停中，等暂停期结束");
                    return;
                }

                var pending = TakeNextBatch(game, WorkshopSource.Steam);
                if (pending.Count == 0)
                {
                    // 当前游戏补完了：这一轮收尾；下次进页面 / 换游戏会重新 Start。
                    if (attemptedThisRun > 0)
                    {
                        _logger.Info("工坊封面后台补齐：本轮结束，共尝试 " + attemptedThisRun + " 张");
                    }

                    return;
                }

                foreach (var entry in pending)
                {
                    if (token.IsCancellationRequested)
                    {
                        return;
                    }

                    var key = WorkshopInfoCache.Key(WorkshopSource.Steam, entry.Id);
                    if (IsInBackoff(key))
                    {
                        continue;
                    }

                    attemptedThisRun++;
                    var local = await _images
                        .EnsureCoverAsync(WorkshopSource.Steam, entry.Id, entry.CoverUrl, token)
                        .ConfigureAwait(false);

                    if (string.IsNullOrWhiteSpace(local))
                    {
                        RecordFailure(WorkshopSource.Steam, entry.Id);
                        consecutiveFailures++;
                        if (consecutiveFailures >= MaxConsecutiveFailures)
                        {
                            Pause("连续 " + consecutiveFailures + " 张失败，暂停 " + PauseAfterFailures.TotalMinutes + " 分钟");
                            return;
                        }
                    }
                    else
                    {
                        consecutiveFailures = 0;
                        lock (_gate)
                        {
                            _priority.Remove(key);
                        }
                    }

                    await DelayAsync(_interval, token).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // 换游戏 / 页面卸载：正常收尾。
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.Warn("工坊封面后台补齐失败：" + ex.Message);
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_lifetime, lifetime))
                {
                    _lifetime = null;
                    _running = false;
                    _gameId = null;
                }
            }
        }
    }

    /// <summary>
    /// 从库里取下一批待补条目：优先队列在前，其次按缓存条目的抓取时间倒序。
    /// 只取 Steam 来源（PDX Mods 的封面数量小、详情页会顺手补，不值得单开一轮）。
    /// </summary>
    private List<WorkshopInfoCacheEntry> TakeNextBatch(GameInstallation game, WorkshopSource source)
    {
        var snapshot = _info.Snapshot(source, game.GameId);
        var result = new List<WorkshopInfoCacheEntry>(MaxPerRound);

        // 第一优先：页面刚报上来的「正在看」的条目。
        List<string> priorityIds;
        lock (_gate)
        {
            priorityIds = [.. _priority];
        }

        if (priorityIds.Count > 0)
        {
            var byKey = new Dictionary<string, WorkshopInfoCacheEntry>(StringComparer.Ordinal);
            foreach (var entry in snapshot)
            {
                byKey[WorkshopInfoCache.Key(source, entry.Id)] = entry;
            }

            foreach (var key in priorityIds)
            {
                if (result.Count >= MaxPerRound)
                {
                    break;
                }

                // 优先级只决定顺序，不改变「有没有图」这个前提：已经命中磁盘的不再排队。
                if (byKey.TryGetValue(key, out var entry)
                    && !string.IsNullOrWhiteSpace(entry.CoverUrl)
                    && !_info.TryGetCachedCover(entry, out _))
                {
                    result.Add(entry);
                }
            }
        }

        // 第二优先：库里其它缺失封面的条目（快照已按最近更新时间倒序）。
        foreach (var entry in snapshot)
        {
            if (result.Count >= MaxPerRound)
            {
                break;
            }

            if (string.IsNullOrWhiteSpace(entry.CoverUrl))
            {
                continue;
            }

            if (_info.TryGetCachedCover(entry, out _))
            {
                continue;
            }

            if (result.Any(existing => string.Equals(existing.Id, entry.Id, StringComparison.Ordinal)))
            {
                continue;
            }

            result.Add(entry);
        }

        return result;
    }

    /// <summary>本轮是否处于「连续失败」的暂停期。</summary>
    private bool IsPaused()
    {
        lock (_gate)
        {
            return _pausedUntilUtc > _clock.UtcNow;
        }
    }

    /// <summary>进入暂停期。</summary>
    private void Pause(string reason)
    {
        lock (_gate)
        {
            _pausedUntilUtc = _clock.UtcNow + PauseAfterFailures;
        }

        _logger.Warn("工坊封面后台补齐：" + reason);
    }

    /// <summary>清掉过期的退避项，避免字典无限增长。</summary>
    private void PruneBackoffLocked()
    {
        var now = _clock.UtcNow;
        var expired = _backoff
            .Where(pair => pair.Value <= now)
            .Select(pair => pair.Key)
            .ToList();
        foreach (var key in expired)
        {
            _backoff.Remove(key);
        }
    }

    /// <summary>可取消的等待：自检把它设成零延迟，避免真等 150 ms × N。</summary>
    private Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken) =>
        delay <= TimeSpan.Zero
            ? Task.CompletedTask
            : Task.Delay(delay, cancellationToken);

    /// <inheritdoc />
    public void Dispose() => Clear();
}
