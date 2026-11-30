namespace PdxLauncher.App.Views;

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using PdxLauncher.App.Localization;
using PdxLauncher.App.ViewModels;
using Windows.ApplicationModel.DataTransfer;

/// <summary>MCP 新手引导子页；只展示本地状态与配置，不直接修改客户端文件。</summary>
public sealed partial class McpGuidePage : Page
{
    public McpGuidePage()
    {
        InitializeComponent();
        ViewModel = new McpGuideViewModel();
    }

    public Localizer L => Localizer.Instance;

    public McpGuideViewModel ViewModel { get; private set; }

    public event EventHandler<McpGuideNavigationResult>? NavigationRequested;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (e.Parameter is McpGuideNavigationRequest request)
        {
            ViewModel.Initialize(request);
        }
    }

    private void OnBackClick(object sender, RoutedEventArgs e) =>
        NavigationRequested?.Invoke(this, new McpGuideNavigationResult());

    private void OnCopyConfigClick(object sender, RoutedEventArgs e)
    {
        Copy(ViewModel.ConfigText);
        CopiedText.Text = L.ModstudioMcpDocsCopied;
    }

    private void OnCopyKeyClick(object sender, RoutedEventArgs e)
    {
        if (!ViewModel.HasAccessKey)
        {
            return;
        }

        Copy(ViewModel.AccessKeyText);
        CopiedText.Text = L.ModstudioMcpDocsCopied;
    }

    private static void Copy(string text)
    {
        var package = new DataPackage();
        package.SetText(text);
        Clipboard.SetContent(package);
    }
}
