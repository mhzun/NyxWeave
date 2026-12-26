using NyxWeave.Core;
using NyxWeave.Storage;

namespace NyxWeave.Tests.Support;

/// <summary>隔离的临时文件 SQLite provider（Dispose 时删库）。</summary>
public sealed class TempStore : IAsyncDisposable
{
    public string Path { get; }
    public LocalSqliteProvider Provider { get; }

    public TempStore(string? tag = null)
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"nyx_{tag ?? Guid.NewGuid().ToString("N")}.db");
        Provider = new LocalSqliteProvider(Path);
    }

    public static TempStore Create(string? tag = null) => new(tag);

    public async ValueTask DisposeAsync()
    {
        await Provider.DisposeAsync();
        foreach (var suffix in new[] { "", "-wal", "-shm", "-journal" })
        {
            try { var f = Path + suffix; if (File.Exists(f)) File.Delete(f); } catch { }
        }
    }
}

/// <summary>可控假时钟。</summary>
public sealed class FakeClock : IClock
{
    public DateTime Now { get; set; } = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    public DateTime UtcNow => Now;
    public void AdvanceMinutes(double m) => Now = Now.AddMinutes(m);
    public void AdvanceSeconds(double s) => Now = Now.AddSeconds(s);
}

/// <summary>记录通知的 INotifier。</summary>
public sealed class RecordingNotifier : INotifier
{
    public List<TodoItem> SoonDue = new();
    public List<TodoItem> Overdue = new();
    public List<(ScheduledTaskItem, string)> Reminders = new();
    public List<(TodoItem, AgentRunResult)> AgentDone = new();
    public int StateSignals;

    public void NotifyTodoSoonDue(TodoItem item) => SoonDue.Add(item);
    public void NotifyTodoOverdue(TodoItem item) => Overdue.Add(item);
    public void NotifyReminder(ScheduledTaskItem task, string message) => Reminders.Add((task, message));
    public void NotifyAgentFinished(TodoItem item, AgentRunResult result) => AgentDone.Add((item, result));
    public void SignalStateChanged() => StateSignals++;
}

/// <summary>进程命令执行器桩。</summary>
public sealed class FakeCommandRunner : ICommandRunner
{
    public List<string> Scripts = new();
    public List<string> Launches = new();
    public bool ScriptResult = true;

    public Task<(bool ok, string detail)> RunScriptAsync(string content, string? workDir, CancellationToken ct)
    { Scripts.Add(content); return Task.FromResult((ScriptResult, "stub")); }
    public Task<(bool ok, string detail)> LaunchProgramAsync(string path, string? args, CancellationToken ct)
    { Launches.Add(path + " " + args); return Task.FromResult((true, "stub")); }
}

/// <summary>简单 Agent 解析器桩。</summary>
public sealed class SimpleResolver : IAgentResolver
{
    private readonly Dictionary<string, IAgent> _d = new(StringComparer.OrdinalIgnoreCase);
    public IAgent? Default;
    public SimpleResolver Add(IAgent a) { _d[a.Id] = a; return this; }
    public IAgent? Resolve(string? agentId)
    {
        if (string.IsNullOrWhiteSpace(agentId)) return Default;
        return _d.TryGetValue(agentId, out var a) ? a : Default;
    }
    public IReadOnlyList<IAgent> All() => _d.Values.ToList();
}

/// <summary>默认 AppSettings 测试工厂。</summary>
public static class Cfg
{
    public static AppSettings Default(StorageMode mode = StorageMode.LocalOnly) => new()
    {
        StorageMode = mode,
        ReminderLeadMinutes = 30,
        AgentAutoRunEnabled = true,
        CloudFallbackToLocal = true,
        SchedulerIntervalSeconds = 15,
    };
}
