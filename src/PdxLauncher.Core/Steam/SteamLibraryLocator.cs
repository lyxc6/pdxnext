namespace PdxLauncher.Core.Steam;

using PdxLauncher.Core.Abstractions;
using PdxLauncher.Core.Games;
using PdxLauncher.Core.Parsing;

/// <summary>
/// 定位 Steam 库目录：先读注册表拿 Steam 安装路径，再解析
/// <c>&lt;steam&gt;\steamapps\libraryfolders.vdf</c> 得到所有库。
/// 注册表读取没有 IFileSystem 抽象可用（此处按任务约定直接用 Microsoft.Win32.Registry），
/// 其余全部走 <see cref="IFileSystem"/>。
/// </summary>
public sealed class SteamLibraryLocator
{
    private const string SteamKeyPath = @"Software\Valve\Steam";
    private const string SteamKeyPathWow64 = @"SOFTWARE\WOW6432Node\Valve\Steam";
    private const string SteamPathValueName = "SteamPath";
    private const string SteamInstallPathValueName = "InstallPath";

    private readonly IFileSystem _fileSystem;
    private readonly IAppLogger _logger;
    private readonly SteamLibraryHintStore? _hintStore;

    /// <summary>构造。</summary>
    public SteamLibraryLocator(IFileSystem fileSystem, IAppLogger logger)
        : this(fileSystem, logger, hintStore: null)
    {
    }

    /// <summary>构造；可注入库提示存储（离线 / 注册表失效时保住上次成功的库根）。</summary>
    public SteamLibraryLocator(IFileSystem fileSystem, IAppLogger logger, SteamLibraryHintStore? hintStore)
    {
        _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _hintStore = hintStore;
    }

    /// <summary>当前 Steam 安装根目录；找不到返回 null。</summary>
    public string? FindSteamRoot()
    {
        if (!OperatingSystem.IsWindows())
        {
            _logger.Warn("非 Windows 平台，跳过 Steam 注册表探测");
            return null;
        }

        var fromHkcu = ReadRegistryValue(Microsoft.Win32.RegistryHive.CurrentUser, SteamKeyPath, SteamPathValueName);
        if (!string.IsNullOrWhiteSpace(fromHkcu) && _fileSystem.DirectoryExists(Normalize(fromHkcu)))
        {
            return Normalize(fromHkcu);
        }

        var fromHklm = ReadRegistryValue(Microsoft.Win32.RegistryHive.LocalMachine, SteamKeyPathWow64, SteamInstallPathValueName);
        if (!string.IsNullOrWhiteSpace(fromHklm) && _fileSystem.DirectoryExists(Normalize(fromHklm)))
        {
            return Normalize(fromHklm);
        }

        // 兜底：注册表里写的是相对/失效路径时，回退到 HKLM 原值（不校验存在性）
        if (!string.IsNullOrWhiteSpace(fromHklm))
        {
            return Normalize(fromHklm);
        }

        if (!string.IsNullOrWhiteSpace(fromHkcu))
        {
            return Normalize(fromHkcu);
        }

        _logger.Warn("未能从注册表读到 Steam 安装路径");
        return null;
    }

    /// <summary>
    /// 返回所有 Steam 库根目录（含 Steam 自身的安装目录），去重、按发现顺序排列。
    /// <para>
    /// 四路来源（都只做存在性与内容校验，不硬编码任何盘符）：注册表 + vdf、上次成功提示、
    /// Steam 默认安装位置自举扫描、Paradox 独立库。注册表失效 / 离线 / 移动硬盘时仍能找回库。
    /// </para>
    /// </summary>
    public IReadOnlyList<string> FindLibraries()
    {
        var candidates = new List<string>();

        // 注意顺序：vdf 里的库路径是用户磁盘上的真实大小写（例如 D:\app\Steam），
        // 而注册表的 SteamPath 常常是安装时写死的小写形态（d:/app/steam）。
        // 必须先收 vdf 的路径、最后再补 steamRoot，否则小写形态会先占坑，
        // 把 vdf 里正确大小写的同一条库判为重复而丢弃，进而污染 InstallRoot/ExePath。
        var steamRoot = FindSteamRoot();
        if (steamRoot is not null)
        {
            var vdfPath = _fileSystem.Combine(steamRoot, "steamapps", "libraryfolders.vdf");
            candidates.AddRange(ReadLibraryFolders(vdfPath));
            candidates.Add(steamRoot);
        }

        // 上次成功解析的库（离线 / 注册表被改坏时的兜底）。
        if (_hintStore is not null)
        {
            candidates.AddRange(_hintStore.Load());
        }

        // 独立自举扫描：不依赖注册表，也不依赖 FindLibraries 本身的结果（避免循环依赖）。
        candidates.AddRange(BootstrapFromDefaults());
        candidates.AddRange(BootstrapFromParadoxLibraries());

        return ResolveLibraries(candidates, _fileSystem);
    }

    /// <summary>
    /// 纯函数：把候选库根列表归一化、只保留存在的目录、OrdinalIgnoreCase 去重并保留首次出现的真实大小写。
    /// <paramref name="mainRoot"/>（如果有）放到最前，保证「装 Steam 自己的库」优先。
    /// </summary>
    public static IReadOnlyList<string> ResolveLibraries(IEnumerable<string> candidates, IFileSystem fileSystem, string? mainRoot = null)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(fileSystem);

        var results = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return;
            }

            var normalized = path.Replace('/', '\\').TrimEnd('\\');
            if (normalized.Length > 0 && fileSystem.DirectoryExists(normalized) && seen.Add(normalized))
            {
                results.Add(normalized);
            }
        }

        Add(mainRoot);
        foreach (var candidate in candidates)
        {
            Add(candidate);
        }

        return results;
    }

    /// <summary>
    /// 把成功解析出的库写回提示文件（调用方在确认库列表可用后调用）；失败只记 Warn。
    /// </summary>
    public void SaveHint(IReadOnlyList<string> libraries)
    {
        if (_hintStore is not null)
        {
            _hintStore.Save(libraries);
        }
    }

    /// <summary>
    /// 自举：扫 Steam 默认安装位置下的 <c>steamapps\appmanifest_*.acf</c> / <c>steamapps\common\*</c>，
    /// 把包含这些内容的目录当作库根。这里只读固定相对结构，不需要注册表、也不需要库列表。
    /// </summary>
    private IReadOnlyList<string> BootstrapFromDefaults()
    {
        var results = new List<string>();
        foreach (var root in SteamClientLocator.DefaultRootsForDiscovery())
        {
            if (string.IsNullOrWhiteSpace(root) || !_fileSystem.DirectoryExists(root))
            {
                continue;
            }

            var steamApps = _fileSystem.Combine(root, "steamapps");
            if (!_fileSystem.DirectoryExists(steamApps))
            {
                continue;
            }

            // 这是 Steam 自身的安装目录（可能不在 vdf 里，例如注册表被改坏）。
            if (_fileSystem.FileExists(_fileSystem.Combine(steamApps, "libraryfolders.vdf"))
                || SafeEnumerateFiles(steamApps, "appmanifest_*.acf").Any())
            {
                results.Add(root);
            }

            // 挂载在 Steam 安装目录下的其它库：libraryfolders.vdf 里未必登记（离线时常见）。
            var common = _fileSystem.Combine(steamApps, "common");
            if (!_fileSystem.DirectoryExists(common))
            {
                continue;
            }

            foreach (var gameDirectory in SafeEnumerateDirectories(common))
            {
                // <root>\steamapps\common\<game> → 库根就是 root（已在上面加入，不重复）。
                if (!string.IsNullOrWhiteSpace(gameDirectory))
                {
                    results.Add(root);
                }
            }
        }

        return results;
    }

    /// <summary>
    /// Paradox 独立游戏库也可能是 mod 的实际存放位置，纳入候选集（只做存在性过滤）。
    /// 这里只取库根本身；游戏装在其中哪个子目录由 GameCatalog 独立发现，不构成循环依赖。
    /// </summary>
    private IReadOnlyList<string> BootstrapFromParadoxLibraries()
    {
        try
        {
            return new ParadoxLauncherLibraryLocator(_fileSystem, _logger).FindLibraries();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.Warn("定位 Paradox 独立库失败：" + ex.Message);
            return Array.Empty<string>();
        }
    }

    private IEnumerable<string> SafeEnumerateFiles(string directory, string pattern)
    {
        try
        {
            return _fileSystem.EnumerateFiles(directory, pattern, recursive: false).ToArray();
        }
        catch (IOException)
        {
            return Array.Empty<string>();
        }
        catch (UnauthorizedAccessException)
        {
            return Array.Empty<string>();
        }
    }

    private IEnumerable<string> SafeEnumerateDirectories(string directory)
    {
        try
        {
            return _fileSystem.EnumerateDirectories(directory).ToArray();
        }
        catch (IOException)
        {
            return Array.Empty<string>();
        }
        catch (UnauthorizedAccessException)
        {
            return Array.Empty<string>();
        }
    }

    /// <summary>
    /// 解析 libraryfolders.vdf，取出全部 <c>path</c> 值。
    /// 兼容新旧两种 schema：新的是 <c>"0" { "path" "..." }</c>，旧的是 <c>"1" "D:\\Steam"</c>。
    /// </summary>
    public IReadOnlyList<string> ReadLibraryFolders(string libraryFoldersVdfPath)
    {
        ArgumentNullException.ThrowIfNull(libraryFoldersVdfPath);
        var results = new List<string>();
        if (!_fileSystem.FileExists(libraryFoldersVdfPath))
        {
            _logger.Warn("libraryfolders.vdf 不存在: " + libraryFoldersVdfPath);
            return results;
        }

        ValveKeyValuesNode root;
        try
        {
            root = ValveKeyValuesParser.ParseFile(_fileSystem, libraryFoldersVdfPath);
        }
        catch (IOException ex)
        {
            _logger.Warn("解析 libraryfolders.vdf 失败: " + libraryFoldersVdfPath + " (" + ex.Message + ")");
            return results;
        }
        catch (UnauthorizedAccessException ex)
        {
            _logger.Warn("无权读取 libraryfolders.vdf: " + libraryFoldersVdfPath + " (" + ex.Message + ")");
            return results;
        }

        var container = root.FindChild("libraryfolders") ?? root;
        foreach (var child in container.Children)
        {
            if (child.IsBlock)
            {
                var path = child.GetValue("path");
                if (!string.IsNullOrWhiteSpace(path))
                {
                    results.Add(Normalize(path));
                }

                continue;
            }

            // 旧 schema：键是序号，值是路径本身（跳过 "contentstatsid" 之类的元数据键）
            if (child.Value is null || child.Value.Length == 0)
            {
                continue;
            }

            var looksLikeIndex = int.TryParse(child.Key, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out _);
            if (looksLikeIndex && (child.Value.Contains(":\\", StringComparison.Ordinal) || child.Value.Contains(":/", StringComparison.Ordinal)))
            {
                results.Add(Normalize(child.Value));
            }
        }

        return results;
    }

    private string? ReadRegistryValue(Microsoft.Win32.RegistryHive hive, string keyPath, string valueName)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        try
        {
            using var baseKey = Microsoft.Win32.RegistryKey.OpenBaseKey(hive, Microsoft.Win32.RegistryView.Registry64);
            using var key = baseKey.OpenSubKey(keyPath, writable: false);
            var value = key?.GetValue(valueName) as string;
            return value;
        }
        catch (System.Security.SecurityException ex)
        {
            _logger.Warn("读取注册表被拒绝: " + hive + "\\" + keyPath + " (" + ex.Message + ")");
            return null;
        }
        catch (UnauthorizedAccessException ex)
        {
            _logger.Warn("无权读取注册表: " + hive + "\\" + keyPath + " (" + ex.Message + ")");
            return null;
        }
        catch (IOException ex)
        {
            _logger.Warn("读取注册表失败: " + hive + "\\" + keyPath + " (" + ex.Message + ")");
            return null;
        }
    }

    private string Normalize(string path) => path.Replace('/', '\\').TrimEnd('\\');
}
