using System.Text;

namespace LocalDocs.Host.Services;

/// <summary>文档/目录 CRUD；文件操作与同级同名 .assets 目录保持联动。</summary>
public sealed class DocumentService
{
    private readonly AppDataPaths _paths;
    private readonly DocumentIndex _index;

    public DocumentService(AppDataPaths paths, DocumentIndex index)
    {
        _paths = paths;
        _index = index;
    }

    public (string Content, long Mtime) Read(string relPath)
    {
        var full = RequireMarkdownFile(relPath);
        return (File.ReadAllText(full, Encoding.UTF8), TimeUtil.ToMilliseconds(File.GetLastWriteTimeUtc(full)));
    }

    public async Task<long> SaveAsync(string relPath, string content)
    {
        var full = RequireMarkdownPath(relPath);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        await WriteAtomicAsync(full, content ?? string.Empty);
        _index.NotifyChanged();
        return TimeUtil.ToMilliseconds(File.GetLastWriteTimeUtc(full));
    }

    public async Task<string> RenameAsync(string oldRelPath, string newName)
    {
        var oldFull = RequireMarkdownFile(oldRelPath);
        var safeName = EnsureMarkdownName(newName);
        var directory = Path.GetDirectoryName(oldFull)!;
        var newFull = Path.GetFullPath(Path.Combine(directory, safeName));
        if (File.Exists(newFull))
        {
            throw new IOException("目标文档已存在。");
        }

        var oldAssets = AssetsPath(oldFull);
        var newAssets = AssetsPath(newFull);
        if (Directory.Exists(oldAssets) && Directory.Exists(newAssets))
        {
            throw new IOException("目标资源目录已存在。");
        }

        File.Move(oldFull, newFull);
        if (Directory.Exists(oldAssets))
        {
            Directory.Move(oldAssets, newAssets);
        }

        var oldBase = Path.GetFileNameWithoutExtension(oldFull);
        var newBase = Path.GetFileNameWithoutExtension(newFull);
        var content = await File.ReadAllTextAsync(newFull, Encoding.UTF8);
        var updated = content
            .Replace("](" + oldBase + ".assets/", "](" + newBase + ".assets/", StringComparison.Ordinal)
            .Replace("](./" + oldBase + ".assets/", "](./" + newBase + ".assets/", StringComparison.Ordinal);
        if (!string.Equals(updated, content, StringComparison.Ordinal))
        {
            await WriteAtomicAsync(newFull, updated);
        }

        _index.NotifyChanged();
        return PathGuard.ToRelative(_paths, newFull);
    }

    public Task<string> RenameDirectoryAsync(string oldRelPath, string newName)
    {
        var oldFull = PathGuard.Resolve(_paths, oldRelPath);
        if (!Directory.Exists(oldFull))
        {
            throw new DirectoryNotFoundException("目录不存在。");
        }

        var safeName = PathGuard.NormalizeFileName(newName);
        var parent = Path.GetDirectoryName(oldFull)!;
        var newFull = Path.GetFullPath(Path.Combine(parent, safeName));
        PathGuard.EnsureInside(_paths.DocsRoot, newFull);
        if (File.Exists(newFull) || Directory.Exists(newFull))
        {
            throw new IOException("目标目录已存在。");
        }

        Directory.Move(oldFull, newFull);
        _index.NotifyChanged();
        return Task.FromResult(PathGuard.ToRelative(_paths, newFull));
    }

    public Task<string> MoveAsync(string srcRelPath, string destDirRelPath)
    {
        var srcFull = PathGuard.Resolve(_paths, srcRelPath);
        if (!Directory.Exists(srcFull) && !File.Exists(srcFull))
        {
            throw new FileNotFoundException("源文件或目录不存在。", srcFull);
        }

        var destDir = ResolveDirectory(destDirRelPath, createIfMissing: true);
        var name = Path.GetFileName(srcFull);
        var target = Path.GetFullPath(Path.Combine(destDir, name));
        PathGuard.EnsureInside(_paths.DocsRoot, target);
        if (File.Exists(target) || Directory.Exists(target))
        {
            throw new IOException("目标位置已存在同名文件或目录。");
        }

        var isFile = File.Exists(srcFull);
        var assets = isFile ? AssetsPath(srcFull) : null;
        var targetAssets = isFile ? AssetsPath(target) : null;
        if (assets is not null && targetAssets is not null && Directory.Exists(assets) && Directory.Exists(targetAssets))
        {
            throw new IOException("目标资源目录已存在。");
        }

        if (isFile)
        {
            File.Move(srcFull, target);
            if (assets is not null && targetAssets is not null && Directory.Exists(assets))
            {
                Directory.Move(assets, targetAssets);
            }
        }
        else
        {
            Directory.Move(srcFull, target);
        }

        _index.NotifyChanged();
        return Task.FromResult(PathGuard.ToRelative(_paths, target));
    }

    public bool Delete(string relPath)
    {
        var full = PathGuard.Resolve(_paths, relPath);
        if (Directory.Exists(full))
        {
            Directory.Delete(full, recursive: true);
        }
        else if (File.Exists(full))
        {
            File.Delete(full);
            var assets = AssetsPath(full);
            if (Directory.Exists(assets))
            {
                Directory.Delete(assets, recursive: true);
            }
        }
        else
        {
            throw new FileNotFoundException("文件或目录不存在。", full);
        }

        _index.NotifyChanged();
        return true;
    }

    public async Task<string> CreateDocumentAsync(string? parentDirRelPath, string? name)
    {
        var parent = ResolveDirectory(parentDirRelPath, createIfMissing: true);
        var baseName = string.IsNullOrWhiteSpace(name) ? "未命名文档" : PathGuard.NormalizeFileName(name);
        if (baseName.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
        {
            baseName = baseName[..^3];
        }

        var candidate = Path.GetFullPath(Path.Combine(parent, baseName + ".md"));
        for (var i = 1; i <= 999 && (File.Exists(candidate) || Directory.Exists(candidate)); i++)
        {
            candidate = Path.GetFullPath(Path.Combine(parent, baseName + "_" + i + ".md"));
        }

        PathGuard.EnsureInside(_paths.DocsRoot, candidate);
        await File.WriteAllTextAsync(candidate, string.Empty, new UTF8Encoding(false));
        _index.NotifyChanged();
        return PathGuard.ToRelative(_paths, candidate);
    }

    public string CreateDirectory(string? parentDirRelPath, string name)
    {
        var parent = ResolveDirectory(parentDirRelPath, createIfMissing: true);
        var safeName = PathGuard.NormalizeFileName(name);
        var target = Path.GetFullPath(Path.Combine(parent, safeName));
        PathGuard.EnsureInside(_paths.DocsRoot, target);
        Directory.CreateDirectory(target);
        _index.NotifyChanged();
        return PathGuard.ToRelative(_paths, target);
    }

    private string RequireMarkdownFile(string relPath)
    {
        var full = RequireMarkdownPath(relPath);
        if (!File.Exists(full))
        {
            throw new FileNotFoundException("文档不存在。", full);
        }

        return full;
    }

    private string RequireMarkdownPath(string relPath)
    {
        var full = PathGuard.Resolve(_paths, relPath);
        if (!full.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("文档路径必须以 .md 结尾。");
        }

        return full;
    }

    private string ResolveDirectory(string? relPath, bool createIfMissing)
    {
        var full = string.IsNullOrWhiteSpace(relPath)
            ? _paths.DocsRoot
            : PathGuard.Resolve(_paths, relPath, allowRoot: true);
        if (File.Exists(full))
        {
            throw new IOException("目标目录路径已被文件占用。");
        }

        if (createIfMissing)
        {
            Directory.CreateDirectory(full);
        }
        else if (!Directory.Exists(full))
        {
            throw new DirectoryNotFoundException(full);
        }

        return full;
    }

    private static string EnsureMarkdownName(string? newName)
    {
        var name = PathGuard.NormalizeFileName(newName);
        return name.EndsWith(".md", StringComparison.OrdinalIgnoreCase) ? name : name + ".md";
    }

    private static string AssetsPath(string markdownFullPath)
    {
        return Path.ChangeExtension(markdownFullPath, ".assets")!;
    }

    private static async Task WriteAtomicAsync(string target, string content)
    {
        var tmp = target + ".tmp";
        await using (var stream = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 4096, useAsync: true))
        {
            await using (var writer = new StreamWriter(stream, new UTF8Encoding(false), 4096, leaveOpen: true))
            {
                await writer.WriteAsync(content);
                await writer.FlushAsync();
            }

            stream.Flush(flushToDisk: true);
        }

        File.Move(tmp, target, overwrite: true);
    }
}
