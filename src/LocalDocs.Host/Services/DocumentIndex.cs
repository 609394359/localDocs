using System.Collections.Concurrent;
using LocalDocs.Host.Models;

namespace LocalDocs.Host.Services;

/// <summary>
/// docs 目录的内存索引；启动时全量扫描，运行期通过 FileSystemWatcher 防抖刷新。
/// </summary>
public sealed class DocumentIndex : IDisposable
{
    private const int DebounceMilliseconds = 150;

    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

    private readonly AppDataPaths _paths;
    private readonly Action<string, object?> _sendEvent;
    private readonly object _sync = new();
    private readonly FileSystemWatcher _watcher;
    private readonly Timer _debounceTimer;
    private readonly ConcurrentQueue<string> _changedDocuments = new();
    private List<TreeNode> _tree = new();
    private int _treeNotificationPending;
    private bool _disposed;

    public DocumentIndex(AppDataPaths paths, Action<string, object?> sendEvent)
    {
        _paths = paths;
        _sendEvent = sendEvent;

        _watcher = new FileSystemWatcher(paths.DocsRoot)
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.CreationTime
        };
        _watcher.Created += OnFileSystemChanged;
        _watcher.Changed += OnFileSystemChanged;
        _watcher.Deleted += OnFileSystemChanged;
        _watcher.Renamed += OnFileSystemRenamed;
        _watcher.Error += OnWatcherError;

        _debounceTimer = new Timer(_ => FlushChanges(), null, Timeout.Infinite, Timeout.Infinite);
    }

    public void Start()
    {
        Refresh();
        _watcher.EnableRaisingEvents = true;
    }

    public IReadOnlyList<TreeNode> GetTree(bool forceRefresh = false)
    {
        if (forceRefresh)
        {
            Refresh();
        }

        lock (_sync)
        {
            return _tree;
        }
    }

    /// <summary>
    /// 内部服务修改文件后请求刷新。与 FileSystemWatcher 共用防抖窗口，
    /// 避免一次操作触发多次全量扫描和事件风暴。
    /// </summary>
    public void NotifyChanged()
    {
        Interlocked.Exchange(ref _treeNotificationPending, 1);
        _debounceTimer.Change(DebounceMilliseconds, Timeout.Infinite);
    }

    public void Refresh()
    {
        var tree = BuildTree();
        lock (_sync)
        {
            _tree = tree;
        }
    }

    public bool IsIgnoredPath(string fullPath)
    {
        var full = Path.GetFullPath(fullPath);
        var docsRoot = Path.GetFullPath(_paths.DocsRoot);
        var docsPrefix = docsRoot.EndsWith(Path.DirectorySeparatorChar)
            ? docsRoot
            : docsRoot + Path.DirectorySeparatorChar;
        if (!full.StartsWith(docsPrefix, PathComparison))
        {
            return false;
        }

        var relative = Path.GetRelativePath(_paths.DocsRoot, fullPath)
            .Replace('\\', '/')
            .Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (relative.Any(part => part.Equals(".assets", StringComparison.OrdinalIgnoreCase) || part.StartsWith(".", StringComparison.Ordinal)))
        {
            return true;
        }

        var current = _paths.DocsRoot;
        foreach (var part in relative)
        {
            current = Path.Combine(current, part);
            if (IsHidden(current))
            {
                return true;
            }
        }

        return false;
    }

    private List<TreeNode> BuildTree()
    {
        try
        {
            return BuildDirectory(_paths.DocsRoot);
        }
        catch (DirectoryNotFoundException)
        {
            return new List<TreeNode>();
        }
    }

    private List<TreeNode> BuildDirectory(string directoryFullPath)
    {
        var directories = new List<TreeNode>();
        var files = new List<TreeNode>();

        IEnumerable<string> entries;
        try
        {
            entries = Directory.EnumerateFileSystemEntries(directoryFullPath).ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DirectoryNotFoundException)
        {
            return new List<TreeNode>();
        }

        foreach (var entry in entries)
        {
            var name = Path.GetFileName(entry);
            if (name.Equals(".assets", StringComparison.OrdinalIgnoreCase) || IsHidden(entry))
            {
                continue;
            }

            FileAttributes attributes;
            try
            {
                attributes = File.GetAttributes(entry);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FileNotFoundException)
            {
                continue;
            }

            if ((attributes & FileAttributes.ReparsePoint) != 0)
            {
                continue;
            }

            var relPath = PathGuard.ToRelative(_paths, entry);
            if ((attributes & FileAttributes.Directory) != 0)
            {
                directories.Add(new TreeNode
                {
                    Key = relPath,
                    Title = name,
                    RelPath = relPath,
                    Type = "directory",
                    Children = BuildDirectory(entry),
                    LastWriteTime = TimeUtil.ToMilliseconds(Directory.GetLastWriteTimeUtc(entry))
                });
            }
            else if (name.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
            {
                files.Add(new TreeNode
                {
                    Key = relPath,
                    Title = name,
                    RelPath = relPath,
                    Type = "file",
                    LastWriteTime = TimeUtil.ToMilliseconds(File.GetLastWriteTimeUtc(entry))
                });
            }
        }

        directories.Sort(CompareNodes);
        files.Sort(CompareNodes);
        directories.AddRange(files);
        return directories;
    }

    private static int CompareNodes(TreeNode left, TreeNode right)
    {
        var byName = string.Compare(left.Title, right.Title, StringComparison.OrdinalIgnoreCase);
        return byName != 0 ? byName : string.Compare(left.Title, right.Title, StringComparison.Ordinal);
    }

    private static bool IsHidden(string fullPath)
    {
        if (Path.GetFileName(fullPath).StartsWith(".", StringComparison.Ordinal))
        {
            return true;
        }

        try
        {
            return (File.GetAttributes(fullPath) & FileAttributes.Hidden) != 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FileNotFoundException)
        {
            return false;
        }
    }

    private void OnFileSystemChanged(object sender, FileSystemEventArgs e)
    {
        if (e.ChangeType != WatcherChangeTypes.Changed)
        {
            Interlocked.Exchange(ref _treeNotificationPending, 1);
        }

        QueueChange(e.FullPath);
    }

    private void OnFileSystemRenamed(object sender, RenamedEventArgs e)
    {
        Interlocked.Exchange(ref _treeNotificationPending, 1);
        QueueChange(e.OldFullPath);
        QueueChange(e.FullPath);
    }

    private void QueueChange(string? fullPath)
    {
        if (string.IsNullOrEmpty(fullPath) || IsIgnoredPath(fullPath))
        {
            return;
        }

        var name = Path.GetFileName(fullPath);
        if (name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (Directory.Exists(fullPath) || name.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
        {
            _changedDocuments.Enqueue(PathGuard.ToRelative(_paths, fullPath));
        }

        _debounceTimer.Change(DebounceMilliseconds, Timeout.Infinite);
    }

    private void OnWatcherError(object sender, ErrorEventArgs e)
    {
        Refresh();
    }

    private void FlushChanges()
    {
        var treeChanged = Interlocked.Exchange(ref _treeNotificationPending, 0) == 1;
        Refresh();

        var changed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (_changedDocuments.TryDequeue(out var relPath))
        {
            if (relPath.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
            {
                changed.Add(relPath);
            }
        }

        foreach (var relPath in changed)
        {
            _sendEvent("doc:changed", new { relPath });
        }

        if (treeChanged)
        {
            _sendEvent("tree:changed", new { tree = GetTree() });
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _watcher.EnableRaisingEvents = false;
        _watcher.Dispose();
        _debounceTimer.Dispose();
    }
}
