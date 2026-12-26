namespace NyxWeave.Core;

/// <summary>待办状态机：未完成 / 进行中(AI工作中) / 已完成 / 已超时 / 即将超时。</summary>
public enum TodoStatus
{
    /// <summary>未完成，等待手动或自动推进。</summary>
    Pending = 0,
    /// <summary>进行中：AI Agent 正在工作，需明确视觉标识与进度反馈。</summary>
    InProgress = 1,
    /// <summary>已完成。</summary>
    Done = 2,
    /// <summary>已超时：当前时间超过截止时间且尚未完成。</summary>
    Overdue = 3,
    /// <summary>即将超时：当前时间进入截止时间的提前量窗口内。</summary>
    SoonDue = 4,
}

public enum TodoPriority
{
    Low = 0,
    Normal = 1,
    High = 2,
    Urgent = 3,
}

/// <summary>存储模式：仅本地 / 仅云端 / 本地优先 + 云端双写备份。</summary>
public enum StorageMode
{
    LocalOnly = 0,
    CloudOnly = 1,
    LocalFirstDualWrite = 2,
}

public enum ClipboardKind
{
    Text = 0,
    Image = 1,
    File = 2,
}

/// <summary>定时任务的执行动作类型。</summary>
public enum TaskActionKind
{
    /// <summary>到点仅提醒（弹窗/通知）。</summary>
    Reminder = 0,
    /// <summary>执行本地脚本（PowerShell/Batch 等）。</summary>
    RunScript = 1,
    /// <summary>启动一个程序。</summary>
    LaunchProgram = 2,
    /// <summary>触发一个 AI 任务（交给绑定的 Agent 执行）。</summary>
    AgentTask = 3,
}

/// <summary>定时任务的调度方式。</summary>
public enum ScheduleKind
{
    /// <summary>一次性，在指定时间点触发。</summary>
    Once = 0,
    /// <summary>每隔固定间隔重复。</summary>
    Interval = 1,
    /// <summary>每天固定时刻重复。</summary>
    Daily = 2,
    /// <summary>每周固定星期几 + 时刻重复。</summary>
    Weekly = 3,
}

/// <summary>Agent 一次执行的结果状态。</summary>
public enum AgentRunStatus
{
    Success = 0,
    Failure = 1,
    /// <summary>超时：被引擎按超时策略中止。</summary>
    Timeout = 2,
    /// <summary>不可用：Agent 未安装 / 未登录 / 无法启动。</summary>
    Unavailable = 3,
}
