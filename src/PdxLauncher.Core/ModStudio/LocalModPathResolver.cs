namespace PdxLauncher.Core.ModStudio;

using PdxLauncher.Core.Abstractions;
using PdxLauncher.Core.Contracts;
using PdxLauncher.Core.Parsing;

/// <summary>
/// 当数据库里的 <c>dirPath</c> 为空或目录已经不存在时，从游戏 <c>mod</c> 目录的
/// <c>*.mod</c> 描述符按名称 / path 找回当前真正可用的目录。
/// </summary>
public static class LocalModPathResolver
{
    /// <summary>
    /// 返回仍在游戏 mod 目录下的有效路径；找不到时返回 null。
    /// </summary>
    public static string? Resolve(
        GameInstallation game,
        string name,
        string? dirPath,
        IFileSystem fileSystem)
    {
        ArgumentNullException.ThrowIfNull(game);
        ArgumentNullException.ThrowIfNull(fileSystem);

        var modRoot = game.ModDir;
        if (string.IsNullOrWhiteSpace(modRoot) || !fileSystem.DirectoryExists(modRoot!))
        {
            return null;
        }

        var wantedName = name.Trim();
        foreach (var descriptor in fileSystem.EnumerateFiles(modRoot!, "*.mod", recursive: false))
        {
            IReadOnlyDictionary<string, string> values;
            try
            {
                values = ClausewitzParser.ParseFile(fileSystem, descriptor);
            }
            catch (IOException)
            {
                continue;
            }
            catch (UnauthorizedAccessException)
            {
                continue;
            }

            var descriptorName = GetValue(values, "name");
            var declaredPath = GetValue(values, "path");
            var matchesName = wantedName.Length > 0
                && string.Equals(descriptorName, wantedName, StringComparison.OrdinalIgnoreCase);
            var matchesPath = !string.IsNullOrWhiteSpace(dirPath)
                && declaredPath is not null
                && string.Equals(Normalize(fileSystem, declaredPath), Normalize(fileSystem, dirPath!), StringComparison.OrdinalIgnoreCase);
            if (!matchesName && !matchesPath)
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(declaredPath)
                && fileSystem.DirectoryExists(declaredPath!)
                && IsUnder(modRoot!, declaredPath!, fileSystem))
            {
                return Normalize(fileSystem, declaredPath!);
            }

            var byFolderName = Path.Combine(modRoot!, Path.GetFileNameWithoutExtension(descriptor));
            if (fileSystem.DirectoryExists(byFolderName))
            {
                return Normalize(fileSystem, byFolderName);
            }
        }

        return null;
    }

    private static bool IsUnder(string root, string path, IFileSystem fileSystem)
    {
        if (string.IsNullOrWhiteSpace(root))
        {
            return false;
        }

        var fullRoot = Normalize(fileSystem, root).TrimEnd(Path.DirectorySeparatorChar);
        var fullPath = Normalize(fileSystem, path).TrimEnd(Path.DirectorySeparatorChar);
        return fullPath.StartsWith(fullRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private static string Normalize(IFileSystem fileSystem, string path)
    {
        try
        {
            return fileSystem.GetFullPath(path.Trim().Replace('/', Path.DirectorySeparatorChar));
        }
        catch (Exception)
        {
            return path.Trim();
        }
    }

    private static string? GetValue(IReadOnlyDictionary<string, string> values, string key) =>
        values.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value)
            ? value.Trim()
            : null;
}
