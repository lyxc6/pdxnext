namespace PdxLauncher.Checks;

using PdxLauncher.Core.Abstractions;

/// <summary>
/// 「重定位不再被绕过」源码契约自检：两条写入口都持有 relocator，
/// 且生产代码确实调用了 LibrarySnapshot.Invalidate（之前只有测试调用）。
/// </summary>
public static class RelocationWiringChecks
{
    public static int Run(IFileSystem fs)
    {
        ArgumentNullException.ThrowIfNull(fs);
        var before = ChecksContext.Failures;
        var root = FindWorkspaceRoot();

        var quickAdd = Read(root, "src", "PdxLauncher.App", "Services", "QuickAddToActivePlaySetService.cs");
        var page = Read(root, "src", "PdxLauncher.App", "Views", "ModLibraryPage.xaml.cs");
        var projector = Read(root, "src", "PdxLauncher.Core", "Playsets", "LauncherDbProjector.cs");
        var app = Read(root, "src", "PdxLauncher.App", "App.xaml.cs");
        var appServices = Read(root, "src", "PdxLauncher.App", "Services", "AppServices.cs");

        ChecksContext.Check(
            "快捷添加持有 ModPathRelocator",
            quickAdd.Contains("private readonly ModPathRelocator? _pathRelocator", StringComparison.Ordinal)
                && quickAdd.Contains("new PlaySetEditor(_playSets, _loadFiles, _logger, _pathRelocator)", StringComparison.Ordinal));
        ChecksContext.Check(
            "快捷添加在 UI 构造点注入共享 relocator",
            page.Contains("AppServices.PathRelocator));", StringComparison.Ordinal));

        ChecksContext.Check(
            "投射器持有 ModPathRelocator",
            projector.Contains("private readonly ModPathRelocator? _pathRelocator", StringComparison.Ordinal)
                && projector.Contains("_pathRelocator.TryRelocate(dirPath, roots", StringComparison.Ordinal));
        ChecksContext.Check(
            "投射器在启动装配时拿到共享 relocator",
            app.Contains("new LauncherDbProjector(fileSystem, sqlitePlaySets, ownPlaySets, database, logger, pathRelocator)", StringComparison.Ordinal));

        ChecksContext.Check(
            "生产代码调用 LibrarySnapshot.Invalidate",
            appServices.Contains("LibrarySnapshot.Invalidate();", StringComparison.Ordinal));

        var reconciler = Read(root, "src", "PdxLauncher.Core", "Playsets", "ModPathReconciler.cs");
        var startup = Read(root, "src", "PdxLauncher.App", "App.xaml.cs");
        ChecksContext.Check(
            "对账器从原始仓储读（不被 Router 读边界遮蔽）",
            reconciler.Contains("Func<GameInstallation, IPlaySetRepository>? rawRead = null", StringComparison.Ordinal)
                && reconciler.Contains("_rawRead(game).GetModLibraryAsync", StringComparison.Ordinal));
        ChecksContext.Check(
            "启动装配把 Router.RawFor 注入对账器",
            startup.Contains("playSets.RawFor", StringComparison.Ordinal));

        return ChecksContext.Failures == before ? 0 : 1;
    }

    private static string Read(string root, params string[] parts) => File.ReadAllText(Path.Combine([root, .. parts]));

    private static string FindWorkspaceRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "tests", "fixtures")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }
        return Directory.GetCurrentDirectory();
    }
}
