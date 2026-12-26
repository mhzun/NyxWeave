using System.Text.Json;
using NyxWeave.Core;

namespace NyxWeave.Storage;

/// <summary>
/// Cloudflare D1 provider —— 经 Worker 的 HTTP API 读写（桌面端不能直连 D1）。
/// 网络/超时/5xx 抛 WorkerException；上层（DualWriteProvider / 调用方）据此降级本地。
/// list 由 Worker 返回全量非删除记录，客户端再按 TodoQuery 过滤排序（个人数据量小）。
/// </summary>
public sealed class CloudflareD1Provider : IStorageProvider
{
    private readonly WorkerClient _client;
    private bool _initialized;

    public string Kind => "d1";

    public CloudflareD1Provider(CloudEndpoint endpoint, WorkerClient? client = null)
        => _client = client ?? new WorkerClient(endpoint);

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        if (_initialized) return;
        await _client.RpcAsync(WorkerProtocol.OpInit, ct: ct);
        _initialized = true;
    }

    public Task<ProviderInfo> GetInfoAsync(CancellationToken ct = default) =>
        Task.FromResult(new ProviderInfo("d1", "Cloudflare D1 (Worker)", true, "经 Worker HTTP API"));

    public async Task<StorageHealth> HealthAsync(CancellationToken ct = default)
    {
        try
        {
            var d = await _client.RpcAsync(WorkerProtocol.OpHealth, ct: ct);
            var msg = d?.ToString() ?? "ok";
            return new StorageHealth(true, "d1", msg, DateTime.UtcNow);
        }
        catch (Exception ex)
        {
            return new StorageHealth(false, "d1", ex.Message, DateTime.UtcNow);
        }
    }

    // ---- todos ----
    public async Task<TodoItem> UpsertTodoAsync(TodoItem item, CancellationToken ct = default)
    {
        await InitializeAsync(ct);
        item.UpdatedAt = DateTime.UtcNow;
        var d = await _client.RpcAsync(WorkerProtocol.OpUpsert, WorkerProtocol.EntityTodos, record: item, ct: ct);
        return Deserialize<TodoItem>(d) ?? item;
    }

    public async Task<bool> DeleteTodoAsync(string id, CancellationToken ct = default)
    {
        var t = await GetTodoAsync(id, ct);
        if (t is null) return false;
        t.Deleted = true; t.Rev++;
        await UpsertTodoAsync(t, ct);
        return true;
    }

    public async Task<TodoItem?> GetTodoAsync(string id, CancellationToken ct = default)
    {
        await InitializeAsync(ct);
        var d = await _client.RpcAsync(WorkerProtocol.OpGet, WorkerProtocol.EntityTodos, id, ct: ct);
        return Deserialize<TodoItem>(d);
    }

    public async Task<IReadOnlyList<TodoItem>> ListTodosAsync(TodoQuery query, CancellationToken ct = default)
    {
        await InitializeAsync(ct);
        var d = await _client.RpcAsync(WorkerProtocol.OpList, WorkerProtocol.EntityTodos, ct: ct);
        var all = Deserialize<List<TodoItem>>(d) ?? new();
        return TodoQueryFilter.Apply(all, query);
    }

    // ---- notes ----
    public async Task<NoteItem> UpsertNoteAsync(NoteItem item, CancellationToken ct = default)
    {
        await InitializeAsync(ct);
        item.UpdatedAt = DateTime.UtcNow;
        var d = await _client.RpcAsync(WorkerProtocol.OpUpsert, WorkerProtocol.EntityNotes, record: item, ct: ct);
        return Deserialize<NoteItem>(d) ?? item;
    }

    public async Task<bool> DeleteNoteAsync(string id, CancellationToken ct = default)
    {
        var all = await ListNotesAsync(null, true, ct);
        var n = all.FirstOrDefault(x => x.Id == id);
        if (n is null) return false;
        n.Deleted = true; n.Rev++;
        await UpsertNoteAsync(n, ct);
        return true;
    }

    public async Task<IReadOnlyList<NoteItem>> ListNotesAsync(string? search = null, bool includeDeleted = false, CancellationToken ct = default)
    {
        await InitializeAsync(ct);
        var d = await _client.RpcAsync(WorkerProtocol.OpList, WorkerProtocol.EntityNotes, ct: ct);
        var all = Deserialize<List<NoteItem>>(d) ?? new();
        if (!includeDeleted) all = all.Where(x => !x.Deleted).ToList();
        if (!string.IsNullOrWhiteSpace(search))
            all = all.Where(x => (x.Content?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false)
                              || (x.Tags?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false)).ToList();
        return all.OrderByDescending(x => x.Pinned).ThenByDescending(x => x.UpdatedAt).ToList();
    }

    // ---- clipboard ----
    public async Task<ClipboardEntry> AddClipboardAsync(ClipboardEntry entry, CancellationToken ct = default)
    {
        await InitializeAsync(ct);
        if (entry.CreatedAt == default) entry.CreatedAt = DateTime.UtcNow;
        entry.UpdatedAt = DateTime.UtcNow;
        var d = await _client.RpcAsync(WorkerProtocol.OpUpsert, WorkerProtocol.EntityClipboard, record: entry, ct: ct);
        return Deserialize<ClipboardEntry>(d) ?? entry;
    }

    public async Task<bool> DeleteClipboardAsync(string id, CancellationToken ct = default)
    {
        await InitializeAsync(ct);
        await _client.RpcAsync(WorkerProtocol.OpRemove, WorkerProtocol.EntityClipboard, id, ct: ct);
        return true;
    }

    public async Task ClearClipboardAsync(CancellationToken ct = default)
    {
        await InitializeAsync(ct);
        await _client.RpcAsync(WorkerProtocol.OpClear, WorkerProtocol.EntityClipboard, ct: ct);
    }

    public async Task<IReadOnlyList<ClipboardEntry>> ListClipboardAsync(int limit = 200, CancellationToken ct = default)
    {
        await InitializeAsync(ct);
        var d = await _client.RpcAsync(WorkerProtocol.OpList, WorkerProtocol.EntityClipboard, ct: ct);
        var all = Deserialize<List<ClipboardEntry>>(d) ?? new();
        return all.Where(x => !x.Deleted).OrderByDescending(x => x.CreatedAt).Take(limit).ToList();
    }

    // ---- tasks ----
    public async Task<ScheduledTaskItem> UpsertTaskAsync(ScheduledTaskItem item, CancellationToken ct = default)
    {
        await InitializeAsync(ct);
        item.UpdatedAt = DateTime.UtcNow;
        var d = await _client.RpcAsync(WorkerProtocol.OpUpsert, WorkerProtocol.EntityTasks, record: item, ct: ct);
        return Deserialize<ScheduledTaskItem>(d) ?? item;
    }

    public async Task<bool> DeleteTaskAsync(string id, CancellationToken ct = default)
    {
        await InitializeAsync(ct);
        await _client.RpcAsync(WorkerProtocol.OpRemove, WorkerProtocol.EntityTasks, id, ct: ct);
        return true;
    }

    public async Task<IReadOnlyList<ScheduledTaskItem>> ListTasksAsync(bool includeDisabled = true, CancellationToken ct = default)
    {
        await InitializeAsync(ct);
        var d = await _client.RpcAsync(WorkerProtocol.OpList, WorkerProtocol.EntityTasks, ct: ct);
        var all = Deserialize<List<ScheduledTaskItem>>(d) ?? new();
        all = all.Where(x => !x.Deleted).ToList();
        if (!includeDisabled) all = all.Where(x => x.Enabled).ToList();
        return all.OrderBy(x => x.NextRunAt is null).ThenBy(x => x.NextRunAt).ToList();
    }

    // ---- export/import ----
    public async Task<StorageSnapshot> ExportAllAsync(CancellationToken ct = default)
    {
        await InitializeAsync(ct);
        var d = await _client.RpcAsync(WorkerProtocol.OpExport, ct: ct);
        return Deserialize<StorageSnapshot>(d) ?? new();
    }

    public async Task ImportAllAsync(StorageSnapshot snapshot, CancellationToken ct = default)
    {
        await InitializeAsync(ct);
        await _client.RpcAsync(WorkerProtocol.OpImport, record: snapshot, ct: ct);
    }

    private static T? Deserialize<T>(JsonElement? el)
    {
        if (el is null || el.Value.ValueKind == JsonValueKind.Null) return default;
        try { return el.Value.Deserialize<T>(NyxJson.Options); }
        catch { return default; }
    }

    public ValueTask DisposeAsync() { _client.Dispose(); return ValueTask.CompletedTask; }
}

/// <summary>客户端内存过滤/排序，供云 provider 与测试复用。</summary>
public static class TodoQueryFilter
{
    public static IReadOnlyList<TodoItem> Apply(IEnumerable<TodoItem> source, TodoQuery q)
    {
        var en = source.AsEnumerable();
        if (!q.IncludeDeleted) en = en.Where(t => !t.Deleted);
        if (q.Statuses is { Count: > 0 }) en = en.Where(t => q.Statuses.Contains(t.Status));
        if (q.Priorities is { Count: > 0 }) en = en.Where(t => q.Priorities.Contains(t.Priority));
        if (!string.IsNullOrWhiteSpace(q.AgentId)) en = en.Where(t => t.AgentId == q.AgentId);
        if (q.HasDue == true) en = en.Where(t => t.DueAt != null);
        if (q.HasDue == false) en = en.Where(t => t.DueAt == null);
        if (!string.IsNullOrWhiteSpace(q.SearchText))
        {
            var s = q.SearchText;
            en = en.Where(t => (t.Title?.Contains(s, StringComparison.OrdinalIgnoreCase) ?? false)
                            || (t.Description?.Contains(s, StringComparison.OrdinalIgnoreCase) ?? false)
                            || (t.Tags?.Contains(s, StringComparison.OrdinalIgnoreCase) ?? false));
        }

        en = q.Sort switch
        {
            TodoSort.DueAt => en.OrderBy(t => t.DueAt == null).ThenBy(t => t.DueAt),
            TodoSort.Priority => en.OrderByDescending(t => t.Priority),
            TodoSort.CreatedAt => en.OrderBy(t => t.CreatedAt),
            TodoSort.UpdatedAt => en.OrderBy(t => t.UpdatedAt),
            _ => en.OrderBy(t => t.Status == TodoStatus.Done)
                   .ThenByDescending(t => t.Priority)
                   .ThenBy(t => t.DueAt == null).ThenBy(t => t.DueAt),
        };
        if (q.Descending && q.Sort != TodoSort.PriorityThenDue) en = en.Reverse();
        if (q.Take is { } n) en = en.Take(n);
        return en.ToList();
    }
}
