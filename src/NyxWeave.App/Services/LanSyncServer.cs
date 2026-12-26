using System.Net;
using System.Text;
using System.Text.Json;
using NyxWeave.Core;
using NyxWeave.Storage;

namespace NyxWeave.App.Services;

/// <summary>
/// 通道2：局域网设备同步的服务端。在本机以 HttpListener 暴露与 Cloudflare Worker 完全相同的
/// /rpc 契约（op: init|health|upsert|get|list|remove|clear|export|import），后端接「本地权威 provider」。
/// 鉴权：Authorization: Bearer &lt;LanPin&gt;。对端 NyxWeave 用同一 PIN 作为共享密钥即可双向合并（客户端复用 WorkerClient）。
/// <para>注意：Windows 上监听 http://+:port/ （对局域网其它机器可达）需要管理员权限或
/// netsh http add urlacl（见 scripts/lan-urlacl.cmd）。失败时自动退回到仅回环，并记录提示。</para>
/// </summary>
public sealed class LanSyncServer : IAsyncDisposable
{
    private readonly IStorageProvider _store;
    private readonly Func<string?> _pin;
    private readonly int _port;
    private readonly Action<string>? _log;
    private HttpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _loop;

    public bool IsListening => _listener?.IsListening ?? false;
    public string BoundPrefix { get; private set; } = "";

    public LanSyncServer(IStorageProvider store, Func<string?> pin, int port, Action<string>? log = null)
    {
        _store = store; _pin = pin; _port = port; _log = log;
    }

    public void Start()
    {
        Stop();
        foreach (var prefix in Candidates())
        {
            var l = new HttpListener();
            l.Prefixes.Add(prefix);
            try
            {
                l.Start();
                _listener = l;
                BoundPrefix = prefix;
                _cts = new CancellationTokenSource();
                _loop = Task.Run(() => Accept(_cts.Token));
                _log?.Invoke("局域网同步服务已监听 " + prefix);
                return;
            }
            catch (Exception ex)
            {
                try { l.Close(); } catch { }
                _log?.Invoke("监听 " + prefix + " 失败：" + ex.Message);
            }
        }
        _log?.Invoke("局域网同步服务启动失败（可运行 scripts/lan-urlacl.cmd 或管理员启动以开放局域网）");
    }

    private IEnumerable<string> Candidates()
    {
        yield return "http://+:" + _port + "/";
        yield return "http://*:" + _port + "/";
        yield return "http://127.0.0.1:" + _port + "/";
        yield return "http://localhost:" + _port + "/";
    }

    private async Task Accept(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener is not null && _listener.IsListening)
        {
            HttpListenerContext ctx;
            try { ctx = await _listener.GetContextAsync(); } catch { break; }
            _ = Task.Run(() => Handle(ctx, ct), ct);
        }
    }

    private async Task Handle(HttpListenerContext ctx, CancellationToken ct)
    {
        try
        {
            var req = ctx.Request;
            var pin = _pin();
            if (!string.IsNullOrEmpty(pin))
            {
                var auth = req.Headers["Authorization"];
                if (auth != "Bearer " + pin) { await Write(ctx, 401, "{\"ok\":false,\"error\":\"unauthorized\"}"); return; }
            }
            if (req.HttpMethod == "GET" && req.Url?.AbsolutePath == "/health")
            {
                await Write(ctx, 200, "{\"ok\":true,\"data\":{\"database\":\"ready\"}}");
                return;
            }
            if (req.HttpMethod != "POST" || req.Url?.AbsolutePath != "/rpc")
            {
                await Write(ctx, 404, "{\"ok\":false,\"error\":\"not found\"}"); return;
            }
            string body;
            using (var sr = new StreamReader(req.InputStream, Encoding.UTF8)) body = await sr.ReadToEndAsync(ct);
            var rpc = JsonSerializer.Deserialize<WorkerRpcRequest>(body, NyxJson.Options);
            if (rpc is null) { await Write(ctx, 400, "{\"ok\":false,\"error\":\"bad json\"}"); return; }
            var resp = await Dispatch(rpc, ct);
            await Write(ctx, 200, JsonSerializer.Serialize(resp, NyxJson.Options));
        }
        catch (Exception ex)
        {
            try { await Write(ctx, 500, "{\"ok\":false,\"error\":\"" + ex.Message.Replace("\"", "'") + "\"}"); } catch { }
        }
    }

    // 与测试 WorkerBackend / 生产 worker.js 同契约
    private async Task<WorkerRpcResponse> Dispatch(WorkerRpcRequest req, CancellationToken ct)
    {
        try
        {
            switch (req.Op)
            {
                case WorkerProtocol.OpInit:
                    await _store.InitializeAsync(ct);
                    return Resp(JsonSerializer.SerializeToElement(true, NyxJson.Options));
                case WorkerProtocol.OpHealth:
                    return Resp(JsonSerializer.SerializeToElement(await _store.HealthAsync(ct), NyxJson.Options));
                case WorkerProtocol.OpUpsert:
                {
                    object stored = req.Entity switch
                    {
                        WorkerProtocol.EntityTodos => await _store.UpsertTodoAsync(Deserialize<TodoItem>(req.Record)!, ct),
                        WorkerProtocol.EntityNotes => await _store.UpsertNoteAsync(Deserialize<NoteItem>(req.Record)!, ct),
                        WorkerProtocol.EntityClipboard => await _store.AddClipboardAsync(Deserialize<ClipboardEntry>(req.Record)!, ct),
                        WorkerProtocol.EntityTasks => await _store.UpsertTaskAsync(Deserialize<ScheduledTaskItem>(req.Record)!, ct),
                        _ => throw new InvalidOperationException("unknown entity"),
                    };
                    return Resp(JsonSerializer.SerializeToElement(stored, NyxJson.Options));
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
                    return Resp(JsonSerializer.SerializeToElement(coll, NyxJson.Options));
                }
                case WorkerProtocol.OpGet:
                {
                    object? val = req.Entity switch
                    {
                        WorkerProtocol.EntityTodos => await _store.GetTodoAsync(req.Id!, ct),
                        WorkerProtocol.EntityNotes => (await _store.ListNotesAsync(null, true, ct)).FirstOrDefault(x => x.Id == req.Id),
                        _ => null,
                    };
                    return Resp(val is null ? (JsonElement?)null : JsonSerializer.SerializeToElement(val, NyxJson.Options));
                }
                case WorkerProtocol.OpRemove:
                {
                    bool ok = req.Entity switch
                    {
                        WorkerProtocol.EntityTodos => await _store.DeleteTodoAsync(req.Id!, ct),
                        WorkerProtocol.EntityNotes => await _store.DeleteNoteAsync(req.Id!, ct),
                        WorkerProtocol.EntityClipboard => await _store.DeleteClipboardAsync(req.Id!, ct),
                        WorkerProtocol.EntityTasks => await _store.DeleteTaskAsync(req.Id!, ct),
                        _ => false,
                    };
                    return Resp(JsonSerializer.SerializeToElement(ok, NyxJson.Options));
                }
                case WorkerProtocol.OpClear:
                    if (req.Entity == WorkerProtocol.EntityClipboard) await _store.ClearClipboardAsync(ct);
                    return Resp(JsonSerializer.SerializeToElement(true, NyxJson.Options));
                case WorkerProtocol.OpExport:
                    return Resp(JsonSerializer.SerializeToElement(await _store.ExportAllAsync(ct), NyxJson.Options));
                case WorkerProtocol.OpImport:
                    await _store.ImportAllAsync(Deserialize<StorageSnapshot>(req.Record) ?? new(), ct);
                    return Resp(JsonSerializer.SerializeToElement(true, NyxJson.Options));
                default:
                    return new WorkerRpcResponse { Ok = false, Error = "unknown op " + req.Op };
            }
        }
        catch (Exception ex) { return new WorkerRpcResponse { Ok = false, Error = ex.Message }; }
    }

    private static WorkerRpcResponse Resp(JsonElement? d) => new() { Ok = true, Data = d };
    private static T? Deserialize<T>(JsonElement? el) =>
        el is null || el.Value.ValueKind == JsonValueKind.Null ? default : el.Value.Deserialize<T>(NyxJson.Options);

    private static async Task Write(HttpListenerContext ctx, int status, string body)
    {
        var data = Encoding.UTF8.GetBytes(body);
        ctx.Response.StatusCode = status;
        ctx.Response.ContentType = "application/json";
        ctx.Response.ContentLength64 = data.Length;
        await ctx.Response.OutputStream.WriteAsync(data);
        ctx.Response.Close();
    }

    public void Stop()
    {
        _cts?.Cancel();
        try { _listener?.Stop(); _listener?.Close(); } catch { }
        _listener = null;
    }

    public async ValueTask DisposeAsync()
    {
        Stop();
        if (_loop is not null) { try { await _loop; } catch { } }
    }
}
