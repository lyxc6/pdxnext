namespace PdxLauncher.Core.Contracts;

/// <summary>一次批量路径对齐要写回库的一行（只改路径列，不动其它字段）。</summary>
/// <param name="ModId">官方 / 自有库 <c>mods.id</c>。</param>
/// <param name="DirPath">磁盘上校验过的新目录路径；null 表示这一列保持原样。</param>
/// <param name="ArchivePath">磁盘上校验过的新压缩包路径；null 表示这一列保持原样。</param>
public sealed record ModPathUpdate(
    Guid ModId,
    string? DirPath,
    string? ArchivePath);
