using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using NyxWeave.Core;

namespace NyxWeave.Storage;

/// <summary>
/// 通道4：直连 Cloudflare D1（无前台）。仅需具备目标 D1 库读写权限的 API Token + Account Id + 数据库名/UUID。
/// <para>用 Cloudflare D1 REST 查询接口（api.cloudflare.com），SQL 与建表 DDL 与 <c>cloud/worker/worker.js</c> 完全同构
/// （同样的 snake 列名、同样的 <c>ON CONFLICT(id) DO UPDATE ... WHERE excluded.rev &gt;= table.rev</c> 新者胜），
/// 因此「Worker 版程序」连上同一库可与本通道<b>无损互读</b>：谁写都行，rev 单调，幂等合并。</para>
/// <para>不提供任何 UI；只做数据通道。数据库名会保存并经 <see cref="ResolveDatabaseAsync"/> 校验解析为 UUID。</para>
/// </summary>
public sealed class D1DirectProvider : IStorageProvider
{
    private const string DefaultApi = "https://api.cloudflare.com/client/v4";
    private readonly HttpClient _http;
    private readonly string _account;
    private readonly string _apiBase;
    private string _database; // uuid 或 name，二者 D1 REST 都接受；解析成功后替换为 uuid
    private readonly int _timeoutSec;
    public int RetryCount { get; set; } = 3; // 瞬时错误（网络/超时/429/5xx）退避重试次数
    private bool _initialized;

    public string Kind => "d1-direct";
    public string Database => _database;

    /// <param name="database">数据库 UUID 或名称。若提供名称，调用 <see cref="ResolveDatabaseAsync"/> 解析并替换为 UUID。</param>
    /// <param name="apiBase">覆盖 REST 基址（默认 Cloudflare，测试可注入本地假 D1）。</param>
    public D1DirectProvider(string apiToken, string account, string database, int timeoutSeconds = 20, HttpClient? http = null, string? apiBase = null)
    {
        _account = account;
        _database = database;
        _apiBase = string.IsNullOrEmpty(apiBase) ? DefaultApi : apiBase!.TrimEnd('/');
        _timeoutSec = Math.Max(5, timeoutSeconds);
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(_timeoutSec) };
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", apiToken);
    }

    // ---------- 列映射（与 worker.js ENTITIES 一一对应） ----------
    private enum Ty { Text, Int, Bool, Iso }
    private sealed record Field(string Json, string Col, Ty Type);
    private static readonly Dictionary<string, (string Table, Field[] F)> Entities = new()
    {
        ["todos"] = ("todos", new[]
        {
            new Field("id","id",Ty.Text), new Field("title","title",Ty.Text), new Field("description","description",Ty.Text),
            new Field("dueAt","due_at",Ty.Iso), new Field("priority","priority",Ty.Int), new Field("status","status",Ty.Int),
            new Field("agentId","agent_id",Ty.Text), new Field("autoRun","auto_run",Ty.Bool), new Field("agentResult","agent_result",Ty.Text),
            new Field("agentLog","agent_log",Ty.Text), new Field("lastError","last_error",Ty.Text), new Field("progress","progress",Ty.Int),
            new Field("tags","tags",Ty.Text), new Field("soonReminded","soon_reminded",Ty.Bool), new Field("overdueReminded","overdue_reminded",Ty.Bool),
            new Field("autoDispatched","auto_dispatched",Ty.Bool), new Field("createdAt","created_at",Ty.Iso), new Field("updatedAt","updated_at",Ty.Iso),
            new Field("rev","rev",Ty.Int), new Field("deleted","deleted",Ty.Bool), new Field("lastSource","last_source",Ty.Text),
        }),
        ["notes"] = ("notes", new[]
        {
            new Field("id","id",Ty.Text), new Field("content","content",Ty.Text), new Field("color","color",Ty.Text),
            new Field("pinned","pinned",Ty.Bool), new Field("tags","tags",Ty.Text), new Field("createdAt","created_at",Ty.Iso),
            new Field("updatedAt","updated_at",Ty.Iso), new Field("rev","rev",Ty.Int), new Field("deleted","deleted",Ty.Bool),
            new Field("lastSource","last_source",Ty.Text),
        }),
        ["clipboard"] = ("clipboard", new[]
        {
            new Field("id","id",Ty.Text), new Field("kind","kind",Ty.Int), new Field("text","text",Ty.Text),
            new Field("hash","hash",Ty.Text), new Field("imagePath","image_path",Ty.Text), new Field("preview","preview",Ty.Text),
            new Field("useCount","use_count",Ty.Int), new Field("createdAt","created_at",Ty.Iso), new Field("updatedAt","updated_at",Ty.Iso),
            new Field("rev","rev",Ty.Int), new Field("deleted","deleted",Ty.Bool), new Field("lastSource","last_source",Ty.Text),
        }),
        ["tasks"] = ("tasks", new[]
        {
            new Field("id","id",Ty.Text), new Field("name","name",Ty.Text), new Field("action","action",Ty.Int),
            new Field("payload","payload",Ty.Text), new Field("schedule","schedule",Ty.Int), new Field("runAt","run_at",Ty.Iso),
            new Field("intervalMinutes","interval_minutes",Ty.Int), new Field("timeOfDayMinutes","time_of_day_minutes",Ty.Int),
            new Field("weekDays","week_days",Ty.Int), new Field("enabled","enabled",Ty.Bool), new Field("lastRunAt","last_run_at",Ty.Iso),
            new Field("nextRunAt","next_run_at",Ty.Iso), new Field("linkedTodoId","linked_todo_id",Ty.Text),
            new Field("agentId","agent_id",Ty.Text), new Field("lastError","last_error",Ty.Text), new Field("createdAt","created_at",Ty.Iso),
            new Field("updatedAt","updated_at",Ty.Iso), new Field("rev","rev",Ty.Int), new Field("deleted","deleted",Ty.Bool),
            new Field("lastSource","last_source",Ty.Text),
        }),
    };

    // ---------- D1 REST ----------
    private async Task<JsonElement> QueryRawAsync(string sql, IReadOnlyList<object?>? parameters = null, CancellationToken ct = default)
    {
        // 与 WorkerClient 一致：对瞬时错误（网络/超时/429/5xx）退避重试，抵御 D1 免费档的偶发限流/抖动。
        int attempts = Math.Max(1, RetryCount + 1);
        WorkerException? last = null;
        for (int i = 0; i < attempts; i++)
        {
            ct.ThrowIfCancellationRequested();
            try { return await QueryOnceAsync(sql, parameters, ct); }
            catch (WorkerException ex) when (ex.Transient)
            {
                last = ex;
                if (i < attempts - 1) { try { await Task.Delay(TimeSpan.FromMilliseconds(250 * Math.Pow(2, i)), ct); } catch (OperationCanceledException) { throw; } continue; }
                throw;
            }
            catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
            {
                last = new WorkerException("D1 请求超时: " + ex.Message, true);
                if (i < attempts - 1) { await Task.Delay(TimeSpan.FromMilliseconds(250 * Math.Pow(2, i)), ct); continue; }
                throw last;
            }
            catch (HttpRequestException ex)
            {
                last = new WorkerException("D1 网络错误: " + ex.Message, true);
                if (i < attempts - 1) { await Task.Delay(TimeSpan.FromMilliseconds(250 * Math.Pow(2, i)), ct); continue; }
                throw last;
            }
        }
        throw last ?? new WorkerException("D1 查询失败");
    }

    private async Task<JsonElement> QueryOnceAsync(string sql, IReadOnlyList<object?>? parameters, CancellationToken ct)
    {
        var payload = new Dictionary<string, object?> { ["sql"] = sql };
        if (parameters is { Count: > 0 })
            payload["params"] = parameters.Select(NormalizeParam).ToArray();
        var body = JsonSerializer.Serialize(payload, NyxJson.Options);
        using var msg = new HttpRequestMessage(HttpMethod.Post, $"{_apiBase}/accounts/{_account}/d1/database/{_database}/query")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        using var resp = await _http.SendAsync(msg, ct);
        var text = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
            throw new WorkerException($"D1 REST HTTP {(int)resp.StatusCode}: {Trunc(text)}", (int)resp.StatusCode >= 500 || resp.StatusCode == HttpStatusCode.TooManyRequests);
        using var doc = JsonDocument.Parse(text);
        var root = doc.RootElement;
        if (!root.TryGetProperty("success", out var succ) || !succ.GetBoolean())
        {
            var errs = root.TryGetProperty("errors", out var e) ? e.ToString() : text;
            throw new WorkerException("D1 API 错误: " + Trunc(errs));
        }
        var result0 = root.GetProperty("result")[0];
        if (result0.TryGetProperty("error", out var qerr) && qerr.ValueKind != JsonValueKind.Null)
            throw new WorkerException("D1 查询错误: " + qerr.ToString());
        return result0.Clone();
    }

    private static object? NormalizeParam(object? v) => v; // D1 REST 接受 string/number/bool/null；bool 由调用处已转 0/1

    private async Task<List<Dictionary<string, JsonElement>>> QueryRowsAsync(string sql, IReadOnlyList<object?>? ps = null, CancellationToken ct = default)
    {
        var r = await QueryRawAsync(sql, ps, ct);
        var list = new List<Dictionary<string, JsonElement>>();
        if (r.TryGetProperty("results", out var results) && results.ValueKind == JsonValueKind.Array)
            foreach (var row in results.EnumerateArray())
            {
                var d = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
                foreach (var prop in row.EnumerateObject()) d[prop.Name] = prop.Value.Clone();
                list.Add(d);
            }
        return list;
    }

    private static string? Iso(object? v) => v switch
    {
        null => null,
        JsonElement je when je.ValueKind == JsonValueKind.String => je.GetString(),
        JsonElement je when je.ValueKind == JsonValueKind.Null => null,
        DateTime dt => dt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
        string s => s,
        _ => null,
    };

    // ---------- CRUD ----------
    private async Task UpsertAsync(string entity, object record, CancellationToken ct)
    {
        var (table, fields) = Entities[entity];
        var el = JsonSerializer.SerializeToElement(record, NyxJson.Options);
        var cols = new List<string>();
        var ps = new List<object?>();
        foreach (var f in fields)
        {
            cols.Add(f.Col);
            ps.Add(ToColVal(f, el));
        }
        var ph = string.Join(",", cols.Select(_ => "?"));
        var updates = string.Join(",", cols.Where(c => c != "id").Select(c => $"{c}=excluded.{c}"));
        var sql = $"INSERT INTO {table} ({string.Join(",", cols)}) VALUES ({ph}) ON CONFLICT(id) DO UPDATE SET {updates} WHERE excluded.rev >= {table}.rev;";
        await QueryRawAsync(sql, ps, ct);
    }

    private static object? ToColVal(Field f, JsonElement rec)
    {
        if (!rec.TryGetProperty(f.Json, out var v)) return f.Type == Ty.Text ? (object?)"" : f.Type == Ty.Int ? 0 : f.Type == Ty.Bool ? 0 : null;
        switch (f.Type)
        {
            case Ty.Bool:
                return v.ValueKind switch { JsonValueKind.True => 1, JsonValueKind.False => 0, JsonValueKind.Number => v.GetInt32() != 0 ? 1 : 0, JsonValueKind.Null => 0, _ => 0 };
            case Ty.Int:
                return v.ValueKind == JsonValueKind.Number ? (object)v.GetInt32() : v.ValueKind == JsonValueKind.String && int.TryParse(v.GetString(), out var n) ? n : 0;
            case Ty.Iso:
                if (v.ValueKind == JsonValueKind.Null) return null;
                var s = v.GetString();
                if (string.IsNullOrEmpty(s)) return null;
                return DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dt)
                    ? dt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture) : s;
            default: // Text
                return v.ValueKind switch { JsonValueKind.Null => null, JsonValueKind.String => v.GetString(), _ => v.ToString() };
        }
    }

    private static T FromRow<T>(Field[] fields, Dictionary<string, JsonElement> row)
    {
        var obj = new Dictionary<string, object?>();
        foreach (var f in fields)
        {
            JsonElement? val = row.TryGetValue(f.Col, out var rv) ? rv : (JsonElement?)null;
            obj[f.Json] = FromColVal(f, val);
        }
        var json = JsonSerializer.Serialize(obj, NyxJson.Options);
        return JsonSerializer.Deserialize<T>(json, NyxJson.Options)!;
    }

    private static object? FromColVal(Field f, JsonElement? v)
    {
        if (v is null || v.Value.ValueKind == JsonValueKind.Null)
            return f.Type switch { Ty.Int => 0, Ty.Bool => false, Ty.Text => "", _ => null };
        var e = v.Value;
        switch (f.Type)
        {
            case Ty.Bool:
                if (e.ValueKind == JsonValueKind.Number) return e.GetInt32() != 0;
                if (e.ValueKind == JsonValueKind.True) return true;
                if (e.ValueKind == JsonValueKind.False) return false;
                return int.TryParse(e.ToString(), out var b) && b != 0;
            case Ty.Int:
                return e.ValueKind == JsonValueKind.Number ? e.GetInt32() : int.TryParse(e.ToString(), out var i) ? i : 0;
            case Ty.Iso:
                if (e.ValueKind != JsonValueKind.String) return null;
                var s = e.GetString();
                if (string.IsNullOrEmpty(s)) return null;
                return DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dt) ? dt.ToUniversalTime() : (DateTime?)null;
            default:
                return e.ValueKind == JsonValueKind.String ? e.GetString() : e.ToString();
        }
    }

    private async Task InitializeImpl(CancellationToken ct)
    {
        if (_initialized) return;
        foreach (var sql in Schema.Statements)
            await QueryRawAsync(sql, null, ct);
        _initialized = true;
    }

    public async Task InitializeAsync(CancellationToken ct = default) => await InitializeImpl(ct);

    public async Task<ProviderInfo> GetInfoAsync(CancellationToken ct = default)
    {
        try { await InitializeImpl(ct); return new ProviderInfo("d1-direct", "Cloudflare D1 (直连)", true, $"account={_account} db={_database}"); }
        catch (Exception ex) { return new ProviderInfo("d1-direct", "Cloudflare D1 (直连)", false, ex.Message); }
    }

    public async Task<StorageHealth> HealthAsync(CancellationToken ct = default)
    {
        try
        {
            await QueryRawAsync("SELECT 1 AS ok;", null, ct);
            return new StorageHealth(true, "d1-direct", "ready", DateTime.UtcNow);
        }
        catch (Exception ex) { return new StorageHealth(false, "d1-direct", ex.Message, DateTime.UtcNow); }
    }

    // ---- todos ----
    public async Task<TodoItem> UpsertTodoAsync(TodoItem item, CancellationToken ct = default)
    {
        await InitializeImpl(ct); item.UpdatedAt = DateTime.UtcNow;
        await UpsertAsync("todos", item, ct); return item;
    }
    public async Task<bool> DeleteTodoAsync(string id, CancellationToken ct = default)
    {
        var t = await GetTodoAsync(id, ct); if (t is null) return false;
        t.Deleted = true; t.Rev++; await UpsertTodoAsync(t, ct); return true;
    }
    public async Task<TodoItem?> GetTodoAsync(string id, CancellationToken ct = default)
    {
        await InitializeImpl(ct);
        var rows = await QueryRowsAsync("SELECT * FROM todos WHERE id=?;", new object?[] { id }, ct);
        return rows.Count == 0 ? null : FromRow<TodoItem>(Entities["todos"].F, rows[0]);
    }
    public async Task<IReadOnlyList<TodoItem>> ListTodosAsync(TodoQuery query, CancellationToken ct = default)
    {
        await InitializeImpl(ct);
        var rows = await QueryRowsAsync("SELECT * FROM todos;", null, ct);
        var all = rows.Select(r => FromRow<TodoItem>(Entities["todos"].F, r)).ToList();
        return TodoQueryFilter.Apply(all, query);
    }

    // ---- notes ----
    public async Task<NoteItem> UpsertNoteAsync(NoteItem item, CancellationToken ct = default)
    {
        await InitializeImpl(ct); item.UpdatedAt = DateTime.UtcNow; await UpsertAsync("notes", item, ct); return item;
    }
    public async Task<bool> DeleteNoteAsync(string id, CancellationToken ct = default)
    {
        var all = await ListNotesAsync(null, true, ct); var n = all.FirstOrDefault(x => x.Id == id); if (n is null) return false;
        n.Deleted = true; n.Rev++; await UpsertNoteAsync(n, ct); return true;
    }
    public async Task<IReadOnlyList<NoteItem>> ListNotesAsync(string? search = null, bool includeDeleted = false, CancellationToken ct = default)
    {
        await InitializeImpl(ct);
        var rows = await QueryRowsAsync("SELECT * FROM notes;", null, ct);
        var all = rows.Select(r => FromRow<NoteItem>(Entities["notes"].F, r)).Where(x => includeDeleted || !x.Deleted).ToList();
        if (!string.IsNullOrWhiteSpace(search))
            all = all.Where(x => (x.Content?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false) || (x.Tags?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false)).ToList();
        return all.OrderByDescending(x => x.Pinned).ThenByDescending(x => x.UpdatedAt).ToList();
    }

    // ---- clipboard ----
    public async Task<ClipboardEntry> AddClipboardAsync(ClipboardEntry entry, CancellationToken ct = default)
    {
        await InitializeImpl(ct); if (entry.CreatedAt == default) entry.CreatedAt = DateTime.UtcNow; entry.UpdatedAt = DateTime.UtcNow;
        await UpsertAsync("clipboard", entry, ct); return entry;
    }
    public async Task<bool> DeleteClipboardAsync(string id, CancellationToken ct = default)
    {
        await InitializeImpl(ct); await QueryRawAsync("DELETE FROM clipboard WHERE id=?;", new object?[] { id }, ct); return true;
    }
    public async Task ClearClipboardAsync(CancellationToken ct = default)
    {
        await InitializeImpl(ct); await QueryRawAsync("DELETE FROM clipboard;", null, ct);
    }
    public async Task<IReadOnlyList<ClipboardEntry>> ListClipboardAsync(int limit = 200, CancellationToken ct = default)
    {
        await InitializeImpl(ct);
        var rows = await QueryRowsAsync("SELECT * FROM clipboard ORDER BY created_at DESC;", null, ct);
        return rows.Select(r => FromRow<ClipboardEntry>(Entities["clipboard"].F, r)).Where(x => !x.Deleted).Take(limit).ToList();
    }

    // ---- tasks ----
    public async Task<ScheduledTaskItem> UpsertTaskAsync(ScheduledTaskItem item, CancellationToken ct = default)
    {
        await InitializeImpl(ct); item.UpdatedAt = DateTime.UtcNow; await UpsertAsync("tasks", item, ct); return item;
    }
    public async Task<bool> DeleteTaskAsync(string id, CancellationToken ct = default)
    {
        await InitializeImpl(ct); await QueryRawAsync("DELETE FROM tasks WHERE id=?;", new object?[] { id }, ct); return true;
    }
    public async Task<IReadOnlyList<ScheduledTaskItem>> ListTasksAsync(bool includeDisabled = true, CancellationToken ct = default)
    {
        await InitializeImpl(ct);
        var rows = await QueryRowsAsync("SELECT * FROM tasks;", null, ct);
        var all = rows.Select(r => FromRow<ScheduledTaskItem>(Entities["tasks"].F, r)).Where(x => !x.Deleted).ToList();
        if (!includeDisabled) all = all.Where(x => x.Enabled).ToList();
        return all.OrderBy(x => x.NextRunAt is null).ThenBy(x => x.NextRunAt).ToList();
    }

    // ---- export/import（含墓碑，供 SyncEngine 双向合并） ----
    public async Task<StorageSnapshot> ExportAllAsync(CancellationToken ct = default)
    {
        await InitializeImpl(ct);
        var snap = new StorageSnapshot { ExportedAtUtc = DateTime.UtcNow };
        var trows = await QueryRowsAsync("SELECT * FROM todos;", null, ct);
        snap.Todos = trows.Select(r => FromRow<TodoItem>(Entities["todos"].F, r)).ToList();
        var nrows = await QueryRowsAsync("SELECT * FROM notes;", null, ct);
        snap.Notes = nrows.Select(r => FromRow<NoteItem>(Entities["notes"].F, r)).ToList();
        var crows = await QueryRowsAsync("SELECT * FROM clipboard;", null, ct);
        snap.Clipboard = crows.Select(r => FromRow<ClipboardEntry>(Entities["clipboard"].F, r)).ToList();
        var krows = await QueryRowsAsync("SELECT * FROM tasks;", null, ct);
        snap.Tasks = krows.Select(r => FromRow<ScheduledTaskItem>(Entities["tasks"].F, r)).ToList();
        return snap;
    }

    public async Task ImportAllAsync(StorageSnapshot snapshot, CancellationToken ct = default)
    {
        await InitializeImpl(ct);
        foreach (var t in snapshot.Todos) await UpsertAsync("todos", t, ct);
        foreach (var n in snapshot.Notes) await UpsertAsync("notes", n, ct);
        foreach (var c in snapshot.Clipboard) await UpsertAsync("clipboard", c, ct);
        foreach (var k in snapshot.Tasks) await UpsertAsync("tasks", k, ct);
    }

    /// <summary>把数据库「名称」解析为 UUID（校验存在性）。返回 (uuid, 是否存在)。D1 REST 用 uuid 最稳。</summary>
    public static async Task<(string? uuid, bool found)> ResolveDatabaseAsync(HttpClient http, string account, string dbName, CancellationToken ct = default, string? apiBase = null)
    {
        var api = string.IsNullOrEmpty(apiBase) ? DefaultApi : apiBase!.TrimEnd('/');
        using var resp = await http.GetAsync($"{api}/accounts/{account}/d1/database", ct);
        var text = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode) return (null, false);
        using var doc = JsonDocument.Parse(text);
        if (!doc.RootElement.TryGetProperty("result", out var res) || res.ValueKind != JsonValueKind.Array) return (null, false);
        foreach (var d in res.EnumerateArray())
        {
            var name = d.TryGetProperty("name", out var nm) ? nm.GetString() : null;
            var uuid = d.TryGetProperty("uuid", out var uu) ? uu.GetString() : null;
            if (string.Equals(name, dbName, StringComparison.Ordinal) && uuid is not null) return (uuid, true);
        }
        return (null, false);
    }

    /// <summary>便捷：用 Token+Account 校验数据库名是否存在并取回 uuid。</summary>
    public static async Task<(string? uuid, bool found)> ResolveDatabaseAsync(string apiToken, string account, string dbName, CancellationToken ct = default, string? apiBase = null)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", apiToken);
        return await ResolveDatabaseAsync(http, account, dbName, ct, apiBase);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static string Trunc(string s) => string.IsNullOrEmpty(s) ? "" : (s.Length <= 300 ? s : s[..300]);
}
