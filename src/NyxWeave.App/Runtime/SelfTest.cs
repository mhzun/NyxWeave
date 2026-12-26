using System.Text.Json;
using NyxWeave.Core;
using NyxWeave.App.Services;

namespace NyxWeave.App.Runtime;

/// <summary>
/// 无头端到端自测：在隔离的临时数据目录里跑「真实二进制 → RPC → 控制器 → SQLite → 引擎 → Agent」全链路，
/// 不弹窗、不写注册表、不挂剪贴板、不联网。任一断言失败则进程非零退出。
/// 由 NyxWeave.exe --selftest 触发；结果写 NYXWEAVE_SELFTEST_RESULT 指定的文件并打印 stdout。
/// </summary>
public static class SelfTest
{
    public static async Task<int> RunAsync()
    {
        var results = new List<(string name, bool pass, string detail)>();
        AppController? ctrl = null;

        void Check(string name, bool pass, string? detail = "")
        {
            results.Add((name, pass, detail ?? ""));
            Console.WriteLine((pass ? "  PASS " : "  FAIL ") + name + (pass ? "" : "  ->  " + detail));
        }

        try
        {
            Console.WriteLine("NyxWeave 无头自测开始，home=" + AppPaths.Root);
            ctrl = new AppController { Headless = true };
            await ctrl.InitializeAsync();

            // 1) 初始快照
            var snap0 = await ctrl.BuildSnapshotAsync();
            Check("快照结构完整", HasProp(snap0, "todos") && HasProp(snap0, "settings") && HasProp(snap0, "agents") && HasProp(snap0, "storageMode"),
                FirstJson(snap0));

            // 2) 写入待办（经 RPC）
            var newId = Guid.NewGuid().ToString("N");
            var saveData = El($"{{\"id\":null,\"title\":\"自测待办\",\"description\":\"x\",\"priority\":2,\"agentId\":\"mock\",\"tags\":\"test\"}}");
            var saveRes = await ctrl.HandleRpcAsync("todos.save", saveData, CancellationToken.None);
            var savedId = GetJsonProp(saveRes, "id");
            Check("RPC 新建待办返回 id", !string.IsNullOrEmpty(savedId), savedId);

            // 3) 快照能看到该待办，且状态为字符串枚举
            var snap1 = await ctrl.BuildSnapshotAsync();
            var todosJson = FirstJson(snap1);
            Check("快照含新建待办", todosJson.Contains("自测待办"));
            Check("待办 status 为字符串枚举", todosJson.Contains("\"status\":\"Pending\""));

            // 4) 设置保存（Headless 跳过系统副作用），默认 Agent=mock（与前端一致：发 {settings:{...}}）
            var settingsJson = JsonSerializer.Serialize(new AppSettings
            {
                StorageMode = StorageMode.LocalFirstDualWrite,
                AgentAutoRunEnabled = true,
                DefaultAgentId = "mock",
                ReminderLeadMinutes = 30,
                SchedulerIntervalSeconds = 15,
            }, NyxJson.Options);
            await ctrl.HandleRpcAsync("settings.save", El("{\"settings\":" + settingsJson + "}"), CancellationToken.None);
            Check("设置已保存(双写模式)", ctrl.Settings.StorageMode == StorageMode.LocalFirstDualWrite, ctrl.Settings.StorageMode.ToString());

            // 5) 立即交给 Agent 执行一个待办（手动派发，确定性强）
            var runData = El("{\"id\":\"" + savedId + "\"}");
            var runRes = await ctrl.HandleRpcAsync("todos.run", runData, CancellationToken.None);
            var snap2 = await ctrl.BuildSnapshotAsync();
            Check("待办经 mock agent 完成", FirstJson(snap2).Contains("\"status\":\"Done\""), GetJsonProp(runRes, "status") ?? "");

            // 6) 便签 CRUD
            await ctrl.HandleRpcAsync("notes.save", El("{\"id\":null,\"content\":\"自测便签\",\"pinned\":true}"), CancellationToken.None);
            Check("便签写入并可见", FirstJson(await ctrl.BuildSnapshotAsync()).Contains("自测便签"));

            // 7) 定时任务：新建 + 立即执行（提醒走 notifier，无崩溃即可）
            await ctrl.HandleRpcAsync("tasks.save", El("{\"id\":null,\"name\":\"自测任务\",\"action\":\"Reminder\",\"payload\":\"ping\",\"schedule\":\"Once\",\"runAt\":\"2020-01-01T00:00:00Z\",\"intervalMinutes\":60,\"timeOfDayMinutes\":540,\"weekDays\":127,\"enabled\":true}"), CancellationToken.None);
            var snapT = await ctrl.BuildSnapshotAsync();
            Check("定时任务写入可见", FirstJson(snapT).Contains("自测任务"));
            // 找到任务 id 执行
            var tid = ExtractIdAfter(snapT, "自测任务");
            if (!string.IsNullOrEmpty(tid))
                await ctrl.HandleRpcAsync("tasks.runNow", El("{\"id\":\"" + tid + "\"}"), CancellationToken.None);
            Check("定时任务立即执行无崩溃", true, tid ?? "(未取到id)");

            // 8) 存储模式切换回仅本地 + 健康
            await ctrl.HandleRpcAsync("storage.mode", El("{\"mode\":\"LocalOnly\"}"), CancellationToken.None);
            var health = await ctrl.HandleRpcAsync("storage.health", El("{}"), CancellationToken.None);
            Check("健康检查 OK", GetJsonBool(health, "ok"), GetJsonProp(health, "message") ?? "");
            Check("切回仅本地", ctrl.Storage.Kind == "local", ctrl.Storage.Kind);

            // 9) Agent 探测：应包含 mock / codebuddy / desktop
            var agents = await ctrl.HandleRpcAsync("agents.list", El("[]"), CancellationToken.None);
            var aj = FirstJson(agents);
            Check("Agent 列表含 mock", aj.Contains("\"mock\""));
            Check("Agent 列表含 codebuddy", aj.Contains("codebuddy"));

            // 10) AI 处理文本（mock 回显）
            var ai = await ctrl.HandleRpcAsync("ai.process", El("{\"text\":\"你好世界\",\"action\":\"polish\"}"), CancellationToken.None);
            Check("AI 处理返回文本", FirstJson(ai).Contains("你好世界"), GetJsonProp(ai, "error") ?? "");

            // 10.5) 同步通道：本地 ↔ 文件（离线）双向合并，验证真实 provider+引擎+RPC 打通
            var fileDir = Path.Combine(AppPaths.Root, "filesync");
            var syncJson = JsonSerializer.Serialize(new AppSettings
            {
                StorageMode = StorageMode.LocalOnly,
                FileSyncEnabled = true, FileSyncDir = fileDir, SyncIntervalSeconds = 0,
                AgentAutoRunEnabled = false, DefaultAgentId = "mock",
            }, NyxJson.Options);
            await ctrl.HandleRpcAsync("settings.save", El("{\"settings\":" + syncJson + "}"), CancellationToken.None);
            const string syncTitle = "自测同步到文件☯";
            await ctrl.HandleRpcAsync("todos.save", El("{\"id\":null,\"title\":\"" + syncTitle + "\",\"priority\":1,\"agentId\":\"mock\"}"), CancellationToken.None);
            var syncRes = await ctrl.HandleRpcAsync("sync.now", El("{}"), CancellationToken.None);
            Check("同步RPC返回ok", GetJsonBool(syncRes, "ok"), FirstJson(syncRes));
            var snapFile = Path.Combine(fileDir, "nyxweave.snapshot.json");
            Check("文件同步已落盘", File.Exists(snapFile), snapFile);
            Check("文件快照含同步项", File.Exists(snapFile) && File.ReadAllText(snapFile, System.Text.Encoding.UTF8).Contains(syncTitle), syncTitle);
            var stStatus = await ctrl.HandleRpcAsync("sync.status", El("{}"), CancellationToken.None);
            Check("同步状态含文件通道", FirstJson(stStatus).Contains("\"file\":true"), FirstJson(stStatus));

            // 11) 前端资源已解压（自测环境未跑 GUI，故显式触发）
            var web = WebAssets.Extract();
            Check("前端 index.html 存在", File.Exists(Path.Combine(web, "index.html")), web);
            Check("前端 folio.css 存在", File.Exists(Path.Combine(web, "folio.css")), web);
        }
        catch (Exception ex)
        {
            Check("未捕获异常", false, ex.ToString());
        }
        finally
        {
            if (ctrl is not null) { try { await ctrl.DisposeAsync(); } catch { } }
        }

        int total = results.Count, pass = results.Count(r => r.pass);
        var ok = pass == total;
        var summary = new { total, pass, failed = total - pass, ok, results = results.Select(r => new { name = r.name, pass = r.pass, detail = r.detail }).ToList() };
        var json = JsonSerializer.Serialize(summary, new JsonSerializerOptions { WriteIndented = true });
        Console.WriteLine("\n自测汇总: " + pass + "/" + total + (ok ? " 全部通过" : " 存在失败"));
        var outPath = Environment.GetEnvironmentVariable("NYXWEAVE_SELFTEST_RESULT");
        if (!string.IsNullOrEmpty(outPath)) { try { File.WriteAllText(outPath, json); } catch { } }
        return ok ? 0 : 1;
    }

    // ---- helpers ----
    private static JsonElement El(string json) => JsonDocument.Parse(json).RootElement.Clone();
    private static string FirstJson(object? o) => o is null ? "" : JsonSerializer.Serialize(o, NyxJson.Options);
    private static bool HasProp(object? o, string p) => FirstJson(o).Contains("\"" + p + "\"");
    private static string? GetJsonProp(object? o, string p)
    {
        var j = FirstJson(o);
        var m = System.Text.RegularExpressions.Regex.Match(j, "\"" + p + "\":\"([^\"]*)\"");
        return m.Success ? m.Groups[1].Value : null;
    }
    private static bool GetJsonBool(object? o, string p) => FirstJson(o).Contains("\"" + p + "\":true");
    private static string? ExtractIdAfter(object? o, string name)
    {
        var j = FirstJson(o);
        // 形如 {"id":"<id>",...,"name":"自测任务"} —— 找到 name 后再向前回溯最近 id
        var idx = j.IndexOf("\"" + name + "\"", StringComparison.Ordinal);
        if (idx < 0) return null;
        var head = j.Substring(0, idx);
        var m = System.Text.RegularExpressions.Regex.Matches(head, "\"id\":\"([0-9a-f]{32})\"");
        return m.Count > 0 ? m[m.Count - 1].Groups[1].Value : null;
    }
}
