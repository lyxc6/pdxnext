namespace PdxLauncher.Core.Steam;

using PdxLauncher.Core.Abstractions;

/// <summary>
/// Steam 库列表的磁盘提示（data\steam-library-hint.txt）：注册表 + libraryfolders.vdf 都读不到时，
/// 让它帮离线 / 移动硬盘场景保住上次成功的库根。
/// <para>
/// 每行一条绝对路径；读回时只接受<b>仍存在、且是有效 Steam 库</b>（steamapps 下有
/// libraryfolders.vdf 或 appmanifest_*.acf）的路径，避免失效路径把扫描带偏。
/// </para>
/// </summary>
public sealed class SteamLibraryHintStore
{
    private const string HintFileName = "steam-library-hint.txt";

    private readonly IFileSystem _fileSystem;
    private readonly IAppLogger _logger;
    private readonly string _path;

    /// <summary>构造；<paramref name="dataRoot"/> 是 PdxNext 自己的 data 目录。</summary>
    public SteamLibraryHintStore(IFileSystem fileSystem, IAppLogger logger, string dataRoot)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentException.ThrowIfNullOrWhiteSpace(dataRoot);
        _fileSystem = fileSystem;
        _logger = logger;
        _path = _fileSystem.Combine(dataRoot, HintFileName);
    }

    /// <summary>提示文件的绝对路径（自检用）。</summary>
    public string Path => _path;

    /// <summary>读回仍然有效的库根；文件不存在或无效时返回空列表，不抛异常。</summary>
    public IReadOnlyList<string> Load()
    {
        if (!_fileSystem.FileExists(_path))
        {
            return Array.Empty<string>();
        }

        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var line in _fileSystem.ReadAllText(_path).Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
            {
                var path = line.Trim();
                if (path.Length == 0 || !seen.Add(path))
                {
                    continue;
                }

                if (IsValidLibrary(path))
                {
                    result.Add(path);
                }
            }
        }
        catch (IOException ex)
        {
            _logger.Warn("读取 Steam 库提示失败：" + _path + "：" + ex.Message);
        }
        catch (UnauthorizedAccessException ex)
        {
            _logger.Warn("读取 Steam 库提示无权限：" + _path + "：" + ex.Message);
        }

        return result;
    }

    /// <summary>成功解析后写回：裁剪失效路径、保留真实大小写，原子替换。</summary>
    public void Save(IReadOnlyList<string> libraries)
    {
        ArgumentNullException.ThrowIfNull(libraries);

        var valid = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var library in libraries)
        {
            if (string.IsNullOrWhiteSpace(library) || !seen.Add(library.Trim()))
            {
                continue;
            }

            if (IsValidLibrary(library))
            {
                valid.Add(library.Trim());
            }
        }

        try
        {
            var parent = _fileSystem.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(parent))
            {
                _fileSystem.EnsureDirectory(parent);
            }

            // 没有有效库：去掉陈旧提示，下次启动不会被带偏。
            if (valid.Count == 0 && !_fileSystem.FileExists(_path))
            {
                return;
            }

            _fileSystem.WriteAllTextAtomic(_path, string.Join('\n', valid) + (valid.Count > 0 ? "\n" : string.Empty));
        }
        catch (IOException ex)
        {
            _logger.Warn("写 Steam 库提示失败：" + _path + "：" + ex.Message);
        }
        catch (UnauthorizedAccessException ex)
        {
            _logger.Warn("写 Steam 库提示无权限：" + _path + "：" + ex.Message);
        }
    }

    /// <summary>库根有效性：目录存在，且 steamapps 下有 vdf 或 appmanifest（离线游戏盘也算）。</summary>
    private bool IsValidLibrary(string path)
    {
        if (!_fileSystem.DirectoryExists(path))
        {
            return false;
        }

        var steamApps = _fileSystem.Combine(path, "steamapps");
        if (!_fileSystem.DirectoryExists(steamApps))
        {
            return false;
        }

        if (_fileSystem.FileExists(_fileSystem.Combine(steamApps, "libraryfolders.vdf")))
        {
            return true;
        }

        try
        {
            return _fileSystem.EnumerateFiles(steamApps, "appmanifest_*.acf", recursive: false).Any();
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }
}
