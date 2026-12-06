namespace PdxLauncher.App.Services;

using PdxLauncher.App.Localization;

/// <summary>设置页 MCP 密钥列表的按钮文案。DataTemplate 里不能写 <c>L.*</c>（x:Bind 根是数据对象）。</summary>
public static class McpPlanText
{
    /// <summary>DataTemplate 里的「编辑」按钮文案。</summary>
    public static string EditText() => Localizer.Instance.SettingsMcpKeyEdit;

    /// <summary>DataTemplate 里的「轮换」按钮文案。</summary>
    public static string RotateText() => Localizer.Instance.SettingsMcpRotateKey;

    /// <summary>DataTemplate 里的「删除」按钮文案。</summary>
    public static string DeleteText() => Localizer.Instance.SettingsMcpDeleteKey;
}
