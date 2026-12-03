namespace PdxLauncher.Checks;

using PdxLauncher.Core.Abstractions;

/// <summary>
/// 播放集页「打开详情页」导航接线自检：页面抛 DetailRequested，外壳挂到已有的
/// OnWorkshopDetailRequested，返回目标用 PlaySetsTag；断线时详情子页会回错页面。
/// </summary>
public static class PlaySetDetailNavChecks
{
    public static int Run(IFileSystem fs)
    {
        ArgumentNullException.ThrowIfNull(fs);
        var before = ChecksContext.Failures;

        var root = FindRepositoryRoot();
        if (root is null)
        {
            ChecksContext.Check("找到仓库根目录（version.props）", false);
            return 1;
        }

        var main = Read(root, "src", "PdxLauncher.App", "MainWindow.xaml.cs");
        var pageCode = Read(root, "src", "PdxLauncher.App", "Views", "ModsPage.xaml.cs");
        var vm = Read(root, "src", "PdxLauncher.App", "ViewModels", "ModsViewModel.cs");

        ChecksContext.Check("播放集详情导航: 页面声明 DetailRequested 事件",
            pageCode.Contains("event EventHandler<WorkshopDetailNavigationRequest>? DetailRequested", StringComparison.Ordinal));
        ChecksContext.Check("播放集详情导航: 外壳挂接 DetailRequested",
            main.Contains("modsPage.DetailRequested += OnWorkshopDetailRequested", StringComparison.Ordinal));
        ChecksContext.Check("播放集详情导航: 外壳退订 DetailRequested",
            main.Contains("modsPage.DetailRequested -= OnWorkshopDetailRequested", StringComparison.Ordinal));
        ChecksContext.Check("播放集详情导航: 详情请求返回播放集页",
            pageCode.Contains("new WorkshopDetailNavigationRequest(detailRow, NavigationService.PlaySetsTag)", StringComparison.Ordinal));
        ChecksContext.Check("播放集详情导航: ViewModel 为两种行提供详情行构造",
            vm.Contains("CreateDetailRow(ModRowViewModel row)", StringComparison.Ordinal)
                && vm.Contains("CreateDetailRow(AddModRowViewModel row)", StringComparison.Ordinal));

        return ChecksContext.Failures == before ? 0 : 1;
    }

    private static string? FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "version.props")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        return null;
    }

    private static string Read(string root, params string[] segments)
    {
        var path = Path.Combine(root, Path.Combine(segments));
        if (File.Exists(path))
        {
            return File.ReadAllText(path);
        }

        ChecksContext.Check("文件存在: " + string.Join('/', segments), false, path);
        return string.Empty;
    }
}
