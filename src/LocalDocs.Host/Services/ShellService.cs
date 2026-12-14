using System.Diagnostics;

namespace LocalDocs.Host.Services;

/// <summary>在系统文件管理器中定位文档或目录。</summary>
public sealed class ShellService
{
    private readonly AppDataPaths _paths;

    public ShellService(AppDataPaths paths)
    {
        _paths = paths;
    }

    public bool Reveal(string relPath)
    {
        var fullPath = PathGuard.Resolve(_paths, relPath);
        var isDirectory = Directory.Exists(fullPath);
        if (!isDirectory && !File.Exists(fullPath))
        {
            throw new FileNotFoundException("要打开的路径不存在。", fullPath);
        }

        ProcessStartInfo startInfo;
        if (OperatingSystem.IsWindows())
        {
            startInfo = new ProcessStartInfo("explorer.exe")
            {
                UseShellExecute = true
            };
            startInfo.ArgumentList.Add(isDirectory ? fullPath : "/select," + fullPath);
        }
        else if (OperatingSystem.IsMacOS())
        {
            startInfo = new ProcessStartInfo("open")
            {
                UseShellExecute = true
            };
            if (!isDirectory)
            {
                startInfo.ArgumentList.Add("-R");
            }
            startInfo.ArgumentList.Add(fullPath);
        }
        else
        {
            // Linux 桌面环境普遍支持 xdg-open；文件则打开其所在目录。
            startInfo = new ProcessStartInfo("xdg-open")
            {
                UseShellExecute = true
            };
            startInfo.ArgumentList.Add(isDirectory ? fullPath : Path.GetDirectoryName(fullPath)!);
        }

        using var process = Process.Start(startInfo);
        return process is not null;
    }
}
