using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LocalDocs.Host.Models;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Webp;
using SixLabors.ImageSharp.Processing;

namespace LocalDocs.Host.Services;

/// <summary>图片压缩落盘、本地 HTTP 流式上传端点与 localdocs:// 协议处理。</summary>
public sealed class AssetService : IDisposable
{
    private const int MaxDimension = 1920;
    private const int WebpQuality = 80;
    private const int MaxHeaderBytes = 16 * 1024;
    private const string UploadPath = "/asset/upload";

    private static readonly Dictionary<string, string> MimeTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".webp"] = "image/webp",
        [".gif"] = "image/gif",
        [".png"] = "image/png",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".bmp"] = "image/bmp"
    };

    private static readonly Dictionary<string, string> StaticMimeTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".html"] = "text/html; charset=utf-8",
        [".htm"] = "text/html; charset=utf-8",
        [".js"] = "text/javascript; charset=utf-8",
        [".mjs"] = "text/javascript; charset=utf-8",
        [".css"] = "text/css; charset=utf-8",
        [".json"] = "application/json; charset=utf-8",
        [".svg"] = "image/svg+xml",
        [".ico"] = "image/x-icon",
        [".png"] = "image/png",
        [".webp"] = "image/webp",
        [".woff"] = "font/woff",
        [".woff2"] = "font/woff2",
        [".map"] = "application/json; charset=utf-8"
    };

    private const string RandomChars = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789";

    private readonly AppDataPaths _paths;
    private readonly DocumentIndex _index;
    private readonly CancellationTokenSource _cancellation = new();
    private readonly TcpListener? _listener;
    private readonly string _token;
    private bool _disposed;

    public AssetService(AppDataPaths paths, DocumentIndex index)
    {
        _paths = paths;
        _index = index;
        _token = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();

        var port = FindFreePort();
        try
        {
            _listener = new TcpListener(IPAddress.Loopback, port);
            _listener.Start();
            WebRootUrl = $"http://127.0.0.1:{port}/";
            UploadEndpoint = $"http://127.0.0.1:{port}{UploadPath}";
        }
        catch (Exception ex) when (ex is SocketException or PlatformNotSupportedException)
        {
            Console.Error.WriteLine($"本地 Web 服务不可用: {ex.Message}");
            WebRootUrl = string.Empty;
            UploadEndpoint = string.Empty;
        }
    }

    public string WebRootUrl { get; }

    public string UploadEndpoint { get; }

    public string UploadToken => _token;

    public void Start()
    {
        if (_listener is not null)
        {
            _ = Task.Run(ListenAsync);
        }
    }

    public async Task<string> UploadAsync(string docRelPath, string fileName, string base64)
    {
        var bytes = DecodeBase64(base64);
        return await SaveImageAsync(docRelPath, fileName, bytes);
    }

    /// <summary>localdocs://docs/工作/x.assets/a.webp -> 图片文件流。</summary>
    public Stream HandleCustomScheme(object sender, string scheme, string url, out string contentType)
    {
        contentType = "application/octet-stream";
        try
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
                || !string.Equals(uri.Host, "docs", StringComparison.OrdinalIgnoreCase))
            {
                return Stream.Null;
            }

            var relative = Uri.UnescapeDataString(uri.AbsolutePath).TrimStart('/');
            var full = PathGuard.Resolve(_paths, relative);
            var extension = Path.GetExtension(full);
            if (!MimeTypes.TryGetValue(extension, out var mime) || !File.Exists(full))
            {
                return Stream.Null;
            }

            contentType = mime;
            return new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"localdocs 协议处理失败: {ex.Message}");
            return Stream.Null;
        }
    }

    private static byte[] DecodeBase64(string base64)
    {
        if (base64 is null)
        {
            throw new ArgumentException("图片数据不能为空。", nameof(base64));
        }

        var value = base64.Trim();
        var comma = value.IndexOf(',');
        if (comma > 0 && value[..comma].StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            value = value[(comma + 1)..];
        }

        if (value.Length == 0)
        {
            throw new ArgumentException("图片数据不能为空。", nameof(base64));
        }

        try
        {
            return Convert.FromBase64String(value);
        }
        catch (FormatException ex)
        {
            throw new ArgumentException("图片 Base64 数据无效。", nameof(base64), ex);
        }
    }

    private async Task<string> SaveImageAsync(string docRelPath, string fileName, byte[] bytes)
    {
        var docFull = PathGuard.Resolve(_paths, docRelPath);
        if (!File.Exists(docFull))
        {
            throw new FileNotFoundException("文档不存在。", docFull);
        }

        // 文件名仅用于判定 GIF；实际落盘名称始终唯一生成。
        var safeName = PathGuard.NormalizeFileName(fileName);
        var isGif = IsGif(bytes) || safeName.EndsWith(".gif", StringComparison.OrdinalIgnoreCase);
        var assetsDirectory = Path.ChangeExtension(docFull, ".assets")!;
        Directory.CreateDirectory(assetsDirectory);

        string target;
        do
        {
            var name = DateTime.Now.ToString("yyyyMMdd_HHmmss") + "_" + RandomCode(6) + (isGif ? ".gif" : ".webp");
            target = Path.GetFullPath(Path.Combine(assetsDirectory, name));
        }
        while (File.Exists(target));

        if (isGif)
        {
            await File.WriteAllBytesAsync(target, bytes);
        }
        else
        {
            await using var input = new MemoryStream(bytes, writable: false);
            using var image = await Image.LoadAsync(input);
            var longestSide = Math.Max(image.Width, image.Height);
            if (longestSide > MaxDimension)
            {
                var scale = (double)MaxDimension / longestSide;
                var width = Math.Max(1, (int)Math.Round(image.Width * scale));
                var height = Math.Max(1, (int)Math.Round(image.Height * scale));
                image.Mutate(context => context.Resize(new ResizeOptions
                {
                    Size = new Size(width, height),
                    Mode = ResizeMode.Max
                }));
            }

            await using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
            await image.SaveAsWebpAsync(output, new WebpEncoder { Quality = WebpQuality });
        }

        _index.NotifyChanged();
        var docBaseName = Path.GetFileNameWithoutExtension(docFull);
        return "./" + docBaseName + ".assets/" + Path.GetFileName(target);
    }

    private static bool IsGif(byte[] bytes)
    {
        return bytes.Length >= 6
               && (bytes.AsSpan(0, 6).SequenceEqual("GIF87a"u8)
                   || bytes.AsSpan(0, 6).SequenceEqual("GIF89a"u8));
    }

    private static string RandomCode(int length)
    {
        var chars = new char[length];
        for (var i = 0; i < chars.Length; i++)
        {
            chars[i] = RandomChars[Random.Shared.Next(RandomChars.Length)];
        }

        return new string(chars);
    }

    private static int FindFreePort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    private async Task ListenAsync()
    {
        while (_listener is not null && !_cancellation.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(_cancellation.Token);
            }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException or InvalidOperationException or OperationCanceledException)
            {
                break;
            }

            _ = Task.Run(() => HandleClientAsync(client));
        }
    }

    private async Task HandleClientAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                client.ReceiveTimeout = 30_000;
                client.SendTimeout = 30_000;
                var stream = client.GetStream();

                var headers = await ReadHeadersAsync(stream);
                if (headers is null)
                {
                    return;
                }

                var requestLine = headers.RequestLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (requestLine.Length < 2)
                {
                    await WriteResponseAsync(stream, headers, 400, new { error = "请求行无效。" });
                    return;
                }

                var method = requestLine[0];
                var target = requestLine[1];

                if (string.Equals(method, "OPTIONS", StringComparison.OrdinalIgnoreCase))
                {
                    await WriteResponseAsync(stream, headers, 204, null);
                    return;
                }

                var question = target.IndexOf('?');
                var path = question < 0 ? target : target[..question];
                var query = ParseQuery(question < 0 ? string.Empty : target[(question + 1)..]);

                if (string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(method, "HEAD", StringComparison.OrdinalIgnoreCase))
                {
                    await ServeStaticFileAsync(stream, headers, path, string.Equals(method, "HEAD", StringComparison.OrdinalIgnoreCase));
                    return;
                }

                if (!string.Equals(method, "POST", StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(path, UploadPath, StringComparison.OrdinalIgnoreCase))
                {
                    await WriteResponseAsync(stream, headers, 404, new { error = "未找到端点。" });
                    return;
                }

                if (!query.TryGetValue("token", out var token)
                    || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(token), Encoding.UTF8.GetBytes(_token)))
                {
                    await WriteResponseAsync(stream, headers, 401, new { error = "上传令牌无效。" });
                    return;
                }

                if (!query.TryGetValue("doc", out var doc) || !query.TryGetValue("fileName", out var fileName)
                    || string.IsNullOrWhiteSpace(doc) || string.IsNullOrWhiteSpace(fileName))
                {
                    await WriteResponseAsync(stream, headers, 400, new { error = "缺少 doc 或 fileName 参数。" });
                    return;
                }

                if (!headers.Values.TryGetValue("Content-Length", out var lengthText)
                    || !long.TryParse(lengthText, out var contentLength) || contentLength < 0)
                {
                    await WriteResponseAsync(stream, headers, 411, new { error = "缺少有效的 Content-Length。" });
                    return;
                }

                var temp = Path.Combine(_paths.TempRoot, "upload_" + Guid.NewGuid().ToString("N") + ".tmp");
                try
                {
                    await using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
                    {
                        await CopyExactlyAsync(stream, output, contentLength);
                    }

                    var bytes = await File.ReadAllBytesAsync(temp);
                    var mdRelPath = await SaveImageAsync(doc, fileName, bytes);
                    await WriteResponseAsync(stream, headers, 200, new { mdRelPath });
                }
                finally
                {
                    if (File.Exists(temp))
                    {
                        File.Delete(temp);
                    }
                }
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"上传请求处理失败: {ex.Message}");
            }
        }
    }

    private static async Task<HttpRequestHead?> ReadHeadersAsync(NetworkStream stream)
    {
        var buffer = new byte[1];
        var text = new StringBuilder();
        while (text.Length < MaxHeaderBytes)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(0, 1));
            if (read == 0)
            {
                return null;
            }

            text.Append((char)buffer[0]);
            if (text.Length >= 4 && text.ToString(text.Length - 4, 4) == "\r\n\r\n")
            {
                break;
            }
        }

        var headerText = text.ToString(0, Math.Max(0, text.Length - 4));
        var lines = headerText.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length == 0)
        {
            return null;
        }

        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 1; i < lines.Length; i++)
        {
            var separator = lines[i].IndexOf(':');
            if (separator <= 0)
            {
                continue;
            }

            values[lines[i][..separator].Trim()] = lines[i][(separator + 1)..].Trim();
        }

        return new HttpRequestHead(lines[0], values);
    }

    private static async Task CopyExactlyAsync(Stream input, Stream output, long count)
    {
        var buffer = new byte[81920];
        var remaining = count;
        while (remaining > 0)
        {
            var toRead = (int)Math.Min(buffer.Length, remaining);
            var read = await input.ReadAsync(buffer.AsMemory(0, toRead));
            if (read == 0)
            {
                throw new EndOfStreamException("上传数据不完整。");
            }

            await output.WriteAsync(buffer.AsMemory(0, read));
            remaining -= read;
        }
    }

    private async Task ServeStaticFileAsync(
        Stream stream,
        HttpRequestHead request,
        string urlPath,
        bool headOnly)
    {
        try
        {
            var relative = string.IsNullOrWhiteSpace(urlPath) || urlPath == "/"
                ? "index.html"
                : Uri.UnescapeDataString(urlPath).TrimStart('/').Replace('\\', '/');
            if (relative.Split('/', StringSplitOptions.RemoveEmptyEntries).Any(part => part == ".."))
            {
                await WriteResponseAsync(stream, request, 403, new { error = "路径越界。" });
                return;
            }

            var full = Path.GetFullPath(
                Path.Combine(_paths.WebRoot, relative.Replace('/', Path.DirectorySeparatorChar)));
            PathGuard.EnsureInside(_paths.WebRoot, full);
            if (Directory.Exists(full))
            {
                full = Path.GetFullPath(Path.Combine(full, "index.html"));
                PathGuard.EnsureInside(_paths.WebRoot, full);
            }

            if (!File.Exists(full))
            {
                await WriteResponseAsync(stream, request, 404, new { error = "文件不存在。" });
                return;
            }

            var extension = Path.GetExtension(full);
            var contentType = StaticMimeTypes.TryGetValue(extension, out var mime)
                ? mime
                : "application/octet-stream";
            var body = await File.ReadAllBytesAsync(full);
            await WriteBytesResponseAsync(stream, request, 200, contentType, body, headOnly);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"静态资源请求失败: {ex.Message}");
            await WriteResponseAsync(stream, request, 404, new { error = "资源不可用。" });
        }
    }

    private static async Task WriteBytesResponseAsync(
        Stream stream,
        HttpRequestHead request,
        int statusCode,
        string contentType,
        byte[] body,
        bool headOnly)
    {
        var status = GetStatusText(statusCode);
        var headers =
            $"HTTP/1.1 {status}\r\n" +
            $"Content-Type: {contentType}\r\n" +
            $"Content-Length: {body.Length}\r\n" +
            "Cache-Control: no-cache\r\n" +
            "Connection: close\r\n" +
            "Access-Control-Allow-Origin: *\r\n" +
            "\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(headers));
        if (!headOnly && body.Length > 0)
        {
            await stream.WriteAsync(body);
        }

        await stream.FlushAsync();
        _ = request;
    }

    private static async Task WriteResponseAsync(
        Stream stream,
        HttpRequestHead request,
        int statusCode,
        object? value)
    {
        var body = value is null ? Array.Empty<byte>() : Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value, IpcJson.Options));
        var status = GetStatusText(statusCode);

        var allowHeaders = request.Values.TryGetValue("Access-Control-Request-Headers", out var requested)
            && !string.IsNullOrWhiteSpace(requested)
                ? requested
                : "*";
        var headers =
            $"HTTP/1.1 {status}\r\n" +
            "Content-Type: application/json; charset=utf-8\r\n" +
            $"Content-Length: {body.Length}\r\n" +
            "Connection: close\r\n" +
            "Access-Control-Allow-Origin: *\r\n" +
            "Access-Control-Allow-Methods: POST, OPTIONS\r\n" +
            $"Access-Control-Allow-Headers: {allowHeaders}\r\n" +
            "Access-Control-Allow-Private-Network: true\r\n" +
            "\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(headers));
        if (body.Length > 0)
        {
            await stream.WriteAsync(body);
        }

        await stream.FlushAsync();
    }

    private static string GetStatusText(int statusCode)
    {
        return statusCode switch
        {
            200 => "200 OK",
            204 => "204 No Content",
            400 => "400 Bad Request",
            401 => "401 Unauthorized",
            403 => "403 Forbidden",
            404 => "404 Not Found",
            411 => "411 Length Required",
            _ => "500 Internal Server Error"
        };
    }

    private static Dictionary<string, string> ParseQuery(string query)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var equals = pair.IndexOf('=');
            var key = Uri.UnescapeDataString((equals < 0 ? pair : pair[..equals]).Replace('+', ' '));
            var value = equals < 0 ? string.Empty : Uri.UnescapeDataString(pair[(equals + 1)..].Replace('+', ' '));
            result[key] = value;
        }

        return result;
    }

    private sealed record HttpRequestHead(string RequestLine, Dictionary<string, string> Values);

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _cancellation.Cancel();
        if (_listener is not null)
        {
            _listener.Stop();
            _listener.Server.Dispose();
        }

        _cancellation.Dispose();
    }
}
