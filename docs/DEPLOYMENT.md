# NyxWeave Cloudflare D1 部署步骤

桌面端不能直连 D1，必须经 Worker 暴露 HTTP API。推荐先建 **测试** D1 + Worker 验证，再上 **正式**。

> **本次已由助手用你提供的 Token 实测完成（测试环境）**：
> - 已建 D1 `nyxweave-test`（uuid `3f1baa32-a97b-49c9-9fb5-3b5652e4c372`）。
> - 已通过 D1 query API 应用 `cloud/d1/schema.sql`（9/9 语句成功，四表建立）。
> - 已用 `wrangler deploy` 部署 Worker：`https://nyxweave-d1-test.1828763805.workers.dev`，绑定 `env.DB → nyxweave-test`。
> - 已用 `scripts/worker-e2e.mjs` 把**部署的 worker.js 代码直连真 D1** 跑通 15/15（建表/健康/增删改查/rev 新者胜/软删）。
> - 说明：本机 `*.workers.dev` 被网络阻断（超时），故 worker↔D1 端到端用「node 运行 worker.js + CF D1 API 作为 env.DB」验证；你在手机/其他网络打开该 URL 即可走完整 HTTP 链路。
> - `WORKER_SECRET` 未在部署时设置（API 端点 405），桌面连接前请按下方 A.5 设一次共享密钥。

## 前置

1. 安装/可用 Cloudflare Worker CLI（wrangler）：
   ```powershell
   npx wrangler --version        # 或 npm i -g wrangler; wrangler --version
   npx wrangler login            # OAuth 登录（过期时重新登录）
   ```
   > 用 `CLOUDFLARE_API_TOKEN` + `CLOUDFLARE_ACCOUNT_ID` 环境变量也可免交互式跑 wrangler（本次即用 Token 部署，未依赖已失效的 OAuth）。
2. 记下你的 **Account ID**（`npx wrangler whoami` 或 dash.cloudflare.com 右侧）。

## A. 测试环境

```powershell
# 1) 建测试 D1（记下输出的 database_id）
npx wrangler d1 create nyxweave-test

# 2) 填 cloud/worker/wrangler.toml：account_id、database_id；name=nyxweave-d1-test, database_name=nyxweave-test

# 3) 应用 schema（与本地表结构一致）
npx wrangler d1 execute nyxweave-test --file=./cloud/d1/schema.sql --yes

# 4) 部署 Worker（得到 https://nyxweave-d1-test.<subdomain>.workers.dev）
cd cloud/worker
npx wrangler deploy

# 5) 设共享密钥（自定义一个强随机串，后面桌面端要填同一个）
npx wrangler secret put WORKER_SECRET

# 一键脚本（封装上面 1–5，需已登录）：
powershell -ExecutionPolicy Bypass -File scripts\deploy-worker.ps1
```

### 应用 worker 域名注意
裸 `*.workers.dev` 在部分网络不可达。若你的网络如此，请给 Worker 绑定**自定义域名**（Cloudflare 域内），桌面端就填该自定义域名 URL。

## B. 桌面端连接

设置 → Cloudflare D1 连接：
- Worker URL：上一步域名（如 `https://d1api.yourdomain.com` 或 `https://nyxweave-d1-test.xxx.workers.dev`）
- Worker 共享密钥：与 `WORKER_SECRET` 相同
- Account ID / D1 Database ID：填测试库的（用于展示与校验）

保存后点「测试连通」应显示健康；点「一键建表并迁移到云端」执行 init 建表并把本地数据导入 D1（按 rev 新者胜合并）。密钥与 Token 经 DPAPI 加密存本机。

## C. 正式环境

复制同样步骤，改为正式命名（避免污染测试库）：
```
npx wrangler d1 create nyxweave-prod
# wrangler.toml: name=nyxweave-d1, database_name=nyxweave-prod, database_id=<prod>, account_id=<你的>
npx wrangler d1 execute nyxweave-prod --file=./cloud/d1/schema.sql --yes
cd cloud/worker; npx wrangler deploy
npx wrangler secret put WORKER_SECRET
```
桌面端在设置里改 Worker URL/密钥/Database ID 指向正式库即可；或建两套 Worker 在需要时切换。

## D. 真实 D1 集成测试（可选，CI/手动）

```powershell
$env:NYX_LIVE='1'
$env:NYX_WORKER_URL='https://<worker-url>'
$env:NYX_WORKER_SECRET='<secret>'
powershell -ExecutionPolicy Bypass -File scripts\run-tests.ps1
# D1LiveTests 此时才连真库读写；未设这些环境变量时自动跳过（不失败）
```

## 表结构

`todos / notes / clipboard / tasks` 四表，列见 `cloud/d1/schema.sql`，与 `src/NyxWeave.Storage/Schema.cs`、`cloud/worker/worker.js` 列映射三处镜像一致（`ParityTests` 校验）。所有写入带 `rev`，`ON CONFLICT(id) DO UPDATE ... WHERE excluded.rev >= <t>.rev` 实现「新者胜」幂等合并；删除为软删除（墓碑），`list` 过滤 `deleted=0`。
