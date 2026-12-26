# NyxWeave 自有服务器（模式 5）

用 Docker 在 Linux/Windows 上跑**与 Cloudflare 版同一份 `cloud/worker/worker.js`**——基于 workerd 运行时（Miniflare v3），
桌面端无需任何额外代码：把「自有服务器同步」的 URL 指到这里即可（协议、鉴权、数据契约与 Cloudflare Worker 完全一致）。

## 特性
- **同一份 Worker 代码**：worker.js 直接复用，Cloudflare ↔ 自有服务器 ↔ 直连 D1 三端 schema/列名/rev-LWW 一致，可无损互读。
- **本地 D1（SQLite 持久化）**：容器卷 `/data` 保存，重启不丢；表结构等同 Cloudflare D1。
- **浏览器管理台（含登录）**：`cloud/admin` 作为静态资源随容器提供，访问 `http://服务器:8787/` 即可登录管理。

## 构建 & 运行
```bash
# 仓库根目录
docker build -f cloud/selfhost/Dockerfile -t nyxweave-selfhost .
docker run -d --name nyxweave -p 8787:8787 \
  -v nyx_data:/data \
  -e WORKER_SECRET=换成你自己的强随机串 \
  nyxweave-selfhost
```
- `WORKER_SECRET` 同时是：桌面端 RPC 的 Bearer 密钥 **和** 浏览器管理台首次设置的 `setupKey`。
- 首次访问 `http://服务器:8787/` → 输入用户名/密码 + setupKey(=WORKER_SECRET) 创建首个管理员，之后只需用户名/密码。

## 不用 Docker（Node 直接跑）
```bash
cd cloud/selfhost && npm install
WORKER_SECRET=xxx node server.mjs      # 监听 8787
```

## 桌面端接法
设置 → 同步 → 「自有服务器」：开启，填 `http://<服务器IP>:8787` 与 `WORKER_SECRET`，保存后「立即同步」。

## 生产加固（建议）
- 反向代理（Nginx/Caddy）加 HTTPS，Cookie 在 https 下自动 `Secure`（worker.js 已处理）。
- 仅在内网/VPN 暴露，或加 IP 白名单。
- 定期备份卷 `/data`（即 SQLite 数据文件）。

## docker-compose 示例
```yaml
services:
  nyxweave:
    build: { context: ., dockerfile: cloud/selfhost/Dockerfile }
    ports: ["8787:8787"]
    volumes: ["nyx_data:/data"]
    environment: { WORKER_SECRET: "换成你自己的强随机串" }
    restart: unless-stopped
volumes: { nyx_data: {} }
```
