// NyxWeave 自有服务器（Linux/Windows）—— 在 workerd 引擎（Miniflare v3）上跑<b>同一份</b> cloud/worker/worker.js。
// 优点：桌面端“Worker 同步 / 自有服务器同步”通道无需任何代码分叉，只是把 BaseUrl 指向本服务。
// D1：用 Miniflare 的本地 D1（持久化为 SQLite 文件），表结构与列名和 Cloudflare D1 完全一致，
//     因此“直连 D1 / Worker”三端（本地 SQLite、Cloudflare D1、本自有服务器 D1）可无损互读。
import { readFileSync, existsSync } from "node:fs";
import { fileURLToPath } from "node:url";
import path from "node:path";
import { Miniflare } from "miniflare";

const here = path.dirname(fileURLToPath(import.meta.url));
const repoRoot = path.resolve(here, "..", "..");
const workerPath = process.env.NYX_WORKER || path.join(repoRoot, "cloud", "worker", "worker.js");
const adminDir = process.env.NYX_ADMIN || path.join(repoRoot, "cloud", "admin");
const dataDir = process.env.NYX_DATA || path.join(here, ".mf-data");
const persist = existsSync(dataDir) || true;

const port = Number(process.env.PORT || 8787);
const secret = process.env.WORKER_SECRET || "";

const mf = new Miniflare({
  modules: true,
  script: readFileSync(workerPath, "utf8"),
  d1Databases: { DB: "nyxweave" },          // env.DB —— 本地 D1（SQLite 持久化）
  assets: { directory: adminDir, binding: "ASSETS" }, // env.ASSETS —— 管理台静态页
  persist: dataDir,                          // 落盘，重启不丢
  bindings: { WORKER_SECRET: secret, APP_NAME: "NyxWeave Self-Host", ...(secret ? {} : {}) },
  // WORKER_SECRET 建议用环境变量而非明文 binding；这里若为空则等同“无鉴权”，仅供内网/本机试用。
  globalScope: false,
  https: process.env.NYX_HTTPS === "1",
});

// 转发到本机的 workerd 服务（Miniflare.dispatchFetch 内部路由）
const nodeServer = await import("node:http").then((m) => m.createServer(async (req, res) => {
  const url = new URL(req.url, `http://${req.headers.host || "localhost"}`);
  const headers = {};
  for (let i = 0; i < req.headers.length; i += 2) headers[req.headers[i]] = req.headers[i + 1];
  const body = (req.method === "GET" || req.method === "HEAD") ? undefined : await readBody(req);
  try {
    const resp = await mf.dispatchFetch(url.toString(), { method: req.method, headers, body });
    res.statusCode = resp.status;
    for (const [k, v] of resp.headers) res.setHeader(k, v);
    res.end(Buffer.from(await resp.arrayBuffer()));
  } catch (e) {
    res.statusCode = 500; res.end("workerd error: " + (e && e.message));
  }
}));
async function readBody(req) {
  const chunks = [];
  for await (const c of req) chunks.push(c);
  return Buffer.concat(chunks);
}
nodeServer.listen(port, () => console.log("[nyx-selfhost] workerd 引擎监听 http://0.0.0.0:" + port + "（WORKER_SECRET " + (secret ? "已设" : "未设=不鉴权") + "）"));
