using NyxWeave.App.Services;
using NyxWeave.Core;
using System.Text.Json;

namespace NyxWeave.App.Runtime;

/// <summary>演示种子：往当前数据目录写入一组示例待办/便签/任务/剪贴板，供 --seed-demo 展示完整界面。</summary>
public static class Demo
{
    public static async Task SeedAsync()
    {
        var ctrl = new AppController { Headless = true };
        await ctrl.InitializeAsync();
        var now = DateTime.UtcNow;

        Task Seed(string title, string desc, DateTime due, TodoPriority pr, TodoStatus st, string? agent, string? result, string? err, bool autoRun, string tags)
        {
            var t = new TodoItem
            {
                Title = title, Description = desc, DueAt = due, Priority = pr, Status = st,
                AgentId = agent, AutoRun = autoRun, Tags = tags,
                AgentResult = result, LastError = err,
                Progress = st == TodoStatus.Done ? 100 : -1,
            };
            return ctrl.Storage.UpsertTodoAsync(t);
        }

        await Seed("完成季度 OKR 复盘", "汇总三条 O 的 KR 进度，输出下季度建议", now.AddMinutes(25), TodoPriority.High, TodoStatus.SoonDue, "mock", null, null, true, "工作,复盘");
        await Seed("生成发布公告草稿", "基于 changelog 起草 NyxWeave v1.0 公告", now.AddMinutes(120), TodoPriority.Urgent, TodoStatus.InProgress, "mock", null, null, true, "发布");
        await Seed("修复登录页 500 报错", "偶发，复现见 issue #128", now.AddMinutes(-95), TodoPriority.Urgent, TodoStatus.Overdue, "mock", null, "CodeBuddy 未登录：请先运行 cbc login 后启用真实 AI", false, "bug");
        await Seed("整理上周会议纪要并归档", "按主题归档到知识库", now.AddHours(-5), TodoPriority.Normal, TodoStatus.Done, "mock", "已按 5 个主题归档，并生成 3 条后续待办。", null, true, "归档");
        await Seed("约牙医（下周）", "洗牙预约", now.AddDays(5), TodoPriority.Low, TodoStatus.Pending, null, null, null, false, "生活");

        await ctrl.HandleRpcAsync("notes.save", El("{\"id\":null,\"content\":\"灵感：把剪贴板历史做成可搜索时间线，支持一键回填。\",\"pinned\":true,\"tags\":\"idea\"}"), CancellationToken.None);
        await ctrl.HandleRpcAsync("notes.save", El("{\"id\":null,\"content\":\"本周计划：\\n1. 发布 v1.0\\n2. 修复登录\\n3. 用户回访 ×5\",\"pinned\":false,\"tags\":\"\"}"), CancellationToken.None);

        await ctrl.HandleRpcAsync("tasks.save", El("{\"id\":null,\"name\":\"每日站会提醒\",\"action\":\"Reminder\",\"payload\":\"该开站会了\",\"schedule\":\"Daily\",\"timeOfDayMinutes\":570,\"intervalMinutes\":60,\"weekDays\":127,\"enabled\":true}"), CancellationToken.None);
        await ctrl.HandleRpcAsync("tasks.save", El("{\"id\":null,\"name\":\"清理临时文件\",\"action\":\"RunScript\",\"payload\":\"Write-Output 'clean'\",\"schedule\":\"Interval\",\"intervalMinutes\":120,\"timeOfDayMinutes\":540,\"weekDays\":127,\"enabled\":true}"), CancellationToken.None);
        await ctrl.HandleRpcAsync("tasks.save", El("{\"id\":null,\"name\":\"AI 周报草稿\",\"action\":\"AgentTask\",\"payload\":\"汇总本周提交生成周报草稿\",\"schedule\":\"Weekly\",\"weekDays\":32,\"timeOfDayMinutes\":1020,\"intervalMinutes\":60,\"enabled\":false,\"agentId\":\"mock\"}"), CancellationToken.None);

        await ctrl.Storage.AddClipboardAsync(new ClipboardEntry { Kind = ClipboardKind.Text, Text = "curl -X POST https://api.example.com/v1/ingest -d @payload.json", Hash = IdGen.Hash("clip1"), Preview = "curl -X POST…" });
        await ctrl.Storage.AddClipboardAsync(new ClipboardEntry { Kind = ClipboardKind.Text, Text = "会议改到明天 10:30，地点 3 号楼 B201。", Hash = IdGen.Hash("clip2"), Preview = "会议改到…" });

        AppLog.Info("演示数据已写入");
        await ctrl.DisposeAsync();
    }

    private static JsonElement El(string json) => JsonDocument.Parse(json).RootElement.Clone();
}
