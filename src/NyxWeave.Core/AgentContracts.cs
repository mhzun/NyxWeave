namespace NyxWeave.Core;

/// <summary>交给 Agent 的一次请求。</summary>
public sealed class AgentRequest
{
    /// <summary>核心指令 / 提示词。</summary>
    public required string Prompt { get; init; }

    /// <summary>可选工作目录（CLI 型 Agent 的 cwd）。</summary>
    public string? WorkDir { get; init; }

    /// <summary>执行超时（秒）；实现需在超时后中止并返回 Timeout。</summary>
    public int TimeoutSeconds { get; init; } = 180;

    /// <summary>附加上下文，如便签选中文本、任务描述等。</summary>
    public string? Context { get; init; }
}

/// <summary>Agent 一次执行结果。</summary>
public sealed class AgentRunResult
{
    public AgentRunStatus Status { get; init; }
    public string OutputText { get; init; } = "";
    public string ErrorText { get; init; } = "";
    public int? ExitCode { get; init; }
    public long DurationMs { get; init; }
    public string RawLog { get; init; } = "";

    public bool IsSuccess => Status == AgentRunStatus.Success;

    public static AgentRunResult Success(string output, long ms, int exitCode = 0, string log = "") =>
        new() { Status = AgentRunStatus.Success, OutputText = output, DurationMs = ms, ExitCode = exitCode, RawLog = log };

    public static AgentRunResult Fail(string err, long ms, int? exitCode = null, string log = "") =>
        new() { Status = AgentRunStatus.Failure, ErrorText = err, DurationMs = ms, ExitCode = exitCode, RawLog = log };

    public static AgentRunResult Unavailable(string why) =>
        new() { Status = AgentRunStatus.Unavailable, ErrorText = why };
}

/// <summary>Agent 可用性探测结果。</summary>
public sealed class AgentProbeResult
{
    public bool Available { get; init; }
    public string Detail { get; init; } = "";
    /// <summary>true=走 CLI 进程；false=只能走桌面软件本体（deep link / 启动）。</summary>
    public bool IsCli { get; init; }
    public bool NeedsLogin { get; init; }

    public static AgentProbeResult Ok(string detail, bool isCli) => new() { Available = true, Detail = detail, IsCli = isCli };
    public static AgentProbeResult Bad(string detail) => new() { Available = false, Detail = detail };
}

/// <summary>统一 Agent 抽象。便于增删不同 Agent 实现。</summary>
public interface IAgent
{
    string Id { get; }
    string DisplayName { get; }

    /// <summary>探测该 Agent 当前是否可用（CLI 是否在 PATH / 已登录 / 桌面本体能否启动）。</summary>
    Task<AgentProbeResult> ProbeAsync(CancellationToken ct = default);

    /// <summary>执行一次推进。实现负责超时与异常兜底，返回结果而非抛出。</summary>
    Task<AgentRunResult> RunAsync(AgentRequest request, CancellationToken ct = default);
}

/// <summary>供前端展示 / 设置页选择的 Agent 条目。</summary>
public sealed record AgentDescriptor(string Id, string DisplayName, string Kind, bool Available, bool IsCli, string Detail);
