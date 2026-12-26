namespace NyxWeave.Core;

/// <summary>
/// 自动化引擎：巡检待办超时/即将超时、到点自动交给 Agent 推进、执行定时任务。
/// 与 OS/UI 解耦：只依赖存储、Agent、时钟、通知器、命令执行器抽象，可被完整单测覆盖。
/// </summary>
public sealed class AutomationEngine
{
    private readonly IStorageProvider _storage;
    private readonly IAgentResolver _agents;
    private readonly IClock _clock;
    private readonly INotifier _notifier;
    private readonly ICommandRunner _runner;
    private readonly Func<AppSettings> _settings;

    public AutomationEngine(
        IStorageProvider storage,
        IAgentResolver agents,
        IClock clock,
        INotifier notifier,
        ICommandRunner runner,
        Func<AppSettings> settings)
    {
        _storage = storage;
        _agents = agents;
        _clock = clock;
        _notifier = notifier;
        _runner = runner;
        _settings = settings;
    }

    /// <summary>单次巡检。由宿主周期性调用（也可被前端“立即刷新”调用）。</summary>
    public async Task RunTickAsync(CancellationToken ct = default)
    {
        var s = _settings();
        var now = _clock.UtcNow;
        var changed = false;

        // ---------- 待办：时间态 + 自动推进 ----------
        IReadOnlyList<TodoItem> todos;
        try { todos = await _storage.ListTodosAsync(new TodoQuery { IncludeDeleted = false }, ct); }
        catch { todos = Array.Empty<TodoItem>(); }

        foreach (var todo in todos)
        {
            ct.ThrowIfCancellationRequested();

            // 进行中的任务这里只等 Agent 完成，不改其态
            if (todo.Status == TodoStatus.InProgress) continue;

            var eff = TodoStateMachine.EffectiveStatus(todo, now, s.ReminderLeadMinutes);
            if (eff != todo.Status)
            {
                todo.Status = eff;
                todo.Rev++;
                changed = true;
            }

            if (eff == TodoStatus.SoonDue && !todo.SoonReminded)
            {
                todo.SoonReminded = true; todo.Rev++; changed = true;
                _notifier.NotifyTodoSoonDue(todo);
            }
            else if (eff == TodoStatus.Pending && todo.SoonReminded)
            {
                // 时间回拨/编辑导致不再临近，复位提醒位
                todo.SoonReminded = false; changed = true;
            }

            if (eff == TodoStatus.Overdue && !todo.OverdueReminded)
            {
                todo.OverdueReminded = true; todo.Rev++; changed = true;
                _notifier.NotifyTodoOverdue(todo);
            }

            if (changed)
            {
                try { await _storage.UpsertTodoAsync(todo, ct); } catch { /* 单条失败不阻断巡检 */ }
                changed = false;
            }

            // 到点自动推进
            if (s.AgentAutoRunEnabled
                && todo.AutoRun
                && !todo.AutoDispatched
                && !string.IsNullOrWhiteSpace(todo.AgentId)
                && todo.DueAt is { } due && now >= due
                && todo.Status is TodoStatus.Pending or TodoStatus.SoonDue or TodoStatus.Overdue)
            {
                await DispatchTodoAsync(todo, source: "auto", ct);
            }
        }

        // ---------- 定时任务 ----------
        IReadOnlyList<ScheduledTaskItem> tasks;
        try { tasks = await _storage.ListTasksAsync(includeDisabled: true, ct); }
        catch { tasks = Array.Empty<ScheduledTaskItem>(); }

        foreach (var task in tasks)
        {
            ct.ThrowIfCancellationRequested();
            if (!task.Enabled) continue;

            // 一次性任务已跑过 → 不再重排
            if (task.Schedule == ScheduleKind.Once && task.LastRunAt.HasValue) continue;

            bool dirty = false;
            if (task.NextRunAt is null)
            {
                task.NextRunAt = ComputeNextRun(task, now);
                dirty = true;
            }
            if (task.NextRunAt is null)
            {
                try { await _storage.UpsertTaskAsync(task, ct); } catch { }
                continue;
            }

            if (now >= task.NextRunAt.Value)
            {
                await ExecuteTaskAsync(task, ct);
                task.LastRunAt = now;
                task.NextRunAt = task.Schedule == ScheduleKind.Once ? null : ComputeNextRun(task, now.AddSeconds(1));
                task.Rev++;
                try { await _storage.UpsertTaskAsync(task, ct); } catch { }
            }
            else if (dirty)
            {
                try { await _storage.UpsertTaskAsync(task, ct); } catch { }
            }
        }

        _notifier.SignalStateChanged();
    }

    /// <summary>
    /// 把一个待办交给其绑定的 Agent 执行，并维护状态：进行中 → 成功完成 / 失败标记。
    /// UI 的“立即执行”按钮与到点自动推进共用此入口。
    /// </summary>
    public async Task<AgentRunResult> DispatchTodoAsync(TodoItem todo, string source, CancellationToken ct = default)
    {
        var s = _settings();
        var agent = _agents.Resolve(todo.AgentId);
        if (agent is null)
        {
            todo.LastError = "未找到绑定的 Agent：" + (todo.AgentId ?? "(空)");
            todo.Rev++; todo.AutoDispatched = true;
            try { await _storage.UpsertTodoAsync(todo, ct); } catch { }
            _notifier.SignalStateChanged();
            return AgentRunResult.Unavailable(todo.LastError);
        }

        // 置“进行中”
        todo.Status = TodoStatus.InProgress;
        todo.Progress = -1;              // 不确定态（CLI 同步执行，跑完即成）
        todo.LastError = null;
        todo.LastSource = source;
        todo.AutoDispatched = true;
        todo.Rev++;
        try { await _storage.UpsertTodoAsync(todo, ct); } catch { }
        _notifier.SignalStateChanged();

        var prompt = BuildPrompt(todo);
        var req = new AgentRequest
        {
            Prompt = prompt,
            WorkDir = null,
            TimeoutSeconds = s.AgentTimeoutSeconds,
            Context = todo.Description,
        };

        AgentRunResult result = AgentRunResult.Fail("未执行", 0);
        var attempts = Math.Max(1, s.AgentRetryCount + 1);
        for (var i = 0; i < attempts; i++)
        {
            result = await SafeRunAsync(agent, req, ct);
            if (result.IsSuccess) break;
            if (ct.IsCancellationRequested) break;
        }

        if (result.IsSuccess)
        {
            todo.Status = TodoStatus.Done;
            todo.Progress = 100;
            todo.AgentResult = Truncate(result.OutputText, 8000);
            todo.AgentLog = Truncate(result.RawLog.Length > 0 ? result.RawLog : $"[exit={result.ExitCode}] {result.OutputText}", 8000);
            todo.LastError = null;
        }
        else
        {
            // 失败：回退未完成 + 记录错误（保留可重跑）
            todo.Status = TodoStatus.Pending;
            todo.Progress = -1;
            todo.LastError = Truncate($"{result.Status}: {FirstNonEmpty(result.ErrorText, result.OutputText)}", 1000);
            todo.AgentLog = Truncate(result.RawLog, 8000);
        }
        todo.Rev++;
        try { await _storage.UpsertTodoAsync(todo, ct); } catch { }
        _notifier.NotifyAgentFinished(todo, result);
        _notifier.SignalStateChanged();
        return result;
    }

    private async Task<AgentRunResult> SafeRunAsync(IAgent agent, AgentRequest req, CancellationToken ct)
    {
        try { return await agent.RunAsync(req, ct); }
        catch (OperationCanceledException) { return new AgentRunResult { Status = AgentRunStatus.Timeout, ErrorText = "执行被取消/超时" }; }
        catch (Exception ex) { return AgentRunResult.Fail("Agent 异常：" + ex.Message, 0); }
    }

    /// <summary>执行一个定时任务的副作用。</summary>
    public async Task ExecuteTaskAsync(ScheduledTaskItem task, CancellationToken ct = default)
    {
        switch (task.Action)
        {
            case TaskActionKind.Reminder:
                _notifier.NotifyReminder(task, string.IsNullOrWhiteSpace(task.Payload) ? task.Name : task.Payload);
                break;

            case TaskActionKind.RunScript:
            {
                var (ok, detail) = await _runner.RunScriptAsync(task.Payload, null, ct);
                task.LastError = ok ? null : Truncate(detail, 1000);
                break;
            }
            case TaskActionKind.LaunchProgram:
            {
                var (path, args) = SplitLaunch(task.Payload);
                var (ok, detail) = await _runner.LaunchProgramAsync(path, args, ct);
                task.LastError = ok ? null : Truncate(detail, 1000);
                break;
            }
            case TaskActionKind.AgentTask:
            {
                var agent = _agents.Resolve(task.AgentId);
                if (agent is null) { task.LastError = "AgentTask 未绑定可用 Agent"; break; }
                var req = new AgentRequest { Prompt = task.Payload, TimeoutSeconds = _settings().AgentTimeoutSeconds };
                var r = await SafeRunAsync(agent, req, ct);
                task.LastError = r.IsSuccess ? null : Truncate($"{r.Status}: {FirstNonEmpty(r.ErrorText, r.OutputText)}", 1000);
                break;
            }
        }
    }

    /// <summary>根据调度规则计算“下一次触发时间”（UTC）。无法再触发返回 null。</summary>
    public static DateTime? ComputeNextRun(ScheduledTaskItem task, DateTime fromUtc)
    {
        switch (task.Schedule)
        {
            case ScheduleKind.Once:
                return task.RunAt;

            case ScheduleKind.Interval:
            {
                var step = TimeSpan.FromMinutes(Math.Max(1, task.IntervalMinutes));
                var anchor = task.LastRunAt ?? task.RunAt ?? fromUtc;
                if (anchor <= fromUtc)
                {
                    var elapsed = fromUtc - anchor;
                    var k = (long)(elapsed / step) + 1;
                    return anchor + step * k;
                }
                return anchor;
            }

            case ScheduleKind.Daily:
            {
                var tod = ClampMinutes(task.TimeOfDayMinutes);
                var today = fromUtc.Date.AddMinutes(tod);
                if (today <= fromUtc) today = today.AddDays(1);
                return today;
            }

            case ScheduleKind.Weekly:
            {
                var tod = ClampMinutes(task.TimeOfDayMinutes);
                var mask = task.WeekDaysMask == 0 ? 0b1111111 : task.WeekDaysMask;
                for (var i = 0; i <= 7; i++)
                {
                    var day = fromUtc.Date.AddDays(i);
                    int dow = (int)day.DayOfWeek; // 0=Sun
                    if ((mask & (1 << dow)) == 0) continue;
                    var candidate = day.AddMinutes(tod);
                    if (candidate > fromUtc) return candidate;
                }
                return fromUtc.AddDays(1);
            }

            default:
                return null;
        }
    }

    private static int ClampMinutes(int m) => Math.Clamp(m, 0, 24 * 60 - 1);

    private static string BuildPrompt(TodoItem t)
    {
        var sb = new System.Text.StringBuilder();
        sb.Append("请推进并完成以下待办：\n");
        sb.Append("标题：").Append(t.Title).Append('\n');
        if (!string.IsNullOrWhiteSpace(t.Description)) sb.Append("描述：").Append(t.Description).Append('\n');
        if (t.DueAt is { } d) sb.Append("截止时间(UTC)：").Append(d.ToString("O")).Append('\n');
        sb.Append("优先级：").Append(t.Priority).Append('\n');
        sb.Append("请给出明确的处理结果与要点。");
        return sb.ToString();
    }

    private static (string path, string? args) SplitLaunch(string payload)
    {
        if (string.IsNullOrWhiteSpace(payload)) return ("", null);
        var p = payload.Trim();
        if (p.StartsWith("\""))
        {
            var close = p.IndexOf('"', 1);
            if (close > 1)
                return (p[1..close], close + 1 < p.Length ? p[(close + 1)..].Trim() : null);
        }
        var sp = p.IndexOf(' ');
        return sp < 0 ? (p, null) : (p[..sp], p[(sp + 1)..]);
    }

    private static string FirstNonEmpty(params string?[] xs)
    {
        foreach (var x in xs) if (!string.IsNullOrWhiteSpace(x)) return x!;
        return "";
    }

    private static string Truncate(string? s, int max) => string.IsNullOrEmpty(s) ? "" : (s.Length <= max ? s : s[..max] + "…");
}
