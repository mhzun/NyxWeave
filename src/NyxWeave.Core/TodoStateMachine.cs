namespace NyxWeave.Core;

/// <summary>
/// 待办状态机：集中管理合法流转与“按时间推导出的有效状态”。
/// 引擎与 UI 都通过它判定状态，保证规则一致。
/// </summary>
public static class TodoStateMachine
{
    /// <summary>
    /// 根据存储状态与时间推导“有效状态”。
    /// 进行中的任务不因时间而改变（AI 正在跑）；已完成永久完成；
    /// 其余（含 Pending/SoonDue/Overdue）按截止时间与提前量重算。
    /// </summary>
    public static TodoStatus EffectiveStatus(TodoItem item, DateTime nowUtc, int soonLeadMinutes)
    {
        if (item.Status == TodoStatus.Done) return TodoStatus.Done;
        if (item.Status == TodoStatus.InProgress) return TodoStatus.InProgress;

        // 无截止时间：保持非超时态
        if (item.DueAt is not { } due)
            return item.Status == TodoStatus.Overdue || item.Status == TodoStatus.SoonDue
                ? TodoStatus.Pending
                : item.Status;

        if (nowUtc > due) return TodoStatus.Overdue;
        if (soonLeadMinutes > 0 && nowUtc >= due.AddMinutes(-soonLeadMinutes)) return TodoStatus.SoonDue;
        return TodoStatus.Pending;
    }

    public static bool IsTerminal(TodoStatus s) => s == TodoStatus.Done;

    public static bool IsOpen(TodoStatus s) =>
        s is TodoStatus.Pending or TodoStatus.InProgress or TodoStatus.Overdue or TodoStatus.SoonDue;

    /// <summary>允许的显式人工流转集合。返回 false 表示该跳转非法，应忽略或提示。</summary>
    public static bool CanTransition(TodoStatus from, TodoStatus to) => (from, to) switch
    {
        // 完成可从任意非完成态进入
        (_, TodoStatus.Done) => from != TodoStatus.Done,
        // 从完成可重开
        (TodoStatus.Done, TodoStatus.Pending) => true,
        (TodoStatus.Done, TodoStatus.InProgress) => true,
        // 进行中的开始 / 取消
        (TodoStatus.Pending, TodoStatus.InProgress) => true,
        (TodoStatus.SoonDue, TodoStatus.InProgress) => true,
        (TodoStatus.Overdue, TodoStatus.InProgress) => true,
        (TodoStatus.InProgress, TodoStatus.Pending) => true, // 取消回到未完成
        (TodoStatus.InProgress, TodoStatus.Overdue) => true, // 进行中超时仍标超时
        // 超时/即将超时的重开由时间自动维护，人工只允许重开为 Pending
        (TodoStatus.Overdue, TodoStatus.Pending) => true,
        (TodoStatus.SoonDue, TodoStatus.Pending) => true,
        (TodoStatus.Pending, TodoStatus.Pending) => true,
        _ => false,
    };

    /// <summary>把状态归一为字符串（存储/桥传输用），大小写稳定。</summary>
    public static string ToWire(TodoStatus s) => s.ToString();

    public static TodoStatus FromWire(string? s) =>
        Enum.TryParse<TodoStatus>(s, ignoreCase: true, out var v) ? v : TodoStatus.Pending;
}

/// <summary>待办查询/筛选条件。null 字段表示不限制。</summary>
public sealed class TodoQuery
{
    public IReadOnlyCollection<TodoStatus>? Statuses { get; init; }
    public IReadOnlyCollection<TodoPriority>? Priorities { get; init; }
    public string? SearchText { get; init; }
    public string? AgentId { get; init; }
    public bool? HasDue { get; init; }
    public bool IncludeDeleted { get; init; } = false;
    public TodoSort Sort { get; init; } = TodoSort.PriorityThenDue;
    public bool Descending { get; init; } = false;
    public int? Take { get; init; }
}

public enum TodoSort
{
    CreatedAt = 0,
    DueAt = 1,
    Priority = 2,
    PriorityThenDue = 3,
    UpdatedAt = 4,
}

/// <summary>Provider 自述信息。</summary>
public sealed record ProviderInfo(string Kind, string DisplayName, bool Writable, string Detail);

/// <summary>健康检查结果。</summary>
public sealed record StorageHealth(bool Ok, string Provider, string Message, DateTime CheckedAtUtc);
