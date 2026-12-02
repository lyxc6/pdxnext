namespace PdxLauncher.Core.Playsets;

using PdxLauncher.Core.Abstractions;
using PdxLauncher.Core.Contracts;
using PdxLauncher.Core.Infrastructure;
using PdxLauncher.Core.LoadFiles;
using PdxLauncher.Core.Steam;

/// <summary>重定位时可用的候选根（全部来自探测结果 / 游戏信息，绝不硬编码盘符）。</summary>
/// <param name="SteamLibraries">注册表 / vdf / hint / 自举扫描得到的全部 Steam 库根。</param>
/// <param name="GameInstallRoot">游戏安装根目录；用来定位「装这个游戏的库」。</param>
/// <param name="GameDataDir">游戏文档目录（本地 mod 的相对身份基准）。</param>
/// <param name="ModDir">本地 mod 根目录（&lt;gameDataDir&gt;\mod）。</param>
public sealed record RelocationRoots(
    IReadOnlyList<string> SteamLibraries,
    string? GameInstallRoot,
    string? GameDataDir,
    string? ModDir);

/// <summary>重定位用了哪条候选路径规则；仅用于诊断 / 自检。</summary>
public enum RelocationStrategy
{
    /// <summary>没有输入路径。</summary>
    None,

    /// <summary>原路径本身有效。</summary>
    Original,

    /// <summary>按旧路径里的 workshop/content/&lt;appid&gt;/&lt;workshopId&gt; 尾巴找。</summary>
    WorkshopTail,

    /// <summary>按 steamAppId + workshopId 拼标准工坊路径找。</summary>
    WorkshopId,

    /// <summary>本地 mod：相对 gameDataDir / ModDir 的相对路径尾巴。</summary>
    LocalRelative,

    /// <summary>跨库按叶子目录名兜底。</summary>
    DirectoryName,

    /// <summary>各候选都无效：路径设为 null，调用方必须跳过，不能回写旧值。</summary>
    Missing,
}

/// <summary>重定位结果。<see cref="Path"/> 为 null 表示无法在磁盘上找回有效内容。</summary>
public sealed record RelocatedPath(
    string? Path,
    bool IsValid,
    RelocationStrategy Strategy,
    string? ReasonKey = null);

/// <summary>候选内容形态：目录型（descriptor.mod / .metadata）或压缩包型。</summary>
public enum ModContentKind
{
    Directory,
    Archive,
}

/// <summary>
/// mod 路径重定位：库里记录的绝对路径可能因为 Steam 库搬迁、移动硬盘、多库、离线、
/// 注册表失效而陈旧。本类把「旧路径 → 新磁盘上的真实路径」收敛成一个纯判定（只读 IFileSystem），
/// 所有写库与写加载文件的入口都必须先过这里。
/// <para>
/// 确定性：候选按「装这个游戏的库 → 原路径 → 各库 workshop 尾巴 → 各库 appId/workshopId →
/// 本地相对根 → 跨库叶子兜底」排序，OrdinalIgnoreCase 去重但保留首次出现的真实大小写。
/// 只有内容校验通过的目录才算有效（空骨架 / 错盘同名不算）。
/// </para>
/// </summary>
public sealed class ModPathRelocator
{
    private const string SteamAppsSegment = "steamapps";
    private const string WorkshopSegment = "workshop";
    private const string ContentSegment = "content";
    private const string MetadataDirectoryName = ".metadata";
    private const string MetadataFileName = "metadata.json";
    private const string DescriptorFileName = "descriptor.mod";
    private const int MinimumWorkshopTailSegments = 3;

    private readonly IFileSystem _fileSystem;
    private readonly IAppLogger _logger;
    private readonly Func<LibrarySnapshot> _libraries;

    /// <summary>构造；<paramref name="libraries"/> 返回全进程共享的库快照。</summary>
    public ModPathRelocator(IFileSystem fileSystem, IAppLogger logger, Func<LibrarySnapshot> libraries)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(libraries);
        _fileSystem = fileSystem;
        _logger = logger;
        _libraries = libraries;
    }

    /// <summary>
    /// 尝试把陈旧路径重定位到磁盘上有效的新路径。
    /// <para>失败一律返回 <c>Path=null</c> + <see cref="ModLoadRules.WarnMissingPath"/>；
    /// 调用方据此「跳过并告警」，绝不写回旧路径。</para>
    /// </summary>
    /// <param name="stalePath">库里 / 描述文件里的旧绝对路径，可为 null。</param>
    /// <param name="roots">候选根集合。</param>
    /// <param name="steamAppId">Steam app id（工坊路径用）。</param>
    /// <param name="workshopId">创意工坊 id；null 时退化为「含描述文件即可」。</param>
    /// <param name="kind">目录型 / 压缩包型。</param>
    public RelocatedPath TryRelocate(
        string? stalePath,
        RelocationRoots roots,
        int? steamAppId,
        string? workshopId,
        ModContentKind kind)
    {
        ArgumentNullException.ThrowIfNull(roots);
        if (string.IsNullOrWhiteSpace(stalePath))
        {
            return new RelocatedPath(null, false, RelocationStrategy.None, ModLoadRules.WarnNoPath);
        }

        var trimmed = stalePath.Trim();
        if (IsValid(trimmed, workshopId, kind))
        {
            return new RelocatedPath(trimmed, true, RelocationStrategy.Original, null);
        }

        var libraries = OrderedLibraries(roots);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { trimmed };
        var leaf = LeafOf(trimmed);

        // 1) 旧路径尾巴：steamapps\workshop\content\<appid>\<id> 整段不动，只换库根。
        //    它同时携带 appid 与 mod id，是最可信的身份，install-root 库优先。
        if (ExtractWorkshopTail(trimmed) is { } tail)
        {
            foreach (var library in libraries)
            {
                if (TryCandidate(Combine(library, SteamAppsSegment, tail), RelocationStrategy.WorkshopTail) is { } found)
                {
                    return found;
                }
            }

            // install-root 库漏检时，从游戏安装根上溯 steamapps 再拼一次。
            if (TryGetSteamAppsRoot(roots.GameInstallRoot) is { } steamApps
                && TryCandidate(Combine(steamApps, tail), RelocationStrategy.WorkshopTail) is { } fromInstallRoot)
            {
                return fromInstallRoot;
            }
        }

        // 2) steamAppId + workshopId 的标准工坊目录。
        if (steamAppId is not null && workshopId is not null)
        {
            var appIdText = steamAppId.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
            foreach (var library in libraries)
            {
                var candidate = Combine(library, SteamAppsSegment, WorkshopSegment, ContentSegment, appIdText, workshopId);
                if (TryCandidate(candidate, RelocationStrategy.WorkshopId) is { } found)
                {
                    return found;
                }
            }

            if (TryGetSteamAppsRoot(roots.GameInstallRoot) is { } steamApps
                && TryCandidate(
                    Combine(steamApps, WorkshopSegment, ContentSegment, appIdText, workshopId),
                    RelocationStrategy.WorkshopId) is { } fromInstallRoot)
            {
                return fromInstallRoot;
            }
        }

        // 3) 本地 mod：相对 gameDataDir / ModDir 的相对路径尾巴（盘符变了身份也不变）。
        foreach (var root in LocalRoots(roots))
        {
            if (TryRelativeTail(trimmed, root) is { } relative
                && TryCandidate(Combine(root, relative), RelocationStrategy.LocalRelative) is { } found)
            {
                return found;
            }
        }

        // 4) 跨库叶子兜底：只按目录名找，内容校验挡住空骨架 / 错 mod。
        if (leaf.Length > 0)
        {
            foreach (var library in libraries)
            {
                var contentRoot = Combine(library, SteamAppsSegment, WorkshopSegment, ContentSegment);
                if (!_fileSystem.DirectoryExists(contentRoot))
                {
                    continue;
                }

                foreach (var appDirectory in SafeEnumerateDirectories(contentRoot))
                {
                    if (TryCandidate(Combine(appDirectory, leaf), RelocationStrategy.DirectoryName) is { } found)
                    {
                        return found;
                    }
                }
            }

            // 本地 mod 根下的叶子（gameDataDir 已整体搬迁时相对尾巴已经覆盖，这里兜底）。
            foreach (var root in LocalRoots(roots))
            {
                if (TryCandidate(Combine(root, leaf), RelocationStrategy.DirectoryName) is { } found)
                {
                    return found;
                }
            }
        }

        return new RelocatedPath(null, false, RelocationStrategy.Missing, ModLoadRules.WarnMissingPath);

        RelocatedPath? TryCandidate(string candidate, RelocationStrategy strategy)
        {
            if (string.IsNullOrWhiteSpace(candidate) || !seen.Add(candidate))
            {
                return null;
            }

            return IsValid(candidate, workshopId, kind)
                ? new RelocatedPath(candidate, true, strategy, null)
                : null;
        }
    }

    /// <summary>内容校验：目录必须含 descriptor.mod 或 .metadata/metadata.json；传 workshopId 时还要对上 id。</summary>
    internal bool HasValidContent(string directory, string? workshopId)
    {
        var descriptor = Combine(directory, DescriptorFileName);
        if (_fileSystem.FileExists(descriptor) && DescriptorMatches(descriptor, workshopId))
        {
            return true;
        }

        var metadata = Combine(directory, MetadataDirectoryName, MetadataFileName);
        return _fileSystem.FileExists(metadata) && MetadataMatches(metadata, workshopId);
    }

    /// <summary>候选库顺序：装这个游戏的库（从 InstallRoot 上溯）排最前，其余按注入顺序。</summary>
    private IReadOnlyList<string> OrderedLibraries(RelocationRoots roots)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var libraries = roots.SteamLibraries.Count > 0 ? roots.SteamLibraries : _libraries().Value;

        void Add(string? path)
        {
            if (!string.IsNullOrWhiteSpace(path) && seen.Add(path.Trim()))
            {
                result.Add(path.Trim());
            }
        }

        var preferred = InstallRootLibrary(roots.GameInstallRoot);
        if (preferred is not null)
        {
            Add(preferred);
        }

        foreach (var library in libraries)
        {
            Add(library);
        }

        // 游戏安装根推导出的 steamapps 的父目录也是一种库根（即使没进 snapshot）。
        if (preferred is null && TryGetSteamAppsRoot(roots.GameInstallRoot) is { } steamApps)
        {
            Add(_fileSystem.GetDirectoryName(steamApps));
        }

        return result;
    }

    private string? InstallRootLibrary(string? installRoot)
    {
        if (TryGetSteamAppsRoot(installRoot) is not { } steamApps)
        {
            return null;
        }

        var candidate = _fileSystem.GetDirectoryName(steamApps);
        return !string.IsNullOrWhiteSpace(candidate) && _fileSystem.DirectoryExists(candidate) ? candidate : null;
    }

    private static string? TryGetSteamAppsRoot(string? installRoot)
    {
        if (string.IsNullOrWhiteSpace(installRoot))
        {
            return null;
        }

        try
        {
            // <library>\steamapps\common\<game> → <library>\steamapps
            return Path.GetFullPath(Path.Combine(installRoot.Trim(), "..", ".."));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException
                                        or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private IEnumerable<string> LocalRoots(RelocationRoots roots)
    {
        foreach (var root in new[] { roots.ModDir, roots.GameDataDir })
        {
            if (!string.IsNullOrWhiteSpace(root))
            {
                yield return root.Trim();
            }
        }
    }

    private static string? TryRelativeTail(string path, string root)
    {
        var normalizedPath = path.Replace('/', '\\').TrimEnd('\\');
        var normalizedRoot = root.Replace('/', '\\').TrimEnd('\\');
        var marker = "\\mod\\";
        var index = normalizedPath.LastIndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (index >= 0 && index + marker.Length < normalizedPath.Length)
        {
            return normalizedPath[(index + marker.Length)..].Replace('\\', Path.DirectorySeparatorChar);
        }

        // 不在 mod 目录下：退化为 path 相对 root 尾巴，至少能覆盖整个 gameDataDir 搬迁。
        var rootLeaf = LeafOf(normalizedRoot);
        if (rootLeaf.Length > 0)
        {
            var rootIndex = normalizedPath.LastIndexOf("\\" + rootLeaf + "\\", StringComparison.OrdinalIgnoreCase);
            if (rootIndex >= 0 && rootIndex + rootLeaf.Length + 2 < normalizedPath.Length)
            {
                return normalizedPath[(rootIndex + rootLeaf.Length + 2)..].Replace('\\', Path.DirectorySeparatorChar);
            }
        }

        return null;
    }

    private bool IsValid(string path, string? workshopId, ModContentKind kind)
    {
        if (kind == ModContentKind.Archive)
        {
            return _fileSystem.FileExists(path);
        }

        return _fileSystem.DirectoryExists(path) && HasValidContent(path, workshopId);
    }

    private bool DescriptorMatches(string descriptor, string? workshopId)
    {
        if (string.IsNullOrWhiteSpace(workshopId))
        {
            return true;
        }

        try
        {
            foreach (var line in _fileSystem.ReadAllText(descriptor).Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
            {
                var text = line.Trim();
                var separator = text.IndexOf('=');
                if (separator <= 0)
                {
                    continue;
                }

                var key = text[..separator].Trim().Trim('"');
                if (!string.Equals(key, "remote_file_id", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(key, "steamId", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var value = text[(separator + 1)..].Trim().Trim('"');
                return string.Equals(value, workshopId, StringComparison.Ordinal);
            }
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }

        // descriptor 里没有 id 键：目录名/指针可兜底，不算校验失败。
        return true;
    }

    private bool MetadataMatches(string metadata, string? workshopId)
    {
        // metadata.json 的 "id" 字段多数是 PDX 侧 id（真机 "tech.res" 之类），不是工坊 id；
        // 只有它恰好是纯数字时才当作工坊 id 校验。工坊 id 通常来自目录名，此时只要求描述文件可读。
        byte[] bytes;
        try
        {
            bytes = _fileSystem.ReadAllBytes(metadata);
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(workshopId))
        {
            return true;
        }

        // "id" 是纯数字时很可能是工坊 id：能对上就接受，对不上再看 remote_file_id。
        // 非数字（"tech.res" 等 PDX id）一律不拿它判失败，避免把有效 mod 误杀。
        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(JsonBytes.WithoutBom(bytes));
            var root = document.RootElement;
            if (root.ValueKind != System.Text.Json.JsonValueKind.Object)
            {
                return true;
            }

            foreach (var propertyName in new[] { "remote_file_id", "id", "steamId" })
            {
                if (!root.TryGetProperty(propertyName, out var property))
                {
                    continue;
                }

                var value = property.ValueKind switch
                {
                    System.Text.Json.JsonValueKind.String => property.GetString(),
                    System.Text.Json.JsonValueKind.Number => property.GetRawText(),
                    _ => null,
                };
                var trimmed = value?.Trim();
                if (SteamWorkshop.IsAllDigits(trimmed)
                    && string.Equals(trimmed, workshopId, StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }
        catch (System.Text.Json.JsonException)
        {
            // 内容损坏不算有效 mod。
            return false;
        }

        return true;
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

    private static string? ExtractWorkshopTail(string? dirPath)
    {
        if (string.IsNullOrWhiteSpace(dirPath))
        {
            return null;
        }

        var segments = dirPath.Trim().Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        for (var index = 0; index < segments.Length; index++)
        {
            if (!string.Equals(segments[index], SteamAppsSegment, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var count = segments.Length - index - 1;
            if (count < MinimumWorkshopTailSegments)
            {
                return null;
            }

            return string.Join(Path.DirectorySeparatorChar, segments, index + 1, count);
        }

        return null;
    }

    private static string LeafOf(string path)
    {
        var trimmed = path.TrimEnd('\\', '/');
        var index = trimmed.LastIndexOfAny(['\\', '/']);
        return index < 0 ? trimmed : trimmed[(index + 1)..];
    }

    private string Combine(params string[] parts) => _fileSystem.Combine(parts);
}

/// <summary>
/// 全仓唯一的 mod 身份口径：注册表 id → 工坊 id → 相对路径 → 绝对目录 → id。
/// 抽出来让 ModCatalog 去重、PlaySetEditor 合并、指纹比较用同一套口径，避免域名分裂。
/// </summary>
public static class ModIdentity
{
    /// <summary>从工坊 id 反解不出来的注册 id 也要参与别名，供跨库重定位后仍能对上。</summary>
    public static string Key(PlaySetMod mod)
    {
        ArgumentNullException.ThrowIfNull(mod);
        if (!string.IsNullOrWhiteSpace(mod.GameRegistryId))
        {
            return "reg:" + mod.GameRegistryId.Trim().Replace('\\', '/').ToUpperInvariant();
        }

        if (SteamWorkshop.GetWorkshopId(mod.SteamId, mod.GameRegistryId) is { } workshopId)
        {
            return "steam:" + workshopId;
        }

        if (!string.IsNullOrWhiteSpace(mod.DirPath))
        {
            return "dir:" + mod.DirPath.Trim().TrimEnd('\\', '/').ToUpperInvariant();
        }

        return "id:" + mod.ModId.ToString("N");
    }

    /// <summary>别名集合：主匹配键失配时按这些别名兜底（都是大小写不敏感的字符串）。</summary>
    public static IEnumerable<string> Aliases(PlaySetMod mod)
    {
        ArgumentNullException.ThrowIfNull(mod);
        if (!string.IsNullOrWhiteSpace(mod.GameRegistryId))
        {
            yield return "reg:" + mod.GameRegistryId.Trim().Replace('\\', '/').ToUpperInvariant();
        }

        var workshopId = SteamWorkshop.GetWorkshopId(mod.SteamId, mod.GameRegistryId);
        if (workshopId is not null)
        {
            yield return "steam:" + workshopId;
        }

        foreach (var path in new[] { mod.DirPath, mod.ArchivePath })
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                continue;
            }

            var trimmed = path.Trim().TrimEnd('\\', '/');
            yield return "dir:" + trimmed.ToUpperInvariant();
            var segments = trimmed.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length > 0)
            {
                yield return "tail:" + segments[^1].ToUpperInvariant();
            }
        }

        yield return "id:" + mod.ModId.ToString("N");
    }

    /// <summary>
    /// 本地 mod 的稳定身份：gameId + 相对 gameDataDir/ModDir 的路径 + 名称（盘符无关）。
    /// 库搬家后同一个本地 mod 不会因绝对路径变化生成新的 Guid。
    /// </summary>
    public static string LocalIdentityKey(GameInstallation game, string dirOrArchive, string name)
    {
        ArgumentNullException.ThrowIfNull(game);
        var relative = RelativeToRoot(dirOrArchive, game.ModDir) ?? RelativeToRoot(dirOrArchive, game.GameDataDir);
        var identity = relative ?? dirOrArchive.Trim().TrimEnd('\\', '/');
        return game.GameId + "|" + identity.Replace('\\', '/').ToUpperInvariant() + "|" + name.ToUpperInvariant();
    }

    /// <summary>
    /// 原始字段版去重键（磁盘扫描中转形态 ModRecord 用）：工坊 id → 目录 → 注册表 id → 名称。
    /// <para>
    /// 工坊 id 优先是必须的：同一个工坊 mod 会同时被 <c>mod\ugc_X.mod</c> 指针（有 registryId）
    /// 与工坊目录里的 descriptor.mod（无 registryId）扫出来，只有以工坊 id 为键才能合并成一条。
    /// </para>
    /// </summary>
    public static string RecordKey(string? steamId, string? dirPath, string gameRegistryId, string name)
    {
        if (SteamWorkshop.GetWorkshopId(steamId, gameRegistryId) is { } workshopId)
        {
            return "steam:" + workshopId;
        }

        if (!string.IsNullOrWhiteSpace(dirPath))
        {
            return "dir:" + dirPath.Trim().TrimEnd('\\', '/').ToUpperInvariant();
        }

        if (!string.IsNullOrWhiteSpace(gameRegistryId))
        {
            return "reg:" + gameRegistryId.Trim().Replace('\\', '/').ToUpperInvariant();
        }

        return "name:" + name.ToUpperInvariant();
    }

    private static string? RelativeToRoot(string path, string? root)
    {
        if (string.IsNullOrWhiteSpace(root))
        {
            return null;
        }

        var normalizedRoot = root.Trim().TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        var normalizedPath = path.Trim().Replace('/', Path.DirectorySeparatorChar);
        return normalizedPath.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase)
            ? normalizedPath[normalizedRoot.Length..]
            : null;
    }
}
