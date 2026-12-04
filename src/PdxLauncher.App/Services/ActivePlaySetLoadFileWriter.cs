namespace PdxLauncher.App.Services;

using PdxLauncher.Core.Abstractions;
using PdxLauncher.Core.Contracts;

/// <summary>
/// 把「当前激活播放集」的 mod / DLC 状态写成游戏加载文件（content_load.json / playset_config.json）。
/// <para>
/// 主页切播放集、导入合并进激活播放集这类只改数据库的入口需要它：否则数据库已经切了，
/// 游戏启动仍读旧加载文件，玩家进游戏看不到新 mod / DLC 状态。
/// 写加载文件与写库分开做，不重复落 sqlite。EU5 / CS2 没有加载文件，直接成功跳过。
/// </para>
/// </summary>
public static class ActivePlaySetLoadFileWriter
{
    /// <summary>
    /// 启动前对齐：读现有加载文件，与「按磁盘真实位置重算」的内容比对，不一致才原子重写。
    /// <para>
    /// 官方启动器可能在我们不参与时按它自己那份陈旧库写坏 content_load.json（真机：20 条路径
    /// 指向不存在的 D:\app\Steam）。本方法让每个启动入口都把加载文件纠正回真路径，
    /// 且只在真有差异时写盘（幂等）。失败只 Warn，绝不阻断启动。
    /// </para>
    /// </summary>
    public static async Task<AppResult<int>> EnsureAlignedAsync(
        GameInstallation game,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(game);
        cancellationToken.ThrowIfCancellationRequested();

        if (!game.WritesLoadFile)
        {
            return AppResult<int>.Ok(0);
        }

        await AppServices.PlaySetSaveGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var playSet = await AppServices.PlaySets
                .GetActivePlaySetAsync(game, cancellationToken)
                .ConfigureAwait(false);
            if (playSet is null)
            {
                return AppResult<int>.Ok(0);
            }

            // Router 读边界已重定位；这里再传 relocator 让 BuildLoadFileContent 对解析失败兜底。
            var mods = await AppServices.PlaySets
                .GetPlaySetModsAsync(game, playSet.Id, cancellationToken)
                .ConfigureAwait(false);
            var savedDlcs = await AppServices.PlaySets
                .GetPlaySetDlcsAsync(game, playSet.Id, cancellationToken)
                .ConfigureAwait(false);
            var dlcCatalog = await AppServices.Dlcs
                .DiscoverAsync(game, cancellationToken)
                .ConfigureAwait(false);
            var dlcs = PlaySetEditor.MergeDlcs(savedDlcs, dlcCatalog);

            var expected = PlaySetEditor
                .BuildLoadFileContent(game, mods, dlcs, dlcCatalog, AppServices.PathRelocator)
                .Content;
            var actual = await AppServices.LoadFiles
                .ReadAsync(game, cancellationToken)
                .ConfigureAwait(false);

            var diffs = PlaySetEditor.CompareContent(game, expected, actual);
            if (diffs.Count == 0)
            {
                return AppResult<int>.Ok(0);
            }

            await AppServices.LoadFiles
                .WriteAsync(game, expected, cancellationToken)
                .ConfigureAwait(false);
            AppServices.Logger.Info("启动前已对齐加载文件（gameId=" + game.GameId + "，差异 "
                + diffs.Count + " 处：" + string.Join("; ", diffs) + "）");
            return AppResult<int>.Ok(diffs.Count);
        }
        finally
        {
            AppServices.PlaySetSaveGate.Release();
        }
    }

    /// <summary>读取当前激活播放集并原子写加载文件。</summary>
    /// <param name="game">当前游戏。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    public static async Task<AppResult<bool>> WriteAsync(
        GameInstallation game,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(game);
        cancellationToken.ThrowIfCancellationRequested();

        if (!game.WritesLoadFile)
        {
            return AppResult<bool>.Ok(true);
        }

        // 与 Mods 自动保存、DLC 保存共用同一把闸门：三者都「先读现状再整份写」，并发会互相覆盖。
        await AppServices.PlaySetSaveGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var playSet = await AppServices.PlaySets
                .GetActivePlaySetAsync(game, cancellationToken)
                .ConfigureAwait(false);
            if (playSet is null)
            {
                return AppResult<bool>.Fail(ErrorKind.NotFound, "no-active-playSet");
            }

            // Router 读边界已重定位；这里再传 relocator 让 BuildLoadFileContent 也对解析失败兜底（绝不写旧盘路径）。
            var mods = await AppServices.PlaySets
                .GetPlaySetModsAsync(game, playSet.Id, cancellationToken)
                .ConfigureAwait(false);
            var savedDlcs = await AppServices.PlaySets
                .GetPlaySetDlcsAsync(game, playSet.Id, cancellationToken)
                .ConfigureAwait(false);
            var dlcCatalog = await AppServices.Dlcs
                .DiscoverAsync(game, cancellationToken)
                .ConfigureAwait(false);
            var dlcs = PlaySetEditor.MergeDlcs(savedDlcs, dlcCatalog);

            var plan = PlaySetEditor.BuildLoadFileContent(game, mods, dlcs, dlcCatalog, AppServices.PathRelocator);
            await AppServices.LoadFiles
                .WriteAsync(game, plan.Content, cancellationToken)
                .ConfigureAwait(false);

            if (plan.Skipped.Count > 0)
            {
                AppServices.Logger.Warn(
                    "加载文件跳过 " + plan.Skipped.Count + " 个 mod（gameId=" + game.GameId + "）："
                    + string.Join(", ", plan.Skipped.Select(static m => m.Name + " [" + m.ModId.ToString("N") + "]")));
            }

            return AppResult<bool>.Ok(true);
        }
        finally
        {
            AppServices.PlaySetSaveGate.Release();
        }
    }
}
