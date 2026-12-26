using System.Net;
using System.Text;
using NyxWeave.Core;
using NyxWeave.Storage;
using NyxWeave.Tests.Support;

namespace NyxWeave.Tests;

public class CloudContractTests
{
    private static CloudEndpoint Ep(string secret = "s3cr3t") => new()
    {
        BaseUrl = "https://nyx.example.workers.dev",
        SharedSecret = secret,
        TimeoutSeconds = 8,
        RetryCount = 1,
    };

    private static (CloudflareD1Provider, FakeWorkerHandler) BuildInProc(TempStore store, string secret = "s3cr3t")
    {
        var backend = new WorkerBackend(store.Provider);
        var handler = new FakeWorkerHandler(backend, secret);
        var http = new HttpClient(handler);
        var provider = new CloudflareD1Provider(Ep(secret), new WorkerClient(Ep(secret), http));
        return (provider, handler);
    }

    [Fact]
    public async Task Cloud_Todo_CRUD_And_Filter()
    {
        await using var store = TempStore.Create("cloud1");
        var (cloud, _) = BuildInProc(store);

        var t = new TodoItem { Title = "云端待办", Priority = TodoPriority.Urgent, DueAt = DateTime.UtcNow.AddMinutes(5) };
        await cloud.UpsertTodoAsync(t);
        var got = await cloud.GetTodoAsync(t.Id);
        Assert.NotNull(got);
        Assert.Equal("云端待办", got!.Title);
        Assert.Equal(TodoPriority.Urgent, got.Priority);

        await cloud.UpsertTodoAsync(new TodoItem { Title = "已完成", Status = TodoStatus.Done });
        var open = await cloud.ListTodosAsync(new TodoQuery { Statuses = new[] { TodoStatus.Pending } });
        Assert.Contains(open, x => x.Id == t.Id);
        Assert.DoesNotContain(open, x => x.Title == "已完成");

        Assert.True(await cloud.DeleteTodoAsync(t.Id));
        Assert.DoesNotContain(await cloud.ListTodosAsync(new TodoQuery()), x => x.Id == t.Id);
    }

    [Fact]
    public async Task Cloud_Notes_Clipboard_Tasks()
    {
        await using var store = TempStore.Create("cloud2");
        var (cloud, _) = BuildInProc(store);

        await cloud.UpsertNoteAsync(new NoteItem { Content = "云端便签", Pinned = true });
        Assert.Single(await cloud.ListNotesAsync());

        await cloud.AddClipboardAsync(new ClipboardEntry { Text = "clip" });
        await cloud.AddClipboardAsync(new ClipboardEntry { Text = "clip2" });
        Assert.Equal(2, (await cloud.ListClipboardAsync()).Count);
        await cloud.ClearClipboardAsync();
        Assert.Empty(await cloud.ListClipboardAsync());

        await cloud.UpsertTaskAsync(new ScheduledTaskItem { Name = "cloud task" });
        Assert.Single(await cloud.ListTasksAsync());
    }

    [Fact]
    public async Task Cloud_And_Local_Have_Same_TableStructure()
    {
        // 两端表结构一致校验：把同一条数据写云端(背后是同一 Schema 的 SQLite)，再导出本地比对列集
        await using var store = TempStore.Create("parity");
        var (cloud, _) = BuildInProc(store);
        var t = new TodoItem { Title = "P", Description = "D", DueAt = new DateTime(2030, 1, 1, 0, 0, 0, DateTimeKind.Utc), Status = TodoStatus.SoonDue, AgentId = "a", Priority = TodoPriority.High };
        await cloud.UpsertTodoAsync(t);

        // 直接从 store 的 SQLite（即 Worker 后端）导出，应完整还原字段
        var back = await store.Provider.GetTodoAsync(t.Id);
        Assert.NotNull(back);
        Assert.Equal(t.Title, back!.Title);
        Assert.Equal(t.Status, back.Status);
        Assert.Equal(t.Priority, back.Priority);
        Assert.Equal(t.DueAt!.Value.ToString("O"), back.DueAt!.Value.ToString("O"));
        Assert.Equal(t.AgentId, back.AgentId);

        // 校验真实建表 SQL 列与实体字段对应（schema 一致性证据）
        Assert.Contains("due_at", Schema.CreateTodos);
        Assert.Contains("agent_id", Schema.CreateTodos);
        Assert.Contains("overdue_reminded", Schema.CreateTodos);
    }

    [Fact]
    public async Task Cloud_BadSecret_Throws_WorkerException()
    {
        await using var store = TempStore.Create("sec");
        var backend = new WorkerBackend(store.Provider);
        var handler = new FakeWorkerHandler(backend, requiredSecret: "right");
        var ep = Ep("wrong");
        var cloud = new CloudflareD1Provider(ep, new WorkerClient(ep, new HttpClient(handler)));
        await Assert.ThrowsAsync<WorkerException>(() => cloud.UpsertTodoAsync(new TodoItem { Title = "x" }));
    }

    [Fact]
    public async Task Cloud_TransientFailure_RetriesThenThrows()
    {
        await using var store = TempStore.Create("transient");
        var (cloud, handler) = BuildInProc(store);
        handler.Failure = FakeWorkerFailure.Unavailable503;

        // 读操作：503 是瞬时错误 → 客户端重试后抛出，标记 Transient=true
        WorkerException? caught = null;
        try { await cloud.ListTodosAsync(new TodoQuery()); } catch (WorkerException we) { caught = we; }
        Assert.NotNull(caught);
        Assert.True(caught!.Transient);

        // 健康检查按设计吞异常，返回不健康状态而非抛出
        var h = await cloud.HealthAsync();
        Assert.False(h.Ok);
    }

    [Fact]
    public async Task Cloud_RetryThenSuccess()
    {
        // 前 1 次 503（在 RetryCount=1 的重试预算内）→ 第 2 次成功，操作应正常完成
        await using var store = TempStore.Create("retryok");
        var (cloud, handler) = BuildInProc(store); // Ep RetryCount=1
        handler.FailFirstCount = 1;

        var t = new TodoItem { Title = "重试后成功" };
        await cloud.UpsertTodoAsync(t); // 第一次 init/请求可能 503，重试成功
        var back = await cloud.GetTodoAsync(t.Id);
        Assert.NotNull(back);
        Assert.Equal("重试后成功", back!.Title);
    }

    [Fact]
    public async Task Cloud_ProtocolError_Throws()
    {
        await using var store = TempStore.Create("proto");
        var (cloud, handler) = BuildInProc(store);
        handler.Failure = FakeWorkerFailure.ProtocolError;
        var ex = await Assert.ThrowsAsync<WorkerException>(() => cloud.UpsertTodoAsync(new TodoItem { Title = "x" }));
        Assert.False(ex.Transient);
    }

    // ---- 真 Socket 端到端（HttpListener 假 Worker）----
    [Fact]
    public async Task Cloud_Socket_EndToEnd()
    {
        await using var store = TempStore.Create("sock");
        var backend = new WorkerBackend(store.Provider);
        await using var server = new FakeWorkerServer(backend, "socketsecret");
        server.Start();

        var ep = new CloudEndpoint { BaseUrl = server.BaseUrl, SharedSecret = "socketsecret", TimeoutSeconds = 8, RetryCount = 1 };
        await using var cloud = new CloudflareD1Provider(ep);

        var h = await cloud.HealthAsync();
        Assert.True(h.Ok);

        var t = new TodoItem { Title = "通过真 Socket 写入", Priority = TodoPriority.Normal };
        await cloud.UpsertTodoAsync(t);
        var read = await cloud.GetTodoAsync(t.Id);
        Assert.NotNull(read);
        Assert.Equal("通过真 Socket 写入", read!.Title);
        Assert.Contains(await cloud.ListTodosAsync(new TodoQuery()), x => x.Id == t.Id);

        // 后端 SQLite 也确有该行（证明两端数据落地一致）
        Assert.NotNull(await store.Provider.GetTodoAsync(t.Id));
    }

    [Fact]
    public async Task Cloud_Socket_WrongSecret_Fails()
    {
        await using var store = TempStore.Create("sock2");
        var backend = new WorkerBackend(store.Provider);
        await using var server = new FakeWorkerServer(backend, "good");
        server.Start();
        var ep = new CloudEndpoint { BaseUrl = server.BaseUrl, SharedSecret = "bad", TimeoutSeconds = 8, RetryCount = 0 };
        await using var cloud = new CloudflareD1Provider(ep);
        await Assert.ThrowsAsync<WorkerException>(() => cloud.UpsertTodoAsync(new TodoItem { Title = "x" }));
    }
}
