namespace PdxLauncher.App.ViewModels;

using System.ComponentModel;
using PdxLauncher.Core.Mcp;

/// <summary>MCP 新手引导的轻量状态：客户端选择、配置路径和安全配置片段。</summary>
public sealed class McpGuideViewModel : INotifyPropertyChanged
{
    private string _exePath = string.Empty;
    private string _dataRoot = string.Empty;
    private bool _enabled = true;
    private McpCreatedAccessKey? _selectedKey;
    private int _clientIndex;

    public event PropertyChangedEventHandler? PropertyChanged;

    public IReadOnlyList<McpClientDescriptor> Clients { get; } = McpClientCatalog.All;

    public int ClientIndex
    {
        get => _clientIndex;
        set
        {
            var next = Math.Clamp(value, 0, Clients.Count - 1);
            if (_clientIndex == next)
            {
                return;
            }

            _clientIndex = next;
            RefreshConfig();
        }
    }

    public McpClientDescriptor SelectedClient => Clients[Math.Clamp(_clientIndex, 0, Clients.Count - 1)];

    public string ConfigText { get; private set; } = string.Empty;

    public string FormatText => SelectedClient.Format == McpClientConfigFormat.Toml ? "TOML" : "JSON";

    public string UserConfigPath => SelectedClient.UserConfigPath;

    public string ProjectConfigPath => SelectedClient.ProjectConfigPath ?? string.Empty;

    public bool HasProjectConfig => !string.IsNullOrEmpty(ProjectConfigPath);

    public bool HasAccessKey => _selectedKey is not null;

    public string AccessKeyText => _selectedKey?.RawToken ?? string.Empty;

    public bool ServiceEnabled => _enabled;

    public string ExePath => _exePath;

    public string DataRoot => _dataRoot;

    public void Initialize(McpGuideNavigationRequest request)
    {
        _exePath = request.ExePath;
        _dataRoot = request.DataRoot;
        _enabled = request.Enabled;
        _selectedKey = request.SelectedKey;
        RefreshConfig();
        OnPropertyChanged(nameof(ServiceEnabled));
        OnPropertyChanged(nameof(ExePath));
        OnPropertyChanged(nameof(DataRoot));
        OnPropertyChanged(nameof(HasAccessKey));
        OnPropertyChanged(nameof(AccessKeyText));
    }

    private void RefreshConfig()
    {
        ConfigText = McpClientConfigGenerator.Create(
            SelectedClient.Kind,
            _exePath,
            _dataRoot,
            _enabled,
            _selectedKey?.Key,
            _selectedKey?.RawToken ?? string.Empty);
        OnPropertyChanged(nameof(SelectedClient));
        OnPropertyChanged(nameof(ConfigText));
        OnPropertyChanged(nameof(FormatText));
        OnPropertyChanged(nameof(UserConfigPath));
        OnPropertyChanged(nameof(ProjectConfigPath));
        OnPropertyChanged(nameof(HasProjectConfig));
    }

    private void OnPropertyChanged(string name) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
