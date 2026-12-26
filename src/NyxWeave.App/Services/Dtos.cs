using NyxWeave.Core;

namespace NyxWeave.App.Services;

// 前端 ↔ 宿主桥的请求 DTO（字段用 camelCase，NyxJson 反序列化）。
// status/action/schedule 等枚举既接受字符串（前端传）也接受数字（兼容）。

public sealed class DtoTodo
{
    public string? Id { get; set; }
    public string Title { get; set; } = "";
    public string? Description { get; set; }
    public DateTime? DueAt { get; set; }
    public TodoPriority Priority { get; set; } = TodoPriority.Normal;
    public TodoStatus? Status { get; set; }
    public string? AgentId { get; set; }
    public string? Tags { get; set; }
    public bool AutoRun { get; set; } = true;
}

public sealed class DtoNote
{
    public string? Id { get; set; }
    public string Content { get; set; } = "";
    public bool Pinned { get; set; }
    public string? Tags { get; set; }
}

public sealed class DtoTask
{
    public string? Id { get; set; }
    public string Name { get; set; } = "";
    public TaskActionKind Action { get; set; } = TaskActionKind.Reminder;
    public string? Payload { get; set; }
    public ScheduleKind Schedule { get; set; } = ScheduleKind.Once;
    public DateTime? RunAt { get; set; }
    public int IntervalMinutes { get; set; } = 60;
    public int TimeOfDayMinutes { get; set; } = 540;
    public int WeekDays { get; set; } = 127;
    public bool Enabled { get; set; } = true;
    public string? AgentId { get; set; }
}

public sealed class DtoSecret
{
    public string? WorkerBaseUrl { get; set; }
    public string? CloudAccountId { get; set; }
    public string? CloudDatabaseId { get; set; }
    public string? WorkerSharedSecret { get; set; }
    // 同步通道敏感项
    public string? LanPin { get; set; }
    public string? SelfHostedUrl { get; set; }
    public string? SelfHostedSecret { get; set; }
    public string? D1DirectApiToken { get; set; }
    public string? D1DirectAccount { get; set; }
    public string? D1DirectDbName { get; set; }
}
