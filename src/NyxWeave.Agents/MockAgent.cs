using NyxWeave.Core;

namespace NyxWeave.Agents;

/// <summary>
/// 测试 / 空跑用 Agent：确定性强、不消耗任何 AI 配额。
/// 可配置成功、失败、超时三种剧本，供自动化测试与“演练模式”使用。
/// </summary>
public sealed class MockAgent : IAgent
{
    public string Id { get; }
    public string DisplayName { get; }

    /// <summary>行为：success / fail / timeout。</summary>
    public string Mode { get; set; } = "success";

    /// <summary>模拟耗时（毫秒）。</summary>
    public int DelayMs { get; set; }

    public MockAgent(string id = "mock", string displayName = "Mock Agent", string mode = "success", int delayMs = 0)
    {
        Id = id; DisplayName = displayName; Mode = mode; DelayMs = delayMs;
    }

    public Task<AgentProbeResult> ProbeAsync(CancellationToken ct = default) =>
        Task.FromResult(AgentProbeResult.Ok("mock 就绪", isCli: true));

    public async Task<AgentRunResult> RunAsync(AgentRequest request, CancellationToken ct = default)
    {
        var start = DateTime.UtcNow;
        if (DelayMs > 0)
        {
            try { await Task.Delay(DelayMs, ct); }
            catch (OperationCanceledException)
            {
                return new AgentRunResult { Status = AgentRunStatus.Timeout, ErrorText = "超时（mock）", DurationMs = (long)(DateTime.UtcNow - start).TotalMilliseconds };
            }
        }

        var ms = (long)(DateTime.UtcNow - start).TotalMilliseconds;
        return Mode switch
        {
            "fail" => AgentRunResult.Fail("mock 模拟失败", ms, exitCode: 1, log: "[mock] simulated failure"),
            "timeout" => new AgentRunResult { Status = AgentRunStatus.Timeout, ErrorText = "mock 模拟超时", DurationMs = ms },
            _ => AgentRunResult.Success($"[mock] 已处理：{Trunc(request.Prompt, 200)}", ms, exitCode: 0, log: "[mock] ok"),
        };
    }

    private static string Trunc(string s, int n) => s.Length <= n ? s : s[..n];
}
