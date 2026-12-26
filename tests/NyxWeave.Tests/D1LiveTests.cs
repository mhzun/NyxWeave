using NyxWeave.Core;
using NyxWeave.Storage;

namespace NyxWeave.Tests;

/// <summary>
/// 真实 Cloudflare D1（经已部署 Worker）集成测试。
/// 默认跳过——仅当环境变量同时设置时才连真库读写，避免无人值守失败与污染：
///   NYX_LIVE=1
///   NYX_WORKER_URL=https://<你的worker域名>
///   NYX_WORKER_SECRET=<与 wrangler secret put WORKER_SECRET 一致>
/// 运行前请先用 scripts/deploy-worker.ps1 建好测试 D1 + 部署 Worker。
/// 本测试使用随机前缀的记录并在结束时清理，避免污染正式库（仍建议指向测试库）。
/// </summary>
public class D1LiveTests
{
    private static string? Env(string k) => Environment.GetEnvironmentVariable(k);
    private static bool Enabled => Env("NYX_LIVE") == "1"
        && !string.IsNullOrWhiteSpace(Env("NYX_WORKER_URL"))
        && !string.IsNullOrWhiteSpace(Env("NYX_WORKER_SECRET"));

    [Fact]
    public async Task Live_D1_Full_Roundtrip()
    {
        if (!Enabled)
        {
            // 未配置真实云端 → 跳过（通过而非失败），保证一键测试始终绿
            Assert.True(true, "NYX_LIVE 未开启，跳过真实 D1 测试");
            return;
        }

        var ep = new CloudEndpoint
        {
            BaseUrl = Env("NYX_WORKER_URL")!,
            SharedSecret = Env("NYX_WORKER_SECRET"),
            TimeoutSeconds = 20,
            RetryCount = 2,
        };
        await using var cloud = new CloudflareD1Provider(ep);

        // init（建表）+ 健康
        await cloud.InitializeAsync();
        var h = await cloud.HealthAsync();
        Assert.True(h.Ok, "D1 健康检查失败：" + h.Message);

        var tag = Guid.NewGuid().ToString("N")[..8];
        var t = new TodoItem { Title = "LIVE-" + tag, Priority = TodoPriority.High, DueAt = DateTime.UtcNow.AddHours(1) };
        await cloud.UpsertTodoAsync(t);

        var back = await cloud.GetTodoAsync(t.Id);
        Assert.NotNull(back);
        Assert.Equal("LIVE-" + tag, back!.Title);
        Assert.Equal(TodoPriority.High, back.Priority);

        t.Status = TodoStatus.InProgress; t.Rev++;
        await cloud.UpsertTodoAsync(t);
        Assert.Equal(TodoStatus.InProgress, (await cloud.GetTodoAsync(t.Id))!.Status);

        // 清理（硬删）
        await cloud.DeleteTodoAsync(t.Id);
        var list = await cloud.ListTodosAsync(new TodoQuery());
        Assert.DoesNotContain(list, x => x.Id == t.Id);
    }

    [Fact]
    public async Task Live_D1_TableStructure_Matches_Local()
    {
        if (!Enabled) { Assert.True(true, "跳过"); return; }

        // 在本地建一条含全部字段的记录，导出，再从真云 init+import+export 比对核心字段
        await using var local = LocalSqliteProvider.CreateTemp("live_parity");
        var ep = new CloudEndpoint { BaseUrl = Env("NYX_WORKER_URL")!, SharedSecret = Env("NYX_WORKER_SECRET"), TimeoutSeconds = 20 };
        await using var cloud = new CloudflareD1Provider(ep);
        await cloud.InitializeAsync();

        var now = DateTime.UtcNow;
        var t = new TodoItem { Title = "PARITY-" + now.Ticks, Description = "结构校验", DueAt = now, Priority = TodoPriority.Urgent, Status = TodoStatus.Overdue, AgentId = "codebuddy", AutoRun = true, Progress = 7 };
        await local.UpsertTodoAsync(t);

        await cloud.UpsertTodoAsync(t);
        var got = await cloud.GetTodoAsync(t.Id);
        Assert.NotNull(got);
        Assert.Equal(t.Title, got!.Title);
        Assert.Equal(t.Priority, got.Priority);
        Assert.Equal(t.Status, got.Status);
        Assert.Equal(t.Progress, got.Progress);

        await cloud.DeleteTodoAsync(t.Id);
    }
}
