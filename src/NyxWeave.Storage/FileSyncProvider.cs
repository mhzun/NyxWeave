using System.Text.Json;
using NyxWeave.Core;

namespace NyxWeave.Storage;

/// <summary>
/// 通道1：本地文件同步（离线）。把权威数据以单个 UTF-8 JSON 文件镜像到指定目录（如 OneDrive/坚果云/移动介质），
/// 也可作为跨机「换盘」搬运介质。文件即快照，读入内存后做 CRUD 并即时落盘。
/// <para>时间戳一律存 UTC 往返格式；文本 UTF-8；与 SQLite/D1 同构，可被 <see cref="SyncEngine"/> 双向合并。</para>
/// </summary>
public sealed class FileSyncProvider : IStorageProvider
{
    private readonly string _dir;
    private readonly string _file;
    private StorageSnapshot _snap = new();
    private readonly object _gate = new();
    private bool _loaded;

    public string Kind => "file";

    public FileSyncProvider(string dir)
    {
        _dir = dir;
        _file = Path.Combine(dir, "nyxweave.snapshot.json");
        Directory.CreateDirectory(dir);
    }

    public Task InitializeAsync(CancellationToken ct = default)
    {
        lock (_gate)
        {
            if (_loaded) return Task.CompletedTask;
            if (File.Exists(_file))
            {
                try
                {
                    var txt = File.ReadAllText(_file, System.Text.Encoding.UTF8);
                    _snap = JsonSerializer.Deserialize<StorageSnapshot>(txt, NyxJson.Options) ?? new();
                }
                catch { _snap = new(); } // 损坏时回退空，避免崩溃（下次同步会以对端为准修复）
            }
            _loaded = true;
        }
        return Task.CompletedTask;
    }

    private void Save()
    {
        var txt = JsonSerializer.Serialize(_snap, NyxJson.Options);
        // 原子写：临时文件 + 替换，避免半截文件（断电/并发）。
        var tmp = _file + ".tmp";
        File.WriteAllText(tmp, txt, new System.Text.UTF8Encoding(false));
        if (File.Exists(_file)) File.Move(tmp, _file, overwrite: true);
        else File.Move(tmp, _file);
    }

    private static DateTime Utc(DateTime d) => d.Kind == DateTimeKind.Utc ? d : d.ToUniversalTime();

    public Task<ProviderInfo> GetInfoAsync(CancellationToken ct = default) =>
        Task.FromResult(new ProviderInfo("file", "本地文件同步", true, _file));

    public Task<StorageHealth> HealthAsync(CancellationToken ct = default)
    {
        try { InitializeAsync(ct).GetAwaiter().GetResult(); return Task.FromResult(new StorageHealth(true, "file", _file, DateTime.UtcNow)); }
        catch (Exception ex) { return Task.FromResult(new StorageHealth(false, "file", ex.Message, DateTime.UtcNow)); }
    }

    public Task<TodoItem> UpsertTodoAsync(TodoItem item, CancellationToken ct = default)
    {
        InitializeAsync(ct).GetAwaiter().GetResult();
        lock (_gate)
        {
            item.UpdatedAt = DateTime.UtcNow;
            var idx = _snap.Todos.FindIndex(x => x.Id == item.Id);
            if (idx >= 0)
            {
                if (item.Rev < _snap.Todos[idx].Rev) return Task.FromResult(_snap.Todos[idx]); // rev-LWW
                _snap.Todos[idx] = item;
            }
            else _snap.Todos.Add(item);
            Save();
        }
        return Task.FromResult(item);
    }

    public Task<bool> DeleteTodoAsync(string id, CancellationToken ct = default)
    {
        InitializeAsync(ct).GetAwaiter().GetResult();
        lock (_gate)
        {
            var t = _snap.Todos.FirstOrDefault(x => x.Id == id);
            if (t is null) return Task.FromResult(false);
            t.Deleted = true; t.Rev++; t.UpdatedAt = DateTime.UtcNow;
            Save();
            return Task.FromResult(true);
        }
    }

    public Task<TodoItem?> GetTodoAsync(string id, CancellationToken ct = default)
    {
        InitializeAsync(ct).GetAwaiter().GetResult();
        lock (_gate) return Task.FromResult(_snap.Todos.FirstOrDefault(x => x.Id == id));
    }

    public Task<IReadOnlyList<TodoItem>> ListTodosAsync(TodoQuery query, CancellationToken ct = default)
    {
        InitializeAsync(ct).GetAwaiter().GetResult();
        lock (_gate) return Task.FromResult(TodoQueryFilter.Apply(_snap.Todos, query));
    }

    public Task<NoteItem> UpsertNoteAsync(NoteItem item, CancellationToken ct = default)
    {
        InitializeAsync(ct).GetAwaiter().GetResult();
        lock (_gate)
        {
            item.UpdatedAt = DateTime.UtcNow;
            var idx = _snap.Notes.FindIndex(x => x.Id == item.Id);
            if (idx >= 0) { if (item.Rev < _snap.Notes[idx].Rev) return Task.FromResult(_snap.Notes[idx]); _snap.Notes[idx] = item; }
            else _snap.Notes.Add(item);
            Save();
        }
        return Task.FromResult(item);
    }

    public Task<bool> DeleteNoteAsync(string id, CancellationToken ct = default)
    {
        InitializeAsync(ct).GetAwaiter().GetResult();
        lock (_gate)
        {
            var n = _snap.Notes.FirstOrDefault(x => x.Id == id);
            if (n is null) return Task.FromResult(false);
            n.Deleted = true; n.Rev++; n.UpdatedAt = DateTime.UtcNow; Save(); return Task.FromResult(true);
        }
    }

    public Task<IReadOnlyList<NoteItem>> ListNotesAsync(string? search = null, bool includeDeleted = false, CancellationToken ct = default)
    {
        InitializeAsync(ct).GetAwaiter().GetResult();
        lock (_gate)
        {
            var q = _snap.Notes.AsEnumerable();
            if (!includeDeleted) q = q.Where(x => !x.Deleted);
            if (!string.IsNullOrWhiteSpace(search))
                q = q.Where(x => (x.Content?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false)
                              || (x.Tags?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false));
            IReadOnlyList<NoteItem> list = q.OrderByDescending(x => x.Pinned).ThenByDescending(x => x.UpdatedAt).ToList();
            return Task.FromResult(list);
        }
    }

    public Task<ClipboardEntry> AddClipboardAsync(ClipboardEntry entry, CancellationToken ct = default)
    {
        InitializeAsync(ct).GetAwaiter().GetResult();
        lock (_gate)
        {
            if (entry.CreatedAt == default) entry.CreatedAt = DateTime.UtcNow;
            entry.UpdatedAt = DateTime.UtcNow;
            var idx = _snap.Clipboard.FindIndex(x => x.Id == entry.Id);
            if (idx >= 0) { if (entry.Rev < _snap.Clipboard[idx].Rev) return Task.FromResult(_snap.Clipboard[idx]); _snap.Clipboard[idx] = entry; }
            else _snap.Clipboard.Add(entry);
            Save();
        }
        return Task.FromResult(entry);
    }

    public Task<bool> DeleteClipboardAsync(string id, CancellationToken ct = default)
    {
        InitializeAsync(ct).GetAwaiter().GetResult();
        lock (_gate)
        {
            var c = _snap.Clipboard.FirstOrDefault(x => x.Id == id);
            if (c is null) return Task.FromResult(false);
            c.Deleted = true; c.Rev++; c.UpdatedAt = DateTime.UtcNow; Save(); return Task.FromResult(true);
        }
    }

    public Task ClearClipboardAsync(CancellationToken ct = default)
    {
        InitializeAsync(ct).GetAwaiter().GetResult();
        lock (_gate) { foreach (var c in _snap.Clipboard) c.Deleted = true; Save(); }
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<ClipboardEntry>> ListClipboardAsync(int limit = 200, CancellationToken ct = default)
    {
        InitializeAsync(ct).GetAwaiter().GetResult();
        lock (_gate)
        {
            IReadOnlyList<ClipboardEntry> list = _snap.Clipboard.Where(x => !x.Deleted)
                .OrderByDescending(x => x.CreatedAt).Take(limit).ToList();
            return Task.FromResult(list);
        }
    }

    public Task<ScheduledTaskItem> UpsertTaskAsync(ScheduledTaskItem item, CancellationToken ct = default)
    {
        InitializeAsync(ct).GetAwaiter().GetResult();
        lock (_gate)
        {
            item.UpdatedAt = DateTime.UtcNow;
            var idx = _snap.Tasks.FindIndex(x => x.Id == item.Id);
            if (idx >= 0) { if (item.Rev < _snap.Tasks[idx].Rev) return Task.FromResult(_snap.Tasks[idx]); _snap.Tasks[idx] = item; }
            else _snap.Tasks.Add(item);
            Save();
        }
        return Task.FromResult(item);
    }

    public Task<bool> DeleteTaskAsync(string id, CancellationToken ct = default)
    {
        InitializeAsync(ct).GetAwaiter().GetResult();
        lock (_gate)
        {
            var t = _snap.Tasks.FirstOrDefault(x => x.Id == id);
            if (t is null) return Task.FromResult(false);
            t.Deleted = true; t.Rev++; t.UpdatedAt = DateTime.UtcNow; Save(); return Task.FromResult(true);
        }
    }

    public Task<IReadOnlyList<ScheduledTaskItem>> ListTasksAsync(bool includeDisabled = true, CancellationToken ct = default)
    {
        InitializeAsync(ct).GetAwaiter().GetResult();
        lock (_gate)
        {
            var q = _snap.Tasks.Where(x => !x.Deleted);
            if (!includeDisabled) q = q.Where(x => x.Enabled);
            IReadOnlyList<ScheduledTaskItem> list = q.OrderBy(x => x.NextRunAt is null).ThenBy(x => x.NextRunAt).ToList();
            return Task.FromResult(list);
        }
    }

    public Task<StorageSnapshot> ExportAllAsync(CancellationToken ct = default)
    {
        InitializeAsync(ct).GetAwaiter().GetResult();
        lock (_gate)
        {
            var copy = new StorageSnapshot
            {
                Todos = _snap.Todos.Select(Clone).ToList(),
                Notes = _snap.Notes.Select(Clone).ToList(),
                Clipboard = _snap.Clipboard.Select(Clone).ToList(),
                Tasks = _snap.Tasks.Select(Clone).ToList(),
                ExportedAtUtc = DateTime.UtcNow,
            };
            return Task.FromResult(copy);
        }
    }

    public Task ImportAllAsync(StorageSnapshot snapshot, CancellationToken ct = default)
    {
        InitializeAsync(ct).GetAwaiter().GetResult();
        lock (_gate)
        {
            foreach (var t in snapshot.Todos) MergeInto(_snap.Todos, t);
            foreach (var n in snapshot.Notes) MergeInto(_snap.Notes, n);
            foreach (var c in snapshot.Clipboard) MergeInto(_snap.Clipboard, c);
            foreach (var k in snapshot.Tasks) MergeInto(_snap.Tasks, k);
            Save();
        }
        return Task.CompletedTask;
    }

    private static void MergeInto<T>(List<T> dst, T incoming) where T : EntityBase
    {
        var idx = dst.FindIndex(x => x.Id == incoming.Id);
        if (idx < 0) { dst.Add(Clone(incoming)); return; }
        if (incoming.Rev < dst[idx].Rev) return;           // rev-LWW：不回退较新行
        if (incoming.Rev == dst[idx].Rev && incoming.UpdatedAt.ToUniversalTime() <= dst[idx].UpdatedAt.ToUniversalTime()) return;
        dst[idx] = Clone(incoming);
    }

    private static T Clone<T>(T e) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(e, NyxJson.Options), NyxJson.Options)!;

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
