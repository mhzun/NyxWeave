using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using NyxWeave.Storage;

namespace NyxWeave.Tests.Support;

/// <summary>
/// 高保真假 D1：用真实 SQLite 执行 <see cref="D1DirectProvider"/> 发来的<b>原始 SQL</b>（列名/rev-LWW upsert/参数位置绑定全部走真 SQL），
/// 并按 Cloudflare D1 REST 的响应形状返回（success/result[].results/meta + 数据库列表）。
/// 这样无需真云端即可验证「直连 D1」的 SQL 正确性、与本地 schema 同构、以及和 Worker 版共用同库的兼容性。
/// </summary>
public sealed class FakeD1Server : IAsyncDisposable
{
    private readonly HttpListener _listener = new();
    private readonly string _dbPath;
    private readonly string _dbName;
    private readonly string _dbUuid;
    private CancellationTokenSource? _cts;
    private Task? _loop;
    public int Port { get; }
    public string Account => "fake-account";
    public string DbName => _dbName;
    public string DbUuid => _dbUuid;

    public FakeD1Server(string dbName = "nyxweave-test")
    {
        _dbName = dbName;
        _dbUuid = Guid.NewGuid().ToString();
        _dbPath = Path.Combine(Path.GetTempPath(), $"fake_d1_{Guid.NewGuid():N}.db");
        Port = FreePort();
        _listener.Prefixes.Add($"http://127.0.0.1:{Port}/");
        // 预建表，使 Health/SELECT 立即可用（真 D1 需先建表，这里模拟已建好的库）
        foreach (var sql in Schema.Statements) Exec(sql, null);
    }

    private static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0); l.Start();
        int p = ((IPEndPoint)l.LocalEndpoint).Port; l.Stop(); return p;
    }

    public void Start()
    {
        _listener.Start();
        _cts = new CancellationTokenSource();
        _loop = Task.Run(() => Accept(_cts.Token));
    }

    private async Task Accept(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            HttpListenerContext ctx;
            try { ctx = await _listener.GetContextAsync(); } catch { break; }
            _ = Task.Run(() => Handle(ctx), ct);
        }
    }

    private async Task Handle(HttpListenerContext ctx)
    {
        try
        {
            var req = ctx.Request;
            var path = req.Url!.AbsolutePath;
            // GET /client/v4/accounts/:acct/d1/database  -> 列表
            if (req.HttpMethod == "GET" && path.EndsWith("/d1/database"))
            {
                var json = JsonSerializer.Serialize(new
                {
                    success = true,
                    result = new[] { new { uuid = _dbUuid, name = _dbName } },
                });
                await Write(ctx, 200, json);
                return;
            }
            // POST /client/v4/accounts/:acct/d1/database/:db/query
            if (req.HttpMethod == "POST" && path.EndsWith("/query"))
            {
                string body;
                using (var sr = new StreamReader(req.InputStream, Encoding.UTF8)) body = await sr.ReadToEndAsync();
                using var doc = JsonDocument.Parse(body);
                var root = doc.RootElement;
                var sql = root.GetProperty("sql").GetString() ?? "";
                var ps = root.TryGetProperty("params", out var pa) && pa.ValueKind == JsonValueKind.Array
                    ? pa.EnumerateArray().Select(JsonToObj).ToList()
                    : null;
                var rows = ExecWithRows(sql, ps);
                var resp = JsonSerializer.Serialize(new
                {
                    success = true,
                    result = new[] { new { results = rows, meta = new { changes = 0, last_row_id = 0 } } },
                });
                await Write(ctx, 200, resp);
                return;
            }
            await Write(ctx, 404, "{\"success\":false,\"errors\":[{\"message\":\"no route\"}]}");
        }
        catch (Exception ex)
        {
            try { await Write(ctx, 200, "{\"success\":false,\"errors\":[{\"message\":" + JsonSerializer.Serialize(ex.Message) + "}]}"); } catch { }
        }
    }

    private static object? JsonToObj(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.String => e.GetString(),
        JsonValueKind.Number => e.TryGetInt64(out var l) ? l : e.GetDouble(),
        JsonValueKind.True => 1L,
        JsonValueKind.False => 0L,
        JsonValueKind.Null => null,
        _ => e.ToString(),
    };

    private SqliteConnection Open()
    {
        var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = _dbPath }.ToString());
        c.Open();
        return c;
    }

    private void Exec(string sql, List<object?>? ps)
    {
        var (rewritten, names) = RewritePositional(sql, ps?.Count ?? 0);
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = rewritten;
        Bind(cmd, names, ps);
        cmd.ExecuteNonQuery();
    }

    private List<Dictionary<string, object?>> ExecWithRows(string sql, List<object?>? ps)
    {
        var (rewritten, names) = RewritePositional(sql, ps?.Count ?? 0);
        var outRows = new List<Dictionary<string, object?>>();
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = rewritten;
        Bind(cmd, names, ps);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var d = new Dictionary<string, object?>();
            for (int i = 0; i < r.FieldCount; i++)
                d[r.GetName(i)] = r.IsDBNull(i) ? null : r.GetValue(i);
            outRows.Add(d);
        }
        return outRows;
    }

    // 真实 D1 REST 用 `?` 位置参数；Microsoft.Data.Sqlite 要命名参数，故把第 k 个 `?` 改写为 $p{k}。
    private static (string sql, string[] names) RewritePositional(string sql, int paramCount)
    {
        var names = new string[paramCount];
        var sb = new StringBuilder();
        int idx = 0;
        foreach (var ch in sql)
        {
            if (ch == '?' && idx < paramCount)
            {
                names[idx] = "$p" + idx;
                sb.Append(names[idx]);
                idx++;
            }
            else sb.Append(ch);
        }
        return (sb.ToString(), names);
    }

    private static void Bind(SqliteCommand cmd, string[] names, List<object?>? ps)
    {
        if (ps is null) return;
        for (int i = 0; i < ps.Count && i < names.Length; i++)
            cmd.Parameters.AddWithValue(names[i], ps[i] ?? DBNull.Value);
    }

    private static async Task Write(HttpListenerContext ctx, int status, string body)
    {
        var data = Encoding.UTF8.GetBytes(body);
        ctx.Response.StatusCode = status;
        ctx.Response.ContentType = "application/json";
        ctx.Response.ContentLength64 = data.Length;
        await ctx.Response.OutputStream.WriteAsync(data);
        ctx.Response.Close();
    }

    public async ValueTask DisposeAsync()
    {
        _cts?.Cancel();
        try { _listener.Stop(); _listener.Close(); } catch { }
        if (_loop is not null) { try { await _loop; } catch { } }
        SqliteConnection.ClearAllPools();
        try { File.Delete(_dbPath); } catch { }
    }
}
