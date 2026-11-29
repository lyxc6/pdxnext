namespace PdxLauncher.Achievements;

using System.Globalization;
using System.Text;

using PdxLauncher.Core.Abstractions;
using PdxLauncher.Core.Steam;

/// <summary>
/// 从游戏本地成就脚本里读取条件。只读安装目录下固定几个文本位置，不写盘、不起进程。
/// 匹配是严格相等的：Steam API 名 == 脚本块名，或 == 块内 localization 字段值，
/// 或 == 本地化提示键；绝不做相似度/模糊匹配。
/// </summary>
public sealed partial class AchievementConditionReader(IFileSystem fileSystem)
{
    /// <summary>单段脚本最多展示多少字符；超出后截断并标注，避免详情撑爆 UI。</summary>
    public const int MaxScriptLength = 2000;

    private const int MaxAliasDepth = 8;

    /// <summary>
    /// 提示键间接层：<c>common/trigger_localization/*.txt</c> 里的
    /// <c>xxx_trigger = { global = ACHIEVEMENT_DESC_xxx }</c>。官方提示词先落在这里的键上，
    /// 再指向真正的本地化条目，只查成就 yml 会一条都拿不到。
    /// </summary>
    private static readonly string[] TriggerLocalizationDirectories =
    [
        "game/common/trigger_localization",
        "common/trigger_localization",
    ];

    /// <summary>
    /// 每个安装目录的脚本索引（块名 / localization 字段 → 块内容），只在第一次 <see cref="Read"/> 时建立。
    /// <para>
    /// 成就页一次刷新要查几百条成就；不做索引时每查一条都要重读并重扫全部成就脚本
    /// （CK3 是 12 份 / 80 KB），累计能把界面拖住好几秒。索引按「读取器实例」缓存，
    /// 数据源每次刷新都会新建一个读取器，因此不会跨刷新读到旧脚本。
    /// </para>
    /// </summary>
    private readonly Dictionary<string, IReadOnlyList<ScriptFileIndex>> _indexes =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>提示键间接层索引，按安装目录缓存（只在第一次 <see cref="Read"/> 时建立）。</summary>
    private readonly Dictionary<string, IReadOnlyDictionary<string, TriggerHint>> _hintKeyIndexes =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 索引对应的脚本清单签名（脚本路径 + 体积、trigger_localization 目录时间戳）。
    /// <para>
    /// 索引一旦建立就会一直复用；如果同一读取器使用期间脚本被增删改（自检会在同一目录里追加文件，
    /// 真实场景是玩家装/删 mod），签名变了就必须重建，否则新成就永远查不到条件。
    /// </para>
    /// </summary>
    private readonly Dictionary<string, string> _indexSignatures = new(StringComparer.OrdinalIgnoreCase);

    private static readonly string[] ScriptDirectories =
    [
        "",
        "game/common/achievements",
        "game/main_menu/common/achievements",
        "game/common",
        "common",
    ];

    /// <summary>
    /// 读一个成就的条件。文件缺失 / 读失败 / 内容损坏都退化成空结果：
    /// 本类没有 logger，条件只是装饰性详情，绝不因为读不到而让成就页失败。
    /// </summary>
    /// <param name="installRoot">游戏安装根目录。</param>
    /// <param name="apiName">Steam 成就 API 名。</param>
    /// <param name="localization">游戏本地化键 → 文案；大小写不敏感。</param>
    public AchievementConditionInfo Read(
        string installRoot,
        string apiName,
        IReadOnlyDictionary<string, string> localization)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);
        ArgumentNullException.ThrowIfNull(localization);
        if (string.IsNullOrWhiteSpace(installRoot) || string.IsNullOrWhiteSpace(apiName))
        {
            return AchievementConditionInfo.Empty;
        }

        var strings = localization;
        var name = apiName.Trim();
        try
        {
            var files = GetIndex(installRoot);
            var hintKeys = _hintKeyIndexes[installRoot];
            var hit = FindBlock(files, name);
            if (hit is { } found)
            {
                return BuildInfo(found.Block, name, RelativeSource(installRoot, found.Path), strings, hintKeys);
            }

            // 未命中才关心「脚本是不是变了」：命中路径只做字典查找，218 条成就不会重复枚举目录。
            // 变了就重建一次再查（自检会在同一读取器下往同一安装目录追加脚本）。
            if (IsSignatureFresh(installRoot))
            {
                return AchievementConditionInfo.Empty;
            }

            files = GetIndex(installRoot, force: true);
            hintKeys = _hintKeyIndexes[installRoot];
            return FindBlock(files, name) is { } refreshed
                ? BuildInfo(refreshed.Block, name, RelativeSource(installRoot, refreshed.Path), strings, hintKeys)
                : AchievementConditionInfo.Empty;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            // 条件只是装饰性详情：索引建不起来就等于没条件，绝不让成就页失败。
            return AchievementConditionInfo.Empty;
        }
    }

    /// <summary>按块名 / localization 字段精确找块，返回块内容与来源文件。</summary>
    private static (string Block, string Path)? FindBlock(IReadOnlyList<ScriptFileIndex> files, string name)
    {
        foreach (var file in files)
        {
            if (file.Blocks.TryGetValue(name, out var block) && block.Length > 0)
            {
                return (block, file.Path);
            }

            if (file.ByLocalization.TryGetValue(name, out var localizedBlock) && localizedBlock.Length > 0)
            {
                return (localizedBlock, file.Path);
            }
        }

        return null;
    }

    /// <summary>索引是否仍与磁盘一致（目录时间戳 + 脚本列表 + 体积）。</summary>
    private bool IsSignatureFresh(string installRoot)
    {
        if (!_indexSignatures.TryGetValue(installRoot, out var cachedSignature))
        {
            return false;
        }

        return string.Equals(cachedSignature, BuildSignature(installRoot), StringComparison.Ordinal);
    }

    /// <summary>取（必要时建立）某个安装目录的脚本索引。</summary>
    private IReadOnlyList<ScriptFileIndex> GetIndex(string installRoot, bool force = false)
    {
        if (!force && _indexes.TryGetValue(installRoot, out var cached))
        {
            return cached;
        }

        var signature = BuildSignature(installRoot);
        var files = new List<ScriptFileIndex>();
        var hintIndex = new Dictionary<string, TriggerHint>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in FindScriptPaths(installRoot))
        {
            string text;
            try
            {
                if (!fileSystem.FileExists(path))
                {
                    continue;
                }

                text = fileSystem.ReadAllText(path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
            {
                continue;
            }

            files.Add(BuildFileIndex(path, text));
        }

        foreach (var relative in TriggerLocalizationDirectories)
        {
            var directory = Path.Combine(
                installRoot,
                relative.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar));
            foreach (var path in EnumerateFiles(directory, "*.txt"))
            {
                string text;
                try
                {
                    if (!fileSystem.FileExists(path))
                    {
                        continue;
                    }

                    text = fileSystem.ReadAllText(path);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
                {
                    continue;
                }

                foreach (var (key, block) in ReadTopLevelBlocks(text))
                {
                    var hint = TriggerHint.FromBlock(block);
                    if (hint.HasAny)
                    {
                        hintIndex.TryAdd(key, hint);
                    }
                }
            }
        }

        _indexes[installRoot] = files;
        _hintKeyIndexes[installRoot] = hintIndex;
        _indexSignatures[installRoot] = signature;
        return files;
    }

    /// <summary>
    /// 脚本集合的轻量签名：目录时间戳 + 路径 + 体积。
    /// <para>
    /// 只做「一次目录枚举 + 目录 mtime」，不逐文件 stat：218 条成就×每条 13 份脚本会多出上千次系统调用。
    /// 代价是同一秒内被追加内容（大小不变）可能漏判，这在真实场景（游戏更新 / 装删 mod）不会发生。
    /// </para>
    /// </summary>
    private string BuildSignature(string installRoot)
    {
        var parts = new List<string>();
        try
        {
            foreach (var path in FindScriptPaths(installRoot))
            {
                parts.Add(path + "|" + fileSystem.GetFileSize(path));
            }

            foreach (var relative in TriggerLocalizationDirectories)
            {
                var directory = Path.Combine(
                    installRoot,
                    relative.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar));
                parts.Add(DirectoryStamp(directory));
                foreach (var path in EnumerateFiles(directory, "*.txt"))
                {
                    parts.Add(path + "|" + fileSystem.GetFileSize(path));
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return string.Empty;
        }

        parts.Sort(StringComparer.OrdinalIgnoreCase);
        return string.Join('\n', parts);
    }

    /// <summary>目录修改时间（目录内容增删都会变）；读不到就用空串。</summary>
    private static string DirectoryStamp(string directory)
    {
        try
        {
            return directory + "|" + Directory.GetLastWriteTimeUtc(directory).Ticks.ToString(CultureInfo.InvariantCulture);
        }
        catch (Exception)
        {
            return string.Empty;
        }
    }

    /// <summary>枚举顶层 <c>name = { ... }</c> 块（跳过注释与未闭合块）。</summary>
    private static IEnumerable<(string Key, string Block)> ReadTopLevelBlocks(string text)
    {
        var index = 0;
        while (index < text.Length)
        {
            if (!TryFindAssignment(text, index, out var key, out var valueStart))
            {
                yield break;
            }

            if (valueStart >= text.Length || text[valueStart] != '{')
            {
                index = valueStart;
                SkipToNextLine(text, ref index);
                continue;
            }

            if (!TryReadBlock(text, valueStart, out var block, out var nextIndex))
            {
                yield break;
            }

            yield return (key, block);
            index = nextIndex;
        }
    }

    /// <summary>
    /// 扫一份脚本，收集顶层 <c>name = { ... }</c> 块，以及每个块 <c>localization</c> 字段的取值。
    /// 只接受行首的顶层赋值：<c>happened</c> / <c>possible</c> 内部的键不能冒充成就块。
    /// </summary>
    private static ScriptFileIndex BuildFileIndex(string path, string text)
    {
        var blocks = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var byLocalization = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var index = 0;
        while (index < text.Length)
        {
            if (!TryFindAssignment(text, index, out var key, out var valueStart))
            {
                break;
            }

            if (valueStart >= text.Length || text[valueStart] != '{')
            {
                index = valueStart;
                SkipToNextLine(text, ref index);
                continue;
            }

            if (!TryReadBlock(text, valueStart, out var block, out var nextIndex))
            {
                // 未闭合块直接丢弃，后面的块也不再解析：与旧的扫描口径一致。
                break;
            }

            // 整块跳过后再找下一个赋值，所以 happened / possible 内部的键不会被当成成就块。
            blocks.TryAdd(key, block);
            var localizationKey = ReadFieldValue(block, "localization");
            if (localizationKey.Length > 0)
            {
                byLocalization.TryAdd(localizationKey, block);
            }

            index = nextIndex;
        }

        return new ScriptFileIndex(path, blocks, byLocalization);
    }

    /// <summary>一份脚本的索引：块名 → 块内容，块 localization 字段 → 块内容。</summary>
    private sealed record ScriptFileIndex(
        string Path,
        IReadOnlyDictionary<string, string> Blocks,
        IReadOnlyDictionary<string, string> ByLocalization);

    private static string ReadFieldValue(string block, string field)
    {
        var index = 0;
        while (index < block.Length)
        {
            if (!TryFindAssignment(block, index, out var key, out var valueStart))
            {
                break;
            }

            if (string.Equals(key, field, StringComparison.OrdinalIgnoreCase))
            {
                var end = valueStart;
                SkipToLineEnd(block, ref end);
                return block[valueStart..end].Trim().Trim('"', '\'').Trim();
            }

            index = valueStart;
            if (index >= block.Length || block[index] != '{')
            {
                SkipToNextLine(block, ref index);
                continue;
            }

            if (!TryReadBlock(block, index, out _, out var nextIndex))
            {
                return string.Empty;
            }

            index = nextIndex;
        }

        return string.Empty;
    }

    private IEnumerable<string> FindScriptPaths(string installRoot)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var relative in ScriptDirectories)
        {
            if (relative.Length == 0)
            {
                foreach (var path in EnumerateFiles(installRoot, "achievements.txt"))
                {
                    if (seen.Add(path))
                    {
                        yield return path;
                    }
                }

                continue;
            }

            var normalized = relative.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
            var directory = Path.Combine(installRoot, normalized);
            if (relative == "common")
            {
                foreach (var path in EnumerateFiles(directory, "achievements.txt")
                    .Concat(EnumerateFiles(Path.Combine(directory, "achievements"), "*.txt")))
                {
                    if (seen.Add(path))
                    {
                        yield return path;
                    }
                }

                continue;
            }

            if (relative.EndsWith("common", StringComparison.Ordinal))
            {
                foreach (var path in EnumerateFiles(directory, "achievements.txt")
                    .Concat(EnumerateFiles(Path.Combine(directory, "achievements"), "*.txt").Where(p =>
                        !p.Replace('\\', '/').Contains("/trigger_localization/", StringComparison.OrdinalIgnoreCase)))
                    .Concat(EnumerateFiles(Path.Combine(directory, "achievement_groups"), "*.txt")))
                {
                    if (seen.Add(path))
                    {
                        yield return path;
                    }
                }

                continue;
            }

            foreach (var path in EnumerateFiles(directory, "*.txt"))
            {
                if (seen.Add(path))
                {
                    yield return path;
                }
            }
        }
    }

    private IEnumerable<string> EnumerateFiles(string directory, string pattern)
    {
        try
        {
            return fileSystem.EnumerateFiles(directory, pattern, recursive: false).ToArray();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return [];
        }
    }

    private static bool TryFindAssignment(string text, int start, out string key, out int valueStart)
    {
        key = string.Empty;
        valueStart = start;
        var index = start;
        while (index < text.Length)
        {
            SkipIgnorable(text, ref index);
            var keyStart = index;
            while (index < text.Length && IsKeyCharacter(text[index]))
            {
                index++;
            }

            if (index == keyStart)
            {
                SkipToNextLine(text, ref index);
                continue;
            }

            var candidate = text[keyStart..index];
            SkipIgnorable(text, ref index);
            if (index >= text.Length || text[index] != '=')
            {
                // 不是赋值（例如 happened 块里的裸 token），跳到下一行继续找顶层块。
                index = keyStart;
                SkipToNextLine(text, ref index);
                continue;
            }

            index++;
            SkipIgnorable(text, ref index);
            key = candidate;
            valueStart = index;
            return true;
        }

        return false;
    }

    private static bool TryReadBlock(string text, int openBrace, out string content, out int nextIndex)
    {
        content = string.Empty;
        nextIndex = openBrace;
        var depth = 0;
        var inQuote = false;
        var quoteCharacter = '\0';
        var index = openBrace;
        while (index < text.Length)
        {
            var character = text[index];
            if (inQuote)
            {
                if (character == '\\')
                {
                    index += 2;
                    continue;
                }

                if (character == quoteCharacter)
                {
                    inQuote = false;
                }

                index++;
                continue;
            }

            if (character is '"' or '\'')
            {
                inQuote = true;
                quoteCharacter = character;
                index++;
                continue;
            }

            if (character == '#')
            {
                SkipToNextLine(text, ref index);
                continue;
            }

            if (character == '{')
            {
                depth++;
            }
            else if (character == '}')
            {
                depth--;
                if (depth == 0)
                {
                    content = text[(openBrace + 1)..index];
                    nextIndex = index + 1;
                    return true;
                }
            }

            index++;
        }

        return false;
    }

    private static AchievementConditionInfo BuildInfo(
        string block,
        string apiName,
        string sourceFile,
        IReadOnlyDictionary<string, string> localization,
        IReadOnlyDictionary<string, TriggerHint> hintKeys)
    {
        var happened = FindFieldText(block, "happened", out var happenedComplete);
        var possible = FindFieldText(block, "possible", out _);

        // 官方提示词有两条来源：成就脚本里的 text / tooltip 键（可能指向 trigger_localization），
        // 以及游戏给这条成就写的 ACHIEVEMENT_DESC_<api>。前者优先，后者兜底。
        var summary = string.Empty;
        foreach (var hintKey in FindTooltipKeys(happened))
        {
            summary = ResolveSummary(hintKey, localization, hintKeys);
            if (summary.Length > 0)
            {
                break;
            }
        }

        if (summary.Length == 0)
        {
            summary = ResolveSummary(SteamAchievementLocalization.DescriptionKeyPrefix + apiName, localization, hintKeys);
        }

        var requirements = BuildReadableConditions(happened, localization, hintKeys, out var unlockReadable);
        var restrictions = BuildReadableConditions(possible, localization, hintKeys, out var possibleReadable);
        var readable = unlockReadable && possibleReadable;
        var anythingReadable = requirements.Count > 0 || restrictions.Count > 0;
        var status = readable && anythingReadable
            ? AchievementConditionStatus.Readable
            : anythingReadable ? AchievementConditionStatus.PartiallyReadable : AchievementConditionStatus.ScriptOnly;

        return new AchievementConditionInfo(
            summary,
            requirements,
            restrictions,
            happenedComplete ? Truncate(happened) : string.Empty,
            Truncate(possible),
            sourceFile,
            summary.Length > 0,
            status);
    }

    /// <summary>
    /// 把一段触发器块转成可读行。只解析能精确映射的叶子；包装块本身不产生行。
    /// 返回的 <paramref name="complete"/> 表示是否所有叶子都成功映射。
    /// </summary>
    private static IReadOnlyList<AchievementConditionLine> BuildReadableConditions(
        string block,
        IReadOnlyDictionary<string, string> localization,
        IReadOnlyDictionary<string, TriggerHint> hintKeys,
        out bool complete)
    {
        complete = true;
        if (string.IsNullOrWhiteSpace(block))
        {
            return [];
        }

        var lines = new List<AchievementConditionLine>();
        var count = 0;
        var tooMany = false;
        ParseConditionScope(
            block,
            0,
            localization,
            hintKeys,
            lines,
            ref count,
            ref complete,
            false,
            ref tooMany);

        if (tooMany)
        {
            lines.Add(new AchievementConditionLine(string.Empty, 0, AchievementConditionLineKind.TooMany));
        }

        if (lines.Count == 0)
        {
            complete = false;
        }

        return lines;
    }

    private const int MaxReadableConditions = 6;
    private const int MaxReadableDepth = 2;

    /// <summary>
    /// 递归解析一段触发器。所有包装块（AND / OR / NOT / scope）只改变行的层级，
    /// 不进入技术详情以外的地方。能精确映射的叶子才写进 <paramref name="lines"/>。
    /// </summary>
    private static void ParseConditionScope(
        string block,
        int depth,
        IReadOnlyDictionary<string, string> localization,
        IReadOnlyDictionary<string, TriggerHint> hintKeys,
        List<AchievementConditionLine> lines,
        ref int count,
        ref bool complete,
        bool isNegated,
        ref bool tooMany)
    {
        var index = 0;
        while (index < block.Length)
        {
            if (!TryFindAssignment(block, index, out var key, out var valueStart))
            {
                break;
            }

            index = valueStart;
            if (string.Equals(key, "limit", StringComparison.OrdinalIgnoreCase))
            {
                if (index < block.Length && block[index] == '{')
                {
                    if (!TryReadBlock(block, index, out _, out var next))
                    {
                        complete = false;
                        return;
                    }

                    // limit 只限定搜索范围，不是玩家要满足的达成条件；整块跳过。
                    index = next;
                    continue;
                }

                index = valueStart;
                SkipToNextLine(block, ref index);
                continue;
            }

            if (index >= block.Length)
            {
                break;
            }

            if (block[index] == '{')
            {
                if (!TryReadBlock(block, index, out var child, out var nextIndex))
                {
                    complete = false;
                    return;
                }

                // 作用域（faith / dynasty / any_held_title…）的块不是逻辑分组，
                // 不显示「同时满足」，其叶子直接接在当前层级下。
                if (key is not ("and" or "or" or "nor" or "not" or "nand"))
                {
                    ParseConditionScope(
                        child,
                        depth + 1,
                        localization,
                        hintKeys,
                        lines,
                        ref count,
                        ref complete,
                        isNegated,
                        ref tooMany);
                    index = nextIndex;
                    continue;
                }

                var kind = WrapperKind(key);
                if (kind is AchievementConditionLineKind.AnyOf or AchievementConditionLineKind.NoneOf)
                {
                    AddGroupHeader(lines, kind, depth, ref count, ref tooMany);
                }

                ParseConditionScope(
                    child,
                    depth + 1,
                    localization,
                    hintKeys,
                    lines,
                    ref count,
                    ref complete,
                    isNegated ^ (kind is AchievementConditionLineKind.NoneOf),
                    ref tooMany);
                index = nextIndex;
                continue;
            }

        var end = valueStart;
        SkipToLineEnd(block, ref end);
        var rawValue = block[valueStart..end].Trim();
            if (string.IsNullOrEmpty(rawValue))
            {
                index = end;
                continue;
            }

            // 只有真正的条件键才尝试映射；包装块内部的 text/tooltip 不当作条件。
            if (key is not ("text" or "tooltip" or "custom_description" or "custom_tooltip" or "custom_trigger_tooltip" or "exists"))
            {
                if (!TryBuildReadableLine(key, rawValue, localization, hintKeys, isNegated,
                    out var line))
                {
                    complete = false;
                }
                else if (line.Length > 0)
                {
                    AddLeafLine(lines, line, depth, ref count, ref tooMany);
                }
            }

            index = end < valueStart ? valueStart : end;
            SkipToNextLine(block, ref index);
        }
    }

    private static AchievementConditionLineKind WrapperKind(string key)
    {
        var kind = key.ToLowerInvariant() switch
        {
            "or" => AchievementConditionLineKind.AnyOf,
            "nor" => AchievementConditionLineKind.NoneOf,
            "not" => AchievementConditionLineKind.NoneOf,
            "nand" => AchievementConditionLineKind.NoneOf,
            _ => AchievementConditionLineKind.AllOf,
        };
        return kind;
    }

    private static void AddGroupHeader(
        List<AchievementConditionLine> lines,
        AchievementConditionLineKind kind,
        int depth,
        ref int count,
        ref bool tooMany)
    {
        if (tooMany)
        {
            return;
        }

        if (count >= MaxReadableConditions)
        {
            tooMany = true;
            return;
        }

        lines.Add(new AchievementConditionLine(string.Empty, Math.Min(depth, MaxReadableDepth), kind));
        count++;
    }

    private static void AddLeafLine(
        List<AchievementConditionLine> lines,
        string text,
        int depth,
        ref int count,
        ref bool tooMany)
    {
        if (tooMany)
        {
            return;
        }

        if (count >= MaxReadableConditions)
        {
            tooMany = true;
            return;
        }

        lines.Add(new AchievementConditionLine(text, Math.Min(depth, MaxReadableDepth)));
        count++;
    }

    /// <summary>
    /// 只把已被游戏本地化明确映射的条件键翻成句子；映射不到就标记为不完整，绝不拼半截。
    /// 支持 <c>k = v</c> 与 <c>k &gt;= v</c> 两种叶子写法。
    /// </summary>
    private static bool TryBuildReadableLine(
        string key,
        string value,
        IReadOnlyDictionary<string, string> localization,
        IReadOnlyDictionary<string, TriggerHint> hintKeys,
        bool negated,
        out string text)
    {
        text = string.Empty;
        var field = key.Trim();
        var arg = value.Trim().Trim('"', '\'');
        if (field.Length == 0 || arg.Length == 0)
        {
            return false;
        }

        var display = string.Empty;
        if (hintKeys.TryGetValue(field, out var hint) && hint.TryGet(negated, out var target))
        {
            display = ResolveConditionSummary(target, arg, localization, hintKeys);
        }

        if (display.Length == 0)
        {
            // 有些条件没有 trigger_localization 条目，但存在确定性的作用域语义。
            // 有些游戏把条件文案直接放在本地化里（EU4 的 owns / HOI4 的 has_war），
            // 没有 trigger_localization 的别名层；按 global / first / third 依次尝试键本身。
            display = ResolveSummaryCore(field, localization, hintKeys, resolveVariables: false);
            if (display.Length == 0)
            {
                display = ResolveSummaryCore(field.ToUpperInvariant(), localization, hintKeys, resolveVariables: false);
            }
        }

        if (display.Length == 0)
        {
            return false;
        }

        display = ResolveHintArguments(display, arg, localization);
        display = ResolveScriptPlaceholders(display, arg, localization);
        if (!IsDisplayValue(display))
        {
            return false;
        }

        text = display;
        return true;
    }

    /// <summary>
    /// 提示词里的目标占位符（$NUM$ / $FLAG$ / $TARGET_CHARACTER$ 等）优先用叶子值补；
    /// 无法补的占位符会让整句失去可信度，由调用方退回技术详情。
    /// </summary>
    private static string ResolveHintArguments(
        string text,
        string rawValue,
        IReadOnlyDictionary<string, string> localization)
    {
        if (text.IndexOf('$') < 0)
        {
            return text;
        }

        var value = rawValue.Trim().Trim('"', '\'');
        if (value is "yes" or "no" or "1")
        {
            value = string.Empty;
        }

        text = VariableRef().Replace(text, match =>
        {
            var token = match.Groups["key"].Value.Trim();
            if (token.Length == 0)
            {
                return string.Empty;
            }

            if (string.Equals(token, "NUM", StringComparison.OrdinalIgnoreCase)
                || string.Equals(token, "VALUE", StringComparison.OrdinalIgnoreCase))
            {
                return value.Length > 0 ? value : "1";
            }

            if (string.Equals(token, "COMPARATOR", StringComparison.OrdinalIgnoreCase))
            {
                return string.Empty;
            }

            if (token.EndsWith("|V0", StringComparison.OrdinalIgnoreCase)
                || token.EndsWith("|V", StringComparison.OrdinalIgnoreCase))
            {
                token = token[..token.LastIndexOf('|')];
                if (string.Equals(token, "NUM", StringComparison.OrdinalIgnoreCase))
                {
                    return value;
                }
            }

            if (string.Equals(token, "FLAG", StringComparison.OrdinalIgnoreCase))
            {
                return HumanizeKey(value);
            }

            if (localization.TryGetValue(token, out var direct) && IsDisplayValue(direct))
            {
                return direct;
            }

            // 概念名 / 目标名只能来自游戏自己的本地化；查不到就剥掉占位符，
            // 由外层检查句子里是否还留着内部键，绝不把内部键拼成假句子。
            return string.Empty;
        });

        return CollapseSpaces(text);
    }

    private static string HumanizeKey(string value)
    {
        var cleaned = value.Trim().Trim('"', '\'').Trim();
        if (cleaned.Length == 0)
        {
            return string.Empty;
        }

        var separator = cleaned.IndexOfAny([':', '.']);
        if (separator >= 0)
        {
            cleaned = cleaned[(separator + 1)..];
        }

        cleaned = cleaned.Replace('_', ' ').Trim();
        return cleaned.Length == 0 ? string.Empty : char.ToUpperInvariant(cleaned[0]) + cleaned[1..];
    }

    /// <summary>
    /// 把 <c>exists = root.faith.religious_head</c> 这类作用域路径翻成明确的稳定名词。
    /// 只翻译固定语义段，不去猜实体名；查不到语义段就返回 false，退回技术详情。
    /// </summary>
    private static bool TryDescribeScope(
        string value,
        IReadOnlyDictionary<string, string> localization,
        out string text)
    {
        text = string.Empty;
        if (value.Length == 0)
        {
            return false;
        }

        var parts = value.Trim().Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var nouns = new List<string>();
        foreach (var part in parts)
        {
            if (part is "root" or "this" or "prev")
            {
                continue;
            }

            var noun = part switch
            {
                "faith" => ResolveConcept("faith", localization),
                "religious_head" => ResolveConcept("religious_head", localization)
                    ?? ResolveConcept("head_of_faith", localization),
                "capital_province" => ResolveConcept("capital_province", localization),
                "primary_title" => ResolveConcept("primary_title", localization),
                "top_liege" => ResolveConcept("top_liege", localization),
                "liege" => ResolveConcept("liege", localization),
                "dynasty" => ResolveConcept("dynasty", localization),
                "culture" => ResolveConcept("culture", localization),
                "government" => ResolveConcept("government", localization),
                _ => null,
            };
            if (noun is null)
            {
                return false;
            }

            nouns.Add(noun);
        }

        if (nouns.Count == 0)
        {
            return false;
        }

        // 只保留最具体的一个名词：「信仰的信仰领袖」这种重复链会被压成「信仰领袖」。
        // 多条路径压成「信仰领袖」这种稳定名词；单段路径也用概念名，避免「信仰」泛化。
        text = nouns.Count >= 2 ? nouns[^1] : nouns[0];
        return true;
    }

    private static string? ResolveConcept(string key, IReadOnlyDictionary<string, string> localization)
    {
        if (localization.TryGetValue("game_concept_" + key, out var prefixed) && IsDisplayValue(prefixed))
        {
            return prefixed;
        }

        if (localization.TryGetValue(key, out var direct) && IsDisplayValue(direct))
        {
            return direct;
        }

        return null;
    }

    /// <summary>把提示词里残留的脚本路径（例如 <c>$root.faith.religious_head$</c>）压成稳定名词。</summary>
    private static string ResolveScriptPlaceholders(
        string text,
        string value,
        IReadOnlyDictionary<string, string> localization)
    {
        if (text.IndexOf('$') < 0)
        {
            return text;
        }

        return VariableRef().Replace(text, match =>
        {
            var token = match.Groups["key"].Value.Trim();
            if (token.StartsWith("root.", StringComparison.OrdinalIgnoreCase)
                || token.StartsWith("this.", StringComparison.OrdinalIgnoreCase)
                || token.Contains('.', StringComparison.Ordinal))
            {
                return TryDescribeScope(token, localization, out var described)
                    ? described
                    : string.Empty;
            }

            return string.Empty;
        });
    }

    private static string FindFieldText(string block, string field, out bool complete)
    {
        complete = false;
        var index = 0;
        while (index < block.Length)
        {
            if (!TryFindAssignment(block, index, out var key, out var valueStart))
            {
                break;
            }

            index = valueStart;
            if (!string.Equals(key, field, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (index < block.Length && block[index] == '{')
            {
                if (!TryReadBlock(block, index, out var content, out var nextIndex))
                {
                    return string.Empty;
                }

                complete = true;
                return content;
            }

            var end = index;
            SkipToNextLine(block, ref end);
            complete = true;
            return block[index..end];
        }

        return string.Empty;
    }

    /// <summary>提示键可出现在 happened 内任意 wrapper 里，不限制 wrapper 名称与嵌套层数。</summary>
    private static IReadOnlyList<string> FindTooltipKeys(string happened)
    {
        var keys = new List<string>();
        var index = 0;
        while (index < happened.Length)
        {
            if (!TryFindAssignment(happened, index, out var key, out var valueStart))
            {
                break;
            }

            index = valueStart;
            if (key is not ("text" or "tooltip") || index >= happened.Length)
            {
                continue;
            }

            var end = valueStart;
            SkipToLineEnd(happened, ref end);
            var value = happened[valueStart..end].Trim().Trim('"', '\'').Trim();
            if (value.Length > 0 && IsKeyToken(value) && !keys.Contains(value, StringComparer.OrdinalIgnoreCase))
            {
                keys.Add(value);
            }
        }

        return keys;
    }

    /// <summary>
    /// 段落里残留的 <c>$变量$</c> 换成展示文案（示例：CK3 的提示词引用活动名）。
    /// 内部键、查不到的变量直接剥掉，绝不把 <c>$xxx$</c> 原样交给界面。
    /// </summary>
    private static string ResolveVariables(
        string text,
        IReadOnlyDictionary<string, string> localization)
    {
        if (text.IndexOf('$') < 0)
        {
            return text;
        }

        return VariableRef().Replace(text, match =>
        {
            var key = match.Groups["key"].Value.Trim();
            if (key.Length == 0 || key.StartsWith("ACHIEVEMENT_", StringComparison.OrdinalIgnoreCase))
            {
                return string.Empty;
            }

            if (localization.TryGetValue(key, out var direct) && IsDisplayValue(direct))
            {
                return direct;
            }

            foreach (var prefix in VariableKeyPrefixes)
            {
                if (!key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                    && localization.TryGetValue(prefix + key, out var prefixed)
                    && IsDisplayValue(prefixed))
                {
                    return prefixed;
                }
            }

            return string.Empty;
        });
    }

    private static bool IsDisplayValue(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && !value!.Contains('$', StringComparison.Ordinal)
        && !value!.Contains('[', StringComparison.Ordinal);

    /// <summary>概念名必须是一段可显示文案，不能是 <c>[Legend.GetProtagonist.GetName]</c> 这类脚本表达式。</summary>
    private static bool IsConceptName(string? value) => IsDisplayValue(value);

    /// <summary>
    /// 成就描述里 <c>$变量$</c> 常省略实体前缀（<c>$innovations$</c> 指 <c>game_concept_innovations</c>）。
    /// 只按这些固定前缀查，查得到才替换，绝不猜相似键。
    /// </summary>
    private static readonly string[] VariableKeyPrefixes =
    [
        "game_concept_",
        "trait_",
        "activity_",
        "activity_group_",
        "legend_",
        "culture_",
        "government_",
        "modifier_",
    ];

    /// <summary>句子里残留的变量引用（<c>$COUNTRY$</c> 之类），查不到实体名时剥掉。</summary>
    [System.Text.RegularExpressions.GeneratedRegex(@"\$(?<key>[^$\r\n]*)\$")]
    private static partial System.Text.RegularExpressions.Regex VariableRef();

    /// <summary>
    /// 按键取官方提示词。先查成就本地化；再查 <c>trigger_localization</c> 里的
    /// <c>key = { global = ACHIEVEMENT_DESC_… }</c> 映射，改查它指向的本地化键。
    /// </summary>
    private static string ResolveSummary(
        string key,
        IReadOnlyDictionary<string, string> localization,
        IReadOnlyDictionary<string, TriggerHint> hintKeys) =>
        ResolveSummaryCore(key, localization, hintKeys, resolveVariables: true);

    private static string ResolveSummaryCore(
        string key,
        IReadOnlyDictionary<string, string> localization,
        IReadOnlyDictionary<string, TriggerHint> hintKeys,
        bool resolveVariables)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var current = key;
        for (var depth = 0; depth < MaxAliasDepth && current.Length > 0; depth++)
        {
            if (!seen.Add(current))
            {
                return string.Empty;
            }

            if (!localization.TryGetValue(current, out var value) || string.IsNullOrWhiteSpace(value))
            {
                if (!hintKeys.TryGetValue(current, out var hint) || !hint.TryGetGlobal(out var mapped))
                {
                    return string.Empty;
                }

                current = mapped;
                continue;
            }

            var cleaned = CleanLocalizationValue(
                resolveVariables ? ResolveVariables(value, localization) : value,
                localization);
            if (cleaned.Length > 2 && cleaned[0] == '$' && cleaned[^1] == '$')
            {
                current = cleaned[1..^1].Trim();
                continue;
            }

            return cleaned;
        }

        return string.Empty;
    }

    /// <summary>
    /// 条件句里带实体占位符时，先按脚本值把这些占位符换成稳定名词（target / character / 路径），
    /// 再走别名和本地化。否则 <c>[TARGET_CHARACTER.GetShortUIName]</c> 会把整句判成不可读。
    /// </summary>
    private static string ResolveConditionSummary(
        string key,
        string arg,
        IReadOnlyDictionary<string, string> localization,
        IReadOnlyDictionary<string, TriggerHint> hintKeys)
    {
        if (localization.TryGetValue(key, out var raw) && !string.IsNullOrWhiteSpace(raw))
        {
            var filled = EntityPlaceholders().Replace(raw, match =>
            {
                var body = match.Groups["body"].Value;
                if (body.StartsWith("TARGET_TITLE", StringComparison.OrdinalIgnoreCase))
                {
                    return TitleName(arg, localization);
                }

                if (body.StartsWith("TARGET_", StringComparison.OrdinalIgnoreCase)
                    || body.StartsWith("CHARACTER.", StringComparison.OrdinalIgnoreCase))
                {
                    return TargetScopeText(arg, localization);
                }

                return match.Value;
            });

            return CleanLocalizationValue(filled, localization);
        }

        return ResolveSummaryCore(key, localization, hintKeys, resolveVariables: false);
    }

    /// <summary>把脚本里的目标作用域换成句子里的名词，例如 <c>root.faith.religious_head</c> → 你的信仰领袖。</summary>
    private static string TargetScopeText(string arg, IReadOnlyDictionary<string, string> localization)
    {
        if (TryDescribeScope(arg, localization, out var normalized))
        {
            return "你的" + normalized;
        }

        return localization.TryGetValue("game_concept_character", out var character) && IsDisplayValue(character)
            ? character
            : string.Empty;
    }

    private static string TitleName(string arg, IReadOnlyDictionary<string, string> localization)
    {
        var title = arg;
        if (title.StartsWith("title:", StringComparison.OrdinalIgnoreCase))
        {
            title = title["title:".Length..];
        }

        return localization.TryGetValue(title, out var name) && IsDisplayValue(name)
            ? name
            : string.Empty;
    }

    private static string CleanLocalizationValue(string value, IReadOnlyDictionary<string, string> localization)
    {
        // 概念链接是句子里的词（`[lifestyle|E]` → 概念名）；能查到 game_concept_<key> 就用
        // 正式文案，查不到再退回链接里写的键（绝不把整个方括号剥掉留下残句）。
        value = LocalizationConceptLink().Replace(value, match =>
        {
            var parts = match.Groups["body"].Value.Split('|');
            var concept = parts[0].Trim();
            // 裸键可能被脚本表达式占用（`legend_protagonist = [Legend.GetProtagonist.GetName]`），
            // 概念名在 game_concept_<key>，带前缀的那条优先。
            if (localization.TryGetValue("game_concept_" + concept, out var prefixedName)
                && IsConceptName(prefixedName))
            {
                return prefixedName;
            }

            if (localization.TryGetValue(concept, out var name) && IsConceptName(name))
            {
                return name;
            }

            return parts.Length > 2 && parts[2].Trim().Length > 0 ? parts[2].Trim() : concept;
        });

        var result = new System.Text.StringBuilder(value.Length);
        var index = 0;
        while (index < value.Length)
        {
            // 同一行里也可能夹着 #bold/#EMP 这类标记：这里不能只看换行，
            // 否则 `获得一套...里的#EMP 所有#!技能` 会原样带着标记上屏。
            var next = value.AsSpan(index).IndexOfAny("\n#£§");
            if (next < 0)
            {
                AppendLocalizationLine(result, value.AsSpan(index));
                break;
            }

            AppendLocalizationLine(result, value.AsSpan(index, next));
            index += next;
            if (value[index] == '\n')
            {
                index++;
                continue;
            }

            // 标记整体跳过（#bold / #EMP / #! / §Y / £icon£）；文字与标记永远按出现位置切开，
            // 不存在「行首是色标就吞掉整行」这种分支。
            // 两侧文字不能粘在一起：`#bold必读#!指南` 去掉标记后是「必读 指南」，不是一个词。
            if (result.Length > 0 && result[^1] != ' ')
            {
                result.Append(' ');
            }

            var markerEnd = index;
            SkipMarker(value, ref markerEnd);
            index = markerEnd < value.Length ? markerEnd : value.Length;
            if (index < value.Length && value[index] != ' ')
            {
                result.Append(' ');
            }
        }

        return CollapseSpaces(result.ToString());
    }

    /// <summary>把连续空白压成一个空格并去掉首尾空白（标记替换会在两侧各补一个空格）。</summary>
    private static string CollapseSpaces(string text)
    {
        var builder = new System.Text.StringBuilder(text.Length);
        var lastWasSpace = false;
        foreach (var character in text)
        {
            var isSpace = char.IsWhiteSpace(character);
            if (isSpace && lastWasSpace)
            {
                continue;
            }

            builder.Append(isSpace ? ' ' : character);
            lastWasSpace = isSpace;
        }

        return builder.ToString().Trim();
    }

    private static void AppendLocalizationLine(System.Text.StringBuilder result, ReadOnlySpan<char> line)
    {
        var quoted = false;
        foreach (var character in line)
        {
            if (character == '"')
            {
                quoted = !quoted;
                continue;
            }

            result.Append(character);
        }
    }

    /// <summary>CK3 的 <c>[concept|E|显示名]</c> 概念链接；只保留可展示的那一段。</summary>
    [System.Text.RegularExpressions.GeneratedRegex(@"\[(?<body>[^\r\n\[\]]*\|[^\r\n\[\]]*)\]")]
    private static partial System.Text.RegularExpressions.Regex LocalizationConceptLink();

    /// <summary>跳过一个 Clausewitz 富文本标记（从 <c>#</c> / <c>£</c> / <c>§</c> 开始）。</summary>
    private static void SkipMarker(string value, ref int index)
    {
        if (index >= value.Length)
        {
            return;
        }

        switch (value[index])
        {
            case '#':
                index++;
                while (index < value.Length
                    && (char.IsAsciiLetterOrDigit(value[index]) || value[index] is '_' or '!' or '*'))
                {
                    index++;
                }

                return;

            case '£':
                index++;
                while (index < value.Length && value[index] != '£' && value[index] != '\n')
                {
                    index++;
                }

                if (index < value.Length && value[index] == '£')
                {
                    index++;
                }

                return;

            case '§':
                index += Math.Min(2, value.Length - index);
                return;
        }

        index++;
    }

    /// <summary>提示词里的实体脚本占位符：<c>[TARGET_CHARACTER.GetShortUIName]</c> 这类。</summary>
    [System.Text.RegularExpressions.GeneratedRegex(@"\[(?<body>[A-Za-z_][A-Za-z0-9_.\x27() ]*)\]")]
    private static partial System.Text.RegularExpressions.Regex EntityPlaceholders();

    /// <summary>提示词键的映射。global 用于条件描述，first 用于玩家视角的完整句子。</summary>
    private sealed record TriggerHint(
        string Global,
        string First,
        string Third,
        string GlobalNot,
        string FirstNot,
        string ThirdNot)
    {
        public bool HasAny => Global.Length > 0 || First.Length > 0 || Third.Length > 0
            || GlobalNot.Length > 0 || FirstNot.Length > 0 || ThirdNot.Length > 0;

        /// <summary>按「是否被 NOT 包裹」选择最合适的提示键。</summary>
        public bool TryGet(bool negated, out string key)
        {
            key = negated ? (GlobalNot.Length > 0 ? GlobalNot : FirstNot) : Global;
            return key.Length > 0;
        }

        public bool TryGetGlobal(out string key)
        {
            key = Global;
            return key.Length > 0;
        }

        public static TriggerHint FromBlock(string block)
        {
            return new TriggerHint(
                ReadFieldValue(block, "global"),
                ReadFieldValue(block, "first"),
                ReadFieldValue(block, "third"),
                ReadFieldValue(block, "global_not"),
                ReadFieldValue(block, "first_not"),
                ReadFieldValue(block, "third_not"));
        }
    }

    private static string Truncate(string script)
    {
        var normalized = script.Trim();
        if (normalized.Length <= MaxScriptLength)
        {
            return normalized;
        }

        return normalized[..MaxScriptLength] + "\n[truncated]";
    }

    private static bool IsKeyCharacter(char character) =>
        char.IsAsciiLetterOrDigit(character) || character is '_' or '.' or '-' or ':';

    private static bool IsKeyToken(string value)
    {
        foreach (var character in value)
        {
            if (!IsKeyCharacter(character))
            {
                return false;
            }
        }

        return true;
    }

    private static void SkipIgnorable(string text, ref int index)
    {
        while (index < text.Length)
        {
            if (char.IsWhiteSpace(text[index]))
            {
                index++;
                continue;
            }

            if (text[index] == '#')
            {
                // 注释必须整行跳过，否则这里会停在 '#' 上原地打转：
                // SkipToLineEnd 遇到行首的 '#' 立刻 break，索引不前进，成就脚本里
                // 只要有一条注释，读取就会死循环（页面一直显示「加载中」）。
                SkipCommentLine(text, ref index);
                continue;
            }

            break;
        }
    }

    private static void SkipToNextLine(string text, ref int index)
    {
        if (index < text.Length && text[index] == '#')
        {
            SkipCommentLine(text, ref index);
            return;
        }

        SkipToLineEnd(text, ref index);
        if (index < text.Length && text[index] == '\n')
        {
            index++;
        }
    }

    /// <summary>
    /// 跳过一整条注释行（从 '#' 到行尾，含换行符）。索引至少要前进一格，
    /// 防止任何调用点因为「停在 '#' 上」而卡死。
    /// </summary>
    private static void SkipCommentLine(string text, ref int index)
    {
        var start = index;
        while (index < text.Length && text[index] != '\n')
        {
            index++;
        }

        if (index < text.Length)
        {
            index++;
        }

        if (index == start)
        {
            index++;
        }
    }

    private static void SkipToLineEnd(string text, ref int index)
    {
        var inQuote = false;
        while (index < text.Length)
        {
            if (text[index] == '"')
            {
                inQuote = !inQuote;
            }
            else if (!inQuote && text[index] == '#')
            {
                break;
            }
            else if (!inQuote && text[index] == '\n')
            {
                break;
            }

            index++;
        }
    }

    /// <summary>
    /// 把安装目录里的绝对路径变成相对安装根的路径，界面不再暴露 <c>E:\</c> 这类本机路径。
    /// </summary>
    private static string RelativeSource(string installRoot, string path)
    {
        var normalizedRoot = installRoot.TrimEnd('\\', '/');
        if (path.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase))
        {
            var relative = path[normalizedRoot.Length..].TrimStart('\\', '/');
            return relative.Length > 0 ? relative.Replace('\\', '/') : path;
        }

        return path.Replace('\\', '/');
    }
}
