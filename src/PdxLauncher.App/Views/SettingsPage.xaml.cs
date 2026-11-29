namespace PdxLauncher.App.Views;

using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using PdxLauncher.Core.Mcp;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using PdxLauncher.App.Controls;
using PdxLauncher.App.Localization;
using PdxLauncher.App.Services;
using PdxLauncher.App.ViewModels;
using PdxLauncher.Core.Configuration;
using PdxLauncher.Core.Contracts;
using Windows.System;

/// <summary>
/// 设置页：界面语言 / 主题 / 网络代理 / 界面档位 / 启动 / 数据 / 程序数据目录 / Mod 缩略图 / 缓存 / 危险区。
/// 页面只负责对话框、确认与 shell 动作（打开目录）；持久化、统计与解析全部在
/// <see cref="SettingsViewModel"/> 里完成。所有文案经 <see cref="Localizer"/> 取，切语言即时生效。
/// </summary>
public sealed partial class SettingsPage : Page, INotifyPropertyChanged
{
    private int _sectionIndex = -1;

    /// <summary>从密钥子页带回来的结果；OnLoaded 恢复分节后消费。</summary>
    private McpKeyEditorNavigationResult? _pendingKeyEditorResult;
    private McpGuideNavigationResult? _pendingGuideResult;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _pendingKeyEditorResult = e.Parameter as McpKeyEditorNavigationResult;
        _pendingGuideResult = e.Parameter as McpGuideNavigationResult;
    }

    /// <summary>供 x:Load / Visibility 绑定：同一时刻只有选中分节为 true。</summary>
    public event PropertyChangedEventHandler? PropertyChanged;

    public bool IsAppearanceSection => _sectionIndex == 0;
    public bool IsLaunchSection => _sectionIndex == 1;
    public bool IsPathsSection => _sectionIndex == 2;
    public bool IsOnlineSection => _sectionIndex == 3;
    public bool IsCacheSection => _sectionIndex == 4;
    public bool IsAdvancedSection => _sectionIndex == 5;
    public bool IsTranslationSection => _sectionIndex == 6;
    public bool IsAboutSection => _sectionIndex == 8;
    public bool IsMcpSection => _sectionIndex == 7;

    private void SetSectionIndex(int index)
    {
        if (_sectionIndex == index)
        {
            return;
        }

        _sectionIndex = index;
        OnPropertyChanged(nameof(IsAppearanceSection));
        OnPropertyChanged(nameof(IsLaunchSection));
        OnPropertyChanged(nameof(IsPathsSection));
        OnPropertyChanged(nameof(IsOnlineSection));
        OnPropertyChanged(nameof(IsCacheSection));
        OnPropertyChanged(nameof(IsAdvancedSection));
        OnPropertyChanged(nameof(IsTranslationSection));
        OnPropertyChanged(nameof(IsAboutSection));
        OnPropertyChanged(nameof(IsMcpSection));
    }

    private void OnPropertyChanged(string name) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    private readonly SettingsViewModel _viewModel = new();
    private readonly GlobalBusyBinding _globalBusyBinding;

    /// <summary>
    /// 页面生命周期令牌：取消它等于「这一页不再接收结果」（缓存统计、校验、删除这些绑定页面的活）。
    /// <para>
    /// 本地模型下载<b>不受它约束</b>——下载归 <see cref="AppServices.LocalModelDownloads"/> 所有，
    /// 页面只是订阅进度；离开设置页不会中断已开始的下载。
    /// </para>
    /// </summary>
    private CancellationTokenSource _lifetime = new();

    /// <summary>重载协调器：连点游戏时取消旧重载，只应用最新那次的结果。</summary>
    private readonly ReloadCoordinator _reload = new();

    public SettingsPage()
    {
        InitializeComponent();
        _globalBusyBinding = new GlobalBusyBinding(_viewModel, Keys.ShellLoadingSettings, nameof(SettingsViewModel.IsBusy));
        _globalBusyBinding.Refresh();

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public SettingsViewModel ViewModel => _viewModel;

    /// <summary>XAML 里取界面文案的入口（切语言时由 Localizer 的属性变更驱动）。</summary>
    public Localizer L => Localizer.Instance;

    // ------------------------------------------------------------ 生命周期

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_lifetime.IsCancellationRequested)
            {
                _lifetime = new CancellationTokenSource();
            }

            AppServices.CurrentGameChanged -= OnCurrentGameChanged;
            AppServices.CurrentGameChanged += OnCurrentGameChanged;

            AlwaysOnTopService.Changed -= OnAlwaysOnTopChanged;
            AlwaysOnTopService.Changed += OnAlwaysOnTopChanged;
            _viewModel.RefreshAlwaysOnTop();

            AppServices.ModEditorPaneVisibilityChanged -= OnModEditorPaneVisibilityChanged;
            AppServices.ModEditorPaneVisibilityChanged += OnModEditorPaneVisibilityChanged;
            _viewModel.RefreshModEditorPane();

            UpdateContentColumnWidth();

            // 本地模型下载活在 App 层协调器里：页面出现时接上，页面离开时退订（下载本身不停）。
            if (AppServices.LocalModelDownloads is { } downloads)
            {
                downloads.Changed -= OnLocalModelDownloadChanged;
                downloads.Changed += OnLocalModelDownloadChanged;
            }

            if (!AppServices.IsInitialized)
            {
                await _viewModel.LoadAsync(null, _lifetime.Token).ConfigureAwait(true);

                // 服务图还没装好时也不能漏掉模型行：否则这条分支回来时下载进度与「已暂停」文案
                // 都不会出现，而「下载」按钮却仍是可点的，看起来像点了没反应。
                _viewModel.RefreshLocalTranslationState();
                _viewModel.ApplyLocalModelDownloads();
                return;
            }

            await ReloadAsync().ConfigureAwait(true);

            // 回到上次停留的分节（冷启动也生效），并把左栏高亮一起同步；
            // 缓存统计紧接着单独跑一次，所以这里不再重复触发。
            RestoreSection();

            // 从 MCP 密钥子页回来：强制停在 MCP 分节并消费一次性明文，
            // 否则 RestoreSection 可能把用户送到别的分节。
            if (_pendingKeyEditorResult is { } keyResult)
            {
                _pendingKeyEditorResult = null;
                ShowSection(McpSectionIndex, refreshCache: false);
                ApplyMcpKeyEditorResult(keyResult);
            }

            if (_pendingGuideResult is { } guideResult)
            {
                _pendingGuideResult = null;
                if (guideResult.ReturnToMcp)
                {
                    ShowSection(McpSectionIndex, refreshCache: false);
                }
            }

            // 缓存占用只看文件属性，独立于设置加载，失败不该影响整页。
            await _viewModel.RefreshCacheStatsAsync(_lifetime.Token).ConfigureAwait(true);

            // 本地模型与术语词典是独立于设置文件的状态，进入页面时读一次。
            _viewModel.RefreshLocalTranslationState();

            // 行已经重建好了：把还在跑 / 已暂停的下载接到新行上，进度不会因为切页而归零。
            _viewModel.ApplyLocalModelDownloads();
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
            // 页面已关闭导致的取消，忽略。
        }
        catch (Exception ex)
        {
            AppServices.Logger.Error("SettingsPage 初始化失败", ex);
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _globalBusyBinding.Dispose();
        AppServices.CurrentGameChanged -= OnCurrentGameChanged;
        AlwaysOnTopService.Changed -= OnAlwaysOnTopChanged;
        AppServices.ModEditorPaneVisibilityChanged -= OnModEditorPaneVisibilityChanged;
        AppServices.LocalModelDownloads?.Changed -= OnLocalModelDownloadChanged;

        // 代理地址是逐键写入内存的，离开页面时统一落盘。
        _viewModel.PersistSettings();
        _lifetime.Cancel();
    }

    /// <summary>
    /// 本地模型下载的进度在后台线程上报：切回 UI 线程写行属性。
    /// 下载本体归协调器所有，所以离开页面只是停止"看"，不会停止下载。
    /// </summary>
    private void OnLocalModelDownloadChanged(object? sender, LocalModelDownloadSnapshot snapshot)
    {
        if (!DispatcherQueue.TryEnqueue(() => _viewModel.ApplyLocalModelDownload(snapshot)))
        {
            AppServices.Logger.Warn("SettingsPage 无法派发本地模型下载进度");
        }
    }

    /// <summary>
    /// 游戏列表被后台刷新时会带着新的记录实例广播过来（主题素材回写等）。
    /// 同一款游戏走轻量刷新，避免把用户选的可执行文件、输入中的代理地址和签名状态清掉；
    /// 真的换了游戏才整页重载。
    /// </summary>
    private void OnCurrentGameChanged(object? sender, GameInstallation? game)
    {
        if (!DispatcherQueue.TryEnqueue(() => HandleCurrentGameChanged(game)))
        {
            AppServices.Logger.Warn("SettingsPage 无法派发游戏切换事件");
        }
    }

    private void HandleCurrentGameChanged(GameInstallation? game)
    {
        try
        {
            if (_viewModel.RefreshAfterGameRefresh(game))
            {
                return;
            }

            _ = ReloadAsync();
        }
        catch (Exception ex)
        {
            AppServices.Logger.Error("SettingsPage 刷新游戏信息失败", ex);
        }
    }

    /// <summary>标题栏图钉改了置顶状态时，同步设置页的开关。</summary>
    private void OnAlwaysOnTopChanged(object? sender, bool alwaysOnTop)
    {
        if (!DispatcherQueue.TryEnqueue(_viewModel.RefreshAlwaysOnTop))
        {
            AppServices.Logger.Warn("SettingsPage 无法派发置顶状态变化");
        }
    }

    /// <summary>Mod 编辑页改了左栏显隐时，同步设置页的开关。</summary>
    private void OnModEditorPaneVisibilityChanged(object? sender, EventArgs e)
    {
        if (!DispatcherQueue.TryEnqueue(_viewModel.RefreshModEditorPane))
        {
            AppServices.Logger.Warn("SettingsPage 无法派发 Mod 编辑页左栏显隐变化");
        }
    }

    // ------------------------------------------------------------ 分节导航

    // 内容列上限 1040 DIP（官方建议 1000–1100）；左右各留 16 DIP，右侧给浮层滚动条。
    private const double ContentColumnMaxWidth = 1040;
    private const double ContentColumnGutter = 16;

    /// <summary>
    /// 视口变化时重算内容列宽度。ScrollViewer 水平滚动被禁用，窗口变窄时必须跟着收缩，
    /// 否则右侧会被裁掉；窗口够宽时锁在 1040 并靠 Grid 的 Center 对齐。
    /// </summary>
    private void OnSettingsScrollerSizeChanged(object sender, SizeChangedEventArgs e) =>
        UpdateContentColumnWidth();

    private void UpdateContentColumnWidth()
    {
        var available = settingsScroller.ViewportWidth - (ContentColumnGutter * 2);
        if (double.IsNaN(available) || available <= 0)
        {
            return;
        }

        settingsContentGrid.Width = Math.Min(ContentColumnMaxWidth, available);
    }

    /// <summary>「缓存」在左侧八个分节里的序号，与 XAML 里 secCache 的顺序一致。</summary>
    private const int CacheSectionIndex = 4;

    /// <summary>「MCP」在「联网」之后、「关于与更新」之前，索引为 7。</summary>
    private const int McpSectionIndex = 7;

    /// <summary>切换左侧分类：只显示选中的那一节，其余折叠（同一时刻只排版一类设置）。</summary>
    private void OnSectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs e)
    {
        ShowSection(CurrentSectionIndex());
    }

    /// <summary>
    /// MCP 文档在首次加载时用当前 exe 目录与数据根填好提示词和 JSON；
    /// 权限开关切换后由 McpDocsContent.RefreshPermissions 更新，不需要重建分节。
    /// </summary>
    private void OnMcpDocsContentLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChangedForMcp;
            _viewModel.PropertyChanged += OnViewModelPropertyChangedForMcp;
            mcpDocsContent.InitializeContent(
                Path.Combine(AppContext.BaseDirectory, "PdxLauncher.Mcp.exe"),
                AppServices.DataRoot,
                _viewModel.McpEnabled,
                readOnlyHint: false);
        _viewModel.RefreshMcpAccessKeys();
        _viewModel.RefreshMcpChangePlans();
        mcpDocsContent.SetSelectedKey(mcpDocsContent.SelectedKey, _viewModel.McpAccessKeys);
        }
        catch (Exception ex)
        {
            AppServices.Logger.Error("SettingsPage 初始化 MCP 文档失败", ex);
        }
    }

    private void OnViewModelPropertyChangedForMcp(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(SettingsViewModel.McpEnabled)
            or nameof(SettingsViewModel.HasMcpWriteCapability)))
        {
            return;
        }

        mcpDocsContent.RefreshPermissions(_viewModel.McpEnabled, !_viewModel.HasMcpWriteCapability);
        mcpDocsContent.SetSelectedKey(mcpDocsContent.SelectedKey, _viewModel.McpAccessKeys);
    }

    private void OnRefreshMcpCallsClick(object sender, RoutedEventArgs e) =>
        _viewModel.RefreshMcpCalls();

    /// <summary>三个筛选项任一变化都重新查询；页码回到第一页。</summary>
    private void OnMcpFilterChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isMcpFilterReady)
        {
            return;
        }

        _viewModel.McpCallPage = 0;
        _viewModel.RefreshMcpCalls(
            SelectedFilterValue(McpFilterToolBox),
            SelectedOutcome(),
            SelectedFilterValue(McpFilterKeyBox));
    }

    /// <summary>首次进分节时 ComboBox 会先发一次 SelectionChanged；避免无谓查询。</summary>
    private bool _isMcpFilterReady;

    private static string? SelectedFilterValue(ComboBox box) =>
        box?.SelectedItem is McpFilterOption option ? option.Value : null;

    private McpCallOutcome? SelectedOutcome() =>
        SelectedFilterValue(McpFilterOutcomeBox) is { } text && Enum.TryParse<McpCallOutcome>(text, out var outcome)
            ? outcome
            : null;

    private async void OnRunMcpProbeClick(object sender, RoutedEventArgs e)
    {
        await _viewModel.RunMcpProbeAsync(mcpDocsContent.SelectedKey?.RawToken);
    }

    private void OnRefreshMcpPlansClick(object sender, RoutedEventArgs e) =>
        _viewModel.RefreshMcpChangePlans();

    private async void OnApproveMcpPlanClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string planId })
        {
            try
            {
                await _viewModel.ApproveMcpChangePlanAsync(planId);
            }
            catch (Exception ex)
            {
                AppServices.Logger.Error("执行 MCP 变更计划失败", ex);
                _viewModel.RefreshMcpChangePlans();
            }
        }
    }

    private void OnRejectMcpPlanClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string planId })
        {
            _viewModel.RejectMcpChangePlan(planId);
        }
    }

    public bool HasNoMcpAccessKeys => _viewModel.McpAccessKeys.Count == 0;

    private void OnPropertyChangedForMcpKeys() => OnPropertyChanged(nameof(HasNoMcpAccessKeys));

    /// <summary>「新建密钥」进独立子页；权限在子页里按能力勾选，不再在这里选预设。</summary>
    private void OnNewMcpKeyClick(object sender, RoutedEventArgs e) =>
        RequestMcpKeyEditor(new McpKeyEditorNavigationRequest(null, string.Empty, null));

    /// <summary>点名字 / 编辑按钮都进同一个编辑页。</summary>
    private void OnEditMcpKeyClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string id })
        {
            var key = _viewModel.McpAccessKeys.FirstOrDefault(candidate =>
                string.Equals(candidate.Id, id, StringComparison.Ordinal));
            if (key is not null)
            {
                RequestMcpKeyEditor(new McpKeyEditorNavigationRequest(key.Id, key.DisplayName, key.KeyPrefix));
            }
        }
    }

    /// <summary>子页只抛事件，导航由 MainWindow 统一执行（与「添加模组」一致）。</summary>
    public event EventHandler<McpKeyEditorNavigationRequest>? McpKeyEditorRequested;

    private void RequestMcpKeyEditor(McpKeyEditorNavigationRequest request) =>
        McpKeyEditorRequested?.Invoke(this, request);

    public event EventHandler<McpGuideNavigationRequest>? McpGuideRequested;

    private void OnOpenMcpGuideClick(object sender, RoutedEventArgs e) =>
        McpGuideRequested?.Invoke(this, new McpGuideNavigationRequest(
            Path.Combine(AppContext.BaseDirectory, "PdxLauncher.Mcp.exe"),
            AppServices.DataRoot,
            _viewModel.McpEnabled,
            mcpDocsContent.SelectedKey));

    /// <summary>从密钥子页回来：刷新列表，并把一次性明文交回文档区的客户端配置。</summary>
    public void ApplyMcpKeyEditorResult(McpKeyEditorNavigationResult result)
    {
        _viewModel.RefreshMcpAccessKeys();
        OnPropertyChangedForMcpKeys();

        if (!string.IsNullOrWhiteSpace(result.CreatedToken) && result.KeyId is { } keyId)
        {
            var key = _viewModel.McpAccessKeys.FirstOrDefault(candidate =>
                string.Equals(candidate.Id, keyId, StringComparison.Ordinal));
            if (key is not null)
            {
                mcpDocsContent.SetSelectedKey(
                    new McpCreatedAccessKey(key, result.CreatedToken),
                    _viewModel.McpAccessKeys);
                return;
            }
        }

        mcpDocsContent.SetSelectedKey(null, _viewModel.McpAccessKeys);
    }

    private void OnMcpCallsPreviousClick(object sender, RoutedEventArgs e)
    {
        _viewModel.McpCallPage = Math.Max(0, _viewModel.McpCallPage - 1);
        _viewModel.RefreshMcpCalls();
    }

    private void OnMcpCallsNextClick(object sender, RoutedEventArgs e)
    {
        _viewModel.McpCallPage++;
        _viewModel.RefreshMcpCalls();
    }

    private void OnClearMcpCallsClick(object sender, RoutedEventArgs e) => _viewModel.ClearMcpCalls();

    private async void OnExportMcpCallsClick(object sender, RoutedEventArgs e)
    {
        var json = _viewModel.ExportMcpCalls();
        var path = await FilePickers.PickSaveJsonAsync("pdxnext-mcp-calls");
        if (string.IsNullOrEmpty(path))
        {
            return;
        }

        try
        {
            await File.WriteAllTextAsync(path, json, System.Text.Encoding.UTF8);
            _viewModel.SetMcpExportStatus(Localizer.Instance.T(Keys.SettingsMcpExportSaved, path));
        }
        catch (Exception ex)
        {
            // 写盘失败时退回剪贴板，不让用户白点。
            AppServices.Logger.Warn("保存 MCP 调用记录失败：" + ex.Message);
            var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
            package.SetText(json);
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
            _viewModel.SetMcpExportStatus(Localizer.Instance.T(Keys.SettingsMcpExportCopied));
        }
    }

    private async void OnCheckUpdatesClick(object sender, RoutedEventArgs e)
    {
        await _viewModel.CheckForUpdatesAsync();
    }

    /// <summary>左侧分类用 NavigationViewItem.Tag 携带序号（"0"–"8"），与 XAML 顺序一致。</summary>
    private int CurrentSectionIndex()
    {
        if (navSettingsSections.SelectedItem is NavigationViewItem item
            && int.TryParse(item.Tag?.ToString(), out var index))
        {
            return index;
        }

        return 0;
    }

    private void ShowSection(int index, bool refreshCache = true)
    {
        // 只让选中的分节 x:Load 为 true；其余分节保持未实例化/已卸载，
        // 首次进页不再一次性构建 147 张 SettingsCard。
        SetSectionIndex(index);

        // 记住停在哪一节：下次进设置页（含冷启动）直接回到这里。
        if (AppServices.IsInitialized)
        {
            AppServices.Settings.LastSettingsSection = index;
            var saved = AppServices.SaveSettings();
            if (!saved.IsSuccess)
            {
                AppServices.Logger.Warn("保存设置页分节失败: " + saved.ErrorMessage);
            }
        }

        if (refreshCache && index == CacheSectionIndex && AppServices.IsInitialized)
        {
            RefreshCacheStatsInBackground();
        }

        if (index == McpSectionIndex)
        {
            _isMcpFilterReady = false;
            _viewModel.RefreshMcpCalls();
            _viewModel.RefreshMcpFilterOptions();
            _isMcpFilterReady = true;
        }
    }

    /// <summary>
    /// 恢复上次停留的分节：越界或从没记过时落到第一节，并把左栏选中项同步过去，
    /// 避免「内容在缓存节、高亮在外观节」。
    /// </summary>
    private void RestoreSection()
    {
        var items = navSettingsSections.MenuItems.OfType<NavigationViewItem>().ToList();
        var stored = AppServices.IsInitialized ? AppServices.Settings.LastSettingsSection ?? 0 : 0;
        var index = stored;
        if (index < 0 || index >= items.Count)
        {
            index = 0;
        }

        // LastSettingsSection 是旧版按位置保存的索引；改序后按 Tag 找同一分节，
        // 避免「高级」和「关于与更新」因为位置变化跳错。
        if (stored >= 0 && stored < items.Count)
        {
            var storedTag = items[stored].Tag?.ToString();
            var sameTag = items.FindIndex(item => string.Equals(item.Tag?.ToString(), storedTag, StringComparison.Ordinal));
            if (sameTag >= 0)
            {
                index = sameTag;
            }
        }

        if (index < items.Count)
        {
            navSettingsSections.SelectedItem = items[index];
        }

        AppServices.Logger.Info($"设置页恢复到分节 index={index}（共 {items.Count} 项）");
        ShowSection(index, refreshCache: false);
    }

    /// <summary>进入「缓存」分区时重新统计占用；失败只记日志，不打断浏览。</summary>
    private async void RefreshCacheStatsInBackground() =>
        await RunGuardedAsync(
            "SettingsPage 统计缓存占用失败",
            () => _viewModel.RefreshCacheStatsAsync(_lifetime.Token));

    private Task ReloadAsync() => _reload.RunAsync(
        token => _viewModel.LoadAsync(AppServices.CurrentGame, token),
        _lifetime.Token,
        ex => AppServices.Logger.Error("SettingsPage 加载失败", ex));

    // ------------------------------------------------------------ 主题区

    private async void OnCheckThemeClick(object sender, RoutedEventArgs e) =>
        await RunGuardedAsync(
            "SettingsPage 立即检查主题失败",
            () => _viewModel.RefreshThemeAsync(_lifetime.Token),
            ex => ShowMessageAsync(T(Keys.SettingsThemeDialogFailedTitle), ex.Message));

    // ------------------------------------------------------------ 翻译区

    /// <summary>Azure 门户的「创建翻译器资源」页（申请微软翻译密钥的入口）。</summary>
    private const string MicrosoftTranslatePortalUrl =
        "https://portal.azure.com/#create/Microsoft.CognitiveServicesTextTranslation";

    /// <summary>Google Cloud 控制台的「凭据 / API 密钥」页（申请谷歌云翻译密钥的入口）。</summary>
    private const string GoogleCloudTranslatePortalUrl =
        "https://console.cloud.google.com/apis/credentials";

    /// <summary>逐个引擎翻一句探针，把结果写进翻译区（不弹窗，失败也不崩页面）。</summary>
    private async void OnTranslateTestClick(object sender, RoutedEventArgs e) =>
        await RunGuardedAsync(
            "SettingsPage 测试翻译失败",
            () => _viewModel.TestTranslationAsync(_lifetime.Token));

    /// <summary>「打开 Azure 门户创建翻译器资源」。</summary>
    private void OnTranslateMicrosoftPortalClick(object sender, RoutedEventArgs e) =>
        OpenTranslatePortal(MicrosoftTranslatePortalUrl, "微软翻译");

    /// <summary>「打开 Google Cloud 控制台创建 API 密钥」。</summary>
    private void OnTranslateGoogleCloudPortalClick(object sender, RoutedEventArgs e) =>
        OpenTranslatePortal(GoogleCloudTranslatePortalUrl, "谷歌云翻译");

    /// <summary>把申请页交给默认浏览器；打不开就在状态里说明，不弹窗打断填写。</summary>
    /// <param name="url">申请页地址。</param>
    /// <param name="who">中文引擎名，用于日志与提示。</param>
    private void OpenTranslatePortal(string url, string who)
    {
        if (ShellLauncher.TryOpenUrl(url, "SettingsPage 打开" + who + "申请页"))
        {
            return;
        }

        _viewModel.SetStatus(Keys.SettingsTranslateStatusPortalFailed, who);
    }

    // -------------------------------------------------- 本地离线翻译

    /// <summary>下载某个本地离线模型：下载本体活在 App 层协调器里，切页也不会断。</summary>
    private async void OnDownloadLocalModelClick(object sender, RoutedEventArgs e) =>
        await RunGuardedAsync(
            "SettingsPage 下载本地模型失败",
            () =>
            {
                if (sender is FrameworkElement { DataContext: LocalModelRowViewModel row })
                {
                    _viewModel.StartLocalModelDownload(row);
                }

                return Task.CompletedTask;
            });

    /// <summary>暂停下载：已下载的残片保留，下次点「下载」从断点续传。</summary>
    private void OnPauseLocalModelClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: LocalModelRowViewModel row })
        {
            _viewModel.PauseLocalModelDownload(row);
        }
    }

    /// <summary>深度校验某个本地模型的完整性（后台算 SHA-256）。</summary>
    private async void OnVerifyLocalModelClick(object sender, RoutedEventArgs e) =>
        await RunGuardedAsync(
            "SettingsPage 校验本地模型失败",
            () => sender is FrameworkElement { DataContext: LocalModelRowViewModel row }
                ? _viewModel.VerifyLocalModelAsync(row, _lifetime.Token)
                : Task.CompletedTask);

    /// <summary>用资源管理器打开模型所在目录，让用户自己确认文件在不在。</summary>
    private void OnOpenLocalModelFolderClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: LocalModelRowViewModel row })
        {
            OpenPath(row.Directory, row.Title);
        }
    }

    /// <summary>确认后删除某个本地离线模型（删除在后台线程执行）。</summary>
    private async void OnRemoveLocalModelClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: LocalModelRowViewModel row })
        {
            return;
        }

        var confirmed = await ConfirmAsync(
            T(Keys.SettingsTranslateLocalModelDialogRemoveTitle),
            T(Keys.SettingsTranslateLocalModelDialogRemoveContent, row.Title),
            T(Keys.CommonDelete),
            InitialFocus.Cancel);
        if (!confirmed)
        {
            return;
        }

        await RunGuardedAsync(
            "SettingsPage 删除本地模型失败",
            () => _viewModel.RemoveLocalModelAsync(row, _lifetime.Token));
    }

    /// <summary>把输入框里的词条追加到词典列表（写盘由「保存词典」负责）。</summary>
    private void OnAddGlossaryEntryClick(object sender, RoutedEventArgs e) =>
        _viewModel.AddGlossaryEntry();

    /// <summary>从词典列表里删掉一条词条（写盘由「保存词典」负责）。</summary>
    private void OnRemoveGlossaryEntryClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: GlossaryEntryViewModel entry })
        {
            _viewModel.RemoveGlossaryEntry(entry);
        }
    }

    /// <summary>把词典列表写盘。</summary>
    private void OnSaveGlossaryClick(object sender, RoutedEventArgs e) =>
        _viewModel.SaveGlossary();

    private void OnProxyUrlChanged(object sender, TextChangedEventArgs e)
    {
        try
        {
            if (sender is not TextBox box)
            {
                return;
            }

            var text = box.Text ?? string.Empty;
            if (string.Equals(text, _viewModel.ProxyUrl, StringComparison.Ordinal))
            {
                return;
            }

            _viewModel.ProxyUrl = text;
        }
        catch (Exception ex)
        {
            AppServices.Logger.Error("SettingsPage 保存代理地址失败", ex);
        }
    }

    private void OnProxyUrlLostFocus(object sender, RoutedEventArgs e)
    {
        try
        {
            // 落盘 + 重建 HttpFetcher/Metadata/Downloader 链路，新代理对下一次联网立即生效。
            _viewModel.ApplyProxySettings();
        }
        catch (Exception ex)
        {
            AppServices.Logger.Error("SettingsPage 保存代理地址失败", ex);
        }
    }

    /// <summary>回车也算「改完了」：不用先点别处再失焦。</summary>
    private void OnProxyUrlKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Enter)
        {
            return;
        }

        try
        {
            _viewModel.ApplyProxySettings();
            e.Handled = true;
        }
        catch (Exception ex)
        {
            AppServices.Logger.Error("SettingsPage 回车应用代理设置失败", ex);
        }
    }

    /// <summary>一键切到检测到的代理（系统代理 / 环境变量里那个）。</summary>
    private void OnUseDetectedProxyClick(object sender, RoutedEventArgs e)
    {
        try
        {
            _viewModel.UseDetectedProxy();
        }
        catch (Exception ex)
        {
            AppServices.Logger.Error("SettingsPage 应用检测到的代理失败", ex);
        }
    }

    /// <summary>跑一次连通性自检：三台 Steam 主机，当前模式与直连各测一遍。</summary>
    private async void OnNetworkProbeClick(object sender, RoutedEventArgs e) =>
        await RunGuardedAsync("SettingsPage 连通性自检失败", _viewModel.RunNetworkProbeAsync);

    // ------------------------------------------------------------ 数据区

    private void OnOpenDataDirectoryClick(object sender, RoutedEventArgs e)
    {
        var path = _viewModel.GameDataPath;
        if (string.IsNullOrWhiteSpace(path))
        {
            _viewModel.SetStatus(Keys.SettingsStatusSelectGameFirst);
            return;
        }

        OpenPath(path, T(Keys.SettingsDataDirLabel), Keys.SettingsStatusOpenedDataDir);
    }

    // ------------------------------------------------------------ 程序数据目录

    private void OnOpenAppDataDirectoryClick(object sender, RoutedEventArgs e) =>
        OpenPath(AppServices.DataRoot, T(Keys.SettingsAppDataCurrent));

    /// <summary>
    /// 打开「安装目录」：已安装时是本程序目录，路径不一致时是卸载记录里的目录
    /// （便于用户判断是不是装了两份）。目录不存在时按钮已禁用，这里再兜一次。
    /// </summary>
    private void OnOpenInstallModeDirectoryClick(object sender, RoutedEventArgs e) =>
        OpenPath(
            _viewModel.InstallModeDirectory,
            T(Keys.SettingsAboutInstallModeDirectory));

    /// <summary>
    /// 用资源管理器打开一个目录；失败时写状态栏并记日志。
    /// <paramref name="openedKey"/> 为空时用通用文案拼 label + path，
    /// 否则用指定的「已打开…」状态键（数据目录的文案固定为一句，不经过 label 拼接）。
    /// </summary>
    private void OpenPath(string path, string label, string? openedKey = null)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path) || !AppServices.FileSystem.DirectoryExists(path))
            {
                _viewModel.SetStatus(Keys.SettingsStatusDirMissing, label, path);
                return;
            }

            if (!StartExplorer(path))
            {
                _viewModel.SetStatus(Keys.SettingsStatusOpenFailed, path);
                return;
            }

            if (openedKey is null)
            {
                _viewModel.SetStatus(Keys.SettingsStatusOpened, label, path);
            }
            else
            {
                _viewModel.SetStatus(openedKey, path);
            }
        }
        catch (Exception ex)
        {
            AppServices.Logger.Error("SettingsPage 打开目录失败：" + path, ex);
            _viewModel.SetStatus(Keys.SettingsStatusOpenFailed, ex.Message);
        }
    }

    /// <summary>打开资源管理器属于 shell 动作，不是文件内容读写，故不经 IFileSystem。</summary>
    private static bool StartExplorer(string path)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = "explorer.exe",
            Arguments = "\"" + path + "\"",
            UseShellExecute = true,
        };

        using var process = Process.Start(startInfo);
        if (process is not null)
        {
            return true;
        }

        AppServices.Logger.Warn("SettingsPage 打开目录失败（Process.Start 返回 null）：" + path);
        return false;
    }

    // ------------------------------------------------------------ 缓存

    private async void OnRefreshCacheClick(object sender, RoutedEventArgs e) =>
        await RunGuardedAsync(
            "SettingsPage 统计缓存占用失败",
            () => _viewModel.RefreshCacheStatsAsync(_lifetime.Token));

    private async void OnClearCacheRowClick(object sender, RoutedEventArgs e) =>
        await RunGuardedAsync(
            "SettingsPage 清除缓存失败",
            () => sender is FrameworkElement { DataContext: CacheRowViewModel row }
                ? _viewModel.ClearCacheAsync(row, _lifetime.Token)
                : Task.CompletedTask);

    private async void OnClearAllCachesClick(object sender, RoutedEventArgs e) =>
        await RunGuardedAsync(
            "SettingsPage 清除全部缓存失败",
            async () =>
            {
                if (!await ConfirmAsync(
                        T(Keys.SettingsCacheDialogClearAllTitle),
                        T(Keys.SettingsCacheDialogClearAllContent),
                        T(Keys.CommonClear),
                        InitialFocus.Cancel).ConfigureAwait(true))
                {
                    return;
                }

                await _viewModel.ClearAllCachesAsync(_lifetime.Token).ConfigureAwait(true);
            });

    // ------------------------------------------------------------ 补丁

    private async void OnApplyPatchClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_viewModel.Game is null)
            {
                _viewModel.SetStatus(Keys.SettingsStatusSelectGameFirst);
                return;
            }

            var confirmed = await ConfirmOverlay.ConfirmAsync(
                T(Keys.SettingsPatchApplyDialogTitle),
                T(Keys.SettingsPatchApplyDialogContent),
                T(Keys.SettingsPatchApplyConfirm),
                T(Keys.CommonCancel),
                initialFocus: InitialFocus.Cancel);
            if (!confirmed)
            {
                return;
            }

            await _viewModel.ApplyPatchAsync(_lifetime.Token).ConfigureAwait(true);

            // Core 不弹窗：版本不在已知登记表里时它只返回「未验证版本」并暂停写盘，
            // 这里提示用户，确认后才带 allowUnverifiedVersion 重试。
            if (!_viewModel.PatchNeedsVersionConfirm)
            {
                return;
            }

            var proceed = await ConfirmOverlay.ConfirmAsync(
                T(Keys.SettingsPatchUnverifiedDialogTitle),
                T(Keys.SettingsPatchUnverifiedDialogContent),
                T(Keys.SettingsPatchUnverifiedConfirm),
                T(Keys.CommonCancel),
                initialFocus: InitialFocus.Cancel);
            if (!proceed)
            {
                return;
            }

            await _viewModel.ApplyPatchAsync(_lifetime.Token, allowUnverifiedVersion: true).ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
            // 页面关闭导致的取消，忽略。
        }
        catch (Exception ex)
        {
            AppServices.Logger.Error("SettingsPage 打补丁失败", ex);
            await ShowMessageAsync(T(Keys.SettingsPatchApplyDialogTitle), ex.Message).ConfigureAwait(true);
        }
    }

    private async void OnRemovePatchClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_viewModel.Game is null)
            {
                _viewModel.SetStatus(Keys.SettingsStatusSelectGameFirst);
                return;
            }

            var confirmed = await ConfirmOverlay.ConfirmAsync(
                T(Keys.SettingsPatchRemoveDialogTitle),
                T(Keys.SettingsPatchRemoveDialogContent),
                T(Keys.SettingsPatchRemoveConfirm),
                T(Keys.CommonCancel),
                initialFocus: InitialFocus.Cancel);
            if (!confirmed)
            {
                return;
            }

            await _viewModel.RemovePatchAsync(_lifetime.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
            // 页面关闭导致的取消，忽略。
        }
        catch (Exception ex)
        {
            AppServices.Logger.Error("SettingsPage 移除补丁失败", ex);
            await ShowMessageAsync(T(Keys.SettingsPatchRemoveDialogTitle), ex.Message).ConfigureAwait(true);
        }
    }

    /// <summary>素材目录可能还不存在（首次运行），这里按需建出来再打开，免得用户对着路径干瞪眼。</summary>
    private void OnOpenPatchAssetsClick(object sender, RoutedEventArgs e)
    {
        var path = AppServices.GamePatch.AssetsDirectory;
        try
        {
            AppServices.FileSystem.EnsureDirectory(path);
        }
        catch (Exception ex)
        {
            AppServices.Logger.Error("SettingsPage 创建补丁素材目录失败：" + path, ex);
            _viewModel.SetStatus(Keys.SettingsStatusOpenFailed, ex.Message);
            return;
        }

        OpenPath(path, T(Keys.SettingsPatchOpenAssetsName));
    }

    // ------------------------------------------------------------ 危险区

    private async void OnRegenerateSignatureClick(object sender, RoutedEventArgs e) =>
        await RunGuardedAsync(
            "SettingsPage 重新生成 dlc_signature 失败",
            async () =>
            {
                if (_viewModel.Game is null)
                {
                    return;
                }

                if (!await ConfirmAsync(
                        T(Keys.SettingsDangerDialogTitle),
                        T(Keys.SettingsDangerDialogContent),
                        T(Keys.SettingsDangerDialogConfirm),
                        InitialFocus.Cancel).ConfigureAwait(true))
                {
                    return;
                }

                await _viewModel.RegenerateDlcSignatureAsync(_lifetime.Token).ConfigureAwait(true);
            },
            ex => ShowMessageAsync(T(Keys.SettingsDangerDialogFailedTitle), ex.Message));

    // ------------------------------------------------------------ 对话框 / 护栏

    /// <summary>
    /// 统一的两键确认框：左边取消、右边确认。默认焦点落在确认上；
    /// 删除、清空等破坏性操作传 <see cref="InitialFocus.Cancel"/>。
    /// </summary>
    private async Task<bool> ConfirmAsync(
        string title,
        string content,
        string primaryText,
        InitialFocus initialFocus = InitialFocus.Confirm)
    {
        return await ConfirmOverlay.ConfirmAsync(
            title,
            content,
            primaryText,
            T(Keys.CommonCancel),
            initialFocus: initialFocus);
    }

    /// <summary>
    /// 事件处理器的统一护栏：页面关闭导致的取消静默忽略，其它异常记日志并按需弹错误框。
    /// </summary>
    private async Task RunGuardedAsync(
        string logMessage,
        Func<Task> action,
        Func<Exception, Task>? onError = null)
    {
        try
        {
            await action().ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
            // 页面关闭导致的取消，忽略。
        }
        catch (Exception ex)
        {
            AppServices.Logger.Error(logMessage, ex);
            if (onError is not null)
            {
                await onError(ex).ConfigureAwait(true);
            }
        }
    }

    private async Task ShowMessageAsync(string title, string message)
    {
        try
        {
            await ConfirmOverlay.ShowMessage(title, message, T(Keys.CommonClose));
        }
        catch (Exception ex)
        {
            AppServices.Logger.Error("SettingsPage 显示对话框失败", ex);
        }
    }

    private static string T(string key, params object?[] args) => Localizer.Instance.T(key, args);
}
