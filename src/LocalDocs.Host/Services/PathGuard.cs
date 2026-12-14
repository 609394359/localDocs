namespace LocalDocs.Host.Services;

/// <summary>
/// 所有前端路径与协议路径的统一校验入口。
/// 规范化后的相对路径一律使用正斜杠，且解析后必须严格位于 data/docs 内。
/// </summary>
public static class PathGuard
{
    private static readonly StringComparison Comparison =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

    private static readonly char[] AlwaysInvalid = { '/', '\\', ':', '*', '?', '"', '<', '>', '|', '\0' };

    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    /// <summary>把用户传入的相对路径规范化为正斜杠形式，拒绝绝对路径、越界和非法文件名。</summary>
    public static string NormalizeRelative(string? relativePath, bool allowEmpty = false)
    {
        if (relativePath is null)
        {
            throw new ArgumentException("路径不能为空。", nameof(relativePath));
        }

        var value = relativePath.Trim();
        if (value.Length == 0)
        {
            if (allowEmpty)
            {
                return string.Empty;
            }

            throw new ArgumentException("路径不能为空。", nameof(relativePath));
        }

        if (Path.IsPathRooted(value) || value.StartsWith('/') || value.StartsWith('\\')
            || Uri.TryCreate(value, UriKind.Absolute, out _))
        {
            throw new ArgumentException("不允许使用绝对路径。", nameof(relativePath));
        }

        var segments = value.Split(new[] { '/', '\\' }, StringSplitOptions.None);
        var normalized = new List<string>(segments.Length);
        foreach (var segment in segments)
        {
            if (segment.Length == 0)
            {
                continue;
            }

            if (segment == ".")
            {
                continue;
            }

            if (segment == "..")
            {
                throw new ArgumentException("路径不能包含 ..。", nameof(relativePath));
            }

            ValidateSegment(segment, nameof(relativePath));
            normalized.Add(segment);
        }

        if (normalized.Count == 0)
        {
            if (allowEmpty)
            {
                return string.Empty;
            }

            throw new ArgumentException("路径不能为空。", nameof(relativePath));
        }

        return string.Join('/', normalized);
    }

    /// <summary>校验单个文件名（不允许包含任何路径分隔符）。</summary>
    public static string NormalizeFileName(string? name)
    {
        var normalized = NormalizeRelative(name);
        if (normalized.Contains('/'))
        {
            throw new ArgumentException("名称不能包含路径分隔符。", nameof(name));
        }

        return normalized;
    }

    /// <summary>把相对于 docs 的路径解析为绝对路径，确保目标严格位于 docs 内。</summary>
    public static string Resolve(AppDataPaths paths, string? relativePath, bool allowRoot = false)
    {
        var normalized = NormalizeRelative(relativePath, allowEmpty: allowRoot);
        var full = Path.GetFullPath(
            Path.Combine(paths.DocsRoot, normalized.Replace('/', Path.DirectorySeparatorChar)));
        EnsureInside(paths.DocsRoot, full, allowEqual: allowRoot);
        return full;
    }

    /// <summary>断言 candidate 位于 root 之内（或允许恰好等于 root），并拒绝符号链接路径。</summary>
    public static void EnsureInside(string root, string candidate, bool allowEqual = false)
    {
        var rootFull = Path.GetFullPath(root);
        var candidateFull = Path.GetFullPath(candidate);

        if (string.Equals(rootFull, candidateFull, Comparison))
        {
            if (!allowEqual)
            {
                throw new ArgumentException("路径不能指向文档根目录本身。");
            }

            return;
        }

        var prefix = rootFull.EndsWith(Path.DirectorySeparatorChar)
            ? rootFull
            : rootFull + Path.DirectorySeparatorChar;
        if (!candidateFull.StartsWith(prefix, Comparison))
        {
            throw new ArgumentException("路径超出文档根目录。");
        }

        RejectReparsePoints(rootFull, candidateFull);
    }

    /// <summary>把 docs 内的绝对路径转换为对外统一的正斜杠相对路径。</summary>
    public static string ToRelative(AppDataPaths paths, string fullPath)
    {
        var relative = Path.GetRelativePath(paths.DocsRoot, Path.GetFullPath(fullPath));
        return relative.Replace('\\', '/');
    }

    private static void ValidateSegment(string segment, string paramName)
    {
        if (segment.IndexOfAny(AlwaysInvalid) >= 0 || segment.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            throw new ArgumentException("路径包含非法字符。", paramName);
        }

        if (!string.Equals(segment, segment.Trim(), StringComparison.Ordinal) || segment.EndsWith('.'))
        {
            throw new ArgumentException("文件名不能以空格或点结尾。", paramName);
        }

        var stem = Path.GetFileNameWithoutExtension(segment);
        if (ReservedNames.Contains(string.IsNullOrEmpty(stem) ? segment : stem))
        {
            throw new ArgumentException("文件名被系统保留。", paramName);
        }
    }

    private static void RejectReparsePoints(string rootFull, string candidateFull)
    {
        var current = candidateFull;
        var rootName = Path.GetPathRoot(rootFull) ?? string.Empty;
        while (!string.Equals(current, rootFull, Comparison)
               && !string.Equals(current, rootName, Comparison)
               && !string.IsNullOrEmpty(current))
        {
            var info = new FileInfo(current);
            if (info.Exists && (info.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new ArgumentException("路径包含符号链接或联接点。");
            }

            var parent = Path.GetDirectoryName(current);
            if (string.IsNullOrEmpty(parent) || string.Equals(parent, current, Comparison))
            {
                break;
            }

            current = parent;
        }
    }
}
