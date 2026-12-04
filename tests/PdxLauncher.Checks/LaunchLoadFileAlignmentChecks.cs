namespace PdxLauncher.Checks;

using PdxLauncher.App.Services;
using PdxLauncher.Core.Abstractions;
using PdxLauncher.Core.Contracts;
using PdxLauncher.Core.LoadFiles;
using PdxLauncher.Core.Playsets;

/// <summary>
/// 启动前「加载文件对齐」自检：行为上验证旧盘路径会被期望内容比对出来，
/// 源码契约上钉住对齐已接到全部启动入口且只写差异。
/// </summary>
public static class LaunchLoadFileAlignmentChecks
{
    public static int Run(IFileSystem fs)
    {
        ArgumentNullException.ThrowIfNull(fs);
        var before = ChecksContext.Failures;
        var root = FindWorkspaceRoot();

        CheckCompareDetectsStalePath(fs, root);
        CheckWiring(root);

        return ChecksContext.Failures == before ? 0 : 1;
    }

    /// <summary>旧盘路径的加载文件与重算内容比对必须有差异，写入期望值后差异归零。</summary>
    private static void CheckCompareDetectsStalePath(IFileSystem fs, string root)
    {
        Console.WriteLine("[LaunchLoadFileAlignmentChecks] 旧盘路径被比对出来，写入后归零");
        var temp = PlaysetChecks.CreateTempRoot(fs, "align-loadfile");
        try
        {
            var game = PlaysetChecks.CreateGame(
                "victoria3",
                Path.Combine(temp, "steamapps", "common", "Victoria 3"),
                LoadFileFormat.ContentLoadV1_1,
                temp,
                Path.Combine(temp, "game", "dlc"),
                Path.Combine(temp, "mod"),
                529340);

            var stale = new LoadFileContent(
                [], [], [],
                [@"D:\app\Steam\steamapps\workshop\content\529340\111"],
                [], []);
            var expected = new LoadFileContent(
                [], [], [],
                [@"F:\SteamLibrary\steamapps\workshop\content\529340\111"],
                [], []);

            var writer = new LoadFileWriter(fs, new NullLogger());
            writer.WriteAsync(game, stale, CancellationToken.None).GetAwaiter().GetResult();
            var actual = writer.ReadAsync(game, CancellationToken.None).GetAwaiter().GetResult();
            var diffs = PlaySetEditor.CompareContent(game, expected, actual);
            ChecksContext.Check("旧盘路径被比对为差异", diffs.Count > 0, string.Join("; ", diffs));

            writer.WriteAsync(game, expected, CancellationToken.None).GetAwaiter().GetResult();
            var after = writer.ReadAsync(game, CancellationToken.None).GetAwaiter().GetResult();
            ChecksContext.Equal("写入期望值后差异归零", 0, PlaySetEditor.CompareContent(game, expected, after).Count);
        }
        finally
        {
            PlaysetChecks.TryDelete(fs, temp);
        }
    }

    /// <summary>源码契约：对齐接到启动咽喉、先对账后对齐、有差异才写。</summary>
    private static void CheckWiring(string root)
    {
        Console.WriteLine("[LaunchLoadFileAlignmentChecks] 启动入口接线与幂等契约");
        var services = Read(root, "src", "PdxLauncher.App", "Services", "AppServices.cs");
        var writer = Read(root, "src", "PdxLauncher.App", "Services", "ActivePlaySetLoadFileWriter.cs");

        ChecksContext.Check(
            "启动请求构造里先做路径对齐",
            services.Contains("AlignPathsBeforeLaunchAsync(game, cancellationToken)", StringComparison.Ordinal));
        ChecksContext.Check(
            "对齐先跑库对账",
            services.IndexOf("RunAsync(game, PdxLauncher.Core.Playsets.PathReconcileScope.ActivePlaySet", StringComparison.Ordinal)
                < services.IndexOf("EnsureAlignedAsync(game, cancellationToken)", StringComparison.Ordinal));
        ChecksContext.Check(
            "EnsureAlignedAsync 只在有差异时写",
            writer.Contains("if (diffs.Count == 0)", StringComparison.Ordinal)
                && writer.Contains("return AppResult<int>.Ok(0);", StringComparison.Ordinal)
                && writer.Contains("CompareContent(game, expected, actual)", StringComparison.Ordinal));
        ChecksContext.Check(
            "对齐失败不阻断启动",
            services.Contains("Logger.Warn(\"启动前路径对齐失败，继续启动", StringComparison.Ordinal));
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

    private sealed class NullLogger : IAppLogger
    {
        public void Info(string message) { }
        public void Warn(string message) { }
        public void Error(string message, Exception? exception = null) { }
    }
}
