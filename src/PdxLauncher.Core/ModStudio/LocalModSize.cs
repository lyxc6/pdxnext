namespace PdxLauncher.Core.ModStudio;

using PdxLauncher.Core.Abstractions;

/// <summary>
/// 本地 mod 的当前磁盘体积。数据库里的 <c>mods.size</c> 由官方启动器写入，既可能缺失
/// （手工放的本地 mod），也可能是几个月前的旧值；详情页要显示此刻的实际字节数。
/// </summary>
public static class LocalModSize
{
    /// <summary>
    /// 统计目录内全部文件的字节数（含隐藏文件）；压缩包型 mod 用压缩包本身的字节数。
    /// 路径无效或读取失败时返回 null，让调用方保留数据库里的旧值而不是误报 0。
    /// </summary>
    public static long? Measure(IFileSystem fileSystem, string? dirPath, string? archivePath)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);

        if (!string.IsNullOrWhiteSpace(dirPath) && fileSystem.DirectoryExists(dirPath!))
        {
            try
            {
                long total = 0;
                foreach (var file in fileSystem.EnumerateFiles(dirPath!, "*", recursive: true))
                {
                    total += fileSystem.GetFileSize(file);
                }

                return total;
            }
            catch (IOException)
            {
                return null;
            }
            catch (UnauthorizedAccessException)
            {
                return null;
            }
        }

        if (!string.IsNullOrWhiteSpace(archivePath) && fileSystem.FileExists(archivePath!))
        {
            var length = fileSystem.GetFileSize(archivePath!);
            return length > 0 ? length : null;
        }

        return null;
    }
}
