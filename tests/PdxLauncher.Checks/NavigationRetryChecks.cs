namespace PdxLauncher.Checks;

using PdxLauncher.Core.Abstractions;

/// <summary>
/// 导航重入与重试的源码断言（D22）。
/// <para>
/// <c>Frame.Navigate</c> 返回 false 只在真机上偶发（同一帧内上一次导航还没走完），
/// 控制台测不到；但把「重入排队」「下一帧重试一次」「CurrentTag 只在成功时更新」
/// 写丢，是重排代码时很容易发生的回归，所以用源码契约钉住。
/// </para>
/// </summary>
public static class NavigationRetryChecks
{
    public static int Run(IFileSystem fs)
    {
        ArgumentNullException.ThrowIfNull(fs);
        var before = ChecksContext.Failures;

        var path = Path.Combine(
            FindWorkspaceRoot(),
            "src",
            "PdxLauncher.App",
            "Services",
            "NavigationService.cs");
        if (!ChecksContext.Check("导航重试: NavigationService.cs 存在", File.Exists(path), path))
        {
            return 1;
        }

        var source = File.ReadAllText(path);

        ChecksContext.Check(
            "导航重试: 有重入闸",
            source.Contains("_navigating", StringComparison.Ordinal)
                && source.Contains("_pending", StringComparison.Ordinal));
        ChecksContext.Check(
            "导航重试: 重入时只保留最新请求",
            source.Contains("PendingNavigation", StringComparison.Ordinal)
                && source.Contains("_pending = new PendingNavigation", StringComparison.Ordinal));
        ChecksContext.Check(
            "导航重试: 失败后下一帧重试",
            source.Contains("DispatcherQueuePriority.Low", StringComparison.Ordinal)
                && source.Contains("_retryScheduled", StringComparison.Ordinal));
        ChecksContext.Check(
            "导航重试: 最多重试两次后放弃",
            source.Contains("MaxRetryAttempts", StringComparison.Ordinal)
                && source.Contains("attempt >= MaxRetryAttempts", StringComparison.Ordinal));
        // 只看 DrainPending 方法体：字符串在 ScheduleRetry 里也有，整篇搜索会「假绿」。
        var drainStart = source.IndexOf("private void DrainPending()", StringComparison.Ordinal);
        var drainEnd = drainStart >= 0
            ? source.IndexOf("private readonly record struct PendingNavigation", drainStart, StringComparison.Ordinal)
            : -1;
        var drainBody = drainStart >= 0 && drainEnd > drainStart ? source[drainStart..drainEnd] : string.Empty;
        ChecksContext.Check("导航重试: 找得到 DrainPending 方法体", drainBody.Length > 0);
        ChecksContext.Check(
            "导航重试: DrainPending 不再同步重入",
            drainBody.Contains("_retryScheduled || _pending is not", StringComparison.Ordinal)
                && drainBody.Contains("DispatcherQueuePriority.Low", StringComparison.Ordinal)
                && drainBody.Contains("() => NavigateCore(pending.Tag, pending.Parameter, pending.Attempt, pending.IsTopLevel)", StringComparison.Ordinal));
        ChecksContext.Check(
            "导航重试: 同页短路也会让旧重试失效",
            source.IndexOf("var version = unchecked(++_requestVersion);", StringComparison.Ordinal)
                < source.IndexOf("string.Equals(CurrentTag, tag", StringComparison.Ordinal));
        ChecksContext.Check(
            "导航重试: 旧代号的重试会放弃",
            source.Contains("version != _requestVersion", StringComparison.Ordinal));
        ChecksContext.Check(
            "导航重试: CurrentTag 只在成功时更新",
            source.Contains("if (navigated)", StringComparison.Ordinal)
                && source.Contains("CurrentTag = tag;", StringComparison.Ordinal));
        ChecksContext.Check(
            "导航重试: 失败日志写明安排了重试",
            source.Contains("安排下一帧重试", StringComparison.Ordinal));

        CheckTopLevelBackStack(source);

        return ChecksContext.Failures == before ? 0 : 1;
    }

    /// <summary>
    /// P3：侧栏一级导航清空回退栈。
    /// 全仓没有任何 <c>Frame.GoBack</c>，回退栈只会累积页面实例；但只清「一级页」、子页保持原样，
    /// 所以这里同时钉住三件事：清栈发生在成功导航之后、判定来自显式集合而不是 Tag 前缀、
    /// 一级页集合里不含子页 Tag。删掉清栈调用、改成前缀匹配、或把子页塞进集合都会红。
    /// </summary>
    private static void CheckTopLevelBackStack(string source)
    {
        ChecksContext.Check(
            "一级导航: 有显式清空回退栈的调用",
            source.Contains("Frame?.BackStack.Clear()", StringComparison.Ordinal));
        ChecksContext.Check(
            "一级导航: 清栈只在导航成功后执行",
            source.IndexOf("CurrentTag = tag;", StringComparison.Ordinal) >= 0
                && source.IndexOf("CurrentTag = tag;", StringComparison.Ordinal)
                    < source.LastIndexOf("ClearBackStackForTopLevel();", StringComparison.Ordinal));
        ChecksContext.Check(
            "一级导航: 判定用固定 Tag 集合而不是前缀",
            source.Contains("private static readonly HashSet<string> TopLevelTags", StringComparison.Ordinal)
                && !source.Contains("TagPrefix", StringComparison.Ordinal));

        // 子页绝不能出现在一级页集合里；按「定义在集合字面量里」检查。
        var setStart = source.IndexOf("TopLevelTags = new", StringComparison.Ordinal);
        var setEnd = setStart >= 0 ? source.IndexOf("};", setStart, StringComparison.Ordinal) : -1;
        var setBody = setStart >= 0 && setEnd > setStart ? source[setStart..setEnd] : string.Empty;
        ChecksContext.Check("一级导航: 找得到一级页集合", setBody.Length > 0);
        foreach (var subpage in new[] { "WorkshopDetailTag", "AddModsTag", "SaveBackupsTag", "McpKeyEditorTag", "McpGuideTag", "ModEditorTag" })
        {
            ChecksContext.Check(
                "一级导航: 子页 " + subpage + " 不在一级页集合里",
                !setBody.Contains(subpage, StringComparison.Ordinal));
        }

        ChecksContext.Check(
            "一级导航: 一级页集合至少含播放集 / 成就 / 存档",
            setBody.Contains("PlaySetsTag", StringComparison.Ordinal)
                && setBody.Contains("AchievementsTag", StringComparison.Ordinal)
                && setBody.Contains("SavesTag", StringComparison.Ordinal));
    }

    private static string FindWorkspaceRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "PdxLauncher.sln")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName
            ?? throw new InvalidOperationException("找不到仓库根（PdxLauncher.sln）");
    }
}
