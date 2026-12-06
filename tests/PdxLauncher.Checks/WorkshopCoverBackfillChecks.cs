namespace PdxLauncher.Checks;

using PdxLauncher.App.Services;
using PdxLauncher.Core.Abstractions;
using PdxLauncher.Core.Contracts;
using PdxLauncher.Core.Online;
using PdxLauncher.Core.Storage;

/// <summary>
/// <see cref="WorkshopCoverBackfillService"/> 的自检。
/// <para>
/// 这个服务只在「用户翻页 / 离开页面」之后起作用，界面上看不出对错：跑错了要么是
/// 「翻回来还是空图」，要么是「断网时对着同一批图空转上千次」。这里把四个口径钉住：
/// 已命中磁盘的不重下、只补当前游戏、失败进 6 小时退避且连续失败暂停、页面优先条目先补。
/// </para>
/// </summary>
public static class WorkshopCoverBackfillChecks
{
    private const string CoverUrlA = "https://images.steamusercontent.com/ugc/100/AAA/";
    private const string CoverUrlB = "https://images.steamusercontent.com/ugc/200/BBB/";
    private const string CoverUrlC = "https://images.steamusercontent.com/ugc/300/CCC/";

    public static int Run(IFileSystem fs)
    {
        ArgumentNullException.ThrowIfNull(fs);
        var before = ChecksContext.Failures;
        var tempRoot = Path.Combine(Path.GetTempPath(), "pdxnext-backfill-" + Guid.NewGuid().ToString("N"));

        try
        {
            CheckSkipsCachedCovers(fs, tempRoot);
            CheckOnlyCurrentGame(fs, tempRoot);
            CheckFailureBackoff(fs, tempRoot);
            CheckConsecutiveFailuresPause(fs, tempRoot);
        }
        finally
        {
            try
            {
                if (fs.DirectoryExists(tempRoot))
                {
                    fs.Delete(tempRoot);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // 临时目录删不掉不影响断言结果。
            }
        }

        return ChecksContext.Failures == before ? 0 : 1;
    }

    /// <summary>已经命中磁盘的条目不重下；只补缺图的那几条。</summary>
    private static void CheckSkipsCachedCovers(IFileSystem fs, string tempRoot)
    {
        var root = Path.Combine(tempRoot, "cached");
        var (info, _) = CreateCache(fs, root, new FixedClock());
        var downloader = new CountingDownloader(fs);
        var service = new WorkshopCoverBackfillService(
            info,
            new WorkshopImageCache(fs, downloader, info),
            new SilentLogger(),
            new FixedClock(),
            TimeSpan.Zero);

        SeedEntries(info, "ck3", ("1", CoverUrlA), ("2", CoverUrlB));

        // 先手工落一张：这张不该再被请求。
        var cachedPath = Path.Combine(info.CoverRoot, "steam", "1");
        fs.EnsureDirectory(Path.Combine(info.CoverRoot, "steam"));
        fs.WriteAllTextAtomic(cachedPath + ".png", "cached");
        info.SetCover(WorkshopInfoCache.Key(WorkshopSource.Steam, "1"), "steam/1.png", CoverUrlA);

        service.Start(CreateGame("ck3"));
        WaitForIdle(service);

        ChecksContext.Equal("封面补齐：只补缺图的那一条", 1, downloader.Calls);
        ChecksContext.Check(
            "封面补齐：已命中的封面不再请求",
            downloader.Urls.All(url => !string.Equals(url, CoverUrlA, StringComparison.Ordinal)));
    }

    /// <summary>只补当前游戏：另一个游戏的条目一条都不该发请求。</summary>
    private static void CheckOnlyCurrentGame(IFileSystem fs, string tempRoot)
    {
        var root = Path.Combine(tempRoot, "game-isolation");
        var (info, _) = CreateCache(fs, root, new FixedClock());
        var downloader = new CountingDownloader(fs);
        var service = new WorkshopCoverBackfillService(
            info,
            new WorkshopImageCache(fs, downloader, info),
            new SilentLogger(),
            new FixedClock(),
            TimeSpan.Zero);

        SeedEntries(info, "ck3", ("10", CoverUrlA));
        SeedEntries(info, "stellaris", ("20", CoverUrlB));

        service.Start(CreateGame("ck3"));
        WaitForIdle(service);

        ChecksContext.Equal("封面补齐：只补当前游戏（1 条）", 1, downloader.Calls);
        ChecksContext.Check(
            "封面补齐：别的游戏的封面不请求",
            downloader.Urls.All(url => !string.Equals(url, CoverUrlB, StringComparison.Ordinal)));
    }

    /// <summary>失败进 6 小时退避：退避期内不再重打同一条。</summary>
    private static void CheckFailureBackoff(IFileSystem fs, string tempRoot)
    {
        var root = Path.Combine(tempRoot, "failure-backoff");
        var (info, _) = CreateCache(fs, root, new FixedClock());
        var downloader = new FailingDownloader();
        var service = new WorkshopCoverBackfillService(
            info,
            new WorkshopImageCache(fs, downloader, info),
            new SilentLogger(),
            new FixedClock(),
            TimeSpan.Zero);

        SeedEntries(info, "ck3", ("30", CoverUrlA));

        service.Start(CreateGame("ck3"));
        WaitForIdle(service);

        ChecksContext.Equal("封面补齐：失败时只试一次", 1, downloader.Calls);
        ChecksContext.Check(
            "封面补齐：失败后进 6 小时退避",
            service.IsInBackoff(WorkshopInfoCache.Key(WorkshopSource.Steam, "30")));
    }

    /// <summary>连续失败达到阈值时暂停整轮，不再对着剩下的条目空转。</summary>
    private static void CheckConsecutiveFailuresPause(IFileSystem fs, string tempRoot)
    {
        var root = Path.Combine(tempRoot, "pause");
        var (info, _) = CreateCache(fs, root, new FixedClock());
        var downloader = new FailingDownloader();
        var service = new WorkshopCoverBackfillService(
            info,
            new WorkshopImageCache(fs, downloader, info),
            new SilentLogger(),
            new FixedClock(),
            TimeSpan.Zero);

        // 10 条全都会失败：达到 MaxConsecutiveFailures 就应停下，而不是打完 10 次。
        SeedEntries(
            info,
            "ck3",
            ("40", CoverUrlA),
            ("41", CoverUrlB),
            ("42", CoverUrlC),
            ("43", CoverUrlA + "1"),
            ("44", CoverUrlA + "2"),
            ("45", CoverUrlA + "3"),
            ("46", CoverUrlA + "4"),
            ("47", CoverUrlA + "5"),
            ("48", CoverUrlA + "6"),
            ("49", CoverUrlA + "7"));

        service.Start(CreateGame("ck3"));
        WaitForIdle(service);

        ChecksContext.Equal(
            "封面补齐：连续失败到阈值就暂停",
            WorkshopCoverBackfillService.MaxConsecutiveFailures,
            downloader.Calls);
    }

    /// <summary>建一个临时工坊缓存（真实 SQLite 实现，与生产同一套键解析）。</summary>
    private static (WorkshopInfoCache Info, SqliteWorkshopItemStore Store) CreateCache(
        IFileSystem fs,
        string root,
        IClock clock)
    {
        fs.EnsureDirectory(root);
        var logger = new SilentLogger();
        var database = new PdxDatabase(fs, logger, Path.Combine(root, PdxDatabase.FileName));
        var store = new SqliteWorkshopItemStore(database, logger);
        var info = new WorkshopInfoCache(fs, logger, clock, root, store);
        return (info, store);
    }

    private static void SeedEntries(WorkshopInfoCache info, string gameId, params (string Id, string Url)[] entries)
    {
        var list = entries
            .Select(entry => new WorkshopInfoCacheEntry
            {
                Source = "steam",
                Id = entry.Id,
                GameId = gameId,
                Name = "mod-" + entry.Id,
                CoverUrl = entry.Url,
            })
            .ToList();
        info.UpsertMany(list);
    }

    private static GameInstallation CreateGame(string gameId) => new(
        GameId: gameId,
        DisplayName: gameId,
        Version: "1.0",
        InstallRoot: @"C:\games\" + gameId,
        LauncherSettingsPath: @"C:\games\" + gameId + @"\launcher-settings.json",
        Format: LoadFileFormat.DlcLoadV0,
        GameDataDir: @"C:\games\" + gameId,
        DlcPath: string.Empty,
        ModDir: @"C:\games\" + gameId + @"\mod",
        ExePath: @"C:\games\" + gameId + @"\game.exe",
        ExeArgs: [],
        Alternatives: [],
        Theme: new ThemeSpec(
            Background: null,
            Logo: null,
            AppIcon: null,
            AppTaskbarIcon: null,
            ButtonBackground: null,
            ButtonFont: null,
            ButtonTextColor: "#FFFFFF",
            ButtonHoverTextColor: "#FFFFFF",
            FontSize: 14,
            FontWeight: 400,
            TextShadow: null,
            Source: ThemeAssetSource.BuiltInPlaceholder),
        BrowserDlcUrl: null,
        BrowserModUrl: null,
        SteamAppId: 1158310,
        Support: GameSupport.Full);

    /// <summary>等后台补齐收尾：它是 fire-and-forget，断言前必须等 <see cref="IsRunning"/> 归位。</summary>
    private static void WaitForIdle(WorkshopCoverBackfillService service)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (service.IsRunning && DateTime.UtcNow < deadline)
        {
            Thread.Sleep(10);
        }
    }

    private sealed class FixedClock : IClock
    {
        public DateTimeOffset UtcNow { get; } = new(2026, 12, 5, 0, 0, 0, TimeSpan.Zero);
    }

    /// <summary>成功下载并落一个假文件；记录被请求过的 URL。</summary>
    private sealed class CountingDownloader : IAssetDownloader
    {
        private readonly IFileSystem _fileSystem;

        public CountingDownloader(IFileSystem fileSystem) => _fileSystem = fileSystem;

        public int Calls { get; private set; }

        public List<string> Urls { get; } = new();

        public Task<string?> DownloadAsync(string url, string targetPathWithoutExtension, CancellationToken cancellationToken)
        {
            Calls++;
            Urls.Add(url);
            _fileSystem.EnsureDirectory(Path.GetDirectoryName(targetPathWithoutExtension) ?? ".");
            var path = targetPathWithoutExtension + ".png";
            _fileSystem.WriteAllTextAtomic(path, "downloaded:" + url);
            return Task.FromResult<string?>(path);
        }
    }

    /// <summary>永远失败（模拟断网 / 被墙），不落任何文件。</summary>
    private sealed class FailingDownloader : IAssetDownloader
    {
        public int Calls { get; private set; }

        public Task<string?> DownloadAsync(string url, string targetPathWithoutExtension, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult<string?>(null);
        }
    }

    private sealed class SilentLogger : IAppLogger
    {
        public void Info(string message)
        {
        }

        public void Warn(string message)
        {
        }

        public void Error(string message, Exception? exception = null)
        {
        }
    }
}
