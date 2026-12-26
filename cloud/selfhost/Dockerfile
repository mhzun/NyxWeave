# NyxWeave 自有服务器镜像：在 workerd 运行时（通过 Miniflare）跑同一份 cloud/worker/worker.js。
# Linux 与 Windows 均可（Docker Desktop / Docker Engine）。数据落在卷 /data（Miniflare 持久化 D1→SQLite）。
# 构建（在仓库根目录）：
#   docker build -f cloud/selfhost/Dockerfile -t nyxweave-selfhost .
# 运行：
#   docker run -d -p 8787:8787 -v nyx_data:/data -e WORKER_SECRET=<与桌面一致> nyxweave-selfhost
# 然后桌面“自有服务器同步”里填 http://<服务器IP>:8787 与同一密钥即可。
FROM node:22-alpine
WORKDIR /app
COPY cloud/selfhost/package.json ./
RUN npm install --omit=dev
COPY cloud/worker ./worker
COPY cloud/admin ./admin
COPY cloud/selfhost/server.mjs ./
ENV PORT=8787 NYX_DATA=/data NYX_WORKER=/app/worker/worker.js NYX_ADMIN=/app/admin
EXPOSE 8787
VOLUME ["/data"]
CMD ["node", "server.mjs"]
