using System.Globalization;
using Microsoft.Data.Sqlite;
using NyxWeave.Core;

namespace NyxWeave.Storage;

/// <summary>
/// 本地 SQLite 存储（Microsoft.Data.Sqlite）。默认模式，断网可用，无需账号。
/// </summary>
public sealed class LocalSqliteProvider : IStorageProvider
{
    private readonly string _conn;
    private bool _initialized;
    private readonly object _initLock = new();

    public string Kind => "local";

    public LocalSqliteProvider(string dbPath)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(dbPath))!);
        _conn = new SqliteConnectionStringBuilder { DataSource = dbPath }.ToString();
    }

    /// <summary>创建一个隔离的临时文件库（每操作短连接模式下，内存库会失效，故用临时文件）。</summary>
    public static LocalSqliteProvider CreateTemp(string? tag = null)
    {
        var path = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(),
            $"nyxweave_{tag ?? Guid.NewGuid().ToString("N")}.db");
        return new LocalSqliteProvider(path);
    }

    private SqliteConnection Open()
    {
        var c = new SqliteConnection(_conn);
        c.Open();
        using (var pragma = c.CreateCommand())
        {
            pragma.CommandText = "PRAGMA journal_mode=WAL; PRAGMA foreign_keys=ON;";
            pragma.ExecuteNonQuery();
        }
        return c;
    }

    public Task InitializeAsync(CancellationToken ct = default)
    {
        lock (_initLock)
        {
            if (_initialized) return Task.CompletedTask;
            using var c = Open();
            foreach (var sql in Schema.Statements)
            {
                using var cmd = c.CreateCommand();
                cmd.CommandText = sql;
                cmd.ExecuteNonQuery();
            }
            _initialized = true;
        }
        return Task.CompletedTask;
    }

    public Task<ProviderInfo> GetInfoAsync(CancellationToken ct = default) =>
        Task.FromResult(new ProviderInfo("local", "本地 SQLite", true, _conn));

    public Task<StorageHealth> HealthAsync(CancellationToken ct = default)
    {
        try
        {
            using var c = Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT 1;";
            cmd.ExecuteScalar();
            return Task.FromResult(new StorageHealth(true, "local", "ok", DateTime.UtcNow));
        }
        catch (Exception ex)
        {
            return Task.FromResult(new StorageHealth(false, "local", ex.Message, DateTime.UtcNow));
        }
    }

    // ---------- helpers ----------
    private static string Iso(DateTime dt) => dt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
    private static string? IsoN(DateTime? dt) => dt.HasValue ? Iso(dt.Value) : null;
    private static DateTime ParseIso(string s) => DateTime.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind).ToUniversalTime();
    private static DateTime? ParseIsoN(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : ParseIso(r.GetString(i));
    private static int Int(object? o) => Convert.ToInt32(o);
    private static bool Bool(object? o) => Convert.ToInt64(o) != 0;

    // ---------- todos ----------
    private const string TodoCols =
        "id,title,description,due_at,priority,status,agent_id,auto_run,agent_result,agent_log,last_error,progress,tags,soon_reminded,overdue_reminded,auto_dispatched,created_at,updated_at,rev,deleted,last_source";

    private const string TodoUpsert = """
        INSERT INTO todos (id,title,description,due_at,priority,status,agent_id,auto_run,agent_result,agent_log,last_error,progress,tags,soon_reminded,overdue_reminded,auto_dispatched,created_at,updated_at,rev,deleted,last_source)
        VALUES ($id,$title,$desc,$due,$priority,$status,$agent,$autoRun,$aResult,$aLog,$lError,$progress,$tags,$soon,$over,$disp,$created,$updated,$rev,$deleted,$lastSource)
        ON CONFLICT(id) DO UPDATE SET
          title=excluded.title, description=excluded.description, due_at=excluded.due_at, priority=excluded.priority,
          status=excluded.status, agent_id=excluded.agent_id, auto_run=excluded.auto_run, agent_result=excluded.agent_result,
          agent_log=excluded.agent_log, last_error=excluded.last_error, progress=excluded.progress, tags=excluded.tags,
          soon_reminded=excluded.soon_reminded, overdue_reminded=excluded.overdue_reminded, auto_dispatched=excluded.auto_dispatched,
          updated_at=excluded.updated_at, rev=excluded.rev, deleted=excluded.deleted, last_source=excluded.last_source
        WHERE excluded.rev >= todos.rev;
        """;

    public async Task<TodoItem> UpsertTodoAsync(TodoItem item, CancellationToken ct = default)
    {
        await InitializeAsync(ct);
        item.UpdatedAt = DateTime.UtcNow;
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = TodoUpsert;
        cmd.Parameters.AddWithValue("$id", item.Id);
        cmd.Parameters.AddWithValue("$title", item.Title);
        cmd.Parameters.AddWithValue("$desc", item.Description);
        cmd.Parameters.AddWithValue("$due", (object?)IsoN(item.DueAt) ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$priority", (int)item.Priority);
        cmd.Parameters.AddWithValue("$status", (int)item.Status);
        cmd.Parameters.AddWithValue("$agent", (object?)item.AgentId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$autoRun", item.AutoRun ? 1 : 0);
        cmd.Parameters.AddWithValue("$aResult", (object?)item.AgentResult ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$aLog", (object?)item.AgentLog ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$lError", (object?)item.LastError ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$progress", item.Progress);
        cmd.Parameters.AddWithValue("$tags", item.Tags);
        cmd.Parameters.AddWithValue("$soon", item.SoonReminded ? 1 : 0);
        cmd.Parameters.AddWithValue("$over", item.OverdueReminded ? 1 : 0);
        cmd.Parameters.AddWithValue("$disp", item.AutoDispatched ? 1 : 0);
        cmd.Parameters.AddWithValue("$created", Iso(item.CreatedAt));
        cmd.Parameters.AddWithValue("$updated", Iso(item.UpdatedAt));
        cmd.Parameters.AddWithValue("$rev", item.Rev);
        cmd.Parameters.AddWithValue("$deleted", item.Deleted ? 1 : 0);
        cmd.Parameters.AddWithValue("$lastSource", (object?)item.LastSource ?? DBNull.Value);
        await cmd.ExecuteNonQueryAsync(ct);
        return item;
    }

    public async Task<bool> DeleteTodoAsync(string id, CancellationToken ct = default)
    {
        await InitializeAsync(ct);
        var existing = await GetTodoAsync(id, ct);
        if (existing is null) return false;
        existing.Deleted = true; existing.Rev++;
        await UpsertTodoAsync(existing, ct);
        return true;
    }

    public async Task<TodoItem?> GetTodoAsync(string id, CancellationToken ct = default)
    {
        await InitializeAsync(ct);
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = $"SELECT {TodoCols} FROM todos WHERE id=$id;";
        cmd.Parameters.AddWithValue("$id", id);
        using var r = await cmd.ExecuteReaderAsync(ct);
        return r.Read() ? ReadTodo(r) : null;
    }

    public async Task<IReadOnlyList<TodoItem>> ListTodosAsync(TodoQuery q, CancellationToken ct = default)
    {
        await InitializeAsync(ct);
        var where = new List<string>();
        if (!q.IncludeDeleted) where.Add("deleted=0");
        if (q.Statuses is { Count: > 0 })
            where.Add($"status IN ({string.Join(",", q.Statuses.Select((_, i) => "$st" + i))})");
        if (q.Priorities is { Count: > 0 })
            where.Add($"priority IN ({string.Join(",", q.Priorities.Select((_, i) => "$pr" + i))})");
        if (!string.IsNullOrWhiteSpace(q.AgentId)) where.Add("agent_id=$agent");
        if (q.HasDue == true) where.Add("due_at IS NOT NULL");
        if (q.HasDue == false) where.Add("due_at IS NULL");
        if (!string.IsNullOrWhiteSpace(q.SearchText)) where.Add("(title LIKE $s OR description LIKE $s OR tags LIKE $s)");

        var sql = new System.Text.StringBuilder($"SELECT {TodoCols} FROM todos");
        if (where.Count > 0) sql.Append(" WHERE ").Append(string.Join(" AND ", where));
        sql.Append(" ORDER BY ").Append(q.Sort switch
        {
            TodoSort.DueAt => "(due_at IS NULL), due_at",
            TodoSort.Priority => "priority",
            TodoSort.CreatedAt => "created_at",
            TodoSort.UpdatedAt => "updated_at",
            _ => "CASE WHEN status=2 THEN 1 ELSE 0 END, priority DESC, (due_at IS NULL), due_at",
        });
        if (q.Descending) sql.Append(" DESC");
        if (q.Take is { } t) sql.Append($" LIMIT {t}");

        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql.ToString();
        if (q.Statuses is { Count: > 0 })
            foreach (var (st, i) in q.Statuses.Select((v, i) => (v, i)))
                cmd.Parameters.AddWithValue("$st" + i, (int)st);
        if (q.Priorities is { Count: > 0 })
            foreach (var (pr, i) in q.Priorities.Select((v, i) => (v, i)))
                cmd.Parameters.AddWithValue("$pr" + i, (int)pr);
        if (!string.IsNullOrWhiteSpace(q.AgentId)) cmd.Parameters.AddWithValue("$agent", q.AgentId);
        if (!string.IsNullOrWhiteSpace(q.SearchText)) cmd.Parameters.AddWithValue("$s", "%" + q.SearchText + "%");

        var list = new List<TodoItem>();
        using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) list.Add(ReadTodo(r));
        return list;
    }

    private static TodoItem ReadTodo(SqliteDataReader r) => new()
    {
        Id = r.GetString(0),
        Title = r.GetString(1),
        Description = r.GetString(2),
        DueAt = ParseIsoN(r, 3),
        Priority = (TodoPriority)Int(r.GetValue(4)),
        Status = (TodoStatus)Int(r.GetValue(5)),
        AgentId = r.IsDBNull(6) ? null : r.GetString(6),
        AutoRun = Bool(r.GetValue(7)),
        AgentResult = r.IsDBNull(8) ? null : r.GetString(8),
        AgentLog = r.IsDBNull(9) ? null : r.GetString(9),
        LastError = r.IsDBNull(10) ? null : r.GetString(10),
        Progress = Int(r.GetValue(11)),
        Tags = r.GetString(12),
        SoonReminded = Bool(r.GetValue(13)),
        OverdueReminded = Bool(r.GetValue(14)),
        AutoDispatched = Bool(r.GetValue(15)),
        CreatedAt = ParseIso(r.GetString(16)),
        UpdatedAt = ParseIso(r.GetString(17)),
        Rev = Convert.ToInt64(r.GetValue(18)),
        Deleted = Bool(r.GetValue(19)),
        LastSource = r.IsDBNull(20) ? null : r.GetString(20),
    };

    // ---------- notes ----------
    public async Task<NoteItem> UpsertNoteAsync(NoteItem item, CancellationToken ct = default)
    {
        await InitializeAsync(ct);
        item.UpdatedAt = DateTime.UtcNow;
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            INSERT INTO notes (id,content,color,pinned,tags,created_at,updated_at,rev,deleted,last_source)
            VALUES ($id,$content,$color,$pinned,$tags,$created,$updated,$rev,$deleted,$lastSource)
            ON CONFLICT(id) DO UPDATE SET
              content=excluded.content,color=excluded.color,pinned=excluded.pinned,tags=excluded.tags,
              updated_at=excluded.updated_at,rev=excluded.rev,deleted=excluded.deleted,last_source=excluded.last_source
            WHERE excluded.rev >= notes.rev;
            """;
        cmd.Parameters.AddWithValue("$id", item.Id);
        cmd.Parameters.AddWithValue("$content", item.Content);
        cmd.Parameters.AddWithValue("$color", item.Color);
        cmd.Parameters.AddWithValue("$pinned", item.Pinned ? 1 : 0);
        cmd.Parameters.AddWithValue("$tags", item.Tags);
        cmd.Parameters.AddWithValue("$created", Iso(item.CreatedAt));
        cmd.Parameters.AddWithValue("$updated", Iso(item.UpdatedAt));
        cmd.Parameters.AddWithValue("$rev", item.Rev);
        cmd.Parameters.AddWithValue("$deleted", item.Deleted ? 1 : 0);
        cmd.Parameters.AddWithValue("$lastSource", (object?)item.LastSource ?? DBNull.Value);
        await cmd.ExecuteNonQueryAsync(ct);
        return item;
    }

    public async Task<bool> DeleteNoteAsync(string id, CancellationToken ct = default)
    {
        await InitializeAsync(ct);
        var list = await ListNotesAsync(null, true, ct);
        var n = list.FirstOrDefault(x => x.Id == id);
        if (n is null) return false;
        n.Deleted = true; n.Rev++;
        await UpsertNoteAsync(n, ct);
        return true;
    }

    public async Task<IReadOnlyList<NoteItem>> ListNotesAsync(string? search = null, bool includeDeleted = false, CancellationToken ct = default)
    {
        await InitializeAsync(ct);
        var sql = "SELECT id,content,color,pinned,tags,created_at,updated_at,rev,deleted,last_source FROM notes";
        var conds = new List<string>();
        if (!includeDeleted) conds.Add("deleted=0");
        if (!string.IsNullOrWhiteSpace(search)) conds.Add("(content LIKE $s OR tags LIKE $s)");
        if (conds.Count > 0) sql += " WHERE " + string.Join(" AND ", conds);
        sql += " ORDER BY pinned DESC, updated_at DESC";

        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        if (!string.IsNullOrWhiteSpace(search)) cmd.Parameters.AddWithValue("$s", "%" + search + "%");
        var list = new List<NoteItem>();
        using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            list.Add(new NoteItem
            {
                Id = r.GetString(0), Content = r.GetString(1), Color = r.GetString(2),
                Pinned = Bool(r.GetValue(3)), Tags = r.GetString(4),
                CreatedAt = ParseIso(r.GetString(5)), UpdatedAt = ParseIso(r.GetString(6)),
                Rev = Convert.ToInt64(r.GetValue(7)), Deleted = Bool(r.GetValue(8)),
                LastSource = r.IsDBNull(9) ? null : r.GetString(9),
            });
        }
        return list;
    }

    // ---------- clipboard ----------
    public async Task<ClipboardEntry> AddClipboardAsync(ClipboardEntry entry, CancellationToken ct = default)
    {
        await InitializeAsync(ct);
        entry.CreatedAt = entry.CreatedAt == default ? DateTime.UtcNow : entry.CreatedAt;
        entry.UpdatedAt = DateTime.UtcNow;
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            INSERT INTO clipboard (id,kind,text,hash,image_path,preview,use_count,created_at,updated_at,rev,deleted,last_source)
            VALUES ($id,$kind,$text,$hash,$img,$preview,$use,$created,$updated,$rev,$deleted,$lastSource)
            ON CONFLICT(id) DO UPDATE SET use_count=excluded.use_count, updated_at=excluded.updated_at;
            """;
        cmd.Parameters.AddWithValue("$id", entry.Id);
        cmd.Parameters.AddWithValue("$kind", (int)entry.Kind);
        cmd.Parameters.AddWithValue("$text", (object?)entry.Text ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$hash", (object?)entry.Hash ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$img", (object?)entry.ImagePath ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$preview", (object?)entry.Preview ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$use", entry.UseCount);
        cmd.Parameters.AddWithValue("$created", Iso(entry.CreatedAt));
        cmd.Parameters.AddWithValue("$updated", Iso(entry.UpdatedAt));
        cmd.Parameters.AddWithValue("$rev", entry.Rev);
        cmd.Parameters.AddWithValue("$deleted", entry.Deleted ? 1 : 0);
        cmd.Parameters.AddWithValue("$lastSource", (object?)entry.LastSource ?? DBNull.Value);
        await cmd.ExecuteNonQueryAsync(ct);
        return entry;
    }

    public async Task<bool> DeleteClipboardAsync(string id, CancellationToken ct = default)
    {
        await InitializeAsync(ct);
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "DELETE FROM clipboard WHERE id=$id;";
        cmd.Parameters.AddWithValue("$id", id);
        return await cmd.ExecuteNonQueryAsync(ct) > 0;
    }

    public async Task ClearClipboardAsync(CancellationToken ct = default)
    {
        await InitializeAsync(ct);
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "DELETE FROM clipboard;";
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<IReadOnlyList<ClipboardEntry>> ListClipboardAsync(int limit = 200, CancellationToken ct = default)
    {
        await InitializeAsync(ct);
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT id,kind,text,hash,image_path,preview,use_count,created_at,updated_at FROM clipboard WHERE deleted=0 ORDER BY created_at DESC LIMIT $lim;";
        cmd.Parameters.AddWithValue("$lim", limit);
        var list = new List<ClipboardEntry>();
        using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            list.Add(new ClipboardEntry
            {
                Id = r.GetString(0), Kind = (ClipboardKind)Int(r.GetValue(1)),
                Text = r.IsDBNull(2) ? null : r.GetString(2), Hash = r.IsDBNull(3) ? null : r.GetString(3),
                ImagePath = r.IsDBNull(4) ? null : r.GetString(4), Preview = r.IsDBNull(5) ? null : r.GetString(5),
                UseCount = Int(r.GetValue(6)), CreatedAt = ParseIso(r.GetString(7)), UpdatedAt = ParseIso(r.GetString(8)),
            });
        }
        return list;
    }

    // ---------- tasks ----------
    public async Task<ScheduledTaskItem> UpsertTaskAsync(ScheduledTaskItem item, CancellationToken ct = default)
    {
        await InitializeAsync(ct);
        item.UpdatedAt = DateTime.UtcNow;
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            INSERT INTO tasks (id,name,action,payload,schedule,run_at,interval_minutes,time_of_day_minutes,week_days,enabled,last_run_at,next_run_at,linked_todo_id,agent_id,last_error,created_at,updated_at,rev,deleted,last_source)
            VALUES ($id,$name,$action,$payload,$schedule,$runAt,$interval,$tod,$week,$enabled,$lastRun,$nextRun,$linked,$agent,$lError,$created,$updated,$rev,$deleted,$lastSource)
            ON CONFLICT(id) DO UPDATE SET
              name=excluded.name,action=excluded.action,payload=excluded.payload,schedule=excluded.schedule,run_at=excluded.run_at,
              interval_minutes=excluded.interval_minutes,time_of_day_minutes=excluded.time_of_day_minutes,week_days=excluded.week_days,
              enabled=excluded.enabled,last_run_at=excluded.last_run_at,next_run_at=excluded.next_run_at,linked_todo_id=excluded.linked_todo_id,
              agent_id=excluded.agent_id,last_error=excluded.last_error,updated_at=excluded.updated_at,rev=excluded.rev,deleted=excluded.deleted,last_source=excluded.last_source
            WHERE excluded.rev >= tasks.rev;
            """;
        cmd.Parameters.AddWithValue("$id", item.Id);
        cmd.Parameters.AddWithValue("$name", item.Name);
        cmd.Parameters.AddWithValue("$action", (int)item.Action);
        cmd.Parameters.AddWithValue("$payload", item.Payload);
        cmd.Parameters.AddWithValue("$schedule", (int)item.Schedule);
        cmd.Parameters.AddWithValue("$runAt", (object?)IsoN(item.RunAt) ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$interval", item.IntervalMinutes);
        cmd.Parameters.AddWithValue("$tod", item.TimeOfDayMinutes);
        cmd.Parameters.AddWithValue("$week", item.WeekDaysMask);
        cmd.Parameters.AddWithValue("$enabled", item.Enabled ? 1 : 0);
        cmd.Parameters.AddWithValue("$lastRun", (object?)IsoN(item.LastRunAt) ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$nextRun", (object?)IsoN(item.NextRunAt) ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$linked", (object?)item.LinkedTodoId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$agent", (object?)item.AgentId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$lError", (object?)item.LastError ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$created", Iso(item.CreatedAt));
        cmd.Parameters.AddWithValue("$updated", Iso(item.UpdatedAt));
        cmd.Parameters.AddWithValue("$rev", item.Rev);
        cmd.Parameters.AddWithValue("$deleted", item.Deleted ? 1 : 0);
        cmd.Parameters.AddWithValue("$lastSource", (object?)item.LastSource ?? DBNull.Value);
        await cmd.ExecuteNonQueryAsync(ct);
        return item;
    }

    public async Task<bool> DeleteTaskAsync(string id, CancellationToken ct = default)
    {
        await InitializeAsync(ct);
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "DELETE FROM tasks WHERE id=$id;";
        cmd.Parameters.AddWithValue("$id", id);
        return await cmd.ExecuteNonQueryAsync(ct) > 0;
    }

    public async Task<IReadOnlyList<ScheduledTaskItem>> ListTasksAsync(bool includeDisabled = true, CancellationToken ct = default)
    {
        await InitializeAsync(ct);
        var sql = "SELECT id,name,action,payload,schedule,run_at,interval_minutes,time_of_day_minutes,week_days,enabled,last_run_at,next_run_at,linked_todo_id,agent_id,last_error,created_at,updated_at,rev,deleted,last_source FROM tasks WHERE deleted=0";
        if (!includeDisabled) sql += " AND enabled=1";
        sql += " ORDER BY (next_run_at IS NULL), next_run_at";
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        var list = new List<ScheduledTaskItem>();
        using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            list.Add(new ScheduledTaskItem
            {
                Id = r.GetString(0), Name = r.GetString(1), Action = (TaskActionKind)Int(r.GetValue(2)),
                Payload = r.GetString(3), Schedule = (ScheduleKind)Int(r.GetValue(4)), RunAt = ParseIsoN(r, 5),
                IntervalMinutes = Int(r.GetValue(6)), TimeOfDayMinutes = Int(r.GetValue(7)), WeekDaysMask = Int(r.GetValue(8)),
                Enabled = Bool(r.GetValue(9)), LastRunAt = ParseIsoN(r, 10), NextRunAt = ParseIsoN(r, 11),
                LinkedTodoId = r.IsDBNull(12) ? null : r.GetString(12), AgentId = r.IsDBNull(13) ? null : r.GetString(13),
                LastError = r.IsDBNull(14) ? null : r.GetString(14), CreatedAt = ParseIso(r.GetString(15)),
                UpdatedAt = ParseIso(r.GetString(16)), Rev = Convert.ToInt64(r.GetValue(17)), Deleted = Bool(r.GetValue(18)),
                LastSource = r.IsDBNull(19) ? null : r.GetString(19),
            });
        }
        return list;
    }

    // ---------- export/import ----------
    public async Task<StorageSnapshot> ExportAllAsync(CancellationToken ct = default)
    {
        await InitializeAsync(ct);
        return new StorageSnapshot
        {
            Todos = (await ListTodosAsync(new TodoQuery { IncludeDeleted = true }, ct)).ToList(),
            Notes = (await ListNotesAsync(null, true, ct)).ToList(),
            Clipboard = (await ListClipboardAsync(100000, ct)).ToList(),
            Tasks = (await ListTasksAsync(true, ct)).ToList(),
        };
    }

    public async Task ImportAllAsync(StorageSnapshot snapshot, CancellationToken ct = default)
    {
        await InitializeAsync(ct);
        foreach (var t in snapshot.Todos) await UpsertTodoAsync(t, ct);
        foreach (var n in snapshot.Notes) await UpsertNoteAsync(n, ct);
        foreach (var cb in snapshot.Clipboard) await AddClipboardAsync(cb, ct);
        foreach (var k in snapshot.Tasks) await UpsertTaskAsync(k, ct);
    }

    public ValueTask DisposeAsync()
    {
        SqliteConnection.ClearAllPools();
        return ValueTask.CompletedTask;
    }
}
