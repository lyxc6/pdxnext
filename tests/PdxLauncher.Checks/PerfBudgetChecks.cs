namespace PdxLauncher.Checks;

using System.Text.Json;

using PdxLauncher.Core.Abstractions;

/// <summary>
/// 交互性能阈值与基线的自检：<c>scripts/perf-budgets.json</c> 必须可解析、必需键齐全、
/// 门禁类型合法，且与本项目红线（AGENTS.md §4.8）一致。
/// <para>
/// 为什么需要它：阈值过去分散在 AGENTS / AGENT-WORKFLOW / DEVELOPMENT / 测量脚本四处，
/// 同一指标出现 500/800ms 三套口径。现在 JSON 是唯一来源，文档引用它；把阈值改成
/// 800 这类漂移必须让自检直接失败，而不是等下一次性能回归才发现。
/// </para>
/// </summary>
public static class PerfBudgetChecks
{
    private const double NavMaxFrameMs = 500;
    private const double ScrollP95FrameMs = 33.3;
    private const double GenerateItemsMaxMs = 150;
    private const double GcSuspensionMaxMs = 20;

    public static int Run(IFileSystem fileSystem)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);

        var before = ChecksContext.Failures;

        var root = FindRepositoryRoot();
        if (!ChecksContext.Check("性能阈值: 找到仓库根", root is not null, root ?? "未找到"))
        {
            return 1;
        }

        var jsonPath = Path.Combine(root!, "scripts", "perf-budgets.json");
        if (!ChecksContext.Check("性能阈值: perf-budgets.json 存在", File.Exists(jsonPath), jsonPath))
        {
            return 1;
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(File.ReadAllText(jsonPath));
        }
        catch (JsonException ex)
        {
            ChecksContext.Check("性能阈值: JSON 可解析", false, ex.Message);
            return 1;
        }

        using (doc)
        {
            CheckGates(doc.RootElement);
        }

        CheckDocumentedBudgets(root!);

        return ChecksContext.Failures == before ? 0 : 1;
    }

    // ------------------------------------------------------------ JSON 结构与数值

    private static void CheckGates(JsonElement root)
    {
        ChecksContext.Equal("性能阈值: schemaVersion 是 1", 1, root.GetProperty("schemaVersion").GetInt32());

        var gates = root.GetProperty("gates");
        CheckGate(gates, "navMaxFrameMs", NavMaxFrameMs, "hard");
        CheckGate(gates, "scrollP95FrameMs", ScrollP95FrameMs, "hard");
        CheckGate(gates, "generateItemsMaxMs", GenerateItemsMaxMs, "report");
        CheckGate(gates, "gcSuspensionMaxMs", GcSuspensionMaxMs, "report");

        var p95 = root.GetProperty("p95").GetProperty("algorithm").GetString();
        ChecksContext.Equal("性能阈值: p95 用 nearest-rank", "nearest-rank", p95);

        var env = root.GetProperty("environment");
        ChecksContext.Check(
            "性能阈值: 记录基线 Windows build",
            env.TryGetProperty("minWindowsBuild", out var build) && build.GetInt32() >= 26100,
            build.ValueKind == JsonValueKind.Number ? build.GetInt32().ToString() : "缺失");
    }

    private static void CheckGate(JsonElement gates, string name, double expected, string expectedMode)
    {
        if (!gates.TryGetProperty(name, out var gate))
        {
            ChecksContext.Check("性能阈值: 存在 " + name, false, "缺失");
            return;
        }

        var value = gate.GetProperty("value").GetDouble();
        var mode = gate.GetProperty("mode").GetString();

        ChecksContext.Equal("性能阈值: " + name + " 数值", expected, value);
        ChecksContext.Equal("性能阈值: " + name + " 门禁类型", expectedMode, mode);
        ChecksContext.Check(
            "性能阈值: " + name + " 有说明",
            !string.IsNullOrWhiteSpace(gate.GetProperty("description").GetString()),
            name);
    }

    // ------------------------------------------------------------ 文档与 JSON 不分叉

    /// <summary>
    /// AGENTS.md 是红线原文；它必须仍然写着 ≤ 500 / ≤ 33 / ≤ 150，
    /// 否则说明文档与 perf-budgets.json 已经分叉（历史上就是这样漂成三套的）。
    /// </summary>
    private static void CheckDocumentedBudgets(string root)
    {
        var agents = ReadRepositoryFile(root, "AGENTS.md");
        if (ChecksContext.Check("性能阈值: 找到 AGENTS.md", agents is not null, "AGENTS.md"))
        {
            ChecksContext.Check(
                "性能阈值: AGENTS.md 仍写一级导航 ≤ 500 ms",
                agents!.Contains("≤ 500 ms", StringComparison.Ordinal),
                "红线原文是否被改动");
            ChecksContext.Check(
                "性能阈值: AGENTS.md 仍写滚动 p95 ≤ 33 ms",
                agents.Contains("p95 严守 ≤ 33 ms", StringComparison.Ordinal),
                "红线原文是否被改动");
            ChecksContext.Check(
                "性能阈值: AGENTS.md 仍写 GenerateItems ≤ 150 ms",
                agents.Contains("GenerateItems", StringComparison.Ordinal)
                    && agents.Contains("≤ 150 ms", StringComparison.Ordinal),
                "红线原文是否被改动");
        }

        var workflow = ReadRepositoryFile(root, "docs", "AGENT-WORKFLOW.md");
        if (ChecksContext.Check("性能阈值: 找到 docs/AGENT-WORKFLOW.md", workflow is not null, "AGENT-WORKFLOW.md"))
        {
            ChecksContext.Check(
                "性能阈值: AGENT-WORKFLOW 指向 perf-budgets.json",
                workflow!.Contains("perf-budgets.json", StringComparison.Ordinal),
                "§5.2 是否引用唯一阈值来源");
            ChecksContext.Check(
                "性能阈值: AGENT-WORKFLOW 要求 PERF_RESULT",
                workflow.Contains("PERF_RESULT", StringComparison.Ordinal),
                "§5.2 是否要求机读结果");
        }

        var report = ReadRepositoryFile(root, "scripts", "perf-report.ps1");
        if (ChecksContext.Check("性能阈值: 找到 scripts/perf-report.ps1", report is not null, "perf-report.ps1"))
        {
            ChecksContext.Check(
                "性能阈值: perf-report 输出 PERF_RESULT",
                report!.Contains("PERF_RESULT=", StringComparison.Ordinal),
                "是否产出机读结果");
            ChecksContext.Check(
                "性能阈值: perf-report 不写死 500/800 阈值",
                !report.Contains("800", StringComparison.Ordinal),
                "阈值应只来自 perf-budgets.json");
            ChecksContext.Check(
                "性能阈值: perf-report 用 nearest-rank",
                report.Contains("Ceiling", StringComparison.Ordinal)
                    && report.Contains("0.95", StringComparison.Ordinal),
                "p95 公式");
        }

        var measure = ReadRepositoryFile(root, "scripts", "measure-interaction.ps1");
        if (ChecksContext.Check("性能阈值: 找到 scripts/measure-interaction.ps1", measure is not null, "measure-interaction.ps1"))
        {
            ChecksContext.Check(
                "性能阈值: 测量脚本修掉了旧列表 id",
                !measure!.Contains("listActiveMods", StringComparison.Ordinal)
                    && !measure.Contains("listModLibrary", StringComparison.Ordinal),
                "应使用 lstMods / lstModLibrary");
            ChecksContext.Check(
                "性能阈值: 测量脚本调用 perf-report",
                measure.Contains("perf-report.ps1", StringComparison.Ordinal),
                "指标计算是否交给统一计算器");
        }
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

    private static string? ReadRepositoryFile(string root, params string[] relative)
    {
        var path = Path.Combine(new[] { root }.Concat(relative).ToArray());
        return File.Exists(path) ? File.ReadAllText(path) : null;
    }
}
