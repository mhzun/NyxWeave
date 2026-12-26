# NyxWeave 夜织

聚合式全系统自动化桌面软件：待办管理 + AI 自动推进 + 定时任务 + 剪贴板/便签一体；存储支持「本地 SQLite」与「免费 Cloudflare D1」双模式可切换；能绑定并调用系统 AI Agent 自动推进任务。仅 Windows。

- 桌面框架：**WinForms 宿主 + WebView2 前端**（无边框窗口、托盘、通知、开机自启）
- 前端 UI：复用本地组件库 **FolioUI**（`G:\File\Project\FolioUI`）
- 通信：WebView2 **JS Bridge**（`chrome.webview.postMessage` ↔ `WebMessageReceived`）
- 本地存储：**Microsoft.Data.Sqlite**（同 SQLite 引擎，.NET 8+ 原生稳定）
- 云存储：**Cloudflare D1**，经 **Cloudflare Worker** 暴露 HTTP API 访问（桌面端不能直连 D1）
- AI Agent：**WorkBuddy AI 自带的 CodeBuddy CLI（`cbc`）** 为主，桌面本体回退，另含 Mock Agent

> 关于技术栈偏离：需求写的是 `System.Data.SQLite`，经确认为可运行性改用 `Microsoft.Data.Sqlite`（同引擎、Core 原生支持，避免 .NET 10/11 上加载失败）。详见 `docs/ARCHITECTURE.md`。

## 同步（5 通道，本地 SQLite 为权威缓存）
1. **本地文件（离线）**：把权威快照镜像为目录里的 UTF-8 JSON 文件，断网可用、可被网盘/移动介质搬运。
2. **局域网设备**：本机内置 HTTP 服务，手动填对端 `IP:端口` + 一次性 PIN 配对，双向合并。
3. **Cloudflare Worker**：多端云同步 + **浏览器管理台（带登录，FolioUI）**；桌面 `Bearer WORKER_SECRET`，浏览器用户名/密码会话。
4. **直连 Cloudflare D1**：无前台，仅需具备 D1 读写权限的 **API Token**；数据库名会保存并校验解析为 UUID；与 Worker 版**同库无损互读**。
5. **自有服务器（Linux/Windows）**：用 Docker（workerd 引擎）跑**同一份** `worker.js`，桌面端把 URL 指过去即可，无需第二套代码（见 `cloud/selfhost/`）。

所有通道共用一个双向合并引擎：`rev` 新者胜、删除用墓碑传播、UTC 时间戳、UTF-8、幂等 upsert——防重复/缺失/混乱/时间错误/乱码。详见 **`docs/SYNC.md`**。

---

---

## 目录结构

```
NyxWeave/
├─ src/
│  ├─ NyxWeave.Core/        领域模型、枚举、状态机、IStorageProvider/IAgent 接口、SettingsStore、AutomationEngine
│  ├─ NyxWeave.Storage/     LocalSqliteProvider、CloudflareD1Provider、DualWriteProvider、WorkerClient、Schema
│  ├─ NyxWeave.Agents/      CodeBuddyAgent、DesktopAppAgent、MockAgent、AgentRegistry、ProcessCommandRunner
│  └─ NyxWeave.App/         WinForms+WebView2 宿主、JS Bridge、托盘、自启、通知、剪贴板监听、调度循环、前端 wwwroot
├─ tests/NyxWeave.Tests/     单元+集成+契约+结构一致性+真云(可选)测试
├─ cloud/
│  ├─ worker/               worker.js（D1 HTTP API）+ wrangler.toml
│  └─ d1/schema.sql         D1 建表 SQL（与本地 SQLite 结构一致）
├─ scripts/                 build.ps1 / run.ps1 / run-tests.ps1 / smoke.ps1 / ui-autotest.ps1 / worker-e2e.mjs / desktop-ctl.ps1（OS 级操控）/ deploy-worker.ps1
├─ reports/                 一键测试生成的 test-report.md + GUI 截图
├─ docs/                    ARCHITECTURE.md / DEPLOYMENT.md / TESTS.md
└─ NyxWeave.slnx
```

---

## 构建 / 运行 / 测试（一键）

前置：本机已具备 .NET 8 SDK（本仓库 SDK 10/11 亦可，目标框架 net8.0(-windows)）、WebView2 Runtime（Edge 自带）。

```powershell
# 构建（Release）
powershell -ExecutionPolicy Bypass -File scripts\build.ps1 -Configuration Release

# 运行
powershell -ExecutionPolicy Bypass -File scripts\run.ps1 -Configuration Release

# 全量测试门：build + 单测/集成 + 无头端到端自测 +（可选 GUI 冒烟），生成 reports\test-report.md
powershell -ExecutionPolicy Bypass -File scripts\run-tests.ps1 -Gui

# 仅无头自测（真实二进制跑全链路，不弹窗、不碰你真实数据）
src\NyxWeave.App\bin\Debug\net8.0-windows\NyxWeave.exe --selftest
```

`run-tests.ps1` 退出码 0 表示 **0 错误 0 失败**。当前结果见 `reports/test-report.md`：
**build · 75 单测/集成 · 16 无头自测 · GUI 冒烟 · 12/12 真机 UI 自动化全流程 · 15/15 真实 Cloudflare D1 Worker 端到端 = ALL GREEN**。

### 更多命令

```powershell
# 启动并预置示例数据（覆盖全部状态，便于查看完整界面）
src\NyxWeave.App\bin\Release\net8.0-windows\NyxWeave.exe --seed-demo

# 真实应用里逐个功能点击 + 每步截图（写到目录，产出 manifest.json）
powershell -ExecutionPolicy Bypass -File scripts\ui-autotest.ps1 `
  -Exe src\NyxWeave.App\bin\Release\net8.0-windows\NyxWeave.exe -Out reports\gui-auto

# 浏览器直接预览前端（脱离宿主、内置 mock 数据）：用任意浏览器打开
start src\NyxWeave.App\wwwroot\index.html

# 真实 D1：用 CF 凭据把已部署 worker.js 直连真 D1 跑端到端
$env:CF_TOKEN='...'; $env:CF_ACCOUNT='...'; $env:CF_DB='<d1-uuid>'; node scripts\worker-e2e.mjs

# 完整门（含真机 UI 自动化 + 真云）：
powershell -ExecutionPolicy Bypass -File scripts\run-tests.ps1 -Gui -Cloud

# 操控电脑做 OS 级测试（已安装 desktop-automation skill）：
powershell -ExecutionPolicy Bypass -File scripts\desktop-ctl.ps1 -Cmd windows
powershell -ExecutionPolicy Bypass -File scripts\desktop-ctl.ps1 -Cmd move -Hwnd <n> -X 150 -Y 120 -W 380 -H 760
powershell -ExecutionPolicy Bypass -File scripts\desktop-ctl.ps1 -Cmd shot -Hwnd <n> -Out shot.png
powershell -ExecutionPolicy Bypass -File scripts\desktop-ctl.ps1 -Cmd click -Hwnd <n> -X 407 -Y 74
```

---

## AI Agent（重要）

- 主 Agent = WorkBuddy AI 自带的 **CodeBuddy CLI（`cbc`）**，已正确走 `CODEBUDDY_FORCE_LITE_WB_BUNDLE=1` 非交互 `-p`。
- **需一次性登录**才能跑真实模型：实测独立 cbc 返回 `Authentication required`（桌面本体登录态不与独立 CLI 共享）。启用真实 AI：
  ```powershell
  node "E:\Program Files\WorkBuddyAI\resources\app.asar.unpacked\cli\bin\codebuddy" login
  ```
  登录前点「交给 AI 执行」会返回可操作的“需登录”提示并标记，不影响其它功能。
- 已内置 **Mock 演练 Agent**：到点自动推进、状态流转、结果/日志、UI 实时刷新全链路用 Mock 已真机跑通（见 `reports/test-report.md` 第 5 节 step 9→10「已完成」）。

---

## UI 设计

界面基于 FolioUI 重做：统一 8px 栅格与控件高度（搜索/下拉/按钮/图标按钮一致）、左右边缘严格对齐、卡片左右分栏互不重叠、状态徽标/优先级点/元数据行语义着色（进行中脉冲点+进度条、已超时红块、已完成绿块）、弹窗可滚动防截断、暗色对比增强。动效：标签滑动指示条、卡片错峰入场+FLIP、悬停上浮、按钮按压、骨架屏 shimmer、logo 呼吸、不确定进度条。多分辨率（宽/窄/超宽）与明/暗主题已用无头 Edge 截图验证。

---

## 功能概览

| 模块 | 说明 |
|---|---|
| 待办 | 状态：未完成/进行中(AI工作中,带不确定进度条)/已完成/已超时/即将超时(提前量可配)。字段：标题/描述/截止时间/优先级/绑定Agent/执行结果+日志。增删改查、筛选排序、手动改状态、立即执行。 |
| AI 自动推进 | 到点自动交给绑定 Agent（无需确认）；优先 CLI `cbc -p`，回退桌面本体；执行置进行中→成功已完成+记录结果→失败标记+写日志。抽象 `IAgent` 可增删。 |
| 定时任务 | 到点触发：提醒弹窗、执行本地脚本、启动程序、触发 AI 任务；支持一次性/间隔/每天/每周调度，与待办打通。 |
| 剪贴板 | 文本/图片历史监听（去重、可配上限、图片存盘）、一键复制回；便签支持 AI 润色/总结/翻译选中文本。 |
| 系统 | 开机自启（HKCU Run，可关）、启动是否显示主窗（否则后台托盘）、托盘图标+右键菜单、通知（托盘气泡+应用内 Toast）。 |
| 存储 | 仅本地 / 仅云端 / 本地+云双写，设置里随时切；一键建表并迁移；云端失败自动降级本地，无人值守不丢数据不崩溃。 |
| 自适应 | PerMonitorV2 DPI 感知；WebView2 内容用响应式布局 + 媒体查询；界面缩放比例 跟随系统/80/100/120%（CSS zoom）。 |

---

## 启用真实 Cloudflare D1

**本次已用你提供的 Token 实测完成（测试环境）**：建 D1 `nyxweave-test` → 应用 `schema.sql` → 部署 Worker `https://nyxweave-d1-test.1828763805.workers.dev` → `worker.js ↔ 真 D1` 端到端 15/15 通过（详见 `docs/DEPLOYMENT.md`）。在应用 **设置 → Cloudflare** 填 Worker URL + 共享密钥 + Account/Database ID（DPAPI 加密存本地）即可切换/双写/迁移。注意：本机 `*.workers.dev` 被网络阻断，该 HTTP 跳需在可达网络验证；DB 层已直连真机验证。

---

## 安全

- CF API Token / Worker 共享密钥经 **DPAPI（当前用户域）加密**存 `%LOCALAPPDATA%\NyxWeave\secure.bin`，**不进源码、不进日志**。
- 敏感信息只在你本机该用户下可解密。
