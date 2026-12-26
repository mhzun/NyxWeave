// worker-e2e.mjs —— 用真实 Cloudflare D1 作为 env.DB，直接跑已部署的 worker.js 代码。
// 绕过本机 *.workers.dev 被墙的限制：api.cloudflare.com 可达，故在 Node 内把 worker.fetch() 接到真 D1。
// 证明生产 Worker 代码（RPC 契约 + camel↔snake 映射 + rev 新者胜 + 建表/读写）在真云端正确。
// 用法(环境变量): CF_TOKEN, CF_ACCOUNT, CF_DB  node worker-e2e.mjs
const TOKEN = process.env.CF_TOKEN;
const ACCOUNT = process.env.CF_ACCOUNT;
const DB = process.env.CF_DB;
const SECRET = 'e2e-secret-' + Math.random().toString(36).slice(2);
if (!TOKEN || !ACCOUNT || !DB) { console.error('CF_TOKEN/CF_ACCOUNT/CF_DB required'); process.exit(2); }

const workerMod = await import(new URL('../cloud/worker/worker.js', import.meta.url).href);
const worker = workerMod.default;

async function q(sql, params = []) {
  // 瞬时错误（网络/超时/429/5xx/D1 写限流）退避重试，保证无人值守门稳定
  let last;
  for (let i = 0; i < 7; i++) {
    try {
      const r = await fetch(`https://api.cloudflare.com/client/v4/accounts/${ACCOUNT}/d1/database/${DB}/query`, {
        method: 'POST',
        headers: { 'Authorization': 'Bearer ' + TOKEN, 'content-type': 'application/json' },
        body: JSON.stringify({ sql, params }),
      });
      const j = await r.json();
      if (!j.success) {
        const transient = r.status === 429 || r.status >= 500;
        const err = new Error('D1 API error: ' + JSON.stringify(j.errors));
        if (!transient) throw err;
        last = err;
      } else return j.result[0];
    } catch (e) { last = e; if (i === 6) throw e; }
    // 指数退避 + 抖动，避免多脚本同刻重试撞 D1 写限流
    await new Promise(z => setTimeout(z, 300 * Math.pow(2, i) + Math.floor(Math.random() * 200)));
  }
  throw last;
}

// 迷你 D1 shim：prepare/bind/run/first/all/batch
function makeEnv() {
  const db = {
    prepare(sql) {
      let params = [];
      const api = {
        bind(...v) { params = v; return api; },
        async run() { const res = await q(sql, params); return { success: true, meta: res.meta }; },
        async first() { const res = await q(sql, params); return res.results && res.results.length ? res.results[0] : null; },
        async all() { const res = await q(sql, params); return { results: res.results || [], success: true, meta: res.meta }; },
        _sql: sql, _params: () => params,
      };
      return api;
    },
    async batch(prepared) { const out = []; for (const p of prepared) out.push(await p.run()); return out; },
  };
  return { DB: db, WORKER_SECRET: SECRET };
}
// batch 收到的是 prepare(sql)（无 run 绑定?），worker 用 env.DB.prepare(s) 然后 batch → 这些是 api 对象，有 run()。OK。

let pass = 0, fail = 0;
const results = [];
function check(name, cond, detail) { results.push({ name, pass: !!cond, detail: detail || '' }); if (cond) pass++; else fail++; console.log((cond ? '  PASS ' : '  FAIL ') + name + (cond ? '' : ' -> ' + detail)); }

async function rpc(op, entity, id, record) {
  const req = new Request('https://nyxweave.test/rpc', {
    method: 'POST',
    headers: { 'content-type': 'application/json', 'Authorization': 'Bearer ' + SECRET },
    body: JSON.stringify({ op, entity, id, record }),
  });
  const resp = await worker.fetch(req, makeEnv(), {});
  return await resp.json();
}

const env0 = makeEnv();
const nowIso = () => new Date().toISOString();

(async () => {
  console.log('[worker-e2e] init (create tables)...');
  let r = await rpc('init');
  check('init ok', r.ok === true, JSON.stringify(r).slice(0, 200));

  r = await rpc('health');
  check('health ok', r.ok && r.data && r.data.database === 'ready', JSON.stringify(r));

  const id = 'e2e-' + Math.random().toString(36).slice(2, 10);
  const rec = { id, title: '真机Worker待办', description: 'e2e', dueAt: nowIso(), priority: 2, status: 0,
    agentId: 'codebuddy', autoRun: true, agentResult: null, agentLog: null, lastError: null, progress: -1,
    tags: 'e2e', soonReminded: false, overdueReminded: false, autoDispatched: false,
    createdAt: nowIso(), updatedAt: nowIso(), rev: 5, deleted: false, lastSource: null };

  r = await rpc('upsert', 'todos', null, rec);
  check('upsert insert ok', r.ok && r.data && r.data.id === id, JSON.stringify(r).slice(0, 200));

  r = await rpc('get', 'todos', id);
  const got = r.data;
  check('get roundtrip title', got && got.title === '真机Worker待办', JSON.stringify(got));
  check('get roundtrip priority(number)', got && got.priority === 2, got && String(got.priority));
  check('get roundtrip autoRun(bool true)', got && got.autoRun === true, JSON.stringify(got && got.autoRun));
  check('get roundtrip dueAt present', got && !!got.dueAt, got && got.dueAt);

  // rev merge: stale rev=3 should be ignored (worker uses WHERE excluded.rev >= todos.rev)
  r = await rpc('upsert', 'todos', null, Object.assign({}, rec, { title: 'STALE', rev: 3 }));
  r = await rpc('get', 'todos', id);
  check('rev stale ignored (still 真机Worker待办/5)', r.data && r.data.title === '真机Worker待办' && r.data.rev === 5, JSON.stringify(r.data));

  // newer rev=9 applies
  r = await rpc('upsert', 'todos', null, Object.assign({}, rec, { title: 'FRESH', rev: 9 }));
  r = await rpc('get', 'todos', id);
  check('rev newer applies (FRESH/9)', r.data && r.data.title === 'FRESH' && r.data.rev === 9, JSON.stringify(r.data));

  // list returns non-deleted
  r = await rpc('list', 'todos');
  check('list contains row', Array.isArray(r.data) && r.data.some(x => x.id === id), 'len=' + (r.data && r.data.length));

  // soft delete via upsert deleted=true
  r = await rpc('upsert', 'todos', null, Object.assign({}, rec, { deleted: true, rev: 11 }));
  r = await rpc('list', 'todos');
  check('list hides soft-deleted', !(r.data || []).some(x => x.id === id), JSON.stringify((r.data||[]).map(x=>x.id)).slice(0,120));

  // hard cleanup
  r = await rpc('remove', 'todos', id);
  check('remove ok', r.ok === true, JSON.stringify(r));
  const rr = await q(`SELECT COUNT(*) AS c FROM todos WHERE id='${id}'`);
  check('physically gone', rr.results[0].c === 0, 'count=' + rr.results[0].c);

  // notes/tasks/clipboard quick
  const nid = 'e2e-n-' + Math.random().toString(36).slice(2,8);
  r = await rpc('upsert','notes',null,{ id:nid, content:'便签', color:'default', pinned:true, tags:'', createdAt:nowIso(), updatedAt:nowIso(), rev:1, deleted:false });
  check('notes upsert', r.ok, JSON.stringify(r).slice(0,160));
  r = await rpc('list','notes'); check('notes list has row', (r.data||[]).some(x=>x.id===nid && x.pinned===true), 'n='+(r.data||[]).length);
  await rpc('remove','notes',nid);

  // ---------- 登录 + 浏览器管理台 API（真 D1） ----------
  // 清理历史管理员/会话，保证 bootstrap 流程可重复
  await q("DELETE FROM sessions"); await q("DELETE FROM users");
  const adminU = 'admin-' + Math.random().toString(36).slice(2,7);
  const adminP = 'passw0rd-' + Math.random().toString(36).slice(2,7);

  // 首次错误 setupKey 应被拒
  let resp = await worker.fetch(new Request('https://nyxweave.test/api/login', {
    method:'POST', headers:{'content-type':'application/json'},
    body: JSON.stringify({ username: adminU, password: adminP, setupKey: 'WRONG' }),
  }), makeEnv(), {});
  check('login bootstrap rejects bad setupKey', resp.status === 401, 'status=' + resp.status);

  // 首次正确 setupKey（=WORKER_SECRET）创建管理员并发 Cookie
  resp = await worker.fetch(new Request('https://nyxweave.test/api/login', {
    method:'POST', headers:{'content-type':'application/json'},
    body: JSON.stringify({ username: adminU, password: adminP, setupKey: SECRET }),
  }), makeEnv(), {});
  const setCookie = resp.headers.get('set-cookie') || '';
  const tokM = /nyx_session=([^;]+)/.exec(setCookie);
  const token = tokM ? tokM[1] : '';
  const loginJson = await resp.json();
  check('login bootstrap ok + cookie', resp.status === 200 && loginJson.ok && loginJson.user === adminU && !!token, 'status=' + resp.status + ' user=' + loginJson.user);

  // 错误密码（已存在管理员）应 401
  resp = await worker.fetch(new Request('https://nyxweave.test/api/login', {
    method:'POST', headers:{'content-type':'application/json'},
    body: JSON.stringify({ username: adminU, password: 'wrong-pass' }),
  }), makeEnv(), {});
  check('login wrong password rejected', resp.status === 401, 'status=' + resp.status);

  // 正确密码再次登录成功
  resp = await worker.fetch(new Request('https://nyxweave.test/api/login', {
    method:'POST', headers:{'content-type':'application/json'},
    body: JSON.stringify({ username: adminU, password: adminP }),
  }), makeEnv(), {});
  check('login correct password ok', resp.status === 200, 'status=' + resp.status);

  // /api/me 带 cookie → 已登录
  resp = await worker.fetch(new Request('https://nyxweave.test/api/me', { headers:{ cookie: 'nyx_session=' + token } }), makeEnv(), {});
  const meJ = await resp.json();
  check('api/me authenticated', meJ.ok && meJ.user === adminU, JSON.stringify(meJ).slice(0,120));

  // 无 cookie 访问 /api/rpc → 401
  resp = await worker.fetch(new Request('https://nyxweave.test/api/rpc', { method:'POST', headers:{'content-type':'application/json'}, body: JSON.stringify({ op:'health' }) }), makeEnv(), {});
  check('api/rpc without session is 401', resp.status === 401, 'status=' + resp.status);

  // 带 cookie 调 /api/rpc list todos → ok（浏览器管理台数据通路）
  resp = await worker.fetch(new Request('https://nyxweave.test/api/rpc', {
    method:'POST', headers:{ 'content-type':'application/json', cookie: 'nyx_session=' + token },
    body: JSON.stringify({ op:'list', entity:'todos' }),
  }), makeEnv(), {});
  const ar = await resp.json();
  check('api/rpc list with session ok', ar.ok && Array.isArray(ar.data), JSON.stringify(ar).slice(0,120));

  // 退出 → 会话失效，/api/me 再 401
  resp = await worker.fetch(new Request('https://nyxweave.test/api/logout', { method:'POST', headers:{ cookie: 'nyx_session=' + token } }), makeEnv(), {});
  check('logout ok', (await resp.json()).ok === true);
  resp = await worker.fetch(new Request('https://nyxweave.test/api/me', { headers:{ cookie: 'nyx_session=' + token } }), makeEnv(), {});
  check('session destroyed after logout', resp.status === 401, 'status=' + resp.status);

  // 清理管理员/会话，不污染测试库
  await q("DELETE FROM sessions"); await q("DELETE FROM users");

  console.log('\n[worker-e2e] SUMMARY: ' + pass + ' passed, ' + fail + ' failed');
  process.exit(fail === 0 ? 0 : 1);
})().catch(e => { console.error('RUNNER ERROR: ' + (e && e.stack || e)); process.exit(1); });
