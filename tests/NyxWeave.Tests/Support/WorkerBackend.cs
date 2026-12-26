using System.Text.Json;
using NyxWeave.Core;
using NyxWeave.Storage;

namespace NyxWeave.Tests.Support;

/// <summary>
/// Worker 后端逻辑 —— 把 RPC 请求映射到一个 <see cref="IStorageProvider"/>。
/// 这是「真 Cloudflare Worker(JS)」与「假 Worker(C# 测试)」共用的契约参考实现：
/// 同样的 op 名、同样的记录 JSON、同样的返回结构。测试用它验证客户端契约与表结构一致性。
/// </summary>
public sealed class WorkerBackend
{
    private readonly IStorageProvider _store;
    public WorkerBackend(IStorageProvider store) => _store = store;

    public async Task<WorkerRpcResponse> HandleAsync(WorkerRpcRequest req, CancellationToken ct = default)
    {
        try
        {
            switch (req.Op)
            {
                case WorkerProtocol.OpInit:
                    await _store.InitializeAsync(ct);
                    return Ok(JsonSerializer.SerializeToElement(true, NyxJson.Options));

                case WorkerProtocol.OpHealth:
                {
                    var h = await _store.HealthAsync(ct);
                    return Ok(JsonSerializer.SerializeToElement(h, NyxJson.Options));
                }

                case WorkerProtocol.OpUpsert:
                {
                    object stored = req.Entity switch
                    {
                        WorkerProtocol.EntityTodos => await _store.UpsertTodoAsync(Deserialize<TodoItem>(req.Record)!, ct),
                        WorkerProtocol.EntityNotes => await _store.UpsertNoteAsync(Deserialize<NoteItem>(req.Record)!, ct),
                        WorkerProtocol.EntityClipboard => await _store.AddClipboardAsync(Deserialize<ClipboardEntry>(req.Record)!, ct),
                        WorkerProtocol.EntityTasks => await _store.UpsertTaskAsync(Deserialize<ScheduledTaskItem>(req.Record)!, ct),
                        _ => throw new InvalidOperationException("unknown entity " + req.Entity),
                    };
                    return Ok(JsonSerializer.SerializeToElement(stored, NyxJson.Options));
                }

                case WorkerProtocol.OpGet:
                {
                    object? val = req.Entity switch
                    {
                        WorkerProtocol.EntityTodos => await _store.GetTodoAsync(req.Id!, ct),
                        WorkerProtocol.EntityNotes => (await _store.ListNotesAsync(null, true, ct)).FirstOrDefault(x => x.Id == req.Id),
                        WorkerProtocol.EntityClipboard => (await _store.ListClipboardAsync(100000, ct)).FirstOrDefault(x => x.Id == req.Id),
                        WorkerProtocol.EntityTasks => (await _store.ListTasksAsync(true, ct)).FirstOrDefault(x => x.Id == req.Id),
                        _ => null,
                    };
                    return Ok(val is null ? (JsonElement?)null : JsonSerializer.SerializeToElement(val, NyxJson.Options));
                }

                case WorkerProtocol.OpList:
                {
                    object coll = req.Entity switch
                    {
                        WorkerProtocol.EntityTodos => await _store.ListTodosAsync(new TodoQuery { IncludeDeleted = true }, ct),
                        WorkerProtocol.EntityNotes => await _store.ListNotesAsync(null, true, ct),
                        WorkerProtocol.EntityClipboard => await _store.ListClipboardAsync(100000, ct),
                        WorkerProtocol.EntityTasks => await _store.ListTasksAsync(true, ct),
                        _ => Array.Empty<object>(),
                    };
                    return Ok(JsonSerializer.SerializeToElement(coll, NyxJson.Options));
                }

                case WorkerProtocol.OpRemove:
                {
                    bool ok = req.Entity switch
                    {
                        WorkerProtocol.EntityClipboard => await _store.DeleteClipboardAsync(req.Id!, ct),
                        WorkerProtocol.EntityTasks => await _store.DeleteTaskAsync(req.Id!, ct),
                        WorkerProtocol.EntityTodos => await _store.DeleteTodoAsync(req.Id!, ct),
                        WorkerProtocol.EntityNotes => await _store.DeleteNoteAsync(req.Id!, ct),
                        _ => false,
                    };
                    return Ok(JsonSerializer.SerializeToElement(ok, NyxJson.Options));
                }

                case WorkerProtocol.OpClear:
                {
                    if (req.Entity == WorkerProtocol.EntityClipboard) await _store.ClearClipboardAsync(ct);
                    return Ok(JsonSerializer.SerializeToElement(true, NyxJson.Options));
                }

                case WorkerProtocol.OpExport:
                    return Ok(JsonSerializer.SerializeToElement(await _store.ExportAllAsync(ct), NyxJson.Options));

                case WorkerProtocol.OpImport:
                {
                    var snap = Deserialize<StorageSnapshot>(req.Record) ?? new();
                    await _store.ImportAllAsync(snap, ct);
                    return Ok(JsonSerializer.SerializeToElement(true, NyxJson.Options));
                }

                default:
                    return Fail("unknown op " + req.Op);
            }
        }
        catch (Exception ex)
        {
            return Fail(ex.Message);
        }
    }

    private static T? Deserialize<T>(JsonElement? el) =>
        el is null || el.Value.ValueKind == JsonValueKind.Null ? default : el.Value.Deserialize<T>(NyxJson.Options);

    private static WorkerRpcResponse Ok(JsonElement? data) => new() { Ok = true, Data = data };
    private static WorkerRpcResponse Fail(string err) => new() { Ok = false, Error = err };
}
