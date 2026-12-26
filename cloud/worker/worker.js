/**
 * NyxWeave Cloudflare Worker —— 暴露 D1 的 HTTP API + 浏览器管理台（带登录）。
 *
 * 数据契约（与 src/NyxWeave.Storage/WorkerContracts.cs 完全一致，桌面端直用）：
 *   GET  /health            -> { ok:true, data:{ database:"ready" } }
 *   POST /rpc  { op, entity, id, record }   鉴权：Authorization: Bearer <WORKER_SECRET>
 *        op: init|health|upsert|get|list|remove|clear|export|import
 *   响应：{ ok:true, data } | { ok:false, error }
 *
 * 浏览器管理台（登录态用 HttpOnly Cookie 会话，存 D1）：
 *   GET  /                  -> 由 Static Assets 提供 FolioUI SPA（无 ASSETS 绑定时回 200 文本提示）
 *   POST /api/login  { username, password, setupKey? }
 *        首个管理员引导：users 表为空时，需带 setupKey === WORKER_SECRET 才能创建；之后仅校验口令。
 *        成功 -> Set-Cookie: nyx_session=<token>; HttpOnly; SameSite=Lax; Path=/
 *   POST /api/logout        -> 失效会话、清 Cookie
 *   GET  /api/me            -> 登录态返回 { ok, user }
 *   POST /api/rpc  {op,...} -> 与 /rpc 同契约，但用会话鉴权（浏览器用）
 *
 * 记录以领域对象 JSON（camelCase，枚举为数字）传输；映射到与本地 SQLite 同构的 typed 表。
 * upsert 采用 rev 新者胜：excluded.rev >= existing.rev 才覆盖，实现幂等与冲突合并（与 D1 直连、本地三方互读无损）。
 */

const COOKIE = "nyx_session";
const SESSION_TTL_S = 60 * 60 * 24 * 14; // 14 天
const PBKDF2_ITER = 12000; // Workers 有 CPU 时间上限（免费版每请求 CPU 很低）；12000 次足够安全且远不超时

// 每个实体的列映射：jsonKey(前端/桌面) <-> dbCol(D1) , type: text|bool|int|iso|nullable
const ENTITIES = {
  todos: {
    table: "todos",
    fields: [
      ["id", "id", "text"], ["title", "title", "text"], ["description", "description", "text"],
      ["dueAt", "due_at", "iso"], ["priority", "priority", "int"], ["status", "status", "int"],
      ["agentId", "agent_id", "text"], ["autoRun", "auto_run", "bool"], ["agentResult", "agent_result", "text"],
      ["agentLog", "agent_log", "text"], ["lastError", "last_error", "text"], ["progress", "progress", "int"],
      ["tags", "tags", "text"], ["soonReminded", "soon_reminded", "bool"], ["overdueReminded", "overdue_reminded", "bool"],
      ["autoDispatched", "auto_dispatched", "bool"], ["createdAt", "created_at", "iso"], ["updatedAt", "updated_at", "iso"],
      ["rev", "rev", "int"], ["deleted", "deleted", "bool"], ["lastSource", "last_source", "text"],
    ],
  },
  notes: {
    table: "notes",
    fields: [
      ["id", "id", "text"], ["content", "content", "text"], ["color", "color", "text"],
      ["pinned", "pinned", "bool"], ["tags", "tags", "text"], ["createdAt", "created_at", "iso"],
      ["updatedAt", "updated_at", "iso"], ["rev", "rev", "int"], ["deleted", "deleted", "bool"], ["lastSource", "last_source", "text"],
    ],
  },
  clipboard: {
    table: "clipboard",
    fields: [
      ["id", "id", "text"], ["kind", "kind", "int"], ["text", "text", "text"],
      ["hash", "hash", "text"], ["imagePath", "image_path", "text"], ["preview", "preview", "text"],
      ["useCount", "use_count", "int"], ["createdAt", "created_at", "iso"], ["updatedAt", "updated_at", "iso"],
      ["rev", "rev", "int"], ["deleted", "deleted", "bool"], ["lastSource", "last_source", "text"],
    ],
  },
  tasks: {
    table: "tasks",
    fields: [
      ["id", "id", "text"], ["name", "name", "text"], ["action", "action", "int"],
      ["payload", "payload", "text"], ["schedule", "schedule", "int"], ["runAt", "run_at", "iso"],
      ["intervalMinutes", "interval_minutes", "int"], ["timeOfDayMinutes", "time_of_day_minutes", "int"], ["weekDays", "week_days", "int"],
      ["enabled", "enabled", "bool"], ["lastRunAt", "last_run_at", "iso"], ["nextRunAt", "next_run_at", "iso"], ["linkedTodoId", "linked_todo_id", "text"],
      ["agentId", "agent_id", "text"], ["lastError", "last_error", "text"], ["createdAt", "created_at", "iso"], ["updatedAt", "updated_at", "iso"],
      ["rev", "rev", "int"], ["deleted", "deleted", "bool"], ["lastSource", "last_source", "text"],
    ],
  },
};

// 建表 DDL（与 src/NyxWeave.Storage/Schema.cs 同构）+ 登录所需的 users/sessions
const SCHEMA = [
  `CREATE TABLE IF NOT EXISTS todos (
     id TEXT PRIMARY KEY, title TEXT NOT NULL DEFAULT '', description TEXT NOT NULL DEFAULT '',
     due_at TEXT, priority INTEGER NOT NULL DEFAULT 1, status INTEGER NOT NULL DEFAULT 0,
     agent_id TEXT, auto_run INTEGER NOT NULL DEFAULT 1, agent_result TEXT, agent_log TEXT, last_error TEXT,
     progress INTEGER NOT NULL DEFAULT -1, tags TEXT NOT NULL DEFAULT '', soon_reminded INTEGER NOT NULL DEFAULT 0,
     overdue_reminded INTEGER NOT NULL DEFAULT 0, auto_dispatched INTEGER NOT NULL DEFAULT 0,
     created_at TEXT NOT NULL DEFAULT '', updated_at TEXT NOT NULL DEFAULT '', rev INTEGER NOT NULL DEFAULT 1,
     deleted INTEGER NOT NULL DEFAULT 0, last_source TEXT);`,
  `CREATE TABLE IF NOT EXISTS notes (
     id TEXT PRIMARY KEY, content TEXT NOT NULL DEFAULT '', color TEXT NOT NULL DEFAULT 'default',
     pinned INTEGER NOT NULL DEFAULT 0, tags TEXT NOT NULL DEFAULT '', created_at TEXT NOT NULL DEFAULT '',
     updated_at TEXT NOT NULL DEFAULT '', rev INTEGER NOT NULL DEFAULT 1, deleted INTEGER NOT NULL DEFAULT 0, last_source TEXT);`,
  `CREATE TABLE IF NOT EXISTS clipboard (
     id TEXT PRIMARY KEY, kind INTEGER NOT NULL DEFAULT 0, text TEXT, hash TEXT, image_path TEXT, preview TEXT,
     use_count INTEGER NOT NULL DEFAULT 0, created_at TEXT NOT NULL DEFAULT '', updated_at TEXT NOT NULL DEFAULT '',
     rev INTEGER NOT NULL DEFAULT 1, deleted INTEGER NOT NULL DEFAULT 0, last_source TEXT);`,
  `CREATE TABLE IF NOT EXISTS tasks (
     id TEXT PRIMARY KEY, name TEXT NOT NULL DEFAULT '', action INTEGER NOT NULL DEFAULT 0, payload TEXT NOT NULL DEFAULT '',
     schedule INTEGER NOT NULL DEFAULT 0, run_at TEXT, interval_minutes INTEGER NOT NULL DEFAULT 60,
     time_of_day_minutes INTEGER NOT NULL DEFAULT 540, week_days INTEGER NOT NULL DEFAULT 127, enabled INTEGER NOT NULL DEFAULT 1,
     last_run_at TEXT, next_run_at TEXT, linked_todo_id TEXT, agent_id TEXT, last_error TEXT,
     created_at TEXT NOT NULL DEFAULT '', updated_at TEXT NOT NULL DEFAULT '', rev INTEGER NOT NULL DEFAULT 1,
     deleted INTEGER NOT NULL DEFAULT 0, last_source TEXT);`,
  `CREATE TABLE IF NOT EXISTS users (
     username TEXT PRIMARY KEY, salt TEXT NOT NULL, hash TEXT NOT NULL,
     iterations INTEGER NOT NULL DEFAULT ${PBKDF2_ITER}, created_at TEXT NOT NULL DEFAULT '');`,
  `CREATE TABLE IF NOT EXISTS sessions (
     token_hash TEXT PRIMARY KEY, username TEXT NOT NULL, created_at TEXT NOT NULL DEFAULT '',
     expires_at TEXT NOT NULL DEFAULT '');`,
  `CREATE INDEX IF NOT EXISTS ix_todos_status_due ON todos(status, due_at);`,
  `CREATE INDEX IF NOT EXISTS ix_tasks_enabled_next ON tasks(enabled, next_run_at);`,
];

const iso = (v) => (v == null ? null : String(v));
// D1 免费版在写突发时会偶发抛错（限流/抖动）；对写操作指数退避重试，避免管理台/同步偶发 500。
async function withRetry(fn, n = 4) {
  let last;
  for (let i = 0; i < n; i++) {
    try { return await fn(); }
    catch (e) { last = e; await new Promise((r) => setTimeout(r, 150 * Math.pow(2, i) + Math.floor(Math.random() * 120))); }
  }
  throw last;
}
const toColVal = (type, val) => {
  if (val === null || val === undefined) return null;
  if (type === "bool") return val ? 1 : 0;
  if (type === "int") return Number(val) | 0;
  return val;
};
const fromColVal = (type, val) => {
  if (val === null || val === undefined) return type === "iso" ? null : type === "int" ? 0 : type === "bool" ? false : null;
  if (type === "bool") return !!val;
  if (type === "int") return Number(val);
  return val;
};

function recordToRow(entity, rec) {
  const cols = [];
  const vals = [];
  for (const [jk, col, type] of entity.fields) {
    cols.push(col);
    vals.push(toColVal(type, rec[jk]));
  }
  return { cols, vals };
}

function rowToRecord(entity, row) {
  const out = {};
  const map = new Map(entity.fields.map(([jk, col, type]) => [col, [jk, type]]));
  for (const key of Object.keys(row)) {
    const m = map.get(key);
    if (m) out[m[0]] = fromColVal(m[1], row[key]);
  }
  return out;
}

async function upsert(entity, rec) {
  const { cols, vals } = recordToRow(entity, rec);
  const placeholders = cols.map(() => "?").join(",");
  const updates = cols.filter((c) => c !== "id").map((c) => `${c}=excluded.${c}`).join(",");
  const sql = `INSERT INTO ${entity.table} (${cols.join(",")}) VALUES (${placeholders})
    ON CONFLICT(id) DO UPDATE SET ${updates} WHERE excluded.rev >= ${entity.table}.rev;`;
  await withRetry(() => env.DB.prepare(sql).bind(...vals).run());
  return rec;
}

async function handleRpc(req) {
  const { op, entity: eName, id, record } = req;

  if (op === "init") {
    await withRetry(() => env.DB.batch(SCHEMA.map((s) => env.DB.prepare(s))));
    return true;
  }
  if (op === "health") {
    await env.DB.prepare("SELECT 1 AS ok").first();
    return { ok: true, database: "ready" };
  }

  const entity = ENTITIES[eName];

  switch (op) {
    case "upsert":
      return await upsert(entity, record);
    case "get": {
      const row = await env.DB.prepare(`SELECT * FROM ${entity.table} WHERE id=?`).bind(id).first();
      return row ? rowToRecord(entity, row) : null;
    }
    case "list": {
      const rs = await env.DB.prepare(`SELECT * FROM ${entity.table} WHERE deleted=0 ORDER BY updated_at DESC`).all();
      return rs.results.map((r) => rowToRecord(entity, r));
    }
    case "remove": {
      await withRetry(() => env.DB.prepare(`DELETE FROM ${entity.table} WHERE id=?`).bind(id).run());
      return true;
    }
    case "clear": {
      if (eName === "clipboard") await withRetry(() => env.DB.prepare(`DELETE FROM clipboard`).run());
      return true;
    }
    case "export": {
      const snap = { todos: [], notes: [], clipboard: [], tasks: [] };
      for (const name of Object.keys(ENTITIES)) {
        const en = ENTITIES[name];
        const rs = await env.DB.prepare(`SELECT * FROM ${en.table}`).all();
        snap[name] = rs.results.map((r) => rowToRecord(en, r));
      }
      snap.exportedAtUtc = new Date().toISOString();
      return snap;
    }
    case "import": {
      for (const name of Object.keys(ENTITIES)) {
        const en = ENTITIES[name];
        const arr = (record && record[name]) || [];
        for (const rec of arr) await upsert(en, rec);
      }
      return true;
    }
    default:
      throw new Error("unknown op " + op);
  }
}

// ---------- 登录：PBKDF2 + 会话 ----------
function hex(buf) {
  return [...new Uint8Array(buf)].map((b) => b.toString(16).padStart(2, "0")).join("");
}
function randomHex(nbytes) {
  const a = new Uint8Array(nbytes);
  crypto.getRandomValues(a);
  return hex(a);
}
async function sha256hex(str) {
  const data = new TextEncoder().encode(str);
  return hex(await crypto.subtle.digest("SHA-256", data));
}
async function pbkdf2(password, saltHex, iterations) {
  const enc = new TextEncoder();
  const key = await crypto.subtle.importKey("raw", enc.encode(password), "PBKDF2", false, ["deriveBits"]);
  const salt = new Uint8Array(saltHex.match(/.{2}/g).map((b) => parseInt(b, 16)));
  const bits = await crypto.subtle.deriveBits({ name: "PBKDF2", salt, iterations, hash: "SHA-256" }, key, 256);
  return hex(bits);
}
// 恒定时间比较，避免计时侧信道
function safeEqualHex(a, b) {
  if (typeof a !== "string" || typeof b !== "string" || a.length !== b.length) return false;
  let diff = 0;
  for (let i = 0; i < a.length; i++) diff |= a.charCodeAt(i) ^ b.charCodeAt(i);
  return diff === 0;
}
function parseCookies(header) {
  const out = {};
  (header || "").split(";").forEach((kv) => {
    const idx = kv.indexOf("=");
    if (idx > 0) out[kv.slice(0, idx).trim()] = kv.slice(idx + 1).trim();
  });
  return out;
}
async function getUserCount() {
  const r = await env.DB.prepare("SELECT COUNT(*) AS c FROM users").first();
  return r ? r.c : 0;
}
async function login(username, password, setupKey) {
  const count = await getUserCount();
  if (count === 0) {
    // 引导首个管理员：必须携带与 WORKER_SECRET 一致的 setupKey
    const secret = env.WORKER_SECRET;
    if (!secret || setupKey !== secret) return { error: "首次设置需正确的 setupKey（与 Worker 共享密钥一致）" };
    if (!username || !password || password.length < 6) return { error: "用户名必填，密码至少 6 位" };
    const salt = randomHex(16);
    const hash = await pbkdf2(password, salt, PBKDF2_ITER);
    await withRetry(() => env.DB.prepare("INSERT INTO users (username,salt,hash,iterations,created_at) VALUES (?,?,?,?,?);")
      .bind(username, salt, hash, PBKDF2_ITER, new Date().toISOString()).run());
    return await createSession(username);
  }
  const u = await env.DB.prepare("SELECT salt,hash,iterations FROM users WHERE username=?").bind(username).first();
  if (!u) return { error: "用户名或密码错误" };
  const attempt = await pbkdf2(password, u.salt, u.iterations || PBKDF2_ITER);
  if (!safeEqualHex(attempt, u.hash)) return { error: "用户名或密码错误" };
  return await createSession(username);
}
async function createSession(username) {
  const token = randomHex(32);
  const th = await sha256hex(token);
  const exp = new Date(Date.now() + SESSION_TTL_S * 1000).toISOString();
  await withRetry(() => env.DB.prepare("INSERT INTO sessions (token_hash,username,created_at,expires_at) VALUES (?,?,?,?);")
    .bind(th, username, new Date().toISOString(), exp).run());
  return { username, token, expiresAt: exp };
}
async function sessionUser(request) {
  const c = parseCookies(request.headers.get("cookie"));
  const tok = c[COOKIE];
  if (!tok) return null;
  const th = await sha256hex(tok);
  const s = await env.DB.prepare("SELECT username,expires_at FROM sessions WHERE token_hash=?").bind(th).first();
  if (!s) return null;
  if (s.expires_at && new Date(s.expires_at).getTime() < Date.now()) {
    await withRetry(() => env.DB.prepare("DELETE FROM sessions WHERE token_hash=?").bind(th).run());
    return null;
  }
  return s.username;
}
async function destroySession(request) {
  const c = parseCookies(request.headers.get("cookie"));
  const tok = c[COOKIE];
  if (!tok) return true;
  const th = await sha256hex(tok);
  await withRetry(() => env.DB.prepare("DELETE FROM sessions WHERE token_hash=?").bind(th).run());
  return true;
}
function sessionCookie(token, maxAge) {
  return `${COOKIE}=${token}; HttpOnly; SameSite=Lax; Path=/; Max-Age=${maxAge}`;
}
function clearCookie() {
  return `${COOKIE}=; HttpOnly; SameSite=Lax; Path=/; Max-Age=0`;
}
// 仅 https 下追加 Secure（本地 http dev 时省略，否则 Cookie 发不出去）
function withSecure(cookie, request) {
  const https = new URL(request.url).protocol === "https:";
  return https ? cookie + "; Secure" : cookie;
}

let env = {};

export default {
  async fetch(request, environment, ctx) {
    env = environment;
    const url = new URL(request.url);

    if (request.method === "OPTIONS") return new Response(null, { headers: cors() });

    // ---- 浏览器管理台 ----
    if (url.pathname === "/api/login" && request.method === "POST") {
      const b = await request.json().catch(() => ({}));
      try {
        await ensureSchema();
        const r = await login(String(b.username || "").trim(), String(b.password || ""), b.setupKey);
        if (r.error) return json({ ok: false, error: r.error }, 401);
        return json({ ok: true, user: r.username }, 200, [["set-cookie", withSecure(sessionCookie(r.token, SESSION_TTL_S), request)]]);
      } catch (e) { return json({ ok: false, error: String(e && e.message ? e.message : e) }, 500); }
    }
    if (url.pathname === "/api/logout" && request.method === "POST") {
      await destroySession(request);
      return json({ ok: true }, 200, [["set-cookie", withSecure(clearCookie(), request)]]);
    }
    if (url.pathname === "/api/me" && request.method === "GET") {
      const u = await sessionUser(request);
      return u ? json({ ok: true, user: u }) : json({ ok: false, error: "unauthenticated" }, 401);
    }
    if (url.pathname === "/api/rpc" && request.method === "POST") {
      const u = await sessionUser(request);
      if (!u) return json({ ok: false, error: "unauthenticated" }, 401);
      const req = await request.json();
      try { const data = await handleRpc(req); return json({ ok: true, data }); }
      catch (e) { return json({ ok: false, error: String(e && e.message ? e.message : e) }, 500); }
    }

    // ---- 静态管理台 SPA（若配置了 ASSETS 绑定）----
    if (request.method === "GET" && !url.pathname.startsWith("/rpc") && url.pathname !== "/health") {
      if (env.ASSETS) return env.ASSETS.fetch(request);
      return new Response("NyxWeave Worker online. Admin SPA served via Static Assets on deploy.", { status: 200, headers: { "content-type": "text/plain; charset=utf-8", ...cors() } });
    }

    // ---- 桌面端：Bearer WORKER_SECRET ----
    const secret = environment.WORKER_SECRET;
    if (secret) {
      const auth = request.headers.get("Authorization") || "";
      if (auth !== `Bearer ${secret}`) return json({ ok: false, error: "unauthorized" }, 401);
    }

    try {
      if (request.method === "GET" && url.pathname === "/health") {
        await env.DB.prepare("SELECT 1 AS ok").first();
        return json({ ok: true, data: { database: "ready" } });
      }
      if (request.method === "POST" && url.pathname === "/rpc") {
        const req = await request.json();
        const data = await handleRpc(req);
        return json({ ok: true, data });
      }
      return json({ ok: false, error: "not found" }, 404);
    } catch (err) {
      return json({ ok: false, error: String(err && err.message ? err.message : err) }, 500);
    }
  },
};

let _schemaOk = false;
async function ensureSchema() {
  if (_schemaOk) return;
  await withRetry(() => env.DB.batch(SCHEMA.map((s) => env.DB.prepare(s))));
  _schemaOk = true;
}

function json(obj, status = 200, extraHeaders) {
  const headers = { "content-type": "application/json", ...cors() };
  if (extraHeaders) for (const [k, v] of extraHeaders) headers[k] = v;
  return new Response(JSON.stringify(obj), { status, headers });
}
function cors() {
  return {
    "access-control-allow-origin": "*",
    "access-control-allow-headers": "authorization,content-type,x-setup-key",
    "access-control-allow-methods": "GET,POST,OPTIONS",
  };
}
