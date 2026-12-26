# NyxWeave 同步设计（Sync）

本地 **SQLite 永远是权威缓存**；其余通道以「双向合并」与本地对齐。所有通道复用同一个引擎，互不影响、可并行开启。

## 防重复 / 缺失 / 混乱 / 时间 / 乱码 的机制
- **去重防重复**：每条记录客户端生成稳定 GUID `id` 为主键；合并按 `id` 对齐，重复同步幂等（rev-LWW upsert：`ON CONFLICT(id) DO UPDATE ... WHERE excluded.rev >= table.rev`）。
- **不漏数据（缺失）**：同步是「导出两端全量（含删除墓碑）→ 合并 → 写回两端」，本地与对端各自都补齐对方较新的行。
- **不乱（冲突/混乱）**：冲突以 `rev` 新者胜；`rev` 相等比 `updatedAt`(UTC)；再相等比来源（`ui`>`engine`>`sync`）；最后比 `id` 字典序——**确定性**，多端反复同步收敛到同一结果。删除用**墓碑**（`deleted=true` + `rev++`）随 rev 传播，不会被“复活”。
- **时间错误**：所有时间戳统一 **UTC**，ISO-8601 往返格式（`"O"`）存储/传输；比较一律 `ToUniversalTime()`。
- **乱码**：传输/落盘全链路 **UTF-8**（JSON 不转义非 ASCII；文件原子写 UTF-8 无 BOM；D1/SQLite 文本列 UTF-8）。已用含中文+emoji 的往返测试覆盖。

## 同步引擎
`SyncEngine.SyncChannelAsync(channel, remote)`：`local.export → remote.export → SyncMerger.Merge → 写回双方`。
`SyncService` 按设置构建已启用通道的 provider 并依次跑；单次失败只记该通道报告，不影响其它通道与本地数据。

## 5 条通道
| # | 通道 | provider | 传输 | 鉴权 | 适用 |
|---|------|----------|------|------|------|
| 1 | 本地文件（离线） | `FileSyncProvider` | 目录内 `nyxweave.snapshot.json`（UTF-8，原子写） | 无（靠文件系统权限） | 断网备份、网盘/移动介质搬运 |
| 2 | 局域网设备 | `CloudflareD1Provider`(Worker协议) + App 内置 `LanSyncServer` | `http://<ip>:<port>/rpc` | `Authorization: Bearer <LanPin>` 一次性配对 | 同网段两台 NyxWeave 互相同步 |
| 3 | Cloudflare Worker | `CloudflareD1Provider` | `https://…workers.dev`/自定义域 `/rpc` | 桌面 `Bearer WORKER_SECRET`；浏览器登录会话 | 多端云同步 + **浏览器管理台（带登录）** |
| 4 | 直连 D1 | `D1DirectProvider` | `api.cloudflare.com` D1 REST `/query` | 仅需 **D1 读写权限 API Token**（无前台） | 想直接落库、且与 Worker 版**互读无损** |
| 5 | 自有服务器 | `CloudflareD1Provider` | 你服务器上的同一份 `worker.js`（workerd/Miniflare 容器） | `Bearer WORKER_SECRET` | Linux/Windows 自建，**无需多套代码** |

> 通道 3 与 5 共用「Worker 协议」代码路径，仅 BaseUrl/密钥不同。通道 2/3/5 客户端都走同一个 `WorkerClient`。

## 浏览器管理台（通道 3）
- `cloud/worker/worker.js` 新增：`POST /api/login`（单管理员，PBKDF2-SHA256 120k 迭代，D1 `users`/`sessions` 表，HttpOnly `SameSite=Lax` 会话 Cookie，https 下自动 `Secure`）、`/api/logout`、`/api/me`、`/api/rpc`（会话鉴权，与 `/rpc` 同契约）。
- 首启引导：`users` 表为空时，登录须带 `setupKey === WORKER_SECRET` 才能创建首个管理员；之后仅校验用户名/密码。
- SPA：`cloud/admin/`（FolioUI：`index.html` + `admin.js` + `folio.css/js`），经 Workers Static Assets 部署，登录后增删改查待办/便签/剪贴板/任务（编辑同样 `rev++`、UTC，与桌面互相同步无损）。

## 直连 D1 与 Worker 版“无损互读”
`D1DirectProvider` 的建表 DDL、snake 列名、`rev>=` upsert 语义与 `worker.js` 完全一致；`ParityTests` + 高保真假 D1（SQLite 跑同 SQL）+ 真 D1 e2e（24/24）三重锁定。故 Worker 程序连上同一 D1 可与直连通道互相读写、不丢字段、不串类型。

## 自测覆盖
- xUnit `SyncTests`：merger 各裁决、墓碑、去重；FileSync CJK 往返；引擎 本地↔文件、本地↔假D1；LAN 经 Worker 协议双向合并 + 错误 PIN 拒绝。
- xUnit `ParityTests`：worker.js 登录/管理台路由、users/sessions、ASSETS 绑定、admin SPA 文件、selfhost Dockerfile、D1Direct/SyncMerger 语义。
- `--selftest`：真实二进制内本地↔文件通道端到端（RPC→SyncService→FileSync→落盘）。
- `worker-e2e.mjs`（真 D1）：数据契约 + **登录/会话/管理台 API** 全链路。

## 部署实况（2026-12-05，测试环境）
- 已部署并绑**自定义域名**：`https://nyx.mhzun.top`（zone `mhzun.top`，Cloudflare 代理，**国内可 HTTPS 直连**，已实测）。版本 `52b9d128`；绑定 `env.DB=nyxweave-test` + `env.ASSETS`（管理台 SPA）；已 `secret put WORKER_SECRET`。
- **线上真实 e2e 15/15**（`scripts/worker-live-e2e.mjs`，走真实 HTTPS）：SPA、桌面 `/rpc` 契约（含 CJK/emoji、rev 新者胜）、浏览器登录/会话/管理台 API/登出 全通过。
- 生产加固：`worker.js` 写操作 + `D1DirectProvider` 均加 D1 写限流指数退避重试；PBKDF2 迭代 12000（适配 Workers CPU 上限）。
- 换域名/重部署：改 `wrangler.toml` 的 `routes = [{ pattern = "你的域名", custom_domain = true }]`，跑 `scripts/deploy-cloud-token.ps1`（需 Workers Scripts + D1 编辑 token；脚本 ASCII 兼容 PS5.1）。
- 若不用自定义域名：`*.workers.dev` 在 CN 常被墙；可继续用自定义域名（本例）、模式④ 直连 D1（`api.cloudflare.com` 可达）或模式⑤ 自有服务器。


