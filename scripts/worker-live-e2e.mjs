// worker-live-e2e.mjs —— 对【已部署】的 Worker（真实 HTTPS URL）跑端到端：
//   桌面契约 /rpc（Bearer WORKER_SECRET）+ 浏览器 /api 登录/会话/管理台 + Static Assets SPA。
// 与 worker-e2e.mjs（在 node 内直接调 worker.js + 真 D1）互补：本脚本验证“线上部署”本身。
// 用法(环境变量): NYX_URL=https://<域名> NYX_SECRET=<WORKER_SECRET> [CF_TOKEN CF_ACCOUNT CF_DB 可选，用于开跑前清空 users/sessions]
const URL_BASE = (process.env.NYX_URL || '').replace(/\/+$/, '');
const SECRET = process.env.NYX_SECRET || '';
if (!URL_BASE || !SECRET) { console.error('NYX_URL and NYX_SECRET required'); process.exit(2); }

let pass = 0, fail = 0; const results = [];
function check(name, cond, detail) { results.push({ name, pass: !!cond, detail: detail || '' }); if (cond) pass++; else fail++; console.log((cond ? '  PASS ' : '  FAIL ') + name + (cond ? '' : ' -> ' + (detail || ''))); }
const nowIso = () => new Date().toISOString();

// D1 REST 直连清理（带退避重试），抵御免费档写限流的瞬时 429/5xx
async function d1Clean(sql) {
  if (!process.env.CF_TOKEN || !process.env.CF_ACCOUNT || !process.env.CF_DB) return;
  for (let i = 0; i < 6; i++) {
    try {
      const r = await fetch(`https://api.cloudflare.com/client/v4/accounts/${process.env.CF_ACCOUNT}/d1/database/${process.env.CF_DB}/query`, {
        method: 'POST', headers: { authorization: 'Bearer ' + process.env.CF_TOKEN, 'content-type': 'application/json' }, body: JSON.stringify({ sql }), signal: AbortSignal.timeout(20000),
      });
      const j = await r.json();
      if (j.success || !(r.status === 429 || r.status >= 500)) return;
    } catch { }
    await new Promise(z => setTimeout(z, 300 * Math.pow(2, i) + Math.floor(Math.random() * 200)));
  }
}

async function rpc(op, entity, id, record) {
  const resp = await fetch(URL_BASE + '/rpc', {
    method: 'POST',
    headers: { 'content-type': 'application/json', 'authorization': 'Bearer ' + SECRET },
    body: JSON.stringify({ op, entity, id, record }),
    signal: AbortSignal.timeout(30000),
  });
  return { status: resp.status, json: await resp.json().catch(() => ({})) };
}
async function apiLogin(body) {
  const resp = await fetch(URL_BASE + '/api/login', { method: 'POST', headers: { 'content-type': 'application/json' }, body: JSON.stringify(body), signal: AbortSignal.timeout(30000) });
  const setCookie = resp.headers.get('set-cookie') || '';
  const m = /nyx_session=([^;]+)/.exec(setCookie);
  return { status: resp.status, json: await resp.json().catch(() => ({})), token: m ? m[1] : '' };
}
async function apiGet(path, token) {
  const resp = await fetch(URL_BASE + path, { headers: token ? { cookie: 'nyx_session=' + token } : {}, signal: AbortSignal.timeout(30000) });
  const ct = resp.headers.get('content-type') || '';
  const text = ct.includes('json') ? JSON.stringify(await resp.json().catch(() => ({}))) : await resp.text();
  return { status: resp.status, text };
}

(async () => {
  // 可选：开跑前清空 users/sessions（用 D1 REST，需 CF_TOKEN，带重试）
  for (const t of ['sessions', 'users']) await d1Clean(`DELETE FROM ${t}`);

  // 1) SPA 静态资源（ASSETS）
  const root = await apiGet('/');
  check('GET / serves admin SPA (html)', root.status === 200 && /NyxWeave/i.test(root.text), 'status=' + root.status + ' len=' + root.length);

  // 2) 桌面 /rpc 无密钥 -> 401
  let r = await fetch(URL_BASE + '/rpc', { method: 'POST', headers: { 'content-type': 'application/json' }, body: JSON.stringify({ op: 'health' }) });
  check('rpc without secret is 401', r.status === 401, 'status=' + r.status);

  // 3) 桌面 /rpc 带密钥 health
  r = await rpc('health');
  check('rpc health with secret ok', r.status === 200 && r.json.ok === true, JSON.stringify(r.json).slice(0, 80));

  // 4) init（建表，含 users/sessions）
  r = await rpc('init');
  check('rpc init ok', r.json.ok === true, JSON.stringify(r.json).slice(0, 120));

  // 5) 桌面写读一条待办（camel + emoji/CJK）
  const id = 'live-' + Math.random().toString(36).slice(2, 10);
  const rec = { id, title: '线上待办 ☯ 夜织', description: 'live e2e', dueAt: nowIso(), priority: 2, status: 0, agentId: 'codebuddy', autoRun: true, progress: -1, tags: 'live', soonReminded: false, overdueReminded: false, autoDispatched: false, createdAt: nowIso(), updatedAt: nowIso(), rev: 5, deleted: false, lastSource: null };
  r = await rpc('upsert', 'todos', null, rec);
  check('rpc upsert insert', r.json.ok && r.json.data && r.json.data.id === id, JSON.stringify(r.json).slice(0, 120));
  r = await rpc('get', 'todos', id);
  check('rpc get roundtrip title(CJK/emoji)', r.json.data && r.json.data.title === '线上待办 ☯ 夜织', JSON.stringify(r.json.data));
  check('rpc get priority(number)', r.json.data && r.json.data.priority === 2, String(r.json.data && r.json.data.priority));

  // 6) rev 新者胜：stale rev=2 被忽略
  await rpc('upsert', 'todos', null, Object.assign({}, rec, { title: 'STALE', rev: 2 }));
  r = await rpc('get', 'todos', id);
  check('rpc rev stale ignored', r.json.data && r.json.data.title === '线上待办 ☯ 夜织' && r.json.data.rev === 5, JSON.stringify(r.json.data).slice(0, 80));

  // 7) 浏览器管理台：错误 setupKey 被拒
  let l = await apiLogin({ username: 'admin', password: 'passw0rd123', setupKey: 'WRONG' });
  check('admin login rejects bad setupKey', l.status === 401, 'status=' + l.status);

  // 8) 正确 setupKey 引导首个管理员
  const adminU = 'admin-' + Math.random().toString(36).slice(2, 6);
  const adminP = 'passw0rd-' + Math.random().toString(36).slice(2, 8);
  l = await apiLogin({ username: adminU, password: adminP, setupKey: SECRET });
  check('admin bootstrap ok + cookie', l.status === 200 && l.json.ok && !!l.token, 'status=' + l.status + ' body=' + JSON.stringify(l.json).slice(0, 160));

  // 9) /api/me 会话有效
  let me = await apiGet('/api/me', l.token);
  check('api/me authenticated', me.status === 200 && JSON.parse(me.text).user === adminU, me.text.slice(0, 80));

  // 10) /api/rpc list todos（会话鉴权）
  let ar = await fetch(URL_BASE + '/api/rpc', { method: 'POST', headers: { 'content-type': 'application/json', cookie: 'nyx_session=' + l.token }, body: JSON.stringify({ op: 'list', entity: 'todos' }) });
  const arj = await ar.json();
  check('api/rpc list with session ok', arj.ok && Array.isArray(arj.data) && arj.data.some(x => x.id === id), 'len=' + (arj.data || []).length);

  // 11) 无会话 /api/rpc 401
  ar = await fetch(URL_BASE + '/api/rpc', { method: 'POST', headers: { 'content-type': 'application/json' }, body: JSON.stringify({ op: 'health' }) });
  check('api/rpc without session 401', ar.status === 401, 'status=' + ar.status);

  // 12) 退出后会话失效
  await fetch(URL_BASE + '/api/logout', { method: 'POST', headers: { cookie: 'nyx_session=' + l.token } });
  me = await apiGet('/api/me', l.token);
  check('session destroyed after logout', me.status === 401, 'status=' + me.status);

  // 13) 清理待办（硬删）
  r = await rpc('remove', 'todos', id);
  check('cleanup remove todo', r.json.ok === true);
  for (const t of ['sessions', 'users']) await d1Clean(`DELETE FROM ${t}`);

  console.log('\n[worker-live-e2e] SUMMARY: ' + pass + ' passed, ' + fail + ' failed');
  process.exit(fail === 0 ? 0 : 1);
})().catch(e => { console.error('RUNNER ERROR', (e && e.stack) || e); process.exit(1); });
