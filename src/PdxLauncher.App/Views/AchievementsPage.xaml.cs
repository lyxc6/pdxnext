namespace PdxLauncher.App.Views;

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using PdxLauncher.App.Localization;
using PdxLauncher.App.Services;
using PdxLauncher.App.ViewModels;
using PdxLauncher.Core.Achievements;
using PdxLauncher.Core.Contracts;
using PdxLauncher.Imaging;

/// <summary>
/// 成就页：数据源是 <see cref="SteamAchievementSource"/>，真实成就通过 Steam 宿主子进程读取
/// （主进程不碰 Steam 原生 API），页面本身只消费 <see cref="AchievementSnapshot"/>。
/// 切游戏时先切到「加载中」中性态、清空旧列表，再重新取数（与 <see cref="DlcPage"/> 同一套生命周期写法）。
/// 页面自身缓存（NavigationCacheMode=Required）：快速来回切页复用同一份 ViewModel 与列表，
/// 短时间内重进不重复拉起 Steam 宿主子进程。
/// </summary>
public sealed partial class AchievementsPage : Page
{
    /// <summary>同一款游戏在这个窗口内重进页面时直接复用已有列表，不再起子进程。</summary>
    private static readonly TimeSpan ReloadFreshWindow = TimeSpan.FromSeconds(30);

    /// <summary>
    /// 成就图标的解码尺寸：行模板显示 48 DIP，按 2 倍缩放取 96 像素；
    /// <see cref="DdsPngCache"/> 只缩不放，64×64 的 CK3 原图因此保持原样，不会被放大糊掉。
    /// </summary>
    private const int IconPngMaxDimension = 96;

    private readonly AchievementsViewModel _viewModel;
    private readonly GlobalBusyBinding _globalBusyBinding;
    private readonly AchievementSnapshotCache _snapshotCache;

    /// <summary>页面生命周期令牌；页面缓存复用，但取数令牌随每次进入/离开重建。</summary>
    private CancellationTokenSource _lifetime = new();

    /// <summary>重载协调器：连点游戏时取消旧重载，只应用最新那次的结果。</summary>
    private readonly ReloadCoordinator _reload = new();

    /// <summary>上一次开始加载的游戏键与完成时间，用于「快速来回切页不重复起子进程」。</summary>
    private string? _lastLoadGameKey;
    private DateTimeOffset _lastLoadCompletedUtc = DateTimeOffset.MinValue;

    public AchievementsPage()
    {
        InitializeComponent();

        _snapshotCache = new AchievementSnapshotCache(
            AppServices.FileSystem,
            Path.Combine(AppServices.DataRoot, "achievement-cache"));
        var iconPngCache = new DdsPngCache(
            Path.Combine(AppServices.DataRoot, "achievement-icons"),
            IconPngMaxDimension);
        _viewModel = new AchievementsViewModel(AppServices.Achievements, _snapshotCache, iconPngCache);
        _globalBusyBinding = new GlobalBusyBinding(_viewModel, Keys.ShellLoadingAchievements, nameof(AchievementsViewModel.IsBusy));
        _globalBusyBinding.Refresh();

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public AchievementsViewModel ViewModel => _viewModel;

    /// <summary>XAML 里 <c>{x:Bind L.Xxx, Mode=OneWay}</c> 的绑定入口。</summary>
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

            await ReloadAsync().ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
            // 页面已关闭导致的取消，忽略。
        }
        catch (Exception ex)
        {
            AppServices.Logger.Error("AchievementsPage 初始化失败", ex);
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _globalBusyBinding.Dispose();
        AppServices.CurrentGameChanged -= OnCurrentGameChanged;

        _lifetime.Cancel();
    }

    /// <summary>
    /// 行容器增量实化：Phase 0 只落骨架（图标框 + 标题），图标源、说明、状态与条件区由 XAML 的
    /// <c>x:Phase="1"</c> 延后；这里在 Phase 0 再注册一次 Phase 1 回调，把读屏用的
    /// Name 一次补齐（模板绑不到容器本身）。
    /// <para>
    /// 图标解析本来就是惰性的（<see cref="AchievementRowViewModel.IconUrl"/> 首次读取才解码 DDS），
    /// 挪到 Phase 1 后，一屏行不会在同一帧里齐刷刷解图 —— 这是进页 / 滚动长帧的主要来源。
    /// </para>
    /// </summary>
    private void OnAchievementContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.ItemContainer is not ListViewItem container)
        {
            return;
        }

        if (args.InRecycleQueue)
        {
            if (container.ContentTemplateRoot is FrameworkElement root)
            {
                AutomationProperties.SetName(root, string.Empty);
            }

            return;
        }

        // Phase 0 不做任何绑定，只安排下一相；读屏名字与内容一起在 Phase 1 补齐。
        // 不写容器 AutomationId：行内状态 TextBlock 已经占用 achievement_<id>，
        // 两处同名会让 UIA 命中多个元素。
        if (args.Phase == 0 && args.Item is AchievementRowViewModel)
        {
            args.RegisterUpdateCallback(OnAchievementContainerPhase1);
        }
    }

    /// <summary>Phase 1：内容已实化，补上模板根的可读名字（读屏按名字区分整行）。</summary>
    private void OnAchievementContainerPhase1(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.InRecycleQueue || args.ItemContainer is not ListViewItem { ContentTemplateRoot: { } root })
        {
            return;
        }

        if (args.Item is AchievementRowViewModel row)
        {
            AutomationProperties.SetName(root, row.Name);
        }
    }

    private void OnCurrentGameChanged(object? sender, GameInstallation? game)
    {
        // 用户切游戏时事件就在 UI 线程上：直接开始取数，少一帧上一款游戏的残留。
        // 后台刷新（主题重建 GameInstallation）仍走派发，避免跨线程碰 ViewModel。
        if (DispatcherQueue.HasThreadAccess)
        {
            _ = ReloadAsync(force: true);
            return;
        }

        if (!DispatcherQueue.TryEnqueue(() => _ = ReloadAsync(force: true)))
        {
            AppServices.Logger.Warn("AchievementsPage 无法派发游戏切换事件");
        }
    }

    /// <summary>
    /// 搜索框输入：只在用户真的打字时把文本回写 ViewModel。
    /// 程序化改写（切游戏重置、绑定回写）进来时 Reason 不是 UserInput，必须直接返回，
    /// 否则会和 ViewModel 的重置互相触发，还会把光标位置抢回去。
    /// </summary>
    private void OnSearchTextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput)
        {
            return;
        }

        var text = sender.Text ?? string.Empty;
        if (!string.Equals(text, _viewModel.SearchText, StringComparison.Ordinal))
        {
            _viewModel.SearchText = text;
        }
    }

    /// <summary>点击整行打开右侧详情；行内按钮也是同一入口。</summary>
    private void OnAchievementClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is AchievementRowViewModel row)
        {
            _viewModel.OpenCondition(row);
        }
    }

    /// <summary>关闭详情抽屉并把焦点还给当前行；行本身不保存展开状态。</summary>
    private void OnCloseConditionClick(object sender, RoutedEventArgs e)
    {
        _viewModel.CloseCondition();
        if (AchievementList.ContainerFromItem(_viewModel.SelectedRow) is ListViewItem item)
        {
            item.Focus(FocusState.Programmatic);
        }
    }

    /// <summary>Esc 在列表或抽屉里都关闭抽屉，焦点回到触发行。</summary>
    private void OnAchievementListKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != Windows.System.VirtualKey.Escape || !_viewModel.IsConditionPaneOpen)
        {
            return;
        }

        _viewModel.CloseCondition();
        e.Handled = true;
    }

    private Task ReloadAsync(bool force = false)
    {
        var game = AppServices.CurrentGame;
        var gameKey = GameKey(game);

        // 同一款游戏正在后台刷新：复用这次在途请求，不再拉第二个子进程。
        if (!force && _reload.IsReloading && string.Equals(gameKey, _lastLoadGameKey, StringComparison.Ordinal))
        {
            return Task.CompletedTask;
        }

        // 页面缓存命中 + 刚才已经成功取过数：直接复用列表，首屏不再等任何 IO/子进程。
        if (!force
            && game is not null
            && _viewModel.HasSnapshot
            && string.Equals(gameKey, _lastLoadGameKey, StringComparison.Ordinal)
            && DateTimeOffset.UtcNow - _lastLoadCompletedUtc < ReloadFreshWindow)
        {
            return Task.CompletedTask;
        }

        _lastLoadGameKey = gameKey;
        return _reload.RunAsync(
            async token =>
            {
                await _viewModel.LoadAsync(game, token).ConfigureAwait(true);
                if (!token.IsCancellationRequested)
                {
                    _lastLoadCompletedUtc = DateTimeOffset.UtcNow;
                }
            },
            _lifetime.Token,
            ex => AppServices.Logger.Error("AchievementsPage 加载失败", ex));
    }

    /// <summary>缓存键与 ViewModel 保持一致：Steam 游戏用 appid，其余用 gameId。</summary>
    private static string? GameKey(GameInstallation? game) =>
        game is null
            ? null
            : game.SteamAppId is > 0
                ? game.SteamAppId.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)
                : game.GameId;
}
