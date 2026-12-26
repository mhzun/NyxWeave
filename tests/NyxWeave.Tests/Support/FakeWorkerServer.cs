using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using NyxWeave.Core;
using NyxWeave.Storage;

namespace NyxWeave.Tests.Support;

/// <summary>
/// 真 Socket 版假 Worker（HttpListener）：在 127.0.0.1 随机端口暴露 /rpc 与 /health，
/// 行为等价于 Cloudflare Worker。用于 socket 级端到端测试，也可作本地开发用的云替身。
/// </summary>
public sealed class FakeWorkerServer : IAsyncDisposable
{
    private readonly HttpListener _listener = new();
    private readonly WorkerBackend _backend;
    private readonly string? _secret;
    private CancellationTokenSource? _cts;
    private Task? _loop;

    public int Port { get; }
    public string BaseUrl => $"http://127.0.0.1:{Port}/";

    public FakeWorkerServer(WorkerBackend backend, string? secret = null)
    {
        _backend = backend;
        _secret = secret;
        Port = GetFreePort();
        _listener.Prefixes.Add($"http://127.0.0.1:{Port}/");
    }

    private static int GetFreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        int port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    public void Start()
    {
        _listener.Start();
        _cts = new CancellationTokenSource();
        _loop = Task.Run(() => AcceptLoop(_cts.Token));
    }

    private async Task AcceptLoop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            HttpListenerContext ctx;
            try { ctx = await _listener.GetContextAsync(); }
            catch { break; }
            _ = Task.Run(() => HandleAsync(ctx, ct), ct);
        }
    }

    private async Task HandleAsync(HttpListenerContext ctx, CancellationToken ct)
    {
        try
        {
            var req = ctx.Request;
            if (_secret is not null)
            {
                var auth = req.Headers["Authorization"];
                if (auth != "Bearer " + _secret)
                {
                    await WriteAsync(ctx, 401, "bad secret");
                    return;
                }
            }
            if (req.HttpMethod == "GET" && req.Url?.AbsolutePath == "/health")
            {
                await WriteAsync(ctx, 200, "{\"ok\":true}");
                return;
            }

            string body;
            using (var sr = new StreamReader(req.InputStream, Encoding.UTF8))
                body = await sr.ReadToEndAsync(ct);

            var rpc = JsonSerializer.Deserialize<WorkerRpcRequest>(body, NyxJson.Options);
            if (rpc is null) { await WriteAsync(ctx, 400, "bad json"); return; }
            if (rpc.Op == WorkerProtocol.OpInit) await _backend.HandleAsync(rpc, ct);
            var resp = await _backend.HandleAsync(rpc, ct);
            await WriteAsync(ctx, 200, JsonSerializer.Serialize(resp, NyxJson.Options));
        }
        catch (Exception ex)
        {
            try { await WriteAsync(ctx, 500, ex.Message); } catch { }
        }
    }

    private static async Task WriteAsync(HttpListenerContext ctx, int status, string body)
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
    }
}
