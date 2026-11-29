namespace PdxLauncher.Achievements;

/// <summary>条件解析的可信度：界面据此决定显示可读条件、技术详情还是明确缺失原因。</summary>
public enum AchievementConditionStatus
{
    /// <summary>找不到成就脚本，或脚本块与成就无法精确匹配。</summary>
    Missing = 0,

    /// <summary>命中了脚本块，但没有任何一条条件能精确翻成可读文本。</summary>
    ScriptOnly = 1,

    /// <summary>一部分条件已可读，另一部分仍只能看脚本原文。</summary>
    PartiallyReadable = 2,

    /// <summary>命中的条件都能精确映射成可读文本。</summary>
    Readable = 3,
}

/// <summary>条件行的类型：叶子条件带正文，分组标题由界面按语言取文案。</summary>
public enum AchievementConditionLineKind
{
    /// <summary>一条可读条件。</summary>
    Text = 0,

    /// <summary>「满足其中任意一项」。</summary>
    AnyOf = 1,

    /// <summary>「同时满足以下全部」。</summary>
    AllOf = 2,

    /// <summary>「不满足以下条件」。</summary>
    NoneOf = 3,

    /// <summary>条件太多，默认区只展示前面几条，完整内容在技术详情。</summary>
    TooMany = 4,

    /// <summary>作用域标题（例如「信仰」「宗族」）。</summary>
    Scope = 5,
}

/// <summary>条件详情里的一行。只带展示所需字段，不暴露脚本 AST。</summary>
/// <param name="Text">已经清理本地化标记的可读文本；分组行可以为空。</param>
/// <param name="Depth">层级；0 是顶层条件，1 是分组内条件。</param>
/// <param name="Kind">行类型；决定界面是否按本地化文案渲染标题。</param>
public sealed record AchievementConditionLine(
    string Text,
    int Depth = 0,
    AchievementConditionLineKind Kind = AchievementConditionLineKind.Text)
{
    /// <summary>是否为分组标题。</summary>
    public bool IsHeader => Kind is not AchievementConditionLineKind.Text;
}

/// <summary>
/// 成就脚本中的完成条件。展示层只消费这份不可变契约：
/// 官方提示优先，可读条件其次，原始脚本只作为技术详情。
/// </summary>
/// <param name="Summary">成就内部提示词（已剥掉本地化标记），没有时为空。</param>
/// <param name="Requirements">从 happened 精确映射出的可读条件。</param>
/// <param name="Restrictions">从 possible 精确映射出的限制条件。</param>
/// <param name="UnlockScript">happened 块原文（已清洗并限量）。</param>
/// <param name="PossibleScript">possible 块原文（已清洗并限量）。</param>
/// <param name="SourceFile">命中的成就脚本文件，相对游戏安装根；没命中时为空。</param>
/// <param name="IsOfficialHint">Summary 是否来自游戏本地化提示词。</param>
/// <param name="Status">条件可读程度。</param>
public sealed record AchievementConditionInfo(
    string Summary,
    IReadOnlyList<AchievementConditionLine> Requirements,
    IReadOnlyList<AchievementConditionLine> Restrictions,
    string UnlockScript,
    string PossibleScript,
    string SourceFile,
    bool IsOfficialHint,
    AchievementConditionStatus Status)
{
    /// <summary>是否存在可展示的条件数据。</summary>
    public bool HasData => Status != AchievementConditionStatus.Missing;

    /// <summary>是否有至少一条可直接展示的条件文本。</summary>
    public bool HasReadableConditions => Requirements.Count > 0 || Restrictions.Count > 0;

    /// <summary>没有任何条件数据时的共享空实例。</summary>
    public static AchievementConditionInfo Empty { get; } = new(
        string.Empty,
        [],
        [],
        string.Empty,
        string.Empty,
        string.Empty,
        false,
        AchievementConditionStatus.Missing);
}
