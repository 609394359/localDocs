using System.IO.Compression;

namespace LocalDocs.Host.Services;

/// <summary>带伴生 .assets 的 ZIP 导入导出，导入时执行严格的 Zip Slip 防护。</summary>
public sealed class ArchiveService
{
    private readonly AppDataPaths _paths;
    private readonly DocumentIndex _index;

    public ArchiveService(AppDataPaths paths, DocumentIndex index)
    {
        _paths = paths;
        _index = index;
    }

    public bool Export(string targetRelPath, string? saveAsPath)
    {
        var target = PathGuard.Resolve(_paths, targetRelPath);
        var isDirectory = Directory.Exists(target);
        if (!isDirectory && !File.Exists(target))
        {
            throw new FileNotFoundException("导出目标不存在。", target);
        }

        string zipPath;
        if (string.IsNullOrWhiteSpace(saveAsPath))
        {
            var name = targetRelPath.Replace('/', '_');
            if (name.EndsWith(".md", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                name = Path.ChangeExtension(name, null)!;
            }

            zipPath = Path.GetFullPath(Path.Combine(_paths.ExportsRoot, name + ".zip"));
        }
        else
        {
            zipPath = Path.IsPathRooted(saveAsPath)
                ? Path.GetFullPath(saveAsPath)
                : Path.GetFullPath(Path.Combine(_paths.DataRoot, saveAsPath));
        }

        Directory.CreateDirectory(Path.GetDirectoryName(zipPath)!);

        using var stream = new FileStream(zipPath, FileMode.Create, FileAccess.Write, FileShare.None);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Create);

        if (isDirectory)
        {
            foreach (var file in Directory.EnumerateFiles(target, "*", SearchOption.AllDirectories))
            {
                if (IsHiddenPath(file))
                {
                    continue;
                }

                AddFile(archive, file, PathGuard.ToRelative(_paths, file));
            }
        }
        else
        {
            AddFile(archive, target, PathGuard.ToRelative(_paths, target));
            var assets = Path.ChangeExtension(target, ".assets")!;
            if (Directory.Exists(assets))
            {
                foreach (var file in Directory.EnumerateFiles(assets, "*", SearchOption.AllDirectories))
                {
                    AddFile(archive, file, PathGuard.ToRelative(_paths, file));
                }
            }
        }

        return true;
    }

    public bool Import(string zipFilePath, string? destDirRelPath)
    {
        var zipFull = Path.GetFullPath(zipFilePath);
        if (!File.Exists(zipFull))
        {
            throw new FileNotFoundException("ZIP 文件不存在。", zipFull);
        }

        var dest = string.IsNullOrWhiteSpace(destDirRelPath)
            ? _paths.DocsRoot
            : PathGuard.Resolve(_paths, destDirRelPath, allowRoot: true);
        Directory.CreateDirectory(dest);

        using var archive = ZipFile.OpenRead(zipFull);
        foreach (var entry in archive.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name))
            {
                continue;
            }

            // Unix 符号链接条目（mode 0xA000）直接拒绝，避免解压后越界。
            var unixMode = (entry.ExternalAttributes >> 16) & 0xF000;
            if (unixMode == 0xA000)
            {
                throw new IOException("ZIP 包含符号链接，已拒绝导入。");
            }

            var normalized = PathGuard.NormalizeRelative(entry.FullName);
            var target = Path.GetFullPath(Path.Combine(dest, normalized.Replace('/', Path.DirectorySeparatorChar)));
            PathGuard.EnsureInside(dest, target);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            entry.ExtractToFile(target, overwrite: true);
        }

        _index.NotifyChanged();
        return true;
    }

    private static void AddFile(ZipArchive archive, string source, string entryName)
    {
        var entry = archive.CreateEntry(entryName.Replace('\\', '/'), CompressionLevel.Optimal);
        using var sourceStream = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var targetStream = entry.Open();
        sourceStream.CopyTo(targetStream);
    }

    private static bool IsHiddenPath(string fullPath)
    {
        if (Path.GetFileName(fullPath).StartsWith(".", StringComparison.Ordinal))
        {
            return true;
        }

        return (File.GetAttributes(fullPath) & FileAttributes.Hidden) != 0;
    }
}
