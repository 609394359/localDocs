using System.Text;
using System.Text.Json;
using LocalDocs.Host.Models;

namespace LocalDocs.Host;

/// <summary>
/// 确定并初始化应用数据目录。默认位于 AppContext.BaseDirectory/data；
/// macOS .app 包内运行时则把数据放在 .app 的同级目录。
/// </summary>
public sealed class AppDataPaths
{
    private const string WelcomeFileName = "欢迎使用.md";

    public string DataRoot { get; }
    public string DocsRoot { get; }
    public string MetaRoot { get; }
    public string ConfigPath { get; }
    public string ExportsRoot { get; }
    public string TempRoot { get; }
    public string WebRoot { get; }

    public AppDataPaths()
    {
        var baseDir = Path.GetFullPath(AppContext.BaseDirectory);
        var parent = FindAppBundleParent(baseDir);
        DataRoot = Path.GetFullPath(Path.Combine(parent, "data"));
        DocsRoot = Path.GetFullPath(Path.Combine(DataRoot, "docs"));
        MetaRoot = Path.GetFullPath(Path.Combine(DataRoot, ".meta"));
        ConfigPath = Path.GetFullPath(Path.Combine(MetaRoot, "config.json"));
        ExportsRoot = Path.GetFullPath(Path.Combine(DataRoot, "exports"));
        TempRoot = Path.GetFullPath(Path.Combine(MetaRoot, "tmp"));
        WebRoot = Path.GetFullPath(Path.Combine(baseDir, "wwwroot"));
    }

    private static string FindAppBundleParent(string baseDir)
    {
        var current = new DirectoryInfo(baseDir);
        while (current is not null)
        {
            if (current.Name.EndsWith(".app", StringComparison.OrdinalIgnoreCase))
            {
                return current.Parent?.FullName ?? current.FullName;
            }

            current = current.Parent;
        }

        return baseDir;
    }

    public void Initialize()
    {
        Directory.CreateDirectory(DataRoot);
        Directory.CreateDirectory(DocsRoot);
        Directory.CreateDirectory(MetaRoot);
        Directory.CreateDirectory(ExportsRoot);
        Directory.CreateDirectory(TempRoot);

        EnsureConfig();
        EnsureWelcomeDocument();
    }

    private void EnsureConfig()
    {
        AppConfig config;
        if (File.Exists(ConfigPath))
        {
            try
            {
                config = JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(ConfigPath), IpcJson.Options) ?? new AppConfig();
            }
            catch (JsonException)
            {
                config = new AppConfig();
            }
        }
        else
        {
            config = new AppConfig();
        }

        config.Version = string.IsNullOrWhiteSpace(config.Version) ? "1.0.0" : config.Version;
        config.LastOpened = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        var tmp = ConfigPath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(config, IpcJson.Options), new UTF8Encoding(false));
        File.Move(tmp, ConfigPath, overwrite: true);
    }

    private void EnsureWelcomeDocument()
    {
        var hasEntry = Directory.EnumerateFileSystemEntries(DocsRoot).Any();
        if (hasEntry)
        {
            return;
        }

        var path = Path.GetFullPath(Path.Combine(DocsRoot, WelcomeFileName));
        const int maxAttempts = 100;
        for (var i = 1; i <= maxAttempts && File.Exists(path); i++)
        {
            var name = Path.GetFileNameWithoutExtension(WelcomeFileName) + "_" + i + ".md";
            path = Path.GetFullPath(Path.Combine(DocsRoot, name));
        }

        const string content = """
            # 欢迎使用本地文档系统

            这是一个完全保存在本机的 Markdown 文档库。

            - 所有文档位于 `data/docs` 目录，可以直接用其他 Markdown 工具打开。
            - 粘贴或拖入图片会自动压缩为 WebP，并保存到同名 `.assets` 目录。
            - 在左侧目录树中可新建文档和文件夹，支持重命名、移动、删除与 ZIP 导入导出。

            开始写作吧！

            """;
        File.WriteAllText(path, content, new UTF8Encoding(false));
    }
}
