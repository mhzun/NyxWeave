namespace NyxWeave.Core;

/// <summary>
/// 统一存储抽象。本地 SQLite、云端 D1（经 Worker）、双写包装都实现它。
/// 约定：
/// <list type="bullet">
/// <item>所有 Id 由客户端生成，本地/云端一致，便于双写与冲突合并（“新 rev 胜”）。</item>
/// <item>删除为软删除（墓碑），List 默认过滤已删除，除非 IncludeDeleted。</item>
/// <item>实现需线程安全；不得在无人值守下抛未捕获异常打断上层，应返回可诊断错误或健康降级。</item>
/// </list>
/// </summary>
public interface IStorageProvider : IAsyncDisposable
{
    string Kind { get; }

    /// <summary>建表/迁移，幂等。可在每个操作前被调用（实现自行去重）。</summary>
    Task InitializeAsync(CancellationToken ct = default);

    Task<ProviderInfo> GetInfoAsync(CancellationToken ct = default);

    Task<StorageHealth> HealthAsync(CancellationToken ct = default);

    // ---- 待办 ----
    Task<TodoItem> UpsertTodoAsync(TodoItem item, CancellationToken ct = default);
    Task<bool> DeleteTodoAsync(string id, CancellationToken ct = default);
    Task<TodoItem?> GetTodoAsync(string id, CancellationToken ct = default);
    Task<IReadOnlyList<TodoItem>> ListTodosAsync(TodoQuery query, CancellationToken ct = default);

    // ---- 便签 ----
    Task<NoteItem> UpsertNoteAsync(NoteItem item, CancellationToken ct = default);
    Task<bool> DeleteNoteAsync(string id, CancellationToken ct = default);
    Task<IReadOnlyList<NoteItem>> ListNotesAsync(string? search = null, bool includeDeleted = false, CancellationToken ct = default);

    // ---- 剪贴板 ----
    Task<ClipboardEntry> AddClipboardAsync(ClipboardEntry entry, CancellationToken ct = default);
    Task<bool> DeleteClipboardAsync(string id, CancellationToken ct = default);
    Task ClearClipboardAsync(CancellationToken ct = default);
    Task<IReadOnlyList<ClipboardEntry>> ListClipboardAsync(int limit = 200, CancellationToken ct = default);

    // ---- 定时任务 ----
    Task<ScheduledTaskItem> UpsertTaskAsync(ScheduledTaskItem item, CancellationToken ct = default);
    Task<bool> DeleteTaskAsync(string id, CancellationToken ct = default);
    Task<IReadOnlyList<ScheduledTaskItem>> ListTasksAsync(bool includeDisabled = true, CancellationToken ct = default);

    // ---- 整体导出/导入（用于模式切换/迁移） ----
    Task<StorageSnapshot> ExportAllAsync(CancellationToken ct = default);

    /// <summary>把快照写入本 provider（按 Id 幂等 upsert，保留较新 rev）。</summary>
    Task ImportAllAsync(StorageSnapshot snapshot, CancellationToken ct = default);
}

/// <summary>跨 provider 迁移用的一致快照。</summary>
public sealed class StorageSnapshot
{
    public List<TodoItem> Todos { get; set; } = new();
    public List<NoteItem> Notes { get; set; } = new();
    public List<ClipboardEntry> Clipboard { get; set; } = new();
    public List<ScheduledTaskItem> Tasks { get; set; } = new();
    public DateTime ExportedAtUtc { get; set; } = DateTime.UtcNow;
}
