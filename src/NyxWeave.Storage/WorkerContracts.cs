using System.Text.Json;
using NyxWeave.Core;

namespace NyxWeave.Storage;

/// <summary>
/// 桌面端 ↔ Cloudflare Worker 的统一 RPC 契约。
/// 记录以领域对象的 JSON（NyxJson：camelCase、枚举为数字）传输；
/// Worker 侧再映射到与本地一致的 typed 列。
/// </summary>
public static class WorkerProtocol
{
    public const string EntityTodos = "todos";
    public const string EntityNotes = "notes";
    public const string EntityClipboard = "clipboard";
    public const string EntityTasks = "tasks";

    public const string OpInit = "init";
    public const string OpUpsert = "upsert";
    public const string OpGet = "get";
    public const string OpList = "list";
    public const string OpRemove = "remove";
    public const string OpClear = "clear";
    public const string OpExport = "export";
    public const string OpImport = "import";
    public const string OpHealth = "health";
}

public sealed class WorkerRpcRequest
{
    [System.Text.Json.Serialization.JsonPropertyName("op")] public string Op { get; set; } = "";
    [System.Text.Json.Serialization.JsonPropertyName("entity")] public string? Entity { get; set; }
    [System.Text.Json.Serialization.JsonPropertyName("id")] public string? Id { get; set; }
    [System.Text.Json.Serialization.JsonPropertyName("record")] public JsonElement? Record { get; set; }
}

public sealed class WorkerRpcResponse
{
    [System.Text.Json.Serialization.JsonPropertyName("ok")] public bool Ok { get; set; }
    [System.Text.Json.Serialization.JsonPropertyName("data")] public JsonElement? Data { get; set; }
    [System.Text.Json.Serialization.JsonPropertyName("error")] public string? Error { get; set; }
}

/// <summary>Worker 连接参数（非敏感部分）。</summary>
public sealed class CloudEndpoint
{
    public required string BaseUrl { get; init; }
    public string? SharedSecret { get; init; }
    public int TimeoutSeconds { get; init; } = 12;
    public int RetryCount { get; init; } = 2;
    public string? AccountId { get; init; }
    public string? DatabaseId { get; init; }
}
