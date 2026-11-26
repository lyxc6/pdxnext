namespace PdxLauncher.App.Services;

using Microsoft.UI.Xaml;
using Microsoft.UI.Text;
using Windows.UI.Text;

/// <summary>条件行的视觉映射：缩进 16 DIP/层，分组标题加粗。</summary>
public static class XamlConditionLine
{
    public static Thickness Indent(int depth) => new(depth * 16, 0, 0, 0);

    public static FontWeight Weight(bool isHeader) => isHeader ? FontWeights.SemiBold : FontWeights.Normal;
}
