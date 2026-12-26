using NyxWeave.Core;
using NyxWeave.Agents;
using NyxWeave.Storage;
using NyxWeave.Tests.Support;

namespace NyxWeave.Tests;

public class AutomationEngineTests
{
    private static (AutomationEngine, TempStore, FakeClock, RecordingNotifier, FakeCommandRunner) Build(
        AppSettings? settings = null, params IAgent[] agents)
    {
        var store = TempStore.Create("engine_" + Guid.NewGuid().ToString("N"));
        var clock = new FakeClock();
        var notifier = new RecordingNotifier();
        var runner = new FakeCommandRunner();
        var resolver = new SimpleResolver();
        foreach (var a in agents) resolver.Add(a);
        if (agents.Length > 0) resolver.Default = agents[0];
        var s = settings ?? Cfg.Default();
        var eng = new AutomationEngine(store.Provider, resolver, clock, notifier, runner, () => s);
        return (eng, store, clock, notifier, runner);
    }

    [Fact]
    public async Task Tick_Transitions_ToOverdue_And_Notifies()
    {
        var (eng, store, clock, notifier, _) = Build();
        var due = clock.Now.AddHours(-1);
        var t = new TodoItem { Title = "已迟到", DueAt = due, Status = TodoStatus.Pending };
        await store.Provider.UpsertTodoAsync(t);

        await eng.RunTickAsync();

        var reloaded = await store.Provider.GetTodoAsync(t.Id);
        Assert.Equal(TodoStatus.Overdue, reloaded!.Status);
        Assert.True(reloaded.OverdueReminded);
        Assert.Single(notifier.Overdue);
    }

    [Fact]
    public async Task Tick_Transitions_ToSoonDue_And_Notifies_Once()
    {
        var (eng, store, clock, notifier, _) = Build(Cfg.Default()); // lead 30
        var t = new TodoItem { Title = "快到期", DueAt = clock.Now.AddMinutes(10), Status = TodoStatus.Pending };
        await store.Provider.UpsertTodoAsync(t);

        await eng.RunTickAsync();
        Assert.Equal(TodoStatus.SoonDue, (await store.Provider.GetTodoAsync(t.Id))!.Status);
        Assert.Single(notifier.SoonDue);

        await eng.RunTickAsync(); // 第二次不应重复提醒
        Assert.Single(notifier.SoonDue);
    }

    [Fact]
    public async Task Tick_AutoDispatch_Success_MarksDone()
    {
        var (eng, store, clock, notifier, _) = Build(Cfg.Default(), new MockAgent("mock", mode: "success"));
        var t = new TodoItem { Title = "自动推进", DueAt = clock.Now.AddMinutes(-1), Status = TodoStatus.Pending, AgentId = "mock", AutoRun = true };
        await store.Provider.UpsertTodoAsync(t);

        await eng.RunTickAsync();

        var after = await store.Provider.GetTodoAsync(t.Id);
        Assert.Equal(TodoStatus.Done, after!.Status);
        Assert.NotNull(after.AgentResult);
        Assert.Single(notifier.AgentDone);
        Assert.True(after.AutoDispatched);
    }

    [Fact]
    public async Task Tick_AutoDispatch_Failure_KeepsPending_With_Error()
    {
        var (eng, store, clock, notifier, _) = Build(Cfg.Default(), new MockAgent("mock", mode: "fail"));
        var t = new TodoItem { Title = "会失败", DueAt = clock.Now.AddMinutes(-1), Status = TodoStatus.Pending, AgentId = "mock", AutoRun = true };
        await store.Provider.UpsertTodoAsync(t);

        await eng.RunTickAsync();

        var after = await store.Provider.GetTodoAsync(t.Id);
        Assert.Equal(TodoStatus.Pending, after!.Status);
        Assert.NotNull(after.LastError);
        Assert.Contains("mock", after.LastError!);
    }

    [Fact]
    public async Task Dispatch_BindsMissingAgent_NoCrash_MarksError()
    {
        // 绑定了不存在的 agent → 引擎应回退不崩溃，置 autoDispatched + LastError
        var (eng, store, _, notifier, _) = Build(Cfg.Default()); // 无 agent 注册
        var t = new TodoItem { Title = "无主任务", AgentId = "ghost", AutoRun = true, DueAt = DateTime.UtcNow.AddMinutes(-1) };
        await store.Provider.UpsertTodoAsync(t);
        var r = await eng.DispatchTodoAsync(t, "manual");
        Assert.Equal(AgentRunStatus.Unavailable, r.Status);
        var after = await store.Provider.GetTodoAsync(t.Id);
        Assert.NotNull(after!.LastError);
        Assert.NotEqual(TodoStatus.InProgress, after.Status);
    }

    [Fact]
    public async Task Tick_NoDoubleDispatch()
    {
        var agent = new CountingMock();
        var (eng, store, clock, notifier, _) = Build(Cfg.Default(), agent);
        var t = new TodoItem { Title = "只跑一次", DueAt = clock.Now.AddMinutes(-1), AgentId = "mock", AutoRun = true };
        await store.Provider.UpsertTodoAsync(t);

        await eng.RunTickAsync();
        await eng.RunTickAsync();
        await eng.RunTickAsync();
        Assert.Equal(1, agent.RunCount);
    }

    [Fact]
    public async Task Tick_Skips_Dispatch_When_AutoRunOff()
    {
        var agent = new CountingMock();
        var (eng, store, clock, _, _) = Build(Cfg.Default(), agent);
        var t = new TodoItem { Title = "不自动", DueAt = clock.Now.AddMinutes(-1), AgentId = "mock", AutoRun = false };
        await store.Provider.UpsertTodoAsync(t);
        await eng.RunTickAsync();
        Assert.Equal(0, agent.RunCount);
    }

    [Fact]
    public async Task Tick_Disables_AutoRun_Global()
    {
        var agent = new CountingMock();
        var s = Cfg.Default(); s.AgentAutoRunEnabled = false;
        var (eng, store, clock, _, _) = Build(s, agent);
        var t = new TodoItem { Title = "全局关", DueAt = clock.Now.AddMinutes(-1), AgentId = "mock", AutoRun = true };
        await store.Provider.UpsertTodoAsync(t);
        await eng.RunTickAsync();
        Assert.Equal(0, agent.RunCount);
    }

    [Fact]
    public async Task ScheduledTask_Reminder_Fires_And_Once_Stops()
    {
        var (eng, store, clock, notifier, _) = Build();
        var task = new ScheduledTaskItem { Name = "开会", Action = TaskActionKind.Reminder, Payload = "记得开会", Schedule = ScheduleKind.Once, RunAt = clock.Now, Enabled = true };
        await store.Provider.UpsertTaskAsync(task);

        clock.AdvanceSeconds(1);
        await eng.RunTickAsync();
        Assert.Single(notifier.Reminders);

        var re = (await store.Provider.ListTasksAsync()).First(x => x.Id == task.Id);
        Assert.True(re.LastRunAt.HasValue);
        Assert.Null(re.NextRunAt); // Once 不再排

        await eng.RunTickAsync();
        Assert.Single(notifier.Reminders); // 不会再触发
    }

    [Fact]
    public async Task ScheduledTask_AgentAction_RunsAgent()
    {
        var agent = new CountingMock();
        var (eng, store, clock, _, _) = Build(Cfg.Default(), agent);
        var task = new ScheduledTaskItem { Name = "AI 任务", Action = TaskActionKind.AgentTask, AgentId = "mock", Payload = "做点事", Schedule = ScheduleKind.Once, RunAt = clock.Now, Enabled = true };
        await store.Provider.UpsertTaskAsync(task);
        clock.AdvanceSeconds(1);
        await eng.RunTickAsync();
        Assert.Equal(1, agent.RunCount);
    }

    [Fact]
    public async Task ScheduledTask_RunScript_InvokesRunner()
    {
        var (eng, store, clock, _, runner) = Build();
        var task = new ScheduledTaskItem { Name = "脚本", Action = TaskActionKind.RunScript, Payload = "echo hi", Schedule = ScheduleKind.Once, RunAt = clock.Now, Enabled = true };
        await store.Provider.UpsertTaskAsync(task);
        clock.AdvanceSeconds(1);
        await eng.RunTickAsync();
        Assert.Contains("echo hi", runner.Scripts);
    }

    [Fact]
    public async Task DispatchTodoManual_ReturnsResult_And_MarksDone()
    {
        var (eng, store, _, notifier, _) = Build(Cfg.Default(), new MockAgent("mock", mode: "success"));
        var t = new TodoItem { Title = "手动跑", AgentId = "mock" };
        await store.Provider.UpsertTodoAsync(t);
        var r = await eng.DispatchTodoAsync(t, "manual");
        Assert.True(r.IsSuccess);
        Assert.Equal(TodoStatus.Done, (await store.Provider.GetTodoAsync(t.Id))!.Status);
    }

    private sealed class CountingMock : IAgent
    {
        public string Id => "mock";
        public string DisplayName => "Counting";
        public int RunCount;
        public Task<AgentProbeResult> ProbeAsync(CancellationToken ct = default) => Task.FromResult(AgentProbeResult.Ok("ok", true));
        public Task<AgentRunResult> RunAsync(AgentRequest request, CancellationToken ct = default)
        { RunCount++; return Task.FromResult(AgentRunResult.Success("done", 0)); }
    }
}
