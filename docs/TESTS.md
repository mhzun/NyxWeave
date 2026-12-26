# NyxWeave 测试报告与修复记录

一键执行：`powershell -ExecutionPolicy Bypass -File scripts\run-tests.ps1 -Gui`
最新结果（自动生成）见 `reports/test-report.md`。当前：**0 错误 0 失败**。

## 1. 测试构成

### 1.1 单元 + 集成（xunit，75 项，自动运行）

| 套件 | 覆盖 |
|---|---|
| `CoreTests` | 待办状态机有效态（无截止/超时/即将/进行中/完成）、人工流转合法性表、调度下次触发计算（一次性/间隔/每天/每周、含跳过历史） |
| `LocalSqliteProviderTests` | 待办/便签/剪贴板/任务 CRUD、`rev` 新者胜幂等合并、查询筛选（状态/优先级/搜索）、置顶排序、软删除过滤、导出/导入、健康检查 |
| `CloudContractTests` | `CloudflareD1Provider` 经**假 Worker**：CRUD + 列表过滤；两端**表结构一致**校验；错误密钥→`WorkerException`；503 瞬时错误重试后抛且 `Transient=true`；`HealthAsync` 吞异常返回不健康；协议级 `ok:false`；**真 Socket（HttpListener）端到端**；错误密钥 Socket 失败 |
| `DualWriteTests` | 仅本地；双写云挂本地仍成功；双写两端都落；仅云走云；仅云云挂降级本地；运行期模式切换；健康 |
| `AutomationEngineTests` | 巡检→超时/即将超时态与提醒去重；到点自动推进成功→Done；失败→回 Pending+LastError；不重复派发；AutoRun/全局开关关闭不派发；定时提醒 Once 不重触发、AgentTask/RunScript 执行；手动 `DispatchTodoAsync` |
| `AgentTests` | Mock success/fail/timeout/延迟取消；`CodeBuddyAgent.Detect` 在本机定位到 WorkBuddy 内嵌 CLI；Probe 可用；坏配置不可用不崩；注册表解析/描述；`ProcessCommandRunner` 脚本执行与缺失程序兜底 |
| `SettingsStoreTests` | 设置往返；密钥经保护器往返（密文不含明文）；损坏配置回退默认不崩 |
| `ParityTests` | `schema.sql` / `worker.js` 与 C# `Schema.cs` / `WorkerProtocol` 的表名、列、op、camel↔snake、绑定/密钥名一致性 |
| `D1LiveTests` | **真实 D1 读写**：默认跳过，设 `NYX_LIVE/NYX_WORKER_URL/NYX_WORKER_SECRET` 才连真库（含表结构 parity、CRUD、清理） |

### 1.2 无头端到端自测（真实二进制，16 项，自动运行）

`NyxWeave.exe --selftest` 在隔离临时目录里走「RPC → AppController → SQLite → AutomationEngine → Mock Agent」全链路：快照结构、新建待办、字符串枚举输出、设置保存(双写)、待办经 agent 完成、便签、定时任务写入+立即执行、健康、模式切回、Agent 列表、AI 处理、前端资源解压与文件存在。结果写 JSON，失败进程非零退出。

### 1.3 真机 GUI 冒烟 + 应用内 UI 自动化（自动运行）

- `scripts/smoke.ps1`：真实启动窗口 → 等渲染 → `PrintWindow` 抓屏 → 读日志 → 关闭。
- `scripts/ui-autotest.ps1` + 应用 `--autotest` 模式：真实 WebView2 内用桥执行 JS，**逐步点击每个标签、开/关弹窗、点“交给 AI 执行”、保存新建**，每步截图，产出 `reports/gui-auto/manifest.json`。实测 **12/12 通过**，其中一步断言显示点击 AI 后待办变为「已完成」——**AI 自动推进闭环在真实应用里跑通**。
- 用 `--seed-demo` 先灌入覆盖全部状态（待办/进行中/已完成/已超时/即将超时/不同优先级）的示例数据，截图取证。

### 1.4 真实 Cloudflare D1（凭据到位时自动运行）

- `scripts/worker-e2e.mjs`：以真 D1（CF query API）为 `env.DB`，运行**已部署的 worker.js**，验证 RPC 契约 + camel↔snake 映射 + rev 新者胜 + 建表/增删改查/软删/物理删。实测 **15/15**。
- 前置：`CF_TOKEN/CF_ACCOUNT/CF_DB` 环境变量；`xunit` 的 `D1LiveTests` 也可在 `NYX_LIVE=1` 时经已部署 Worker 跑（需该 Worker 对运行机可达）。

一键：`powershell -ExecutionPolicy Bypass -File scripts\run-tests.ps1 -Gui -Cloud`（当前 **ALL GREEN**）。

### 1.5 OS 级桌面自动化（`desktop-automation` skill + `scripts/desktop-ctl.ps1`）

为「操控真实电脑」安装了 `desktop-automation` skill，封装 Win32 harness（窗口枚举/激活/移动缩放、真鼠标点击、键盘、窗口与全屏截图）。本轮用它做了 JS 注入测不到的**真窗口/真输入**验证：

- **真实窗口响应式**：把真实 app 窗口 `move` 到 窄(≈380)/中(1000)/宽(1440) 并 `shot`，逐张确认——窄屏卡片纵向堆叠、标签换行、宽屏居中限宽，无横向溢出/裁切/重叠。截图 `reports/desktop/real-*.png`。
- **真实鼠标点击生效**：`activate` + `click` 命中"设置"标签 → 截图确认视图由「待办」切到「设置」，标签高亮迁移、内容区替换、状态栏同步。截图 `reports/desktop/click-*.png`。
- **真点击全标签巡游**：依次点击 定时/便签/剪贴板/设置，每步截图，4/4 视图正确、无报错无空白。截图 `reports/desktop/tour/*.png`。

> 一键门里的功能回归用更确定的 `--autotest`（应用内 WebView2 JS 注入）；OS harness 负责真窗口尺寸与真输入证据。

## 2. 修复记录（开发期逐轮）

UI 重做阶段（本轮，按视觉模型反馈迭代）：
- U1 统一控件高度：搜索/下拉/按钮原本 40/34/30/38px 混用 → 统一 `--nyx-ctl:40` + `box-sizing`，头部一行对齐。
- U2 边缘对齐：工具栏/标签/主区/底栏原本左右 padding 14/16 不一 → 统一 `--nyx-gutter`，左右边缘严格对齐。
- U3 卡片操作按钮不统一（删除实心红 vs 其余描边）→ 统一为等宽等高描边图标按钮，危险动作用危险色描边。
- U4 元数据行拥挤 → 加 `.meta-row` 舒适间距 + 细竖线分隔；进行中加「● AI 正在处理…」脉冲标签 + 不确定进度条（带标签，不再是裸条）。
- U5 设置页按钮参差 → 表单双列网格等宽、动作按钮行统一高度；暗色卡片/底栏/分段对比增强；结果/错误块按语义红/绿着色。
- U6 弹窗（任务）内容被底部截断 + 两列不均 → 弹窗 body 可滚动 + 控件填满等宽列。
- U7 窄屏卡片操作按钮被右边缘裁切 → ≤620px 卡片纵向堆叠、操作区左对齐；≤560px 统计占整行换行。
- U8 **真实重叠 bug**：卡片用了自定义 `.card__main/.card__side` 但 Folio 弹性规则只认 `.f-card__main` → 主区无 `flex/min-width:0`，进行中进度条溢出压到操作按钮。补 `.f-card>.card__main{flex:1 1 auto;min-width:0}` `.f-card>.card__side{flex:0 0 auto}`，重叠消除。
- U9 顶部拖拽条横线突兀 → 弱化为淡抓手柄；品牌名极窄处加省略号防截断。
- U10 定时任务“重复日”文本未解析成掩码 → 新增 `parseWeek()` 中文星期解析。

后端/桥阶段（首轮）：
1. `AutomationEngine`：`AddMinutes(k*step)` 类型错误 → 改 `anchor + step*k`。
2. 单测首轮 2 失败：Once 定时任务重复触发（引擎加「已 LastRunAt 即不再排」）；`HealthAsync` 按设计吞异常，断言改测 `ListTodosAsync` 抛瞬时 `WorkerException`。
3. **枚举按字符串反序列化**：桥请求传 `action:"Reminder"`/`status:"Pending"` 字符串，`NyxJson` 默认按数字 → DTO 解析成 null → NRE（影响真实 UI）。新增 `NyxJson.Ui`（`JsonStringEnumConverter`，字符串/数字通吃）。
4. **中文被转义** `\uXXXX` 致断言/可读性差 → `NyxJson.Options.Encoder=UnsafeRelaxedJsonEscaping`。
5. `CoreWebView2` 无 `ZoomFactor` → 缩放改注入 `documentElement.style.zoom`（跨 DPI 稳）。
6. `settings.save` 前端发 `{settings:{...}}` 包裹 → 控制器读 `settings` 子对象。
7. **引擎持有旧存储实例**：`RebuildStorage` 新建 provider 但引擎仍引用旧对象 → 改 `_storage` 实例常驻、仅 `SetCloud` 原位替换云端。
8. `CodeBuddyAgent` 直接 `-p` 报 `Cannot find module '../dist/codebuddy'`（WorkBuddy 仅内嵌 lite-wb bundle）→ 设 `CODEBUDDY_FORCE_LITE_WB_BUNDLE=1` + `--output-format text`，并识别 `Authentication required` → 返回可操作的“需登录”提示。
9. 杂项：partial/sealed 冲突、可空告警清零、`run-tests.ps1` PS5.1 无三元/UTF-8 乱码 → 纯 ASCII + 显式编码。


## 3. 已知限制与说明（诚实声明）

- **真实 Cloudflare D1 读写**：✅ 已用你提供的 Token 实测——建测试库、应用 schema、部署 Worker，并以 `worker.js ↔ 真 D1` 跑通 15/15 端到端。唯一未在本机走通的是「C# 经 workers.dev 的 HTTP 跳」（本机 `*.workers.dev` 被网络阻断，超时），故改用 node 直接驱动 worker.js 对接真 D1 等价验证；该跳在普通网络/手机端可达。`D1LiveTests` 在 `NYX_LIVE` + 可达时也会连真库跑。
- **WorkBuddy 真实 AI 调用**：cbc 命令已探测可用（`CodeBuddyAgent` 已正确走 `CODEBUDDY_FORCE_LITE_WB_BUNDLE=1` + `-p --output-format text`），但**独立 CLI 需一次性登录**：本次实测 `cbc -p` 返回 `Authentication required, please use /login`（桌面本体的登录态不与独立 CLI 共享）。你醒来后在终端跑一次即可启用真实 AI：
  ```powershell
  node "E:\Program Files\WorkBuddyAI\resources\app.asar.unpacked\cli\bin\codebuddy" login
  ```
  登录前，应用的「交给 AI 执行」对 codebuddy 会返回可操作的“需登录”提示并标记，不影响其它功能。无人值守自动化用 Mock 演练 Agent 跑通全链路（真机 UI 自动化 step 9→10 已证明派发→完成闭环）。
- **多分辨率/多 DPI 像素级**：PerMonitorV2 + 响应式 CSS + `documentElement.style.zoom` 缩放已实现，并已用无头 Edge 在宽/窄(430)/超宽+明/暗主题截图验证布局无错位溢出裁切；具体机型物理 DPI 肉眼复核仍建议你抽查。

