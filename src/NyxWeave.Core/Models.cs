using System.Text.Json.Serialization;

namespace NyxWeave.Core;

/// <summary>
/// 所有持久化实体的公共基类。
/// <para>Id 为客户端生成的 GUID：本地与云端使用同一 Id，便于双写与去重。</para>
/// </summary>
public abstract class EntityBase
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    [JsonPropertyName("createdAt")]
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    [JsonPropertyName("updatedAt")]
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>每次业务写入自增，用于双写冲突时“新者胜”与前端增量渲染指纹。</summary>
    [JsonPropertyName("rev")]
    public long Rev { get; set; } = 1;

    /// <summary>软删除标记：双写/同步场景下删除需要墓碑记录才能传播到对端。</summary>
    [JsonPropertyName("deleted")]
    public bool Deleted { get; set; }

    /// <summary>标记本条最近一次由谁推进（UI 手工 / AI 引擎），仅用于日志与展示。</summary>
    [JsonPropertyName("lastSource")]
    public string? LastSource { get; set; }
}

/// <summary>待办事项（核心实体）。</summary>
public sealed class TodoItem : EntityBase
{
    [JsonPropertyName("title")]
    public string Title { get; set; } = "";

    [JsonPropertyName("description")]
    public string Description { get; set; } = "";

    /// <summary>截止时间；null 表示无截止。</summary>
    [JsonPropertyName("dueAt")]
    public DateTime? DueAt { get; set; }

    [JsonPropertyName("priority")]
    public TodoPriority Priority { get; set; } = TodoPriority.Normal;

    [JsonPropertyName("status")]
    public TodoStatus Status { get; set; } = TodoStatus.Pending;

    /// <summary>绑定的 AI Agent Id；为空表示不自动推进。</summary>
    [JsonPropertyName("agentId")]
    public string? AgentId { get; set; }

    /// <summary>是否允许引擎在该任务到点时自动交给 Agent 执行。</summary>
    [JsonPropertyName("autoRun")]
    public bool AutoRun { get; set; } = true;

    /// <summary>Agent 执行结果 / 结论。</summary>
    [JsonPropertyName("agentResult")]
    public string? AgentResult { get; set; }

    /// <summary>Agent 执行日志（stdout/stderr/退出码摘要）。</summary>
    [JsonPropertyName("agentLog")]
    public string? AgentLog { get; set; }

    /// <summary>最近一次执行失败信息；null 表示无错误。</summary>
    [JsonPropertyName("lastError")]
    public string? LastError { get; set; }

    /// <summary>进行中的进度提示（0..100，-1 表示不确定）。</summary>
    [JsonPropertyName("progress")]
    public int Progress { get; set; } = -1;

    /// <summary>标签，逗号分隔，便于筛选。</summary>
    [JsonPropertyName("tags")]
    public string Tags { get; set; } = "";

    /// <summary>是否已提醒过“即将超时”，避免重复弹窗。</summary>
    [JsonPropertyName("soonReminded")]
    public bool SoonReminded { get; set; }

    /// <summary>是否已提醒过“已超时”，避免重复弹窗。</summary>
    [JsonPropertyName("overdueReminded")]
    public bool OverdueReminded { get; set; }

    /// <summary>是否已因到点触发过自动执行，避免重复派发。</summary>
    [JsonPropertyName("autoDispatched")]
    public bool AutoDispatched { get; set; }

    public TodoItem Clone() => (TodoItem)MemberwiseClone();
}

/// <summary>便签。</summary>
public sealed class NoteItem : EntityBase
{
    [JsonPropertyName("content")]
    public string Content { get; set; } = "";

    [JsonPropertyName("color")]
    public string Color { get; set; } = "default";

    [JsonPropertyName("pinned")]
    public bool Pinned { get; set; }

    [JsonPropertyName("tags")]
    public string Tags { get; set; } = "";

    public NoteItem Clone() => (NoteItem)MemberwiseClone();
}

/// <summary>剪贴板历史条目。文本存内联，图片/文件存路径或哈希引用。</summary>
public sealed class ClipboardEntry : EntityBase
{
    [JsonPropertyName("kind")]
    public ClipboardKind Kind { get; set; } = ClipboardKind.Text;

    /// <summary>文本内容（Kind=Text/File 时有效）。图片不内联存二进制，避免 DB 膨胀。</summary>
    [JsonPropertyName("text")]
    public string? Text { get; set; }

    /// <summary>内容哈希，用于去重（连续复制同一内容不重复入库）。</summary>
    [JsonPropertyName("hash")]
    public string? Hash { get; set; }

    /// <summary>图片条目在本地缓存目录中的文件路径。</summary>
    [JsonPropertyName("imagePath")]
    public string? ImagePath { get; set; }

    /// <summary>预览文本（图片可放尺寸/文件名等）。</summary>
    [JsonPropertyName("preview")]
    public string? Preview { get; set; }

    /// <summary>纯展示次数/复制次数。</summary>
    [JsonPropertyName("useCount")]
    public int UseCount { get; set; }

    public ClipboardEntry Clone() => (ClipboardEntry)MemberwiseClone();
}

/// <summary>定时任务。</summary>
public sealed class ScheduledTaskItem : EntityBase
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("action")]
    public TaskActionKind Action { get; set; } = TaskActionKind.Reminder;

    /// <summary>负载：提醒文本 / 脚本内容 / 程序路径 / Agent 提示词。</summary>
    [JsonPropertyName("payload")]
    public string Payload { get; set; } = "";

    [JsonPropertyName("schedule")]
    public ScheduleKind Schedule { get; set; } = ScheduleKind.Once;

    /// <summary>一次性或首次触发时间（UTC）。</summary>
    [JsonPropertyName("runAt")]
    public DateTime? RunAt { get; set; }

    /// <summary>间隔（分钟），Interval 调度使用。</summary>
    [JsonPropertyName("intervalMinutes")]
    public int IntervalMinutes { get; set; } = 60;

    /// <summary>Daily/Weekly 的“当天分钟数”(0..1439)。</summary>
    [JsonPropertyName("timeOfDayMinutes")]
    public int TimeOfDayMinutes { get; set; } = 9 * 60;

    /// <summary>Weekly 的星期位掩码：bit0=周日 ... bit6=周六。</summary>
    [JsonPropertyName("weekDays")]
    public int WeekDaysMask { get; set; } = 0b1111111;

    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; } = true;

    [JsonPropertyName("lastRunAt")]
    public DateTime? LastRunAt { get; set; }

    /// <summary>下次应触发时间（UTC），由引擎计算，可空表示不再触发。</summary>
    [JsonPropertyName("nextRunAt")]
    public DateTime? NextRunAt { get; set; }

    /// <summary>关联的待办 Id（“截止时间生成提醒”场景）。</summary>
    [JsonPropertyName("linkedTodoId")]
    public string? LinkedTodoId { get; set; }

    /// <summary>AgentTask 时绑定的 Agent。</summary>
    [JsonPropertyName("agentId")]
    public string? AgentId { get; set; }

    /// <summary>执行失败信息。</summary>
    [JsonPropertyName("lastError")]
    public string? LastError { get; set; }

    public ScheduledTaskItem Clone() => (ScheduledTaskItem)MemberwiseClone();
}
