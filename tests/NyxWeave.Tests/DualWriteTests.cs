using NyxWeave.Core;
using NyxWeave.Storage;
using NyxWeave.Tests.Support;

namespace NyxWeave.Tests;

public class DualWriteTests
{
    private static CloudflareD1Provider MakeCloud(TempStore store, FakeWorkerHandler handler, out FakeWorkerHandler h)
    {
        var backend = new WorkerBackend(store.Provider);
        h = new FakeWorkerHandler(backend);
        var ep = new CloudEndpoint { BaseUrl = "https://x.test", SharedSecret = null, TimeoutSeconds = 5, RetryCount = 0 };
        return new CloudflareD1Provider(ep, new WorkerClient(ep, new HttpClient(h)));
    }

    [Fact]
    public async Task LocalOnly_Writes_Only_Local()
    {
        await using var local = TempStore.Create("dw_local1");
        var settings = Cfg.Default(StorageMode.LocalOnly);
        await using var dw = new DualWriteProvider(local.Provider, cloud: null, () => settings);

        await dw.UpsertTodoAsync(new TodoItem { Title = "本地" });
        Assert.Single(await dw.ListTodosAsync(new TodoQuery()));
        Assert.Single(await local.Provider.ListTodosAsync(new TodoQuery()));
    }

    [Fact]
    public async Task DualWrite_CloudDown_LocalStillSucceeds()
    {
        await using var local = TempStore.Create("dw_local2");
        await using var cloudStore = TempStore.Create("dw_cloud2");
        var settings = Cfg.Default(StorageMode.LocalFirstDualWrite);
        var cloud = MakeCloud(cloudStore, new FakeWorkerHandler(new WorkerBackend(cloudStore.Provider)), out var handler);
        await using var dw = new DualWriteProvider(local.Provider, cloud, () => settings);

        handler.Failure = FakeWorkerFailure.Unavailable503; // 云端整体不可用
        var t = new TodoItem { Title = "双写但云挂" };
        await dw.UpsertTodoAsync(t); // 不应抛异常

        // 本地已存
        Assert.NotNull(await local.Provider.GetTodoAsync(t.Id));
        // 读取走本地
        Assert.Contains(await dw.ListTodosAsync(new TodoQuery()), x => x.Id == t.Id);
    }

    [Fact]
    public async Task DualWrite_BothGet_WhenCloudUp()
    {
        await using var local = TempStore.Create("dw_local3");
        await using var cloudStore = TempStore.Create("dw_cloud3");
        var settings = Cfg.Default(StorageMode.LocalFirstDualWrite);
        var cloud = MakeCloud(cloudStore, new FakeWorkerHandler(new WorkerBackend(cloudStore.Provider)), out _);
        await using var dw = new DualWriteProvider(local.Provider, cloud, () => settings);

        var t = new TodoItem { Title = "双写都成功", Description = "X" };
        await dw.UpsertTodoAsync(t);
        Assert.NotNull(await local.Provider.GetTodoAsync(t.Id));
        Assert.NotNull(await cloudStore.Provider.GetTodoAsync(t.Id));
    }

    [Fact]
    public async Task CloudOnly_Uses_Cloud_WhenUp()
    {
        await using var local = TempStore.Create("dw_local4");
        await using var cloudStore = TempStore.Create("dw_cloud4");
        var settings = Cfg.Default(StorageMode.CloudOnly);
        var cloud = MakeCloud(cloudStore, new FakeWorkerHandler(new WorkerBackend(cloudStore.Provider)), out _);
        await using var dw = new DualWriteProvider(local.Provider, cloud, () => settings);

        var t = new TodoItem { Title = "仅云" };
        await dw.UpsertTodoAsync(t);
        Assert.NotNull(await cloudStore.Provider.GetTodoAsync(t.Id));
        // 本地不写
        Assert.Null(await local.Provider.GetTodoAsync(t.Id));
    }

    [Fact]
    public async Task CloudOnly_FallbackToLocal_WhenCloudDown()
    {
        await using var local = TempStore.Create("dw_local5");
        await using var cloudStore = TempStore.Create("dw_cloud5");
        var settings = Cfg.Default(StorageMode.CloudOnly);
        settings.CloudFallbackToLocal = true;
        var cloud = MakeCloud(cloudStore, new FakeWorkerHandler(new WorkerBackend(cloudStore.Provider)), out var handler);
        await using var dw = new DualWriteProvider(local.Provider, cloud, () => settings);

        handler.Failure = FakeWorkerFailure.Unavailable503; // 云不可用 → 降级本地
        var t = new TodoItem { Title = "云挂降级" };
        await dw.UpsertTodoAsync(t);
        Assert.NotNull(await local.Provider.GetTodoAsync(t.Id));
        var read = await dw.GetTodoAsync(t.Id); // 读也降级本地
        Assert.NotNull(read);
        Assert.Equal("云挂降级", read!.Title);
    }

    [Fact]
    public async Task ModeSwitch_AtRuntime()
    {
        await using var local = TempStore.Create("dw_local6");
        await using var cloudStore = TempStore.Create("dw_cloud6");
        var settings = Cfg.Default(StorageMode.LocalOnly);
        var cloud = MakeCloud(cloudStore, new FakeWorkerHandler(new WorkerBackend(cloudStore.Provider)), out _);
        await using var dw = new DualWriteProvider(local.Provider, cloud, () => settings);

        await dw.UpsertTodoAsync(new TodoItem { Title = "仅本地时建" });
        Assert.Null(await cloudStore.Provider.GetTodoAsync((await dw.ListTodosAsync(new TodoQuery()))[0].Id));

        settings.StorageMode = StorageMode.LocalFirstDualWrite; // 切到双写
        var t2 = new TodoItem { Title = "双写后建" };
        await dw.UpsertTodoAsync(t2);
        Assert.NotNull(await cloudStore.Provider.GetTodoAsync(t2.Id));
    }

    [Fact]
    public async Task Health_Modes()
    {
        await using var local = TempStore.Create("dw_local7");
        var settings = Cfg.Default(StorageMode.LocalOnly);
        await using var dw = new DualWriteProvider(local.Provider, null, () => settings);
        var h = await dw.HealthAsync();
        Assert.True(h.Ok);
        Assert.Equal("local", h.Provider);
    }
}
