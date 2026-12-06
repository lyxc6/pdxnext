namespace PdxLauncher.Core.Mcp;

using PdxLauncher.Core.Configuration;
using PdxLauncher.Core.Contracts;
using PdxLauncher.Core.Games;

/// <summary>把页面背后的业务数据投影成 MCP 只读快照。</summary>
public static class McpPageSnapshotSource
{
    /// <summary>设置页允许进入快照的字段；凭据、代理与内部 UI 状态一律不在内（见 <see cref="McpSettingCatalog"/>）。</summary>
    public static IReadOnlyList<string> PublicSettingKeys => McpSettingCatalog.ReadableKeys;

    /// <summary>播放集页快照。</summary>
    public static McpPageSnapshot PlaySets(
        IReadOnlyList<GameInstallation> games,
        Func<GameInstallation, IReadOnlyList<PlaySet>> readSets,
        string gameId,
        int offset,
        int limit)
    {
        var game = FindGame(games, gameId);
        if (game is null)
        {
            return McpPageSnapshotPaging.Slice("playsets", "播放集", gameId, [], offset, limit);
        }

        var rows = readSets(game)
            .OrderBy(static set => set.Name, StringComparer.OrdinalIgnoreCase)
            .Select(set => new McpPageRow(
                set.Id.ToString("D"),
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["name"] = set.Name,
                    ["isActive"] = McpPageValueText.Bool(set.IsActive),
                }))
            .ToArray();
        return McpPageSnapshotPaging.Slice("playsets", "播放集", game.GameId, rows, offset, limit);
    }

    /// <summary>设置页快照；敏感字段不进入输出。</summary>
    public static McpPageSnapshot Settings(AppSettings settings, int offset, int limit)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var rows = McpSettingCatalog.ReadableKeys
            .Select(key =>
            {
                // 展示值与写命令的反向解析必须同源（见 McpPageValueText / McpSettingValue）。
                var text = McpPageValueText.FromSetting(settings, key);
                return new McpPageRow(
                    key,
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["key"] = key,
                        ["value"] = text,
                        ["writable"] = McpPageValueText.Bool(McpSettingCatalog.IsWritable(key)),
                    });
            })
            .ToArray();
        return McpPageSnapshotPaging.Slice("settings", "设置", string.Empty, rows, offset, limit);
    }

    private static GameInstallation? FindGame(IReadOnlyList<GameInstallation> games, string gameId) =>
        string.IsNullOrWhiteSpace(gameId)
            ? games.FirstOrDefault()
            : games.FirstOrDefault(game => string.Equals(game.GameId, gameId, StringComparison.OrdinalIgnoreCase));
}
