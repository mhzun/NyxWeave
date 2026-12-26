using System.Net;
using System.Text;
using System.Text.Json;
using NyxWeave.Core;
using NyxWeave.Storage;

namespace NyxWeave.Tests.Support;

public enum FakeWorkerFailure
{
    None = 0,
    /// <summary>所有请求返回 503（瞬时错误）。</summary>
    Unavailable503 = 1,
    /// <summary>upsert 请求返回 500。</summary>
    RejectWrites = 2,
    /// <summary>协议级 ok:false。</summary>
    ProtocolError = 3,
}

/// <summary>
/// 内存版 Worker：把 HttpClient 的请求直接路由到 <see cref="WorkerBackend"/>，无需真实网络。
/// 可注入失败模式以测试超时/重试/降级。
/// </summary>
public sealed class FakeWorkerHandler : HttpMessageHandler
{
    private readonly WorkerBackend _backend;
    private readonly string? _requiredSecret;
    public volatile FakeWorkerFailure Failure = FakeWorkerFailure.None;
    public int DelayMs;
    /// <summary>前 FailFirstCount 次请求返回 503，之后成功——用于验证客户端重试后成功。</summary>
    public int FailFirstCount;
    private int _seen;

    public FakeWorkerHandler(WorkerBackend backend, string? requiredSecret = null)
    {
        _backend = backend;
        _requiredSecret = requiredSecret;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (DelayMs > 0) await Task.Delay(DelayMs, ct);

        if (FailFirstCount > 0 && Interlocked.Increment(ref _seen) <= FailFirstCount)
            return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Content = new StringContent("flaky") };


        // 鉴权
        if (_requiredSecret is not null)
        {
            var auth = request.Headers.Authorization?.Parameter;
            if (auth != _requiredSecret)
                return new HttpResponseMessage(HttpStatusCode.Unauthorized) { Content = new StringContent("bad secret") };
        }

        if (Failure == FakeWorkerFailure.Unavailable503)
            return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Content = new StringContent("down") };

        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
        WorkerRpcRequest? req;
        try { req = JsonSerializer.Deserialize<WorkerRpcRequest>(body, NyxJson.Options); }
        catch { return new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent("bad json") }; }
        if (req is null) return new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent("null") };

        if (Failure == FakeWorkerFailure.RejectWrites && req.Op == WorkerProtocol.OpUpsert)
            return new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = new StringContent("write rejected") };

        if (Failure == FakeWorkerFailure.ProtocolError)
            return JsonResp(new WorkerRpcResponse { Ok = false, Error = "protocol simulated error" });

        if (req.Op == WorkerProtocol.OpInit) await _backend.HandleAsync(req, ct);
        var resp = await _backend.HandleAsync(req, ct);
        return JsonResp(resp);
    }

    private static HttpResponseMessage JsonResp(WorkerRpcResponse r) =>
        new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(r, NyxJson.Options), Encoding.UTF8, "application/json") };
}
