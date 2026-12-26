# NyxWeave 架构说明

## 1. 分层

```
NyxWeave.Core      —— 纯领域层：模型、枚举、状态机、接口、AutomationEngine、SettingsStore、NyxJson。无 OS/UI 依赖。
NyxWeave.Storage   —— 存储层：LocalSqliteProvider / CloudflareD1Provider / DualWriteProvider / WorkerClient / Schema。
NyxWeave.Agents    —— Agent 层：CodeBuddyAgent / DesktopAppAgent / MockAgent / AgentRegistry / ProcessCommandRunner。
NyxWeave.App       —— 桌面宿主：WinForms 无边框窗 + WebView2 前端 + JS Bridge + 托盘/自启/通知/剪贴板监听/调度循环。
```

依赖方向单向向下（App → Storage/Agents → Core）。Core 不反向依赖任何上层，保证可测。

## 2. 进程内数据流

```
FolioUI 页面(app.js)  --Folio.rpc-->  {id,type,data}
        (WebView2 chrome.webview.postMessage)
                │
                ▼
MainForm.WebMessageReceived  ──► AppController.HandleRpcAsync(type, data)
                │                        │
                │                        ├─ DualWriteProvider ─┬─ LocalSqliteProvider (SQLite)
                │                        │                     └─ CloudflareD1Provider ─WorkerClient─HTTP─► Worker.js ─► D1
                │                        ├─ AutomationEngine ─► IAgent(CodeBuddy/Mock)  ─进程 cbc -p─► 输出
                │                        └─ StorageFactory.Migrate (导出/导入)
                ▼
   PostWebMessageAsJson({id,ok,data,error})  ── 回给 Folio.rpc Promise
后台循环(MainForm/AppController) ──► AutomationEngine.RunTickAsync ──► INotifier
                ▼
   BeginInvoke → 推送 {type:'state',data:快照} / {type:'event',name:'toast'} 给页面增量重渲染
```

## 3. 存储抽象与模式切换 / 降级

- `IStorageProvider`（Core）定义：`Initialize / GetInfo / Health`；todos/notes/clipboard/tasks 的 upsert/get/list/delete；`ExportAll / ImportAll`（迁移）。
- `LocalSqliteProvider`：每操作短连接 + WAL；`rev` 列实现「新者胜」幂等 upsert；软删除（墓碑）以便双写传播。
- `CloudflareD1Provider`：经 `WorkerClient` 调 Worker `/rpc`。记录以领域对象 JSON（camelCase）传输，Worker 映射到与本地同构的 typed 表。瞬时错误（5xx/超时）重试后抛 `WorkerException(Transient=true)`。
- `DualWriteProvider`（门面，上层只见它）：
  - `LocalOnly`：只用本地。
  - `LocalFirstDualWrite`：先写本地（必须成功），再尽力写云端（失败仅记录、不影响本地成功）；读走本地。
  - `CloudOnly`：读写走云端；若 `CloudFallbackToLocal` 且云端抛 `WorkerException`，自动降级本地，保证无人值守不丢数据。
- 切换模式只改 `AppSettings.StorageMode`，运行期生效（每读写即时读取设置）。`StorageFactory.MigrateAsync` 通过 导出→导入（按 rev 合并）在两端间搬运。

### 关于 SQLite 库偏离（重要）
需求原文为 `System.Data.SQLite`。该库主要面向 .NET Framework，在 .NET 8/10/11 上原生互操作不稳定，可能运行期加载失败，违背“能编译能运行/无人值守”的硬约束。经用户确认改用 **`Microsoft.Data.Sqlite`**：同为 SQLite 引擎、`Microsoft.Data` 体系、.NET Core 原生支持。表结构、SQL、行为与需求一致。

## 4. Cloudflare Worker 契约（两端一致）

- 入口：`POST /rpc` `{op, entity, id, record}`；`GET /health`。鉴权 `Authorization: Bearer WORKER_SECRET`。
- `op`：`init|health|upsert|get|list|remove|clear|export|import`。响应 `{ok,data,error}`。
- 表：`todos/notes/clipboard/tasks`，列与 `src/NyxWeave.Storage/Schema.cs` 完全一致；`cloud/d1/schema.sql` 与 `cloud/worker/worker.js` 都镜像同一份。
- 一致性证据：`ParityTests` 从磁盘核对 schema.sql / worker.js 与 C# Schema.cs / WorkerProtocol 的表名、列、op、camel↔snake 映射；`CloudContractTests` 用「假 Worker」（内存版 + 真 Socket 版，均复用同一 Schema 的 SQLite 后端）跑通客户端契约 + 真 HTTP 端到端。

## 5. AI Agent 集成

- 抽象 `IAgent { Id, DisplayName, ProbeAsync, RunAsync }`；`AgentRegistry : IAgentResolver` 按 Id 解析 + `DescribeAsync` 探测。
- `CodeBuddyAgent`：优先 PATH 上的 `cbc/codebuddy` shim；否则用本机 `node` 执行 WorkBuddy 安装目录内嵌的 `cli/bin/codebuddy`，非交互 `cbc -p <prompt>`，捕获 stdout/stderr/退出码，超时 `Kill(entireProcessTree)`。`ProcessStartInfo.ArgumentList` 传参避免引号注入。
- `DesktopAppAgent`：CLI 不可用时回退，启动 WorkBuddy 本体 / `workbuddy-ai://`（无法非交互取结果，记为已派发）。
- `MockAgent`：success/fail/timeout + 可控延迟，确定性强，测试与“演练模式”用。
- 调用优先级在 `AutomationEngine.DispatchTodoAsync`：置 InProgress→跑 Agent→成功 Done+记录 / 失败 回 Pending+LastError+日志。带重试次数与全局开关。

## 6. 自适应缩放

- 窗口：`FormBorderStyle.None` + `WM_NCHITTEST` 边缘缩放 + `window.drag` 拖拽 + Win11 DWM 圆角。`PerMonitorV2`（项目属性 `ApplicationHighDpiMode` + manifest 已移除 DPI 项，避免 WFAC010 冲突）。
- 内容：WebView2 用虚拟域 `app.local` 加载本地前端；响应式 CSS（Flex/Grid + 媒体查询，覆盖窄屏/小窗/竖屏/超宽屏）；“界面缩放比例” 经注入 `document.documentElement.style.zoom` 实现（0=跟随系统 DPI）。
- 限制说明：多分辨率/多 DPI 已通过响应式布局与缩放设置项支持并在代码层覆盖；像素级跨机型截图需真机手动复核（见 TESTS.md）。

## 7. 配置与密钥

- `appsettings.json`（明文）：存储模式、调度间隔、超时提前量、Agent 超时/重试、缩放、主题、自启、剪贴板开关等。
- `secure.bin`（DPAPI 当前用户域加密）：CF API Token、Worker 共享密钥、Account/Database ID、Worker URL。`SettingsStore` + `ISecretProtector`（App 注入 `DpapiSecretProtector`，测试注入假实现）。损坏/解密失败回退默认、绝不崩。

## 8. 线程模型

- UI：单 STA 线程（WinForms）。WebView2 CoreWebView2 仅在创建线程（UI）访问；`WebMessageReceived` 在 UI 线程，`async void` 处理并 `await` 控制器后回投——续体回到 UI 线程，满足 WebView2 线程约束。
- 后台：`AppController` 启动 `Task` 巡检循环（线程池），按 `SchedulerIntervalSeconds` 调 `AutomationEngine.RunTickAsync`。SQLite 每操作短连接，线程安全。
- 跨线程 UI：引擎通知/状态变化经 `INotifier → 控制器事件 → MainForm.BeginInvoke` 回投到 UI 线程推送/弹通知，绝不在后台线程直接碰 WebView/托盘。
- 韧性：循环 `try/catch` 持续运行；存储、Agent、脚本、云均有超时/重试/兜底；单模块失败不影响整体。

## 9. 无人值守可靠性要点

- 云端不可用自动降级本地（双写/仅云）。
- Agent 调用失败标记并记录，不抛出打断循环。
- 配置/DB 损坏回退默认。
- 启动支持 `--minimized` 后台常驻托盘；崩溃日志写 `logs/`。
