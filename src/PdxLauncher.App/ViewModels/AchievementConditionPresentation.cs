namespace PdxLauncher.App.ViewModels;

using System.Text;

using PdxLauncher.Achievements;
using PdxLauncher.Core.Contracts;
using PdxLauncher.App.Localization;

/// <summary>
/// 成就条件的展示映射。只产出字符串和分组模型，自检工程不需要 WinUI 即可覆盖。
/// </summary>
public sealed class AchievementConditionPresentation
{
    private readonly AchievementEntry _entry;

    public AchievementConditionPresentation(AchievementEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        _entry = entry;
    }

    public bool HasData => _entry.Condition is { HasData: true };

    public bool HasReadableConditions => _entry.Condition is { HasReadableConditions: true };

    public AchievementConditionStatus Status => _entry.Condition?.Status ?? AchievementConditionStatus.Missing;

    public bool ShowOfficialHint => _entry.Condition is { IsOfficialHint: true, Summary.Length: > 0 };

    public string SummaryText => _entry.Condition?.Summary ?? string.Empty;

    public string UnlockText => NormalizeScript(_entry.Condition?.UnlockScript);

    public string PossibleText => NormalizeScript(_entry.Condition?.PossibleScript);

    public string SourceText => _entry.Condition?.SourceFile ?? string.Empty;

    public IReadOnlyList<AchievementConditionDisplayLine> Requirements =>
        BuildLines(
            _entry.Condition?.Requirements ?? [],
            Localizer.Instance.T(Keys.AchievementsConditionAnyOf),
            Localizer.Instance.T(Keys.AchievementsConditionAllOf),
            Localizer.Instance.T(Keys.AchievementsConditionNoneOf),
            Localizer.Instance.T(Keys.AchievementsConditionTooMany));

    public IReadOnlyList<AchievementConditionDisplayLine> Restrictions =>
        BuildLines(
            _entry.Condition?.Restrictions ?? [],
            Localizer.Instance.T(Keys.AchievementsConditionAnyOf),
            Localizer.Instance.T(Keys.AchievementsConditionAllOf),
            Localizer.Instance.T(Keys.AchievementsConditionNoneOf),
            Localizer.Instance.T(Keys.AchievementsConditionTooMany));

    public string ToggleAutomationId => "btnAchievementCondition_" + _entry.Id;

    public string DetailsAutomationId => "pnlAchievementCondition_" + _entry.Id;

    public string SummaryAutomationId => "txtAchievementConditionHint_" + _entry.Id;

    public string UnlockAutomationId => "txtAchievementConditionUnlock_" + _entry.Id;

    public string PossibleAutomationId => "txtAchievementConditionPossible_" + _entry.Id;

    public string SourceAutomationId => "txtAchievementConditionSource_" + _entry.Id;

    public string NoDataAutomationId => "txtAchievementConditionEmpty_" + _entry.Id;

    private static IReadOnlyList<AchievementConditionDisplayLine> BuildLines(
        IReadOnlyList<AchievementConditionLine> source,
        string anyOf,
        string allOf,
        string noneOf,
        string tooMany)
    {
        var rows = new List<AchievementConditionDisplayLine>(source.Count);
        foreach (var line in source)
        {
            var text = line.Kind switch
            {
                AchievementConditionLineKind.AnyOf => anyOf,
                AchievementConditionLineKind.AllOf => allOf,
                AchievementConditionLineKind.NoneOf => noneOf,
                AchievementConditionLineKind.TooMany => tooMany,
                _ => line.Text,
            };
            rows.Add(new AchievementConditionDisplayLine(text, line.Depth, line.IsHeader));
        }

        return rows;
    }

    /// <summary>
    /// 技术详情里的原文只做展示归一化：制表符转 4 空格、去掉每行公共缩进、去尾空白。
    /// 不改脚本内容，但避免 CK3 的 tab 缩进在等宽字体下错位成「一行两段」。
    /// </summary>
    private static string NormalizeScript(string? script)
    {
        if (string.IsNullOrWhiteSpace(script))
        {
            return string.Empty;
        }

        var lines = script
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace("\t", "    ", StringComparison.Ordinal)
            .Split('\n');
        var common = int.MaxValue;
        foreach (var line in lines)
        {
            if (line.Trim().Length == 0)
            {
                continue;
            }

            common = Math.Min(common, line.Length - line.TrimStart(' ').Length);
        }

        if (common is int.MaxValue or <= 0)
        {
            common = 0;
        }

        var builder = new StringBuilder(lines.Length * 8);
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (line.Length >= common)
            {
                line = line[common..];
            }

            builder.Append(line.TrimEnd());
            if (i < lines.Length - 1)
            {
                builder.Append('\n');
            }
        }

        return builder.ToString().Trim();
    }
}

/// <summary>一行条件在界面上的渲染信息。</summary>
/// <param name="Text">正文或分组标题。</param>
/// <param name="Text">正文；标题行为空。</param>
/// <param name="Depth">缩进层级。</param>
/// <param name="IsHeader">是否为分组标题。</param>
public sealed record AchievementConditionDisplayLine(
    string Text,
    int Depth,
    bool IsHeader);
