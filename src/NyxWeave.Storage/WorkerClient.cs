using System.Net;
using System.Text;
using System.Text.Json;
using NyxWeave.Core;

namespace NyxWeave.Storage;

/// <summary>Worker 调用异常（网络/HTTP/协议错误），供上层判定降级。</summary>
public sealed class WorkerException : Exception
{
    public bool Transient { get; }
    public WorkerException(string message, bool transient = false) : base(message) { Transient = transient; }
}

/// <summary>对 Worker 的薄 HTTP 客户端：超时、重试、鉴权头。所有 RPC 走 POST /rpc。</summary>
public sealed class WorkerClient
{
    private readonly HttpClient _http;
    private readonly CloudEndpoint _ep;
    private readonly bool _ownsHttp;

    public WorkerClient(CloudEndpoint ep, HttpClient? http = null)
    {
        _ep = ep;
        _ownsHttp = http is null;
        _http = http ?? new HttpClient(new HttpClientHandler
        {
            // 避免无人值守下代理导致连不上
            UseProxy = false,
        });
        var timeout = TimeSpan.FromSeconds(Math.Max(3, ep.TimeoutSeconds));
        if (_ownsHttp) _http.Timeout = timeout;
    }

    /// <summary>发起一次 RPC；对瞬时错误重试 ep.RetryCount 次。失败抛 WorkerException。</summary>
    public async Task<JsonElement?> RpcAsync(string op, string? entity = null, string? id = null, object? record = null, CancellationToken ct = default)
    {
        var req = new WorkerRpcRequest
        {
            Op = op,
            Entity = entity,
            Id = id,
            Record = record is null ? null : JsonSerializer.SerializeToElement(record, NyxJson.Options),
        };
        var body = JsonSerializer.Serialize(req, NyxJson.Options);

        var attempts = Math.Max(1, _ep.RetryCount + 1);
        WorkerException? last = null;

        for (var i = 0; i < attempts; i++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                using var msg = new HttpRequestMessage(HttpMethod.Post, Combine(_ep.BaseUrl, "rpc"));
                msg.Content = new StringContent(body, Encoding.UTF8, "application/json");
                if (!string.IsNullOrEmpty(_ep.SharedSecret))
                    msg.Headers.TryAddWithoutValidation("Authorization", "Bearer " + _ep.SharedSecret);

                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                if (!_ownsHttp) cts.CancelAfter(TimeSpan.FromSeconds(Math.Max(3, _ep.TimeoutSeconds)));

                using var resp = await _http.SendAsync(msg, cts.Token);
                var text = await resp.Content.ReadAsStringAsync(cts.Token);

                if (!resp.IsSuccessStatusCode)
                {
                    bool transient = (int)resp.StatusCode >= 500 || resp.StatusCode == HttpStatusCode.TooManyRequests
                                     || resp.StatusCode == HttpStatusCode.RequestTimeout;
                    last = new WorkerException($"HTTP {(int)resp.StatusCode}: {Trunc(text)}", transient);
                    if (transient && i < attempts - 1) { await Task.Delay(Backoff(i), ct); continue; }
                    throw last;
                }

                var parsed = JsonSerializer.Deserialize<WorkerRpcResponse>(text, NyxJson.Options);
                if (parsed is null) throw new WorkerException("空响应");
                if (!parsed.Ok) throw new WorkerException("Worker 错误: " + (parsed.Error ?? "未知"), false);
                return parsed.Data;
            }
            catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
            {
                last = new WorkerException("请求超时: " + ex.Message, true);
                if (i < attempts - 1) { await Task.Delay(Backoff(i), ct); continue; }
                throw last;
            }
            catch (HttpRequestException ex)
            {
                last = new WorkerException("网络错误: " + ex.Message, true);
                if (i < attempts - 1) { await Task.Delay(Backoff(i), ct); continue; }
                throw last;
            }
        }
        throw last ?? new WorkerException("RPC 失败");
    }

    private static TimeSpan Backoff(int attempt) => TimeSpan.FromMilliseconds(200 * Math.Pow(2, attempt));

    private static string Combine(string baseUrl, string path)
    {
        baseUrl = baseUrl.TrimEnd('/');
        if (!baseUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase)) baseUrl = "https://" + baseUrl;
        return baseUrl + "/" + path.TrimStart('/');
    }

    private static string Trunc(string s) => string.IsNullOrEmpty(s) ? "" : (s.Length <= 200 ? s : s[..200]);

    public void Dispose() { if (_ownsHttp) _http.Dispose(); }
}
