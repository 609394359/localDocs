using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace LocalDocs.Host.Services;

/// <summary>
/// 为 WebView2 配置远程调试端口，并提供从宿主打开控制台的入口。
/// 默认禁用 GPU，以规避远程桌面/虚拟机中 WebView2 空白的问题；
/// 如需恢复 GPU，可设置环境变量 LOCALDOCS_ENABLE_GPU=1。
/// </summary>
public static class WebDebug
{
    public static int Port { get; private set; }

    public static string DevToolsUrl => Port > 0 ? $"http://127.0.0.1:{Port}" : string.Empty;

    public static void Configure()
    {
        Port = FindFreePort();
        var arguments = new List<string>
        {
            $"--remote-debugging-port={Port}",
            "--remote-allow-origins=*"
        };

        if (!string.Equals(Environment.GetEnvironmentVariable("LOCALDOCS_ENABLE_GPU"), "1", StringComparison.Ordinal))
        {
            arguments.Add("--disable-gpu");
        }

        var additional = string.Join(' ', arguments);
        var existing = Environment.GetEnvironmentVariable("WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS");
        Environment.SetEnvironmentVariable(
            "WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS",
            string.IsNullOrWhiteSpace(existing) ? additional : existing + " " + additional);
    }

    public static bool OpenDevTools()
    {
        if (string.IsNullOrWhiteSpace(DevToolsUrl))
        {
            return false;
        }

        var startInfo = new ProcessStartInfo(DevToolsUrl)
        {
            UseShellExecute = true
        };
        using var process = Process.Start(startInfo);
        return process is not null;
    }

    private static int FindFreePort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }
}
