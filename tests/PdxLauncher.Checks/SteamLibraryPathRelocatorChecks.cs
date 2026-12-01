namespace PdxLauncher.Checks;

using PdxLauncher.App.Services;
using PdxLauncher.Core.Abstractions;
using PdxLauncher.Core.Contracts;
using PdxLauncher.Core.LoadFiles;
using PdxLauncher.Core.Playsets;
using PdxLauncher.Core.Steam;

/// <summary>
/// Steam 库搬迁 / 移动硬盘 / 多库 / 离线下的 mod 路径重定位自检。
/// <para>
/// 全用临时目录 + 显式注入库根（不读注册表），覆盖：
/// 旧路径失效+新路径有效、同 id 跨库确定性选择、无 Steam 注册表、本地 mod、空路径、
/// 内容校验（空骨架拒绝）、库快照失效、本地 mod 盘符无关身份、加载文件不写旧盘路径。
/// </para>
/// </summary>
public static class SteamLibraryPathRelocatorChecks
{
    private const string AppId = "529340";
    private const int AppIdInt = 529340;
    private const string WorkshopId = "123";

    public static int Run(IFileSystem fs)
    {
        ArgumentNullException.ThrowIfNull(fs);
        var before = ChecksContext.Failures;
        var logger = new NullLogger();

        CheckWorkshopTailRelocation(fs, logger);
        CheckEmptySkeletonRejected(fs, logger);
        CheckWorkshopIdMismatchRejected(fs, logger);
        CheckSameIdAcrossLibraries(fs, logger);
        CheckNoRegistryUsesInjectedRoots(fs, logger);
        CheckLocalModRelocation(fs, logger);
        CheckEmptyPath(fs, logger);
        CheckSnapshotInvalidate(fs, logger);
        CheckLocalIdentityStable(fs, logger);
        CheckLoadFileSkipsStalePath(fs, logger);

        return ChecksContext.Failures == before ? 0 : 1;
    }

    private static void CheckWorkshopTailRelocation(IFileSystem fs, IAppLogger logger)
    {
        Console.WriteLine("[SteamLibraryPathRelocatorChecks] 旧路径失效 + 新路径有效（工坊尾巴）");
        var root = PlaysetChecks.CreateTempRoot(fs, "reloc-tail");
        try
        {
            var library = Path.Combine(root, "F-Library");
            var newDir = Path.Combine(library, "steamapps", "workshop", "content", AppId, WorkshopId);
            WriteDescriptor(fs, newDir, WorkshopId);
            var staleOld = @"D:\app\Steam\steamapps\workshop\content\" + AppId + @"\" + WorkshopId;

            var relocator = MakeRelocator(fs, logger, library);
            var roots = new RelocationRoots(new[] { library }, null, null, null);
            var result = relocator.TryRelocate(staleOld, roots, AppIdInt, WorkshopId, ModContentKind.Directory);

            ChecksContext.Check("重定位成功", result.IsValid, result.Strategy.ToString());
            ChecksContext.Equal("命中新库路径", newDir, result.Path);
            ChecksContext.Equal("策略=工坊尾巴", RelocationStrategy.WorkshopTail, result.Strategy);
        }
        finally
        {
            PlaysetChecks.TryDelete(fs, root);
        }
    }

    private static void CheckEmptySkeletonRejected(IFileSystem fs, IAppLogger logger)
    {
        Console.WriteLine("[SteamLibraryPathRelocatorChecks] 空骨架不算有效");
        var root = PlaysetChecks.CreateTempRoot(fs, "reloc-skeleton");
        try
        {
            var library = Path.Combine(root, "F-Library");
            var skeleton = Path.Combine(library, "steamapps", "workshop", "content", AppId, "999");
            fs.EnsureDirectory(skeleton); // 只有空目录，没有 descriptor / metadata
            var staleOld = @"D:\app\Steam\steamapps\workshop\content\" + AppId + @"\999";

            var relocator = MakeRelocator(fs, logger, library);
            var roots = new RelocationRoots(new[] { library }, null, null, null);
            var result = relocator.TryRelocate(staleOld, roots, AppIdInt, "999", ModContentKind.Directory);

            ChecksContext.Check("空骨架不被接受", !result.IsValid, result.Strategy.ToString());
            ChecksContext.Equal("判定为缺失", RelocationStrategy.Missing, result.Strategy);
            ChecksContext.Equal("缺失给 WarnMissingPath", ModLoadRules.WarnMissingPath, result.ReasonKey);
        }
        finally
        {
            PlaysetChecks.TryDelete(fs, root);
        }
    }

    private static void CheckWorkshopIdMismatchRejected(IFileSystem fs, IAppLogger logger)
    {
        Console.WriteLine("[SteamLibraryPathRelocatorChecks] 同目录但工坊 id 对不上 ⇒ 不接受");
        var root = PlaysetChecks.CreateTempRoot(fs, "reloc-mismatch");
        try
        {
            var library = Path.Combine(root, "F-Library");
            var dir = Path.Combine(library, "steamapps", "workshop", "content", AppId, "456");
            WriteDescriptor(fs, dir, "456"); // descriptor 里是 456
            var staleOld = @"D:\app\Steam\steamapps\workshop\content\" + AppId + @"\456";

            var relocator = MakeRelocator(fs, logger, library);
            var roots = new RelocationRoots(new[] { library }, null, null, null);
            // 传 789（对不上 456）应拒绝；传 null（退化只判含描述文件）应接受。
            var mismatch = relocator.TryRelocate(staleOld, roots, AppIdInt, "789", ModContentKind.Directory);
            var accept = relocator.TryRelocate(staleOld, roots, AppIdInt, null, ModContentKind.Directory);

            ChecksContext.Check("id 对不上被拒绝", !mismatch.IsValid, mismatch.Strategy.ToString());
            ChecksContext.Check("id 为空时只看描述文件", accept.IsValid, accept.Strategy.ToString());
        }
        finally
        {
            PlaysetChecks.TryDelete(fs, root);
        }
    }

    private static void CheckSameIdAcrossLibraries(IFileSystem fs, IAppLogger logger)
    {
        Console.WriteLine("[SteamLibraryPathRelocatorChecks] 同 id 跨库：装游戏的库优先、其余按序确定");
        var root = PlaysetChecks.CreateTempRoot(fs, "reloc-multi");
        try
        {
            var libA = Path.Combine(root, "LibA");
            var libB = Path.Combine(root, "LibB");
            WriteDescriptor(fs, Path.Combine(libA, "steamapps", "workshop", "content", AppId, WorkshopId), WorkshopId);
            WriteDescriptor(fs, Path.Combine(libB, "steamapps", "workshop", "content", AppId, WorkshopId), WorkshopId);
            var staleOld = @"D:\app\Steam\steamapps\workshop\content\" + AppId + @"\" + WorkshopId;

            var relocator = MakeRelocator(fs, logger, libA, libB);

            // 无 install-root：按注入顺序第一个（LibA）。
            var rootsOrdered = new RelocationRoots(new[] { libA, libB }, null, null, null);
            var pickFirst = relocator.TryRelocate(staleOld, rootsOrdered, AppIdInt, WorkshopId, ModContentKind.Directory);
            ChecksContext.Equal("无安装根时取注入序第一个", Path.Combine(libA, "steamapps", "workshop", "content", AppId, WorkshopId), pickFirst.Path);

            // install-root 在 LibB 里：应优先 LibB（确定性 tie-break，不靠注入序）。
            var installRoot = Path.Combine(libB, "steamapps", "common", "Victoria 3");
            fs.EnsureDirectory(installRoot);
            var rootsInstall = new RelocationRoots(new[] { libA, libB }, installRoot, null, null);
            var pickInstall = relocator.TryRelocate(staleOld, rootsInstall, AppIdInt, WorkshopId, ModContentKind.Directory);
            ChecksContext.Equal("装游戏的库优先", Path.Combine(libB, "steamapps", "workshop", "content", AppId, WorkshopId), pickInstall.Path);
        }
        finally
        {
            PlaysetChecks.TryDelete(fs, root);
        }
    }

    private static void CheckNoRegistryUsesInjectedRoots(IFileSystem fs, IAppLogger logger)
    {
        Console.WriteLine("[SteamLibraryPathRelocatorChecks] 无 Steam 注册表：靠显式库根仍可重定位");
        var root = PlaysetChecks.CreateTempRoot(fs, "reloc-noregistry");
        try
        {
            var library = Path.Combine(root, "OfflineLib");
            var newDir = Path.Combine(library, "steamapps", "workshop", "content", AppId, WorkshopId);
            WriteDescriptor(fs, newDir, WorkshopId);
            var staleOld = @"E:\Moved\steamapps\workshop\content\" + AppId + @"\" + WorkshopId;

            // 快照返回空（模拟注册表 / vdf 全失效），只靠 Roots.SteamLibraries 提供库。
            var relocator = new ModPathRelocator(fs, logger, () => new LibrarySnapshot(() => Array.Empty<string>()));
            var roots = new RelocationRoots(new[] { library }, null, null, null);
            var result = relocator.TryRelocate(staleOld, roots, AppIdInt, WorkshopId, ModContentKind.Directory);

            ChecksContext.Check("无注册表仍能重定位", result.IsValid, result.Strategy.ToString());
            ChecksContext.Equal("命中离线库", newDir, result.Path);
        }
        finally
        {
            PlaysetChecks.TryDelete(fs, root);
        }
    }

    private static void CheckLocalModRelocation(IFileSystem fs, IAppLogger logger)
    {
        Console.WriteLine("[SteamLibraryPathRelocatorChecks] 本地 mod：按相对尾巴在不同盘找回");
        var root = PlaysetChecks.CreateTempRoot(fs, "reloc-local");
        try
        {
            var modDir = Path.Combine(root, "F-Docs", "mod");
            var newDir = Path.Combine(modDir, "mymod");
            WriteMetadata(fs, newDir, "mymod");
            var staleOld = Path.Combine(root, "D-Docs", "mod", "mymod"); // D 盘旧位置不存在

            var relocator = MakeRelocator(fs, logger);
            var roots = new RelocationRoots(Array.Empty<string>(), null, Path.Combine(root, "F-Docs"), modDir);
            var result = relocator.TryRelocate(staleOld, roots, null, null, ModContentKind.Directory);

            ChecksContext.Check("本地 mod 重定位成功", result.IsValid, result.Strategy.ToString());
            ChecksContext.Equal("命中新 mod 目录", newDir, result.Path);
            ChecksContext.Equal("策略=本地相对", RelocationStrategy.LocalRelative, result.Strategy);
        }
        finally
        {
            PlaysetChecks.TryDelete(fs, root);
        }
    }

    private static void CheckEmptyPath(IFileSystem fs, IAppLogger logger)
    {
        Console.WriteLine("[SteamLibraryPathRelocatorChecks] 空路径不抛、返回 WarnNoPath");
        var relocator = MakeRelocator(fs, logger);
        var roots = new RelocationRoots(Array.Empty<string>(), null, null, null);
        var result = relocator.TryRelocate(null, roots, null, null, ModContentKind.Directory);
        ChecksContext.Check("空路径 IsValid=false", !result.IsValid);
        ChecksContext.Equal("空路径 ReasonKey", ModLoadRules.WarnNoPath, result.ReasonKey);
        ChecksContext.Equal("空路径策略 None", RelocationStrategy.None, result.Strategy);
    }

    private static void CheckSnapshotInvalidate(IFileSystem fs, IAppLogger logger)
    {
        Console.WriteLine("[SteamLibraryPathRelocatorChecks] LibrarySnapshot.Invalidate 后重新探测");
        var calls = 0;
        var snapshot = new LibrarySnapshot(() =>
        {
            calls++;
            return Array.Empty<string>();
        });

        _ = snapshot.Value;
        _ = snapshot.Value;
        ChecksContext.Equal("命中缓存只探测一次", 1, calls);
        snapshot.Invalidate();
        _ = snapshot.Value;
        ChecksContext.Equal("失效后再探测一次", 2, calls);
    }

    private static void CheckLocalIdentityStable(IFileSystem fs, IAppLogger logger)
    {
        Console.WriteLine("[SteamLibraryPathRelocatorChecks] 本地 mod 换盘后身份不变");

        // 换盘时游戏文档目录的盘符也一起变：两个 GameInstallation 只有盘符不同。
        var gameF = PlaysetChecks.CreateGame(
            "victoria3",
            @"F:\install\Victoria 3",
            LoadFileFormat.ContentLoadV1_1,
            @"F:\Docs\Victoria 3",
            @"F:\install\Victoria 3\game\dlc",
            @"F:\Docs\Victoria 3\mod",
            AppIdInt);
        var gameE = PlaysetChecks.CreateGame(
            "victoria3",
            @"E:\install\Victoria 3",
            LoadFileFormat.ContentLoadV1_1,
            @"E:\Docs\Victoria 3",
            @"E:\install\Victoria 3\game\dlc",
            @"E:\Docs\Victoria 3\mod",
            AppIdInt);

        var keyOnF = ModIdentity.LocalIdentityKey(gameF, @"F:\Docs\Victoria 3\mod\mymod", "MyMod");
        var keyOnE = ModIdentity.LocalIdentityKey(gameE, @"E:\Docs\Victoria 3\mod\mymod", "MyMod");
        ChecksContext.Equal("换盘后本地身份一致", keyOnF, keyOnE);

        var otherName = ModIdentity.LocalIdentityKey(gameF, @"F:\Docs\Victoria 3\mod\mymod", "Other");
        ChecksContext.Check("改名后身份变化", !string.Equals(keyOnF, otherName, StringComparison.Ordinal));

        // 同 registry+steam 的两个 PlaySetMod 身份一致，路径不同也一致。
        var a = MakeMod(@"D:\x\mod\a", "123", "mod/ugc_123.mod");
        var b = MakeMod(@"F:\y\mod\a", "123", "mod/ugc_123.mod");
        ChecksContext.Equal("同 id 跨库身份一致", ModIdentity.Key(a), ModIdentity.Key(b));
    }

    private static void CheckLoadFileSkipsStalePath(IFileSystem fs, IAppLogger logger)
    {
        Console.WriteLine("[SteamLibraryPathRelocatorChecks] 加载文件不写旧盘路径（重定位失败的跳过）");
        var root = PlaysetChecks.CreateTempRoot(fs, "reloc-loadfile");
        try
        {
            var library = Path.Combine(root, "F-Library");
            var newDir = Path.Combine(library, "steamapps", "workshop", "content", AppId, WorkshopId);
            WriteDescriptor(fs, newDir, WorkshopId);
            fs.EnsureDirectory(Path.Combine(root, "Docs", "mod"));

            var game = PlaysetChecks.CreateGame(
                "victoria3",
                Path.Combine(root, "install"),
                LoadFileFormat.ContentLoadV1_1,
                Path.Combine(root, "Docs"),
                Path.Combine(root, "install", "game", "dlc"),
                Path.Combine(root, "Docs", "mod"),
                AppIdInt);

            var relocator = MakeRelocator(fs, logger, library);
            var goodMod = MakeMod(@"D:\app\Steam\steamapps\workshop\content\" + AppId + @"\" + WorkshopId, WorkshopId, "mod/ugc_" + WorkshopId + ".mod");
            var badMod = MakeMod(@"D:\gone\nowhere\gone_mod", null, string.Empty, name: "gone_mod");

            var plan = PlaySetEditor.BuildLoadFileContent(game, new[] { goodMod, badMod }, [], [], relocator);

            ChecksContext.Equal("只写一条目录型", 1, plan.Content.EnabledModDirPaths.Count);
            ChecksContext.Equal("写的是新库路径", newDir, plan.Content.EnabledModDirPaths[0]);
            ChecksContext.Check("不含旧盘路径", !plan.Content.EnabledModDirPaths.Any(p => p.Contains(@"D:\gone", StringComparison.OrdinalIgnoreCase)));
            ChecksContext.Equal("失效那条被跳过", 1, plan.Skipped.Count);
            ChecksContext.Equal("跳过的是 badMod", "gone_mod", plan.Skipped[0].Name);
        }
        finally
        {
            PlaysetChecks.TryDelete(fs, root);
        }
    }

    // ------------------------------------------------------------ helpers

    private static ModPathRelocator MakeRelocator(IFileSystem fs, IAppLogger logger, params string[] libraries)
    {
        var snapshot = new LibrarySnapshot(() => libraries);
        return new ModPathRelocator(fs, logger, () => snapshot);
    }

    private static void WriteDescriptor(IFileSystem fs, string directory, string workshopId)
    {
        fs.EnsureDirectory(directory);
        fs.WriteAllTextAtomic(
            Path.Combine(directory, "descriptor.mod"),
            "name=\"mod\"\nremote_file_id=\"" + workshopId + "\"\npath=\"\"\n");
    }

    private static void WriteMetadata(IFileSystem fs, string directory, string name)
    {
        var metadataDir = Path.Combine(directory, ".metadata");
        fs.EnsureDirectory(metadataDir);
        fs.WriteAllTextAtomic(Path.Combine(metadataDir, "metadata.json"), "{\"name\":\"" + name + "\"}");
    }

    private static PlaySetMod MakeMod(string dirPath, string? steamId, string registryId, string name = "mod_x") =>
        new(
            ModId: Guid.NewGuid(),
            Name: name,
            DirPath: dirPath,
            ArchivePath: null,
            GameRegistryId: registryId,
            ThumbnailPath: null,
            RequiredVersion: string.Empty,
            Status: "ready_to_play",
            Enabled: true,
            Position: 0,
            SteamId: steamId);


    private sealed class NullLogger : IAppLogger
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
