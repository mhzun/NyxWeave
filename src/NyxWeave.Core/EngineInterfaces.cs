namespace NyxWeave.Core;

/// <summary>提醒 / 通知回调。桌面端用托盘通知与 WebView 事件实现，测试用记录器。</summary>
public interface INotifier
{
    void NotifyTodoSoonDue(TodoItem item);
    void NotifyTodoOverdue(TodoItem item);
    void NotifyReminder(ScheduledTaskItem task, string message);
    void NotifyAgentFinished(TodoItem item, AgentRunResult result);
    /// <summary>状态可能已变化，通知宿主把最新数据推送给前端。</summary>
    void SignalStateChanged();
}

/// <summary>本地脚本 / 程序执行。桌面端用进程实现，测试用桩。</summary>
public interface ICommandRunner
{
    Task<(bool ok, string detail)> RunScriptAsync(string content, string? workDir, CancellationToken ct);
    Task<(bool ok, string detail)> LaunchProgramAsync(string path, string? args, CancellationToken ct);
}

/// <summary>按 Id 解析 Agent（双写/引擎只依赖此抽象，不依赖具体注册表实现）。</summary>
public interface IAgentResolver
{
    IAgent? Resolve(string? agentId);
    IReadOnlyList<IAgent> All();
}

/// <summary>引擎空通知实现：用于仅做存储迁移等不需要提醒的场合。</summary>
public sealed class NullNotifier : INotifier
{
    public void NotifyTodoSoonDue(TodoItem item) { }
    public void NotifyTodoOverdue(TodoItem item) { }
    public void NotifyReminder(ScheduledTaskItem task, string message) { }
    public void NotifyAgentFinished(TodoItem item, AgentRunResult result) { }
    public void SignalStateChanged() { }
}
