using System.Text.Json;
using LocalDocs.Host;
using LocalDocs.Host.Models;
using LocalDocs.Host.Services;
using Photino.NET;

internal class Program
{
    [STAThread]
    static void Main(string[] args)
    {

        var paths = new AppDataPaths();
        paths.Initialize();

        WebDebug.Configure();

        var sendLock = new object();
        var window = new PhotinoWindow();

        var iconFile = OperatingSystem.IsWindows() ? "app.ico" : "app.png";
        var iconPath = Path.Combine(AppContext.BaseDirectory, "assets", iconFile);
        if (File.Exists(iconPath))
        {
            window.SetIconFile(iconPath);
        }

        window.SetDevToolsEnabled(true)
            .SetContextMenuEnabled(true)
            .SetTitle("本地文档系统")
            .SetWidth(1280)
            .SetHeight(800)
            .SetResizable(true)
            .Center();

        void SendEvent(string eventName, object? data)
        {
            var json = JsonSerializer.Serialize(new { @event = eventName, data }, IpcJson.Options);
            try
            {
                lock (sendLock)
                {
                    window.SendWebMessage(json);
                }
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"发送前端事件失败 [{eventName}]: {ex.Message}");
            }
        }

        var index = new DocumentIndex(paths, SendEvent);
        var documents = new DocumentService(paths, index);
        var assets = new AssetService(paths, index);
        var archive = new ArchiveService(paths, index);
        var dispatcher = new IpcDispatcher(paths, index, documents, assets, archive, window, message =>
        {
            try
            {
                lock (sendLock)
                {
                    window.SendWebMessage(message);
                }
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"发送 IPC 响应失败: {ex.Message}");
            }
        });

        window.RegisterCustomSchemeHandler("localdocs", assets.HandleCustomScheme);
        window.RegisterWebMessageReceivedHandler((_, message) =>
        {
            _ = Task.Run(() => dispatcher.HandleAsync(message));
        });
        window.RegisterWindowClosingHandler((_, _) =>
        {
            assets.Dispose();
            index.Dispose();
            return false;
        });

        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            assets.Dispose();
            index.Dispose();
        };

        index.Start();
        assets.Start();

        var startUrl = string.IsNullOrWhiteSpace(assets.WebRootUrl)
            ? Path.Combine(AppContext.BaseDirectory, "wwwroot", "index.html")
            : assets.WebRootUrl;
        window.Load(startUrl);
        window.WaitForClose();

        assets.Dispose();
        index.Dispose();
    }

}