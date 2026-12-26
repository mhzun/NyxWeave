using System.Text.Json;
using NyxWeave.Agents;
using NyxWeave.Core;
using NyxWeave.Storage;
using NyxWeave.App.Runtime;

namespace NyxWeave.App.Services;

/// <summary>
/// 应用控制器：组合根。持有存储/设置/Agent/引擎，负责快照构建与 RPC 分发。
/// 与 UI 解耦：通过事件请求刷新 / 弹提示；具体渲染与 WebView 由 MainForm 完成。
/// </summary>
public sealed class AppController
{
    public AppSettings Settings { get; private set; }
    public SecureSettings Secure { get; private set; }
    private readonly SettingsStore _store;
    private readonly LocalSqliteProvider _local;
    private DualWriteProvider _storage = null!;
    private CloudflareD1Provider? _cloud;
    private SyncService? _sync;
    private LanSyncServer? _lan;
    private CancellationTokenSource? _syncCts;
    private DateTime _lastSyncUtc = DateTime.MinValue;
    public AgentRegistry Agents { get; } = new();
    public ProcessCommandRunner Runner { get; } = new();
    public AutomationEngine Engine { get; }
    public ClipboardMonitor Clipboard { get; }
    private readonly UINotifier _notifier;
    private CancellationTokenSource? _loopCts;

    /// <summary>无头模式：不启动后台循环、不改系统（自启/剪贴板），供自测调用。</summary>
    public bool Headless { get; set; }

    // UI 桥接事件
    public event Action? UiRefreshRequested;
    public event Action<string, string>? ToastRequested;      // kind, message
    public event Action<string, string>? SystemNotifyRequested; // title, body

    public DualWriteProvider Storage => _storage;

    public AppController()
    {
        var protector = new DpapiSecretProtector();
        if (!protector.IsAvailable) AppLog.Warn("DPAPI 不可用，敏感项将明文存储（非 Windows 环境）。");
        _store = new SettingsStore(AppPaths.ConfigDir, protector);
        Settings = _store.LoadSettings();
        Secure = _store.LoadSecrets();

        _local = new LocalSqliteProvider(AppPaths.DbPath);
        _cloud = StorageFactory.TryCreateCloud(Secure, Settings);
        _storage = new DualWriteProvider(_local, _cloud, () => Settings, m => AppLog.Warn("storage: " + m));
        _sync = new SyncService(_local, () => Settings, () => Secure, m => AppLog.Log?.Info("sync: " + m));

        _notifier = new UINotifier(this);
        Engine = new AutomationEngine(_storage, Agents, new SystemClock(), _notifier, Runner, () => Settings);
        Clipboard = new ClipboardMonitor(_storage, () => Settings, AppLog.Log ?? new Logger(AppPaths.Logs));

        BuildAgents();
    }

    /// <summary>凭据/超时变更时原位替换云端 provider，保持 _storage 实例不变（引擎引用稳定）。</summary>
    private void UpdateCloud()
    {
        _cloud = StorageFactory.TryCreateCloud(Secure, Settings);
        _storage.SetCloud(_cloud);
    }

    private void BuildAgents()
    {
        Agents.Register(new CodeBuddyAgent());
        Agents.Register(new DesktopAppAgent());
        Agents.Register(new MockAgent("mock", "演练 Agent（Mock）"));
        if (string.IsNullOrWhiteSpace(Settings.DefaultAgentId))
        {
            // 默认优先 WorkBuddy CLI
            var cb = Agents.All().FirstOrDefault(a => a.Id == "codebuddy");
            Agents.DefaultAgentId = cb?.Id ?? "mock";
        }
        else Agents.DefaultAgentId = Settings.DefaultAgentId;
    }

    public async Task InitializeAsync()
    {
        await _local.InitializeAsync();
        if (_cloud is not null)
        {
            try { await _cloud.InitializeAsync(); }
            catch (Exception ex) { AppLog.Warn("云端初始化失败（继续本地）：" + ex.Message); }
        }
        AppLog.Info($"NyxWeave 启动，存储模式={Settings.StorageMode}");
        if (!Headless)
        {
            EnsureLanServer();
            StartLoop();
            StartSyncLoop();
            if (Settings.SyncOnStartup) _ = Task.Run(async () => { try { await _sync!.SyncOnceAsync(); } catch (Exception ex) { AppLog.Warn("启动同步异常：" + ex.Message); } });
        }
    }

    // 依据设置启停局域网服务端（幂等，设置变更时调用）
    private void EnsureLanServer()
    {
        if (Headless) return;
        var wantOn = Settings.LanSyncEnabled;
        if (!wantOn)
        {
            if (_lan is not null) { try { _lan.DisposeAsync().AsTask().GetAwaiter().GetResult(); } catch { } _lan = null; }
            return;
        }
        if (_lan is null || _lanPort != Settings.LanSyncPort)
        {
            if (_lan is not null) { try { _lan.DisposeAsync().AsTask().GetAwaiter().GetResult(); } catch { } }
            _lan = new LanSyncServer(_local, () => Secure.LanPin, Settings.LanSyncPort, m => AppLog.Log?.Info("lan: " + m));
            _lanPort = Settings.LanSyncPort;
            try { _lan.Start(); } catch (Exception ex) { AppLog.Warn("局域网服务启动失败：" + ex.Message); }
        }
    }
    private int _lanPort;

    // ---------- 后台同步循环 ----------
    private void StartSyncLoop()
    {
        if (Headless) return; // 无头自测不起后台任务，仅用 sync.now 手动触发
        _syncCts?.Cancel();
        _syncCts = new CancellationTokenSource();
        var ct = _syncCts.Token;
        _ = Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                var interval = Math.Clamp(Settings.SyncIntervalSeconds, 0, 86400);
                if (interval > 0 && Settings.EnabledChannels() != SyncChannel.None)
                {
                    try { await _sync!.SyncOnceAsync(ct); }
                    catch (OperationCanceledException) { break; }
                    catch (Exception ex) { AppLog.Error("同步循环异常", ex); }
                }
                var wait = Math.Max(10, interval > 0 ? interval : 60);
                try { await Task.Delay(TimeSpan.FromSeconds(wait), ct); }
                catch (OperationCanceledException) { break; }
            }
        }, ct);
    }

    // ---------- 后台巡检循环 ----------
    private void StartLoop()
    {
        _loopCts?.Cancel();
        _loopCts = new CancellationTokenSource();
        var ct = _loopCts.Token;
        _ = Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                try { await Engine.RunTickAsync(ct); }
                catch (OperationCanceledException) { break; }
                catch (Exception ex) { AppLog.Error("巡检循环异常", ex); }
                var secs = Math.Clamp(Settings.SchedulerIntervalSeconds, 3, 600);
                try { await Task.Delay(TimeSpan.FromSeconds(secs), ct); }
                catch (OperationCanceledException) { break; }
            }
        }, ct);
    }

    public void StopLoop() => _loopCts?.Cancel();

    /// <summary>写系统剪贴板（带重试，避免偶发占用报错）。需在 UI(STA) 线程调用。</summary>
    private static void SetClipboardText(string text)
    {
        for (int i = 0; i < 6; i++)
        {
            try { System.Windows.Forms.Clipboard.SetDataObject(text, true); return; }
            catch { System.Threading.Thread.Sleep(40); }
        }
    }

    // ---------- 快照 ----------
    public async Task<object> BuildSnapshotAsync()
    {
        var now = DateTime.UtcNow;
        var todos = await _storage.ListTodosAsync(new TodoQuery { IncludeDeleted = false });
        var notes = await _storage.ListNotesAsync();
        var clip = await _storage.ListClipboardAsync(Settings.ClipboardMaxItems);
        var tasks = await _storage.ListTasksAsync();
        var health = await _storage.HealthAsync();
        var agents = await Agents.DescribeAsync();

        return new
        {
            todos = todos.Select(t => new
            {
                id = t.Id, title = t.Title, description = t.Description,
                dueAt = t.DueAt?.ToString("O"),
                status = TodoStateMachine.EffectiveStatus(t, now, Settings.ReminderLeadMinutes).ToString(),
                priority = (int)t.Priority, agentId = t.AgentId, tags = t.Tags,
                progress = t.Progress, agentResult = t.AgentResult, lastError = t.LastError,
                rev = t.Rev, updatedAt = t.UpdatedAt.ToString("O"), autoRun = t.AutoRun,
            }).ToList(),
            notes = notes.Select(n => new
            {
                id = n.Id, content = n.Content, color = n.Color, pinned = n.Pinned,
                tags = n.Tags, rev = n.Rev, updatedAt = n.UpdatedAt.ToString("O"),
            }).ToList(),
            clipboard = clip.Select(c => new
            {
                id = c.Id, kind = c.Kind.ToString(), text = c.Text, hash = c.Hash,
                imagePath = c.ImagePath, preview = c.Preview, createdAt = c.CreatedAt.ToString("O"),
            }).ToList(),
            tasks = tasks.Select(t => new
            {
                id = t.Id, name = t.Name, action = t.Action.ToString(), payload = t.Payload,
                schedule = t.Schedule.ToString(), runAt = t.RunAt?.ToString("O"),
                intervalMinutes = t.IntervalMinutes, timeOfDayMinutes = t.TimeOfDayMinutes,
                weekDays = t.WeekDaysMask, enabled = t.Enabled, lastRunAt = t.LastRunAt?.ToString("O"),
                nextRunAt = t.NextRunAt?.ToString("O"), agentId = t.AgentId, lastError = t.LastError,
                rev = t.Rev, linkedTodoId = t.LinkedTodoId,
            }).ToList(),
            agents = agents.Select(a => new { id = a.Id, displayName = a.DisplayName, kind = a.Kind, available = a.Available, isCli = a.IsCli, detail = a.Detail }).ToList(),
            settings = Settings,
            cloud = new
            {
                baseUrl = Secure.WorkerBaseUrl ?? "",
                accountId = Secure.CloudAccountId ?? "",
                databaseId = Secure.CloudDatabaseId ?? "",
                secretSet = !string.IsNullOrEmpty(Secure.WorkerSharedSecret),
                configured = !string.IsNullOrWhiteSpace(Secure.WorkerBaseUrl),
            },
            health = new { ok = health.Ok, provider = health.Provider, message = health.Message },
            storageMode = _storage.Kind,
            sync = new
            {
                channels = Settings.EnabledChannels().ToString(),
                file = Settings.FileSyncEnabled && !string.IsNullOrWhiteSpace(Settings.FileSyncDir),
                fileDir = Settings.FileSyncDir ?? "",
                lan = Settings.LanSyncEnabled,
                lanPort = Settings.LanSyncPort,
                lanListening = _lan?.IsListening ?? false,
                lanPrefix = _lan?.BoundPrefix ?? "",
                lanPeers = Settings.LanPeers,
                worker = Settings.WorkerSyncEnabled,
                d1Direct = Settings.D1DirectEnabled,
                d1DbName = Secure.D1DirectDbName ?? "",
                d1Validated = !string.IsNullOrWhiteSpace(Secure.D1DirectDbUuid),
                selfHosted = Settings.SelfHostedSyncEnabled,
                interval = Settings.SyncIntervalSeconds,
                lastOk = _sync?.LastRun?.AllOk,
                lastAt = _sync?.LastRun?.StartedAtUtc.ToString("O"),
            },
            serverNowUtc = now.ToString("O"),
        };
    }

    // ---------- RPC 分发 ----------
    public async Task<object?> HandleRpcAsync(string type, JsonElement data, CancellationToken ct)
    {
        switch (type)
        {
            case "app.snapshot":
                return await BuildSnapshotAsync();

            case "todos.save":
            {
                var dto = Deserialize<DtoTodo>(data);
                var existing = dto!.Id is not null ? await _storage.GetTodoAsync(dto.Id) : null;
                var t = existing ?? new TodoItem();
                t.Title = dto.Title; t.Description = dto.Description ?? ""; t.DueAt = dto.DueAt;
                t.Priority = dto.Priority; t.Tags = dto.Tags ?? "";
                if (dto.AgentId is not null) t.AgentId = dto.AgentId;
                t.AutoRun = dto.AutoRun;
                if (existing is null) { if (dto.Status is { } st) t.Status = st; }
                else { t.AutoDispatched = false; t.SoonReminded = false; t.OverdueReminded = false; if (dto.Status is { } st2 && dto.Status != t.Status) t.Status = st2; }
                t.Rev++;
                t.LastSource = "ui";
                var saved = await _storage.UpsertTodoAsync(t, ct);
                return new { ok = true, id = saved.Id };
            }

            case "todos.delete":
                return new { ok = await _storage.DeleteTodoAsync(GetId(data), ct) };

            case "todos.status":
            {
                var id = GetId(data); var st = ParseEnum<TodoStatus>(data, "status");
                var t = await _storage.GetTodoAsync(id, ct);
                if (t is not null && TodoStateMachine.CanTransition(t.Status, st))
                {
                    t.Status = st; t.Rev++; t.LastSource = "ui";
                    if (st == TodoStatus.Pending) { t.SoonReminded = false; t.OverdueReminded = false; t.AutoDispatched = false; }
                    if (st == TodoStatus.Done) t.Progress = 100; else t.Progress = -1;
                    await _storage.UpsertTodoAsync(t, ct);
                }
                return new { ok = true };
            }

            case "todos.run":
            {
                var t = await _storage.GetTodoAsync(GetId(data), ct);
                if (t is null) return new { ok = false, error = "待办不存在" };
                var r = await Engine.DispatchTodoAsync(t, "manual", ct);
                UiRefreshRequested?.Invoke();
                return new { ok = r.IsSuccess, status = r.Status.ToString(), error = r.ErrorText };
            }

            case "notes.save":
            {
                var dto = Deserialize<DtoNote>(data);
                var existing = dto!.Id is not null ? (await _storage.ListNotesAsync(null, true, ct)).FirstOrDefault(x => x.Id == dto.Id) : null;
                var n = existing ?? new NoteItem();
                n.Content = dto.Content; n.Pinned = dto.Pinned; n.Tags = dto.Tags ?? ""; n.Rev++;
                await _storage.UpsertNoteAsync(n, ct);
                return new { ok = true, id = n.Id };
            }
            case "notes.delete": return new { ok = await _storage.DeleteNoteAsync(GetId(data), ct) };

            case "clipboard.delete": return new { ok = await _storage.DeleteClipboardAsync(GetId(data), ct) };
            case "clipboard.clear": { await _storage.ClearClipboardAsync(ct); return new { ok = true }; }
            case "clipboard.copy":
            {
                var id = GetId(data);
                var item = (await _storage.ListClipboardAsync(100000, ct)).FirstOrDefault(x => x.Id == id);
                if (item is null || string.IsNullOrEmpty(item.Text))
                    return new { ok = false, error = "无文本可复制" };
                if (Headless) return new { ok = true };
                try { Clipboard.SuppressNext(); } catch { }
                SetClipboardText(item.Text!);
                return new { ok = true };
            }

            case "tasks.save":
            {
                var dto = Deserialize<DtoTask>(data);
                var existing = dto!.Id is not null ? (await _storage.ListTasksAsync(true, ct)).FirstOrDefault(x => x.Id == dto.Id) : null;
                var t = existing ?? new ScheduledTaskItem();
                t.Name = dto.Name; t.Action = dto.Action; t.Payload = dto.Payload ?? "";
                t.Schedule = dto.Schedule; t.RunAt = dto.RunAt; t.IntervalMinutes = dto.IntervalMinutes;
                t.TimeOfDayMinutes = dto.TimeOfDayMinutes; t.WeekDaysMask = dto.WeekDays; t.Enabled = dto.Enabled;
                t.AgentId = dto.AgentId; t.NextRunAt = null; t.Rev++;
                await _storage.UpsertTaskAsync(t, ct);
                return new { ok = true, id = t.Id };
            }
            case "tasks.delete": return new { ok = await _storage.DeleteTaskAsync(GetId(data), ct) };
            case "tasks.runNow":
            {
                var t = (await _storage.ListTasksAsync(true, ct)).FirstOrDefault(x => x.Id == GetId(data));
                if (t is null) return new { ok = false };
                await Engine.ExecuteTaskAsync(t, ct);
                t.LastRunAt = DateTime.UtcNow; t.Rev++;
                await _storage.UpsertTaskAsync(t, ct);
                UiRefreshRequested?.Invoke();
                return new { ok = true };
            }
            case "tasks.toggle":
            {
                var t = (await _storage.ListTasksAsync(true, ct)).FirstOrDefault(x => x.Id == GetId(data));
                if (t is null) return new { ok = false };
                t.Enabled = GetBool(data, "enabled"); t.NextRunAt = null; t.Rev++;
                await _storage.UpsertTaskAsync(t, ct);
                return new { ok = true };
            }

            case "settings.save":
            {
                var sEl = data.TryGetProperty("settings", out var sp) ? sp.Clone() : data;
                var loaded = Deserialize<AppSettings>(sEl);
                if (loaded is not null) Settings = loaded;
                _store.SaveSettings(Settings);
                ApplySettingsSideEffects();
                UpdateCloud();
                EnsureLanServer();
                StartSyncLoop();
                await InitializeLoopIfNeeded();
                return new { ok = true };
            }

            case "settings.secret":
            {
                var d = Deserialize<DtoSecret>(data)!;
                if (d.WorkerBaseUrl is not null) Secure.WorkerBaseUrl = d.WorkerBaseUrl;
                if (d.CloudAccountId is not null) Secure.CloudAccountId = d.CloudAccountId;
                if (d.CloudDatabaseId is not null) Secure.CloudDatabaseId = d.CloudDatabaseId;
                if (!string.IsNullOrEmpty(d.WorkerSharedSecret)) Secure.WorkerSharedSecret = d.WorkerSharedSecret;
                // 新增通道敏感项（仅在提供时更新）
                if (d.LanPin is not null) Secure.LanPin = d.LanPin;
                if (d.SelfHostedUrl is not null) Secure.SelfHostedUrl = d.SelfHostedUrl;
                if (d.SelfHostedSecret is not null) Secure.SelfHostedSecret = d.SelfHostedSecret;
                if (d.D1DirectApiToken is not null) { Secure.D1DirectApiToken = d.D1DirectApiToken; Secure.D1DirectDbUuid = null; } // token 变更需重解析
                if (d.D1DirectAccount is not null) { Secure.D1DirectAccount = d.D1DirectAccount; Secure.D1DirectDbUuid = null; }
                if (d.D1DirectDbName is not null) { Secure.D1DirectDbName = d.D1DirectDbName; Secure.D1DirectDbUuid = null; }
                _store.SaveSecrets(Secure);
                UpdateCloud();
                EnsureLanServer();
                return new { ok = true };
            }

            case "sync.now":
            {
                if (_sync is null) return new { ok = false, error = "同步服务未就绪" };
                var run = await _sync.SyncOnceAsync(ct);
                return new
                {
                    ok = run.AllOk,
                    pulled = run.TotalPulled,
                    pushed = run.TotalPushed,
                    conflicts = run.TotalConflicts,
                    reports = run.Reports.Select(r => new { channel = r.Channel.ToString(), ok = r.Ok, r.Pulled, r.Pushed, r.Conflicts, r.Merged, error = r.Error }).ToList(),
                };
            }

            case "sync.status":
            {
                var chan = Settings.EnabledChannels();
                return new
                {
                    ok = true,
                    channels = chan.ToString(),
                    file = Settings.FileSyncEnabled && !string.IsNullOrWhiteSpace(Settings.FileSyncDir),
                    lan = Settings.LanSyncEnabled,
                    lanListening = _lan?.IsListening ?? false,
                    lanPrefix = _lan?.BoundPrefix ?? "",
                    lanPeers = Settings.LanPeers,
                    worker = Settings.WorkerSyncEnabled && !string.IsNullOrWhiteSpace(Secure.WorkerBaseUrl),
                    d1Direct = Settings.D1DirectEnabled && !string.IsNullOrWhiteSpace(Secure.D1DirectApiToken),
                    d1DbName = Secure.D1DirectDbName ?? "",
                    d1Validated = !string.IsNullOrWhiteSpace(Secure.D1DirectDbUuid),
                    selfHosted = Settings.SelfHostedSyncEnabled && !string.IsNullOrWhiteSpace(Secure.SelfHostedUrl),
                    last = _sync?.LastRun is null ? null : new
                    {
                        at = _sync!.LastRun!.StartedAtUtc.ToString("O"),
                        allOk = _sync.LastRun.AllOk,
                        pulled = _sync.LastRun.TotalPulled,
                        pushed = _sync.LastRun.TotalPushed,
                        conflicts = _sync.LastRun.TotalConflicts,
                        reports = _sync.LastRun.Reports.Select(r => new { channel = r.Channel.ToString(), ok = r.Ok, r.Pulled, r.Pushed, r.Conflicts, error = r.Error }).ToList(),
                    },
                };
            }

            case "sync.validateD1":
            {
                var token = Secure.D1DirectApiToken; var acct = Secure.D1DirectAccount; var dbName = Secure.D1DirectDbName;
                if (string.IsNullOrWhiteSpace(token) || string.IsNullOrWhiteSpace(acct) || string.IsNullOrWhiteSpace(dbName))
                    return new { ok = false, error = "请先填写 Token / Account / 数据库名" };
                var (uuid, found) = await SyncService.ValidateD1DirectAsync(token!, acct!, dbName!, ct);
                if (!found) return new { ok = false, error = $"未找到名为 “{dbName}” 的 D1 数据库（检查 Token 权限/名称）" };
                Secure.D1DirectDbUuid = uuid; Secure.D1DirectDbName = dbName;
                _store.SaveSecrets(Secure);
                return new { ok = true, uuid, name = dbName };
            }

            case "sync.peerAdd":
            {
                var addr = (data.TryGetProperty("address", out var a) ? a.GetString() : "") ?? "";
                addr = addr.Trim();
                if (!string.IsNullOrWhiteSpace(addr) && !Settings.LanPeers.Contains(addr))
                {
                    Settings.LanPeers.Add(addr);
                    _store.SaveSettings(Settings);
                }
                return new { ok = true, peers = Settings.LanPeers };
            }
            case "sync.peerRemove":
            {
                var addr = (data.TryGetProperty("address", out var a) ? a.GetString() : "") ?? "";
                Settings.LanPeers.Remove(addr);
                _store.SaveSettings(Settings);
                return new { ok = true, peers = Settings.LanPeers };
            }

            case "storage.mode":
            {
                Settings.StorageMode = ParseEnum<StorageMode>(data, "mode");
                _store.SaveSettings(Settings);
                var h = await _storage.HealthAsync(ct);
                return new { ok = true, storageMode = _storage.Kind, health = new { ok = h.Ok, message = h.Message } };
            }
            case "storage.health":
            {
                var h = await _storage.HealthAsync(ct);
                return new { ok = h.Ok, provider = h.Provider, message = h.Message };
            }
            case "storage.migrate":
            {
                var target = data.TryGetProperty("target", out var tp) ? tp.GetString() : "cloud";
                if (target == "cloud")
                {
                    if (_cloud is null) throw new InvalidOperationException("未配置云端");
                    var counts = await StorageFactory.MigrateAsync(_local, _cloud, ct);
                    return new { ok = true, counts = new { todos = counts.todos, notes = counts.notes, clipboard = counts.clipboard, tasks = counts.tasks } };
                }
                else
                {
                    if (_cloud is null) throw new InvalidOperationException("未配置云端");
                    var counts = await StorageFactory.MigrateAsync(_cloud, _local, ct);
                    return new { ok = true, counts = new { todos = counts.todos, notes = counts.notes, clipboard = counts.clipboard, tasks = counts.tasks } };
                }
            }

            case "agents.list":
            {
                var descs = await Agents.DescribeAsync(ct);
                return descs.Select(a => new { id = a.Id, displayName = a.DisplayName, kind = a.Kind, available = a.Available, isCli = a.IsCli, detail = a.Detail }).ToList();
            }

            case "ai.process":
            {
                var text = data.TryGetProperty("text", out var tx) ? tx.GetString() ?? "" : "";
                var action = data.TryGetProperty("action", out var ac) ? ac.GetString() ?? "polish" : "polish";
                var agent = Agents.Resolve(Settings.DefaultAgentId) ?? Agents.All().FirstOrDefault();
                if (agent is null) return new { ok = false, text, error = "无可用 Agent" };
                var prompt = action switch
                {
                    "summarize" => "请把下面内容总结成简短要点：\n" + text,
                    "translate" => "请把下面内容翻译成英文（若已是英文则译成中文），只给译文：\n" + text,
                    _ => "请润色下面这段文字，使其更通顺自然，只给润色后的结果：\n" + text,
                };
                var r = await agent.RunAsync(new AgentRequest { Prompt = prompt, TimeoutSeconds = Settings.AgentTimeoutSeconds }, ct);
                return new { ok = r.IsSuccess, text = r.IsSuccess ? r.OutputText : text, error = r.ErrorText };
            }

            default:
                throw new InvalidOperationException("未知 type: " + type);
        }
    }

    private void ApplySettingsSideEffects()
    {
        if (Headless) return;
        // 自启
        var exe = Environment.ProcessPath ?? "";
        Autostart.Set(Settings.AutoStart, exe);
        // Agent 默认
        if (!string.IsNullOrWhiteSpace(Settings.DefaultAgentId)) Agents.DefaultAgentId = Settings.DefaultAgentId;
        // 剪贴板监听启停（句柄已在启动时 Attach，这里仅按设置开关）
        Clipboard.SetEnabled(Settings.ClipboardMonitorEnabled);
    }

    private async Task InitializeLoopIfNeeded()
    {
        await _local.InitializeAsync();
    }

    // ---------- 反序列化辅助 ----------
    private static T? Deserialize<T>(JsonElement el)
    {
        try { return el.ValueKind == JsonValueKind.Null ? default : el.Deserialize<T>(NyxJson.Ui); }
        catch { return default; }
    }
    private static string GetId(JsonElement data) => data.TryGetProperty("id", out var id) ? id.GetString() ?? "" : "";
    private static bool GetBool(JsonElement data, string p) => data.TryGetProperty(p, out var v) && (v.ValueKind == JsonValueKind.True);
    private static TEnum ParseEnum<TEnum>(JsonElement data, string prop) where TEnum : struct, Enum
    {
        if (!data.TryGetProperty(prop, out var v)) return default;
        if (v.ValueKind == JsonValueKind.String)
            return Enum.TryParse<TEnum>(v.GetString(), true, out var e) ? e : default;
        if (v.ValueKind == JsonValueKind.Number && Enum.IsDefined(typeof(TEnum), (int)v.GetDouble()))
            return (TEnum)Enum.ToObject(typeof(TEnum), (int)v.GetDouble());
        return default;
    }

    public void PostToast(string kind, string msg) => ToastRequested?.Invoke(kind, msg);
    public void PostSystemNotify(string title, string body) => SystemNotifyRequested?.Invoke(title, body);
    public void RequestRefresh() => UiRefreshRequested?.Invoke();

    public async ValueTask DisposeAsync()
    {
        StopLoop();
        _syncCts?.Cancel();
        if (_lan is not null) { try { await _lan.DisposeAsync(); } catch { } _lan = null; }
        Clipboard.Dispose();
        await _storage.DisposeAsync();
    }
}

/// <summary>把引擎/通知器的回调桥接到控制器，再转成 UI 事件。</summary>
public sealed class UINotifier : INotifier
{
    private readonly AppController _c;
    public UINotifier(AppController c) { _c = c; }

    public void NotifyTodoSoonDue(TodoItem item) => _c.PostToast("warn", "即将超时：" + item.Title);
    public void NotifyTodoOverdue(TodoItem item) => _c.PostSystemNotify("待办已超时", item.Title);
    public void NotifyReminder(ScheduledTaskItem task, string message) => _c.PostSystemNotify("定时提醒 · " + task.Name, message);
    public void NotifyAgentFinished(TodoItem item, AgentRunResult result)
    {
        var ok = result.IsSuccess;
        _c.PostToast(ok ? "ok" : "danger", (ok ? "AI 完成：" : "AI 失败：") + item.Title);
    }
    public void SignalStateChanged() => _c.RequestRefresh();
}

