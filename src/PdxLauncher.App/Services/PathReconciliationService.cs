namespace PdxLauncher.App.Services;

using PdxLauncher.Core.Contracts;
using PdxLauncher.Core.Playsets;

/// <summary>
/// 搬迁后的后台路径对账：把磁盘上找回的真路径批量写回库，不删行、不搬文件、不碰 UI。
/// <para>
/// 冷启动游戏发现完成后对当前游戏跑一次；游戏库页 / Mod 库页刷新时再跑一次。
/// 加载文件的纠正放在启动前（见 <see cref="ActivePlaySetLoadFileWriter.EnsureAlignedAsync"/>），
/// 这里只负责让库里的绝对路径保持新鲜，这样官方启动器下次从库里写加载文件也是对的。
/// </para>
/// </summary>
public static class PathReconciliationService
{
    private static readonly SemaphoreSlim Gate = new(1, 1);

    /// <summary>
    /// 后台跑一次全库对账；失败只记 Warn，绝不抛给调用方。
    /// </summary>
    /// <returns>写回的行数；0 表示无需改动或对账失败。</returns>
    public static async Task<int> RunInBackgroundAsync(
        GameInstallation? game,
        CancellationToken cancellationToken = default)
    {
        if (game is null || !AppServices.IsInitialized || !game.SupportsContentManagement)
        {
            return 0;
        }

        if (!await Gate.WaitAsync(0, cancellationToken).ConfigureAwait(false))
        {
            // 已有一次对账在跑（例如冷启动后台与手动刷新撞上）：跳过，不排队。
            return 0;
        }

        try
        {
            return await Task.Run(
                async () =>
                {
                    var started = System.Diagnostics.Stopwatch.StartNew();
                    try
                    {
                        // 库列表可能刚变：先让共享快照与扫描缓存失效，下次读就是新磁盘事实。
                        AppServices.InvalidateLibrarySnapshotAndCaches();

                        var reconciler = new ModPathReconciler(
                            AppServices.FileSystem,
                            AppServices.Logger,
                            AppServices.PlaySets,
                            AppServices.PathRelocator,
                            AppServices.RawPlaySets);
                        var changed = await reconciler
                            .RunAsync(game, PathReconcileScope.AllLibrary, cancellationToken)
                            .ConfigureAwait(false);

                        AppServices.Logger.Info("后台路径对账完成（gameId=" + game.GameId
                            + "，写回 " + changed + " 行，耗时 " + started.ElapsedMilliseconds + " ms）");
                        return changed;
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        AppServices.Logger.Warn("后台路径对账失败（gameId=" + game.GameId + "）：" + ex.Message);
                        return 0;
                    }
                },
                cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return 0;
        }
        finally
        {
            Gate.Release();
        }
    }
}
