using System.Reflection;
using System.Text.Json;
using LocalDocs.Host.Models;
using Photino.NET;

namespace LocalDocs.Host.Services;

/// <summary>解析前端 JSON 消息并按 action 路由，统一封装响应与异常。</summary>
public sealed class IpcDispatcher
{
    private readonly AppDataPaths _paths;
    private readonly DocumentIndex _index;
    private readonly DocumentService _documents;
    private readonly AssetService _assets;
    private readonly ArchiveService _archive;
    private readonly ShellService _shell;
    private readonly PhotinoWindow _window;
    private readonly Action<string> _sendMessage;
    private readonly object _sendLock = new();
    private readonly string _version;

    public IpcDispatcher(
        AppDataPaths paths,
        DocumentIndex index,
        DocumentService documents,
        AssetService assets,
        ArchiveService archive,
        PhotinoWindow window,
        Action<string> sendMessage)
    {
        _paths = paths;
        _index = index;
        _documents = documents;
        _assets = assets;
        _archive = archive;
        _shell = new ShellService(paths);
        _window = window;
        _sendMessage = sendMessage;
        // InformationalVersion 取 csproj 的 <Version>（如 1.0.1），去掉可能携带的提交哈希后缀，
        // 保证 app:info 与设置页显示简洁的三段版本号。
        var informational = Assembly.GetExecutingAssembly()
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        _version = string.IsNullOrWhiteSpace(informational)
            ? Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "1.0.0"
            : informational.Split('+')[0];
    }

    public async Task HandleAsync(string message)
    {
        var id = string.Empty;
        try
        {
            var request = JsonSerializer.Deserialize<IpcRequest>(message, IpcJson.Options)
                          ?? throw new ArgumentException("IPC 消息为空。");
            id = request.Id ?? string.Empty;
            var data = await RouteAsync(request.Action, request.Payload);
            Reply(new IpcResponse { Id = id, Ok = true, Data = data });
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"IPC 处理失败 [{id}]: {ex}");
            Reply(new IpcResponse { Id = id, Ok = false, Error = ex.Message });
        }
    }

    private void Reply(IpcResponse response)
    {
        var json = JsonSerializer.Serialize(response, IpcJson.Options);
        lock (_sendLock)
        {
            _sendMessage(json);
        }
    }

    private async Task<object?> RouteAsync(string action, JsonElement payload)
    {
        return action switch
        {
            "tree:init" => _index.GetTree(OptionalBool(payload, "forceRefresh")),
            "doc:read" => ReadDocument(payload),
            "doc:save" => await SaveDocumentAsync(payload),
            "doc:rename" => await RenameDocumentAsync(payload),
            "dir:rename" => await RenameDirectoryAsync(payload),
            "doc:move" => await MoveDocumentAsync(payload),
            "doc:delete" => _documents.Delete(RequiredString(payload, "relPath")),
            "asset:upload" => await UploadAssetAsync(payload),
            "archive:export" => _archive.Export(RequiredString(payload, "targetRelPath"), OptionalString(payload, "saveAsPath")),
            "archive:import" => _archive.Import(RequiredString(payload, "zipFilePath"), OptionalString(payload, "destDirRelPath")),
            "app:info" => new
            {
                version = _version,
                uploadEndpoint = _assets.UploadEndpoint,
                uploadToken = _assets.UploadToken,
                dataRoot = _paths.DataRoot,
                devToolsUrl = WebDebug.DevToolsUrl
            },
            "doc:create" => new
            {
                relPath = await _documents.CreateDocumentAsync(
                    OptionalString(payload, "parentDirRelPath"),
                    OptionalString(payload, "name"))
            },
            "dir:create" => new
            {
                relPath = _documents.CreateDirectory(
                    OptionalString(payload, "parentDirRelPath"),
                    RequiredString(payload, "name"))
            },
            "devtools:open" => WebDebug.OpenDevTools(),
            "shell:reveal" => _shell.Reveal(RequiredString(payload, "relPath")),
            "dialog:openFile" => await OpenFileAsync(payload),
            "dialog:saveFile" => await SaveFileAsync(payload),
            _ => throw new NotSupportedException($"未知的 IPC action: {action}")
        };
    }

    private object ReadDocument(JsonElement payload)
    {
        var result = _documents.Read(RequiredString(payload, "relPath"));
        return new { content = result.Content, mtime = result.Mtime };
    }

    private async Task<object> SaveDocumentAsync(JsonElement payload)
    {
        var mtime = await _documents.SaveAsync(
            RequiredString(payload, "relPath"),
            RequiredString(payload, "content"));
        return new { mtime };
    }

    private async Task<object> RenameDocumentAsync(JsonElement payload)
    {
        var newRelPath = await _documents.RenameAsync(
            RequiredString(payload, "oldRelPath"),
            RequiredString(payload, "newName"));
        return new { newRelPath };
    }

    private async Task<object> RenameDirectoryAsync(JsonElement payload)
    {
        var newRelPath = await _documents.RenameDirectoryAsync(
            RequiredString(payload, "oldRelPath"),
            RequiredString(payload, "newName"));
        return new { newRelPath };
    }

    private async Task<object> MoveDocumentAsync(JsonElement payload)
    {
        var newRelPath = await _documents.MoveAsync(
            RequiredString(payload, "srcRelPath"),
            RequiredString(payload, "destDirRelPath"));
        return new { newRelPath };
    }

    private async Task<object> UploadAssetAsync(JsonElement payload)
    {
        var mdRelPath = await _assets.UploadAsync(
            RequiredString(payload, "docRelPath"),
            RequiredString(payload, "fileName"),
            RequiredString(payload, "base64"));
        return new { mdRelPath };
    }

    private async Task<object> OpenFileAsync(JsonElement payload)
    {
        var filters = ParseFilters(payload);
        // Photino 在 Windows 上把 defaultPath 作为「必须已存在」的初始目录；
        // 传空字符串会让 SHCreateItemFromParsingName 失败，对话框直接不弹出。
        var files = await _window.ShowOpenFileAsync(
            OptionalString(payload, "title") ?? "选择文件",
            _paths.DocsRoot,
            false,
            filters ?? Array.Empty<(string, string[])>());
        return new { filePath = files.FirstOrDefault() ?? string.Empty };
    }

    private async Task<object> SaveFileAsync(JsonElement payload)
    {
        // Photino 的 ShowSaveFileAsync 没有单独的默认文件名参数，defaultPath 实际上是
        // 初始目录，且必须是已存在的目录；传目标文件的完整路径会导致对话框无法弹出。
        // 这里取默认文件名的父目录（不存在则回退到 data），并确保其存在。
        Directory.CreateDirectory(_paths.DataRoot);
        var defaultName = OptionalString(payload, "defaultName");
        var defaultDir = _paths.DataRoot;
        if (!string.IsNullOrWhiteSpace(defaultName))
        {
            var candidate = Path.IsPathRooted(defaultName)
                ? Path.GetFullPath(defaultName)
                : Path.GetFullPath(Path.Combine(_paths.DataRoot, defaultName));
            var parent = Path.GetDirectoryName(candidate);
            if (!string.IsNullOrWhiteSpace(parent))
            {
                defaultDir = parent;
            }
        }
        Directory.CreateDirectory(defaultDir);

        var filters = ParseFilters(payload);
        var filePath = await _window.ShowSaveFileAsync(
            OptionalString(payload, "title") ?? "保存文件",
            defaultDir,
            filters ?? Array.Empty<(string, string[])>());
        return new { filePath = filePath ?? string.Empty };
    }

    private static string RequiredString(JsonElement payload, string name)
    {
        if (TryGet(payload, name, out var value) && value.ValueKind == JsonValueKind.String)
        {
            return value.GetString() ?? string.Empty;
        }

        throw new ArgumentException($"缺少字符串参数: {name}");
    }

    private static string? OptionalString(JsonElement payload, string name)
    {
        return TryGet(payload, name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }

    private static bool OptionalBool(JsonElement payload, string name)
    {
        return TryGet(payload, name, out var value)
               && (value.ValueKind == JsonValueKind.True || value.ValueKind == JsonValueKind.False)
               && value.GetBoolean();
    }

    private static bool TryGet(JsonElement payload, string name, out JsonElement value)
    {
        if (payload.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in payload.EnumerateObject())
            {
                if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    value = property.Value;
                    return true;
                }
            }
        }

        value = default;
        return false;
    }

    /// <summary>支持 [{name, extensions}] 与 [[name, [extensions]]] 两种过滤器写法。</summary>
    private static (string, string[])[]? ParseFilters(JsonElement payload)
    {
        if (!TryGet(payload, "filters", out var filters) || filters.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var result = new List<(string, string[])>();
        foreach (var item in filters.EnumerateArray())
        {
            string? name = null;
            JsonElement extensions = default;

            if (item.ValueKind == JsonValueKind.Object)
            {
                if (item.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String)
                {
                    name = n.GetString();
                }

                foreach (var property in item.EnumerateObject())
                {
                    if (string.Equals(property.Name, "extensions", StringComparison.OrdinalIgnoreCase))
                    {
                        extensions = property.Value;
                        break;
                    }
                }
            }
            else if (item.ValueKind == JsonValueKind.Array && item.GetArrayLength() >= 2)
            {
                name = item[0].ValueKind == JsonValueKind.String ? item[0].GetString() : null;
                extensions = item[1];
            }

            if (string.IsNullOrWhiteSpace(name) || extensions.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            var values = new List<string>();
            foreach (var ext in extensions.EnumerateArray())
            {
                if (ext.ValueKind != JsonValueKind.String)
                {
                    continue;
                }

                var text = ext.GetString();
                if (!string.IsNullOrWhiteSpace(text))
                {
                    values.Add(text.StartsWith(".", StringComparison.Ordinal) ? text : "." + text);
                }
            }

            if (values.Count > 0)
            {
                result.Add((name, values.ToArray()));
            }
        }

        return result.Count > 0 ? result.ToArray() : null;
    }
}
