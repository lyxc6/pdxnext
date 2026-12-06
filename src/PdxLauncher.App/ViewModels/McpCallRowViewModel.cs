namespace PdxLauncher.App.ViewModels;

using PdxLauncher.App.Localization;
using PdxLauncher.App.Services;
using PdxLauncher.Core.Mcp;

/// <summary>
/// 「最近调用」列表的一行：本地化工具名 + 等宽原始工具名 + 「时间 · 耗时 · 结果」。
/// <para>
/// 做成行视图模型而不是在 <c>DataTemplate</c> 里调静态函数，是为了让切语言时行文本当场刷新：
/// <see cref="LocalizedObservableObject"/> 会在 <c>Localizer.Apply</c> 后重发属性通知，
/// 静态函数的求值结果则不会重算。行 VM 只读，不持有库连接。
/// </para>
/// </summary>
public sealed class McpCallRowViewModel : LocalizedObservableObject
{
    private readonly McpCallHistoryEntry _entry;

    public McpCallRowViewModel(McpCallHistoryEntry entry) =>
        _entry = entry ?? throw new ArgumentNullException(nameof(entry));

    /// <summary>库里的原始工具名（ASCII 机器标识，筛选与导出都以它为准）。</summary>
    public string ToolName => _entry.ToolName;

    /// <summary>当前语言的工具短名；目录里没有这个名字时为空串。</summary>
    public string ToolTitle => McpToolNameText.Text(_entry.ToolName);

    /// <summary>没有本地化名时只显示原始名，不重复同一个字符串两遍。</summary>
    public bool HasToolTitle => McpToolNameText.HasText(_entry.ToolName);

    /// <summary>「21:50:32 · 4 ms · 成功」，与导出 JSON 的字符口径一致。</summary>
    public string Detail => McpCallText.Format(_entry.StartedUtc, _entry.DurationMs, _entry.Outcome);
}
