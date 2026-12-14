using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LocalDocs.Host.Models;

/// <summary>IPC 消息统一使用的 JSON 配置：camelCase、中文不转义。</summary>
public static class IpcJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DictionaryKeyPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };
}

/// <summary>前端 -> 宿主的 RPC 请求。</summary>
public sealed class IpcRequest
{
    public string Id { get; set; } = string.Empty;
    public string Action { get; set; } = string.Empty;
    public JsonElement Payload { get; set; }
}

/// <summary>宿主 -> 前端的 RPC 响应。</summary>
public sealed class IpcResponse
{
    public string Id { get; set; } = string.Empty;
    public bool Ok { get; set; }
    public object? Data { get; set; }
    public string? Error { get; set; }
}

/// <summary>目录树节点。</summary>
public sealed class TreeNode
{
    public string Key { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string RelPath { get; set; } = string.Empty;
    public string Type { get; set; } = string.Empty;
    public List<TreeNode> Children { get; set; } = new();
    public long LastWriteTime { get; set; }
}

/// <summary>data/.meta/config.json 的结构。</summary>
public sealed class AppConfig
{
    public string Version { get; set; } = "1.0.1";
    public long LastOpened { get; set; }
    public string? LastOpenedDoc { get; set; }
    public string Theme { get; set; } = "light";
}
