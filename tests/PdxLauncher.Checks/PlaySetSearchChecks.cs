namespace PdxLauncher.Checks;

using PdxLauncher.App.Services;
using PdxLauncher.App.ViewModels;
using PdxLauncher.Core.Abstractions;
using PdxLauncher.Core.Contracts;

/// <summary>
/// 播放集页搜索的工坊 ID 匹配自检：链接真实的 <see cref="PlaySetEditor.Filter"/> 与
/// <see cref="AddModRowViewModel.Matches"/>，覆盖纯数字 ID、大小写/前导零、ugc_ 回退、
/// 空搜索与本地 mod 不误命中。口径与「在 Steam / 浏览器中打开」完全一致。
/// </summary>
public static class PlaySetSearchChecks
{
    public static int Run(IFileSystem fs)
    {
        ArgumentNullException.ThrowIfNull(fs);
        var before = ChecksContext.Failures;

        var mods = new[]
        {
            new PlaySetMod(Guid.Parse("11111111-1111-1111-1111-111111111111"), "Alpha", "steam/123456789.mod", null, "steam/123456789.mod", null, "1.0", "ready_to_play", true, 0, "123456789"),
            new PlaySetMod(Guid.Parse("22222222-2222-2222-2222-222222222222"), "Beta", "mod/ugc_987654321.mod", null, "mod/ugc_987654321.mod", null, "1.0", "ready_to_play", true, 1, null),
            new PlaySetMod(Guid.Parse("33333333-3333-3333-3333-333333333333"), "Local Mod", "local-mod", null, "local-mod", null, "1.0", "ready_to_play", true, 2, null),
            new PlaySetMod(Guid.Parse("44444444-4444-4444-4444-444444444444"), "Gamma", "steam/1001.mod", null, "steam/1001.mod", null, "1.0", "ready_to_play", true, 3, "001001"),
        };

        var all = PlaySetEditor.Filter(mods, null);
        ChecksContext.Equal("播放集搜索: 空搜索返回全部", mods.Length, all.Count);

        var byId = PlaySetEditor.Filter(mods, "123456789");
        ChecksContext.Equal("播放集搜索: 纯数字工坊 ID 命中", 1, byId.Count);
        ChecksContext.Check("播放集搜索: 命中正确的行", byId.Count == 1 && byId[0].Name == "Alpha");

        var byFallback = PlaySetEditor.Filter(mods, "987654321");
        ChecksContext.Equal("播放集搜索: ugc_ 注册 ID 回退命中", 1, byFallback.Count);

        var byName = PlaySetEditor.Filter(mods, "alpha");
        ChecksContext.Equal("播放集搜索: 名称仍可命中（不区分大小写）", 1, byName.Count);

        var byRegistry = PlaySetEditor.Filter(mods, "001");
        ChecksContext.Equal(
            "播放集搜索: 工坊 ID 子串命中（前导零）",
            1,
            byRegistry.Count);
        ChecksContext.Check("播放集搜索: 前导零子串命中 Gamma", byRegistry.Count == 1 && byRegistry[0].Name == "Gamma");

        var none = PlaySetEditor.Filter(mods, "999999999");
        ChecksContext.Equal("播放集搜索: 不存在的 ID 无结果", 0, none.Count);

        var candidates = new[]
        {
            Candidate("Alpha", "steam/123456789.mod", "123456789"),
            Candidate("Beta", "mod/ugc_987654321.mod", null),
            Candidate("Local Mod", "local-mod", null),
        };

        ChecksContext.Check("播放集搜索: 候选行按纯数字工坊 ID 命中", candidates[0].Matches("123456789"));
        ChecksContext.Check("播放集搜索: 候选行按 ugc_ 回退命中", candidates[1].Matches("987654321"));
        ChecksContext.Check("播放集搜索: 候选行名称仍可命中", candidates[0].Matches("alpha"));
        ChecksContext.Check("播放集搜索: 本地候选行不被数字误命中", !candidates[2].Matches("123456789"));
        ChecksContext.Check("播放集搜索: 不存在的 ID 候选行不命中", !candidates[0].Matches("999999999"));

        return ChecksContext.Failures == before ? 0 : 1;
    }

    private static AddModRowViewModel Candidate(string name, string registryId, string? steamId)
        => new(new ModLibraryEntry(
            Guid.NewGuid(),
            name,
            registryId,
            null,
            null,
            null,
            "1.0",
            "ready_to_play",
            "steam",
            null,
            null,
            Array.Empty<Guid>(),
            false,
            steamId));
}
