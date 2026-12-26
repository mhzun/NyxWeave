/* =====================================================================
   NyxWeave 前端逻辑：通过 Folio.rpc 与 C# 宿主通信，渲染待办/定时/便签/剪贴板/设置。
   数据以宿主快照为准；宿主在后台状态变化时推送 {type:'state'} 触发增量重渲染。
   ===================================================================== */

const S = {
  todos: [], notes: [], clipboard: [], tasks: [],
  agents: [], settings: null, cloud: {}, health: null,
  storageMode: 'local', serverNowUtc: null,
  view: 'todos',
  todosSearch: '', todosFilter: 'all', notesSearch: '',
};

/* ---------- 桥 ---------- */
async function rpc(type, data) {
  try {
    const res = await Folio.rpc(type, data);
    return res;
  } catch (e) {
    Folio.toast(String(e.message || e), 'danger');
    throw e;
  }
}

/* ---------- 状态元数据 ---------- */
const STATUS_META = {
  Pending:    { label: '未完成', badge: 'f-badge--neutral' },
  InProgress: { label: 'AI 进行中', badge: 'f-badge--info' },
  Done:       { label: '已完成', badge: 'f-badge--success' },
  Overdue:    { label: '已超时', badge: 'f-badge--danger' },
  SoonDue:    { label: '即将超时', badge: 'f-badge--warn' },
};
const PRIORITY_LABEL = ['低', '普通', '高', '紧急'];
const AGENT_KIND = { Reminder: '提醒', RunScript: '脚本', LaunchProgram: '启动程序', AgentTask: 'AI 任务' };
const SCHEDULE_LABEL = { Once: '一次性', Interval: '间隔', Daily: '每天', Weekly: '每周' };

/* ---------- 工具 ---------- */
function esc(s) { return (s == null ? '' : String(s)).replace(/[&<>"]/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' }[c])); }
// FolioUI 风格的自定义下拉：可见控件自绘，值存在同名 hidden input（现有 .value 读取/ change 监听照常可用）
function ddHTML(id, options, value) {
  const cur = options.find(o => String(o.v) === String(value)) || options[0] || { v: '', l: '' };
  const opts = options.map(o => `<div class="f-dd__opt${String(o.v) === String(cur.v) ? ' is-active' : ''}" data-v="${esc(o.v)}">${esc(o.l)}</div>`).join('');
  return `<div class="f-dd"><input type="hidden" id="${id}" value="${esc(cur.v)}">`
    + `<button type="button" class="f-dd__btn" data-ddfor="${id}"><span class="f-dd__lbl">${esc(cur.l)}</span>`
    + `<svg class="f-dd__arw" viewBox="0 0 24 24" width="14" height="14" fill="none" stroke="currentColor" stroke-width="2.4" stroke-linecap="round" stroke-linejoin="round"><path d="M6 9l6 6 6-6"/></svg></button>`
    + `<div class="f-dd__menu">${opts}</div></div>`;
}
function fromWire(d) { return d ? new Date(d) : null; }
function fmtDT(d) {
  if (!d) return '—';
  const p = n => String(n).padStart(2, '0');
  return `${d.getMonth() + 1}-${p(d.getDate())} ${p(d.getHours())}:${p(d.getMinutes())}`;
}
function agentName(id) { const a = S.agents.find(x => x.id === id); return a ? a.displayName : (id || '未绑定'); }

/* ---------- 视图切换 ---------- */
function setView(v) {
  S.view = v;
  document.querySelectorAll('.tab').forEach(t => t.classList.toggle('is-active', t.dataset.view === v));
  document.querySelectorAll('.view').forEach(s => { s.hidden = s.id !== 'view-' + v; });
  const active = document.querySelector('.view#view-' + v);
  if (active) { active.classList.remove('is-entering'); void active.offsetWidth; active.classList.add('is-entering'); }
  moveInk();
  render();
}
function moveInk() {
  const ink = document.getElementById('tabInk');
  const t = document.querySelector('.tab.is-active');
  if (!ink || !t) return;
  ink.hidden = false;
  ink.style.width = t.offsetWidth + 'px';
  ink.style.transform = 'translateX(' + t.offsetLeft + 'px)';
}
window.addEventListener('resize', () => { moveInk(); });

/* ---------- 标签计数 ---------- */
function updateTabCounts() {
  const set = (id, n) => { const el = document.getElementById(id); if (el) { el.textContent = n; el.style.display = n > 0 ? '' : 'none'; } };
  set('tcTodos', S.todos.filter(t => t.status !== 'Done').length);
  set('tcTasks', S.tasks.filter(t => t.enabled).length);
  set('tcNotes', S.notes.length);
  set('tcClip', S.clipboard.length);
}

/* ---------- 待办渲染 ---------- */
function dueBadge(t) {
  const due = fromWire(t.dueAt);
  if (!due) return '';
  const cls = t.status === 'Overdue' ? 'due--danger' : (t.status === 'SoonDue' ? 'due--warn' : '');
  return `<span class="meta-item ${cls}">⏰ ${fmtDT(due)}</span>`;
}
function todoCard(t) {
  const meta = STATUS_META[t.status] || STATUS_META.Pending;
  const isProg = t.status === 'InProgress';
  const bar = isProg
    ? `<div class="prog-wrap"><div class="prog-label"><span class="live-dot"></span> AI 正在处理…</div>
       <div class="f-progress f-progress--indeterminate"><div class="f-progress__track"><div class="f-progress__fill"></div></div></div></div>`
    : '';
  const callout = (t.status === 'Done' && t.agentResult)
    ? `<div class="callout callout--ok">🤖 ${esc(t.agentResult)}</div>`
    : (t.lastError ? `<div class="callout callout--err">⚠ ${esc(t.lastError)}</div>` : '');
  const actions = isProg
    ? `<button class="iact f-btn" data-act="cancel" data-id="${t.id}" title="取消执行">■</button>`
    : `<button class="iact iact--primary f-btn" data-act="run" data-id="${t.id}" title="交给 AI 执行">▶</button>`;
  const doneBtn = t.status === 'Done'
    ? `<button class="iact f-btn" data-act="reopen" data-id="${t.id}" title="重新打开">↺</button>`
    : `<button class="iact iact--primary f-btn" data-act="done" data-id="${t.id}" title="标记完成">✓</button>`;
  return `<article class="f-card f-card--hover card f-card--enter">
    <div class="card__main">
      <div class="card__title">
        <span class="prio-dot prio-${t.priority}" title="${PRIORITY_LABEL[t.priority]}"></span>
        <span class="card__name">${esc(t.title)}</span>
        <span class="f-badge ${meta.badge}">${isProg ? '<span class="live-dot"></span> ' : ''}${meta.label}</span>
      </div>
      ${t.description ? `<div class="f-card__meta"><span class="card__desc">${esc(t.description)}</span></div>` : ''}
      ${bar}
      <div class="meta-row">
        ${dueBadge(t)}
        ${dueBadge(t) ? '<span class="sep"></span>' : ''}
        <span class="meta-item">${PRIORITY_LABEL[t.priority]}</span>
        ${t.agentId ? `<span class="sep"></span><span class="meta-item">🤖 ${esc(agentName(t.agentId))}</span>` : ''}
      </div>
      ${callout}
    </div>
    <div class="card__side"><div class="iactions">
      ${actions}${doneBtn}
      <button class="iact f-btn" data-act="edit" data-id="${t.id}" title="编辑">✎</button>
      <button class="iact iact--danger f-btn" data-act="del" data-id="${t.id}" title="删除">🗑</button>
    </div></div>
  </article>`;
}

function renderTodos() {
  let list = S.todos.slice();
  const q = S.todosSearch.toLowerCase();
  if (q) list = list.filter(t => (t.title || '').toLowerCase().includes(q) || (t.description || '').toLowerCase().includes(q) || (t.tags || '').toLowerCase().includes(q));
  if (S.todosFilter === 'open') list = list.filter(t => t.status === 'Pending' || t.status === 'SoonDue');
  else if (S.todosFilter === 'progress') list = list.filter(t => t.status === 'InProgress');
  else if (S.todosFilter === 'overdue') list = list.filter(t => t.status === 'Overdue');
  else if (S.todosFilter === 'done') list = list.filter(t => t.status === 'Done');

  list.sort((a, b) => {
    if ((a.status === 'Done') !== (b.status === 'Done')) return a.status === 'Done' ? 1 : -1;
    if (b.priority !== a.priority) return b.priority - a.priority;
    const da = a.dueAt ? Date.parse(a.dueAt) : Infinity, db = b.dueAt ? Date.parse(b.dueAt) : Infinity;
    return da - db;
  });

  const el = document.getElementById('todosList');
  const open = S.todos.filter(t => t.status !== 'Done').length;
  const over = S.todos.filter(t => t.status === 'Overdue').length;
  document.getElementById('todosStat').textContent = `未完成 ${open}${over ? ' · 超时 ' + over : ''} · 共 ${S.todos.length}`;
  el.innerHTML = list.length ? list.map(todoCard).join('') : emptyBlock('还没有待办，点右上「＋ 新建」开始');
  updateTabCounts();
}

/* ---------- 定时任务渲染 ---------- */
function taskCard(t) {
  const next = fromWire(t.nextRunAt);
  let sched = SCHEDULE_LABEL[t.schedule] || t.schedule;
  if (t.schedule === 'Once') sched += ' · ' + fmtDT(fromWire(t.runAt));
  else if (t.schedule === 'Interval') sched += ' · 每 ' + t.intervalMinutes + ' 分钟';
  else if (t.schedule === 'Daily') sched += ' · ' + pad(Math.floor(t.timeOfDayMinutes / 60)) + ':' + pad(t.timeOfDayMinutes % 60);
  else if (t.schedule === 'Weekly') sched += ' · 周' + weekLabel(t.weekDays);
  const callout = t.lastError ? `<div class="callout callout--err">⚠ ${esc(t.lastError)}</div>` : '';
  return `<article class="f-card f-card--hover card f-card--enter">
    <div class="card__main">
      <div class="card__title">
        <span class="card__name">${esc(t.name)}</span>
        <span class="f-badge f-badge--info">${AGENT_KIND[t.action] || t.action}</span>
        ${!t.enabled ? '<span class="f-badge f-badge--neutral">已停用</span>' : ''}
        ${t.lastError ? '<span class="f-badge f-badge--danger">失败</span>' : ''}
      </div>
      ${t.payload ? `<div class="f-card__meta"><span class="card__desc">${esc(t.payload)}</span></div>` : ''}
      <div class="meta-row">
        <span class="meta-item">🗓 ${sched}</span>
        ${t.nextRunAt ? `<span class="sep"></span><span class="meta-item">下次 ${fmtDT(next)}</span>` : ''}
        ${t.agentId ? `<span class="sep"></span><span class="meta-item">🤖 ${esc(agentName(t.agentId))}</span>` : ''}
      </div>
      ${callout}
    </div>
    <div class="card__side"><div class="iactions">
      <button class="iact iact--primary f-btn" data-act="taskrun" data-id="${t.id}" title="立即执行">▶</button>
      <button class="iact f-btn" data-act="tasktoggle" data-id="${t.id}" title="${t.enabled ? '停用' : '启用'}">${t.enabled ? '⏸' : '▶'}</button>
      <button class="iact f-btn" data-act="taskedit" data-id="${t.id}" title="编辑">✎</button>
      <button class="iact iact--danger f-btn" data-act="taskdel" data-id="${t.id}" title="删除">🗑</button>
    </div></div>
  </article>`;
}
function pad(n) { return String(n).padStart(2, '0'); }
function weekLabel(mask) { const n = ['日', '一', '二', '三', '四', '五', '六']; return n.map((x, i) => (mask & (1 << i)) ? x : '').join('、') || '—'; }
function parseWeek(text) {
  const n = { '日': 0, '一': 1, '二': 2, '三': 3, '四': 4, '五': 5, '六': 6, '天': 0 };
  let mask = 0;
  for (const ch of (text || '')) if (ch in n) mask |= (1 << n[ch]);
  return mask || 127; // 未填则全选，避免空掩码导致任务从不触发
}

function renderTasks() {
  const el = document.getElementById('tasksList');
  const enabled = S.tasks.filter(t => t.enabled).length;
  document.getElementById('tasksStat').textContent = `共 ${S.tasks.length} 条 · 启用 ${enabled}`;
  el.innerHTML = S.tasks.length ? S.tasks.map(taskCard).join('') : emptyBlock('还没有定时任务');
  updateTabCounts();
}

/* ---------- 便签渲染 ---------- */
function noteCard(n) {
  return `<article class="f-card f-card--hover card f-card--enter ${n.pinned ? 'note--pinned' : ''}">
    <div class="card__main">
      <div class="note__content">${esc(n.content)}</div>
      <div class="meta-row">
        ${n.pinned ? '<span class="meta-item" style="color:var(--f-brand-1)">📌 置顶</span><span class="sep"></span>' : ''}
        <span class="meta-item">${fmtDT(fromWire(n.updatedAt))}</span>
      </div>
    </div>
    <div class="card__side"><div class="iactions">
      <button class="iact f-btn ${n.pinned ? 'is-active' : ''}" data-act="notepin" data-id="${n.id}" title="置顶">${n.pinned ? '📌' : '📍'}</button>
      <button class="iact f-btn" data-act="noteai" data-id="${n.id}" title="AI 处理">🪄</button>
      <button class="iact f-btn" data-act="noteedit" data-id="${n.id}" title="编辑">✎</button>
      <button class="iact iact--danger f-btn" data-act="notedel" data-id="${n.id}" title="删除">🗑</button>
    </div></div>
  </article>`;
}
function renderNotes() {
  let list = S.notes.slice();
  const q = S.notesSearch.toLowerCase();
  if (q) list = list.filter(n => (n.content || '').toLowerCase().includes(q) || (n.tags || '').toLowerCase().includes(q));
  const el = document.getElementById('notesList');
  document.getElementById('notesStat').textContent = `共 ${S.notes.length} 条`;
  el.innerHTML = list.length ? list.map(noteCard).join('') : emptyBlock('还没有便签');
  updateTabCounts();
}

/* ---------- 剪贴板渲染 ---------- */
function clipCard(c) {
  const body = c.kind === 'Image'
    ? `<div class="clip-body f-muted">🖼 图片 ${esc(c.preview || '')}</div>`
    : `<div class="clip-body">${esc((c.text || '').slice(0, 300))}</div>`;
  return `<article class="f-card f-card--hover card f-card--enter">
    <div class="card__main">
      <div class="card__title"><span class="f-badge f-badge--neutral">${c.kind === 'Image' ? '图片' : '文本'}</span>
        <span class="meta-item f-muted">${fmtDT(fromWire(c.createdAt))}</span></div>
      <div class="clip-body-wrap">${body}</div>
    </div>
    <div class="card__side"><div class="iactions">
      ${c.kind !== 'Image' ? `<button class="iact f-btn" data-act="clipcopy" data-id="${c.id}" title="复制回剪贴板">📋</button>` : ''}
      <button class="iact iact--danger f-btn" data-act="clipdel" data-id="${c.id}" title="删除">🗑</button>
    </div></div>
  </article>`;
}
function renderClipboard() {
  const el = document.getElementById('clipList');
  document.getElementById('clipStat').textContent = `历史 ${S.clipboard.length} 条`;
  el.innerHTML = S.clipboard.length ? S.clipboard.map(clipCard).join('') : emptyBlock('剪贴板历史为空');
  updateTabCounts();
}

function emptyBlock(text) { return `<div class="f-empty"><span class="f-empty__icon">✦</span><p>${esc(text)}</p></div>`; }

/* ---------- 设置渲染 ---------- */
function renderSettings() {
  const s = S.settings || {};
  const c = S.cloud || {};
  const sync = S.sync || {};
  const el = document.getElementById('settingsBody');
  const mode = s.storageMode ?? 0;
  el.innerHTML = `<div class="settings">

    <div class="f-section"><div class="f-section__head">
      <span class="f-section__icon f-section__icon--config">⚙</span><span>存储模式</span>
      <svg class="f-section__collapse" viewBox="0 0 24 24"><path d="M9 6l6 6-6 6" fill="none" stroke="currentColor" stroke-width="2.4" stroke-linecap="round" stroke-linejoin="round"/></svg>
    </div><div class="f-section__body"><div class="f-section__inner">
      <div class="f-segmented" id="segMode">
        <button data-mode="0" class="${mode === 0 ? 'is-active' : ''}">仅本地</button>
        <button data-mode="1" class="${mode === 1 ? 'is-active' : ''}">仅云端</button>
        <button data-mode="2" class="${mode === 2 ? 'is-active' : ''}">本地+云双写</button>
      </div>
      <div class="f-switch-row"><label class="f-switch"><input type="checkbox" id="setFallback" ${s.cloudFallbackToLocal ? 'checked' : ''}><span class="f-switch__track"></span></label><div><div class="f-strong">云端不可用自动降级本地</div><p class="f-hint">无人值守下务必开启，保证不丢数据、不崩溃。</p></div></div>
      <div class="f-detail">当前生效：<b>${esc(S.storageMode)}</b>${S.health ? (S.health.ok ? ' · 健康 ✓' : ' · 健康异常：' + esc(S.health.message)) : ''}</div>
    </div></div></div>

    <div class="f-section"><div class="f-section__head">
      <span class="f-section__icon f-section__icon--network">☁</span><span>Cloudflare D1 连接</span>
      <svg class="f-section__collapse" viewBox="0 0 24 24"><path d="M9 6l6 6-6 6" fill="none" stroke="currentColor" stroke-width="2.4" stroke-linecap="round" stroke-linejoin="round"/></svg>
    </div><div class="f-section__body"><div class="f-section__inner">
      <div class="form-grid">
        <div class="f-field"><label class="f-label">Worker URL</label><input class="f-input" id="setBaseUrl" value="${esc(c.baseUrl || '')}" placeholder="https://xxx.workers.dev"></div>
        <div class="f-field"><label class="f-label">Account ID</label><input class="f-input" id="setAccountId" value="${esc(c.accountId || '')}"></div>
        <div class="f-field"><label class="f-label">D1 Database ID</label><input class="f-input" id="setDbId" value="${esc(c.databaseId || '')}"></div>
        <div class="f-field"><label class="f-label">Worker 共享密钥</label><input class="f-input" id="setSecret" type="password" placeholder="${c.secretSet ? '（已保存，留空不改）' : '与 Worker 的 WORKER_SECRET 一致'}"></div>
      </div>
      <p class="inline-note">敏感信息经本机加密保存，不进源码、不进日志。云端经 Worker HTTP API 读写 D1。</p>
      <div class="actions-row">
        <button class="f-btn" id="btnSaveConn">保存连接</button>
        <button class="f-btn" id="btnTestCloud">测试连通</button>
        <button class="f-btn f-btn--primary" id="btnMigrateToCloud">一键建表并迁移到云端</button>
        <button class="f-btn f-btn--ghost" id="btnMigrateToLocal">把云端拉回本地</button>
      </div>
      <div class="f-detail" id="cloudResult">${c.configured ? '已配置云端。' : '尚未配置云端。'}</div>
    </div></div></div>

    <div class="f-section"><div class="f-section__head">
      <span class="f-section__icon f-section__icon--network">⇅</span><span>同步通道（本地为权威缓存，可多选并行双向合并）</span>
      <svg class="f-section__collapse" viewBox="0 0 24 24"><path d="M9 6l6 6-6 6" fill="none" stroke="currentColor" stroke-width="2.4" stroke-linecap="round" stroke-linejoin="round"/></svg>
    </div><div class="f-section__body"><div class="f-section__inner">
      <div class="form-grid">
        <div class="f-field"><label class="f-label">自动同步间隔（秒，0=仅手动）</label><input class="f-input" id="setSyncInterval" type="number" min="0" max="86400" value="${s.syncIntervalSeconds ?? 30}"></div>
      </div>
      <div class="f-switch-row"><label class="f-switch"><input type="checkbox" id="setSyncOnStartup" ${s.syncOnStartup ? 'checked' : ''}><span class="f-switch__track"></span></label><div><div class="f-strong">启动后立即同步一次</div></div></div>

      <div class="f-strong" style="margin:8px 0 4px">① 本地文件同步（离线）</div>
      <div class="f-switch-row"><label class="f-switch"><input type="checkbox" id="setFileSyncEnabled" ${s.fileSyncEnabled ? 'checked' : ''}><span class="f-switch__track"></span></label><div><div class="f-strong">启用文件同步</div><p class="f-hint">把权威数据镜像为目录里的 JSON 文件，可被网盘/移动介质搬运，断网可用。</p></div></div>
      <div class="f-field"><label class="f-label">文件同步目录</label><input class="f-input" id="setFileSyncDir" value="${esc(s.fileSyncDir || '')}" placeholder="例如 G:\\NyxSync 或 网盘同步目录"></div>

      <div class="f-strong" style="margin:8px 0 4px">② 局域网设备同步</div>
      <div class="f-switch-row"><label class="f-switch"><input type="checkbox" id="setLanEnabled" ${s.lanSyncEnabled ? 'checked' : ''}><span class="f-switch__track"></span></label><div><div class="f-strong">启用局域网同步</div><p class="f-hint">本机开 HTTP 服务并对已配对设备双向合并。开放给同网段其它机器需管理员或运行 scripts/lan-urlacl.cmd。</p></div></div>
      <div class="form-grid">
        <div class="f-field"><label class="f-label">监听端口</label><input class="f-input" id="setLanPort" type="number" min="1024" max="65535" value="${s.lanSyncPort ?? 8790}"></div>
        <div class="f-field"><label class="f-label">配对 PIN（两端一致）</label><input class="f-input" id="setLanPin" type="password" placeholder="${sync.lanPeers ? '（已保存，留空不改）' : '设置一个 6 位以上配对码'}"></div>
      </div>
      <div class="f-field"><label class="f-label">已配对设备（每行一个 IP:端口）</label>
        <textarea class="f-input" id="setLanPeers" rows="3" placeholder="192.168.1.20:8790">${esc((s.lanPeers || []).join('\n'))}</textarea></div>
      <div class="f-detail">本机服务状态：<b>${sync.lanListening ? '监听中 ' + esc(sync.lanPrefix || '') : '未监听'}</b></div>

      <div class="f-strong" style="margin:8px 0 4px">③ Cloudflare Worker（浏览器管理台 + 登录）</div>
      <div class="f-switch-row"><label class="f-switch"><input type="checkbox" id="setWorkerEnabled" ${s.workerSyncEnabled ? 'checked' : ''}><span class="f-switch__track"></span></label><div><div class="f-strong">启用 Worker 同步</div><p class="f-hint">连接参数见上方「Cloudflare D1 连接」的 Worker URL + 共享密钥。管理台登录入口即该 Worker URL。</p></div></div>

      <div class="f-strong" style="margin:8px 0 4px">④ 直连 Cloudflare D1（无前台，仅 Token）</div>
      <div class="f-switch-row"><label class="f-switch"><input type="checkbox" id="setD1Enabled" ${s.d1DirectEnabled ? 'checked' : ''}><span class="f-switch__track"></span></label><div><div class="f-strong">启用直连 D1</div><p class="f-hint">仅需具备该 D1 读写权限的 API Token；与 Worker 版同库可无损互读。数据库名会保存并校验。</p></div></div>
      <div class="form-grid">
        <div class="f-field"><label class="f-label">D1 API Token</label><input class="f-input" id="setD1Token" type="password" placeholder="（已保存则留空不改）"></div>
        <div class="f-field"><label class="f-label">Account ID</label><input class="f-input" id="setD1Account" value="${esc(c.accountId || '')}"></div>
        <div class="f-field"><label class="f-label">数据库名</label><input class="f-input" id="setD1DbName" value="${esc(sync.d1DbName || '')}" placeholder="nyxweave-test"></div>
      </div>
      <div class="f-detail">校验状态：<b>${sync.d1Validated ? '已解析数据库 ✓' : '未校验'}</b> <button class="f-btn f-btn--sm" id="btnValidateD1">保存并校验数据库</button></div>

      <div class="f-strong" style="margin:8px 0 4px">⑤ 自有服务器（Docker 跑同一份 worker.js）</div>
      <div class="f-switch-row"><label class="f-switch"><input type="checkbox" id="setSelfEnabled" ${s.selfHostedSyncEnabled ? 'checked' : ''}><span class="f-switch__track"></span></label><div><div class="f-strong">启用自有服务器同步</div><p class="f-hint">见 cloud/selfhost/README.md。协议与 Worker 完全一致。</p></div></div>
      <div class="form-grid">
        <div class="f-field"><label class="f-label">服务器 URL</label><input class="f-input" id="setSelfUrl" placeholder="http://192.168.1.10:8787"></div>
        <div class="f-field"><label class="f-label">服务器密钥</label><input class="f-input" id="setSelfSecret" type="password" placeholder="（已保存则留空不改）"></div>
      </div>

      <div class="actions-row">
        <button class="f-btn f-btn--primary" id="btnSaveSync">保存同步设置与密钥</button>
        <button class="f-btn" id="btnSyncNow">立即同步</button>
      </div>
      <div class="f-detail" id="syncResult">${sync.lastAt ? ('上次同步 ' + esc(String(sync.lastAt).slice(0, 19).replace('T', ' ')) + '：' + (sync.lastOk ? '成功 ✓' : '有失败')) : '尚未同步。当前通道：' + esc(sync.channels || 'None')}</div>
    </div></div></div>

    <div class="f-section"><div class="f-section__head">
      <span class="f-section__icon f-section__icon--bolt">🤖</span><span>AI Agent</span>
      <svg class="f-section__collapse" viewBox="0 0 24 24"><path d="M9 6l6 6-6 6" fill="none" stroke="currentColor" stroke-width="2.4" stroke-linecap="round" stroke-linejoin="round"/></svg>
    </div><div class="f-section__body"><div class="f-section__inner">
      <div class="f-switch-row"><label class="f-switch"><input type="checkbox" id="setAutoRun" ${s.agentAutoRunEnabled ? 'checked' : ''}><span class="f-switch__track"></span></label><div><div class="f-strong">启用 AI 自动推进</div><p class="f-hint">待办到点自动交给绑定的 Agent 执行。</p></div></div>
      <div class="f-field"><label class="f-label">默认 Agent</label>${ddHTML('setDefaultAgent', [{ v: '', l: '（无）' }].concat((S.agents || []).map(a => ({ v: a.id, l: a.displayName + (a.available ? '' : '（不可用）') }))), s.defaultAgentId)}</div>
      <div style="display:flex;flex-direction:column;gap:8px">
        ${(S.agents || []).map(a => `<div class="agent-row"><span class="f-badge ${a.available ? 'f-badge--success' : 'f-badge--neutral'}">${a.available ? '可用' : '未就绪'}</span><div class="f-grow"><div class="f-strong">${esc(a.displayName)}</div><p class="f-hint">${esc(a.detail || '')} · ${a.kind}</p></div><button class="f-btn f-btn--sm" data-act="agentprobe" data-id="${a.id}">探测</button></div>`).join('') || '<p class="f-muted">未发现可用 Agent</p>'}
      </div>
      <p class="inline-note">调用优先级：CLI（如 WorkBuddy 自带 cbc）→ 桌面本体回退。失败记录日志并标记，不崩溃。</p>
    </div></div></div>

    <div class="f-section"><div class="f-section__head">
      <span class="f-section__icon f-section__icon--notify">🔔</span><span>提醒与剪贴板</span>
      <svg class="f-section__collapse" viewBox="0 0 24 24"><path d="M9 6l6 6-6 6" fill="none" stroke="currentColor" stroke-width="2.4" stroke-linecap="round" stroke-linejoin="round"/></svg>
    </div><div class="f-section__body"><div class="f-section__inner">
      <div class="form-grid">
        <div class="f-field"><label class="f-label">即将超时提前量（分钟）</label><input class="f-input" id="setLead" type="number" min="0" max="1440" value="${s.reminderLeadMinutes ?? 30}"></div>
        <div class="f-field"><label class="f-label">调度巡检间隔（秒）</label><input class="f-input" id="setInterval" type="number" min="3" max="600" value="${s.schedulerIntervalSeconds ?? 15}"></div>
        <div class="f-field"><label class="f-label">Agent 执行超时（秒）</label><input class="f-input" id="setAgentTimeout" type="number" min="10" max="3600" value="${s.agentTimeoutSeconds ?? 180}"></div>
        <div class="f-field"><label class="f-label">剪贴板历史上限</label><input class="f-input" id="setClipMax" type="number" min="20" max="2000" value="${s.clipboardMaxItems ?? 200}"></div>
      </div>
      <div class="f-switch-row"><label class="f-switch"><input type="checkbox" id="setClipMonitor" ${s.clipboardMonitorEnabled ? 'checked' : ''}><span class="f-switch__track"></span></label><div><div class="f-strong">剪贴板监听</div></div></div>
      <div class="f-switch-row"><label class="f-switch"><input type="checkbox" id="setKeepImages" ${s.clipboardKeepImages ? 'checked' : ''}><span class="f-switch__track"></span></label><div><div class="f-strong">保留图片历史</div></div></div>
    </div></div></div>

    <div class="f-section"><div class="f-section__head">
      <span class="f-section__icon f-section__icon--ech">🖥</span><span>界面与系统</span>
      <svg class="f-section__collapse" viewBox="0 0 24 24"><path d="M9 6l6 6-6 6" fill="none" stroke="currentColor" stroke-width="2.4" stroke-linecap="round" stroke-linejoin="round"/></svg>
    </div><div class="f-section__body"><div class="f-section__inner">
      <div class="f-field"><label class="f-label">界面缩放比例</label><div class="f-segmented" id="segScale">
        <button data-scale="0" class="${s.uiScalePercent === 0 ? 'is-active' : ''}">跟随系统</button>
        <button data-scale="80" class="${s.uiScalePercent === 80 ? 'is-active' : ''}">80%</button>
        <button data-scale="100" class="${s.uiScalePercent === 100 ? 'is-active' : ''}">100%</button>
        <button data-scale="120" class="${s.uiScalePercent === 120 ? 'is-active' : ''}">120%</button>
      </div></div>
      <div class="f-switch-row"><label class="f-switch"><input type="checkbox" id="setAutostart" ${s.autoStart ? 'checked' : ''}><span class="f-switch__track"></span></label><div><div class="f-strong">开机自启</div><p class="f-hint">写入当前用户启动项，可一键关闭。</p></div></div>
      <div class="f-switch-row"><label class="f-switch"><input type="checkbox" id="setShowOnStart" ${s.showWindowOnStartup ? 'checked' : ''}><span class="f-switch__track"></span></label><div><div class="f-strong">启动时显示主窗口</div><p class="f-hint">关闭则后台常驻托盘。</p></div></div>
      <div class="f-field"><label class="f-label">主题</label><div class="f-segmented" id="segTheme">
        <button data-theme="0" class="${s.themeMode === 0 ? 'is-active' : ''}">跟随系统</button>
        <button data-theme="1" class="${s.themeMode === 1 ? 'is-active' : ''}">浅色</button>
        <button data-theme="2" class="${s.themeMode === 2 ? 'is-active' : ''}">深色</button>
      </div></div>
    </div></div></div>

    <div class="actions-row"><button class="f-btn f-btn--primary f-btn--block" id="btnSaveSettings">保存全部设置</button></div>
  </div>`;

  // 绑定
  el.querySelectorAll('.f-section').forEach(sec => {
    sec.querySelector('.f-section__head')?.addEventListener('click', () => sec.classList.toggle('is-collapsed'));
  });
  bindSegmented(el, '#segMode', (v) => { el.querySelectorAll('#segMode button').forEach(b => b.classList.toggle('is-active', b.dataset.mode === v)); });
  bindSegmented(el, '#segScale', applyScale);
  bindSegmented(el, '#segTheme', (v) => { setTheme(+v); });

  document.getElementById('btnSaveSettings')?.addEventListener('click', saveSettings);
  document.getElementById('btnSaveConn')?.addEventListener('click', saveConn);
  document.getElementById('btnTestCloud')?.addEventListener('click', testCloud);
  document.getElementById('btnMigrateToCloud')?.addEventListener('click', () => migrate('cloud'));
  document.getElementById('btnMigrateToLocal')?.addEventListener('click', () => migrate('local'));
  document.getElementById('btnSaveSync')?.addEventListener('click', saveSync);
  document.getElementById('btnSyncNow')?.addEventListener('click', syncNow);
  document.getElementById('btnValidateD1')?.addEventListener('click', validateD1);
  el.querySelectorAll('[data-act="agentprobe"]').forEach(b => b.onclick = () => probeAgent(b.dataset.id));
}

function bindSegmented(scope, sel, cb) {
  scope.querySelectorAll(sel + ' button').forEach(b => {
    b.onclick = () => {
      scope.querySelectorAll(sel + ' button').forEach(x => x.classList.toggle('is-active', x === b));
      cb(b.dataset.scale || b.dataset.mode || b.dataset.theme, b);
    };
  });
}

function currentSettingsForm() {
  const s = Object.assign({}, S.settings);
  s.storageMode = +document.querySelector('#segMode .is-active')?.dataset.mode || 0;
  s.cloudFallbackToLocal = !!document.getElementById('setFallback')?.checked;
  s.agentAutoRunEnabled = !!document.getElementById('setAutoRun')?.checked;
  s.defaultAgentId = document.getElementById('setDefaultAgent')?.value || null;
  s.reminderLeadMinutes = +(document.getElementById('setLead')?.value || 30);
  s.schedulerIntervalSeconds = +(document.getElementById('setInterval')?.value || 15);
  s.agentTimeoutSeconds = +(document.getElementById('setAgentTimeout')?.value || 180);
  s.clipboardMaxItems = +(document.getElementById('setClipMax')?.value || 200);
  s.clipboardMonitorEnabled = !!document.getElementById('setClipMonitor')?.checked;
  s.clipboardKeepImages = !!document.getElementById('setKeepImages')?.checked;
  s.autoStart = !!document.getElementById('setAutostart')?.checked;
  s.showWindowOnStartup = !!document.getElementById('setShowOnStart')?.checked;
  s.uiScalePercent = +(document.querySelector('#segScale .is-active')?.dataset.scale ?? 100);
  s.themeMode = +(document.querySelector('#segTheme .is-active')?.dataset.theme ?? 0);
  // 同步通道（非敏感项）
  s.syncIntervalSeconds = +(document.getElementById('setSyncInterval')?.value ?? 30);
  s.syncOnStartup = !!document.getElementById('setSyncOnStartup')?.checked;
  s.fileSyncEnabled = !!document.getElementById('setFileSyncEnabled')?.checked;
  s.fileSyncDir = (document.getElementById('setFileSyncDir')?.value || '').trim();
  s.lanSyncEnabled = !!document.getElementById('setLanEnabled')?.checked;
  s.lanSyncPort = +(document.getElementById('setLanPort')?.value || 8790);
  s.lanPeers = (document.getElementById('setLanPeers')?.value || '').split('\n').map(x => x.trim()).filter(Boolean);
  s.workerSyncEnabled = !!document.getElementById('setWorkerEnabled')?.checked;
  s.d1DirectEnabled = !!document.getElementById('setD1Enabled')?.checked;
  s.selfHostedSyncEnabled = !!document.getElementById('setSelfEnabled')?.checked;
  return s;
}

async function saveSettings() {
  const s = currentSettingsForm();
  const r = await rpc('settings.save', { settings: s });
  S.settings = s;
  applyScale(String(s.uiScalePercent));
  Folio.toast('设置已保存', 'ok');
  refresh();
}
async function saveConn() {
  await rpc('settings.secret', {
    workerBaseUrl: document.getElementById('setBaseUrl').value.trim(),
    cloudAccountId: document.getElementById('setAccountId').value.trim(),
    cloudDatabaseId: document.getElementById('setDbId').value.trim(),
    workerSharedSecret: document.getElementById('setSecret').value || null,
  });
  document.getElementById('setSecret').value = '';
  Folio.toast('云连接已保存', 'ok');
  refresh();
}
async function testCloud() {
  const box = document.getElementById('cloudResult');
  if (box) box.textContent = '测试中…';
  try {
    const h = await rpc('storage.health', {});
    if (box) box.textContent = h.ok ? '✓ 云端连通，健康' : '✗ 不健康：' + (h.message || '');
  } catch (e) { if (box) box.textContent = '✗ ' + e.message; }
}
async function migrate(target) {
  const box = document.getElementById('cloudResult');
  if (box) box.textContent = target === 'cloud' ? '建表并迁移中…' : '拉回本地中…';
  try {
    const r = await rpc('storage.migrate', { target });
    if (box) box.textContent = '✓ 完成：待办 ' + r.counts.todos + ' · 便签 ' + r.counts.notes + ' · 剪贴板 ' + r.counts.clipboard + ' · 任务 ' + r.counts.tasks;
    refresh();
  } catch (e) { if (box) box.textContent = '✗ 迁移失败：' + e.message; }
}
async function probeAgent(id) { Folio.toast('已重新探测 ' + id, 'info'); refresh(); }

async function saveSync() {
  const s = currentSettingsForm();
  await rpc('settings.save', { settings: s });
  S.settings = s;
  await rpc('settings.secret', {
    d1DirectApiToken: (document.getElementById('setD1Token')?.value || '') || null,
    d1DirectAccount: (document.getElementById('setD1Account')?.value || '').trim() || null,
    d1DirectDbName: (document.getElementById('setD1DbName')?.value || '').trim() || null,
    lanPin: (document.getElementById('setLanPin')?.value || '') || null,
    selfHostedUrl: (document.getElementById('setSelfUrl')?.value || '').trim() || null,
    selfHostedSecret: (document.getElementById('setSelfSecret')?.value || '') || null,
  });
  ['setD1Token', 'setLanPin', 'setSelfSecret'].forEach(id => { const e = document.getElementById(id); if (e) e.value = ''; });
  Folio.toast('同步设置已保存', 'ok');
  refresh();
}
async function validateD1() {
  const box = document.getElementById('syncResult');
  if (box) box.textContent = '校验直连 D1 中…';
  try {
    await rpc('settings.secret', {
      d1DirectApiToken: (document.getElementById('setD1Token')?.value || '') || null,
      d1DirectAccount: (document.getElementById('setD1Account')?.value || '').trim() || null,
      d1DirectDbName: (document.getElementById('setD1DbName')?.value || '').trim() || null,
    });
    const r = await rpc('sync.validateD1', {});
    if (box) box.textContent = r.ok ? ('✓ 数据库存在，已解析 UUID：' + r.uuid) : ('✗ ' + r.error);
    if (r.ok) refresh();
  } catch (e) { if (box) box.textContent = '✗ ' + e.message; }
}
async function syncNow() {
  const box = document.getElementById('syncResult');
  if (box) box.textContent = '同步中…';
  try {
    const r = await rpc('sync.now', {});
    const parts = (r.reports || []).map(x => x.channel + (x.ok ? (' ✓+' + x.pushed + '/-' + x.pulled) : (' ✗')));
    if (box) box.textContent = (r.ok ? '✓ 同步完成' : '⚠ 部分失败') + ' 拉取' + r.pulled + ' 推送' + r.pushed + ' 冲突' + r.conflicts + '：' + (parts.join('，') || '无启用通道');
    refresh();
  } catch (e) { if (box) box.textContent = '✗ ' + e.message; }
}

/* ---------- 渲染主入口 ---------- */
function render() {
  updateFooter();
  if (S.view === 'todos') renderTodos();
  else if (S.view === 'tasks') renderTasks();
  else if (S.view === 'notes') renderNotes();
  else if (S.view === 'clipboard') renderClipboard();
  else if (S.view === 'settings') renderSettings();
}
function updateFooter() {
  const open = S.todos.filter(t => t.status !== 'Done').length;
  document.getElementById('footCount').textContent = open + (open ? ' 项待办' : ' 无待办');
  const modeMap = { local: '本地', 'cloud(d1)': '云端', 'local+d1': '本地+云' };
  document.getElementById('footMode').textContent = modeMap[S.storageMode] || S.storageMode;
  document.getElementById('footDetail').textContent = S.serverNowUtc ? ('同步于 ' + fmtDT(new Date(S.serverNowUtc))) : '就绪';
}

/* ---------- 快照应用 ---------- */
function applySnapshot(snap) {
  S.todos = snap.todos || []; S.notes = snap.notes || []; S.clipboard = snap.clipboard || [];
  S.tasks = snap.tasks || []; S.agents = snap.agents || []; S.settings = snap.settings || S.settings;
  S.cloud = snap.cloud || {}; S.health = snap.health || S.health;
  S.sync = snap.sync || S.sync;
  S.storageMode = snap.storageMode || S.storageMode; S.serverNowUtc = snap.serverNowUtc;
  setThemeFromSettings();
  updateTabCounts();
  render();
}

/* ---------- 主题 ---------- */
function setThemeFromSettings() {
  const t = S.settings?.themeMode ?? 0;
  let name = 'light';
  if (t === 2) name = 'dark';
  else if (t === 0) name = (window.matchMedia && matchMedia('(prefers-color-scheme: dark)').matches) ? 'dark' : 'light';
  Folio.theme.set(name);
}
function setTheme(v) {
  if (S.settings) { S.settings.themeMode = +v; rpc('settings.save', { settings: S.settings }).catch(() => {}); }
  setThemeFromSettings();
}
function applyScale(v) {
  const pct = +(v || 100);
  if (S.settings) { S.settings.uiScalePercent = pct; rpc('settings.save', { settings: S.settings }).catch(() => {}); }
  rpc('window.scale', { percent: pct }).catch(() => {});
}

/* ---------- 待办编辑弹窗 ---------- */
function openTodoEditor(existing) {
  const t = existing || { title: '', description: '', dueAt: null, priority: 1, status: 'Pending', agentId: '', autoRun: true, tags: '' };
  const dueLocal = t.dueAt ? toLocalInput(fromWire(t.dueAt)) : '';
  Folio.modal({
    title: existing ? '编辑待办' : '新建待办',
    confirmText: '保存', cancelText: '取消',
    body: `
      <div class="f-field"><label class="f-label">标题</label><input class="f-input" id="m_title" value="${esc(t.title)}" placeholder="要做什么"></div>
      <div class="f-field"><label class="f-label">描述</label><textarea class="f-input" id="m_desc" rows="3" placeholder="可选">${esc(t.description || '')}</textarea></div>
      <div class="form-grid">
        <div class="f-field"><label class="f-label">截止时间</label><input class="f-input" id="m_due" type="datetime-local" value="${dueLocal}"></div>
        <div class="f-field"><label class="f-label">优先级</label>${ddHTML('m_prio', PRIORITY_LABEL.map((p, i) => ({ v: i, l: p })), t.priority)}</div>
        <div class="f-field"><label class="f-label">绑定 AI Agent</label>${ddHTML('m_agent', [{ v: '', l: '不绑定' }].concat((S.agents || []).map(a => ({ v: a.id, l: a.displayName }))), t.agentId)}</div>
        <div class="f-field"><label class="f-label">标签</label><input class="f-input" id="m_tags" value="${esc(t.tags || '')}" placeholder="逗号分隔"></div>
      </div>
      <div class="f-switch-row"><label class="f-switch"><input type="checkbox" id="m_autorun" ${t.autoRun ? 'checked' : ''}><span class="f-switch__track"></span></label><div><div class="f-strong">到点自动交给 AI 执行</div></div></div>`,
    onConfirm: async () => {
      const title = document.getElementById('m_title').value.trim();
      if (!title) { Folio.toast('标题不能为空', 'warn'); return false; }
      const dueVal = document.getElementById('m_due').value;
      const payload = {
        id: existing?.id || null, title,
        description: document.getElementById('m_desc').value,
        dueAt: dueVal ? fromLocalInput(dueVal) : null,
        priority: +document.getElementById('m_prio').value,
        agentId: document.getElementById('m_agent').value || null,
        tags: document.getElementById('m_tags').value,
        autoRun: document.getElementById('m_autorun').checked,
        status: existing?.status || 'Pending',
        rev: existing?.rev || 1,
        createdAt: existing?.createdAt || null,
      };
      await rpc('todos.save', { todo: payload });
      Folio.toast('已保存', 'ok'); refresh();
    },
  });
}
function toLocalInput(d) { const p = n => String(n).padStart(2, '0'); return `${d.getFullYear()}-${p(d.getMonth() + 1)}-${p(d.getDate())}T${p(d.getHours())}:${p(d.getMinutes())}`; }
function fromLocalInput(s) { return new Date(s).toISOString(); }

/* ---------- 定时任务编辑 ---------- */
function openTaskEditor(existing) {
  const t = existing || { name: '', action: 'Reminder', payload: '', schedule: 'Once', runAt: null, intervalMinutes: 60, timeOfDayMinutes: 540, weekDays: 127, enabled: true, agentId: '' };
  Folio.modal({
    title: existing ? '编辑定时任务' : '新建定时任务', confirmText: '保存', cancelText: '取消',
    body: `
      <div class="f-field"><label class="f-label">名称</label><input class="f-input" id="t_name" value="${esc(t.name)}"></div>
      <div class="form-grid">
        <div class="f-field"><label class="f-label">动作</label>${ddHTML('t_action', Object.keys(AGENT_KIND).map(k => ({ v: k, l: AGENT_KIND[k] })), t.action)}</div>
        <div class="f-field"><label class="f-label">调度</label>${ddHTML('t_schedule', Object.keys(SCHEDULE_LABEL).map(k => ({ v: k, l: SCHEDULE_LABEL[k] })), t.schedule)}</div>
        <div class="f-field"><label class="f-label">执行时间(一次性)</label><input class="f-input" id="t_runat" type="datetime-local" value="${toLocalInput(new Date())}"></div>
        <div class="f-field"><label class="f-label">间隔(分钟)</label><input class="f-input" id="t_interval" type="number" min="1" value="${t.intervalMinutes}"></div>
        <div class="f-field"><label class="f-label">每日/每周时刻</label><input class="f-input" id="t_tod" type="time" value="${pad(Math.floor(t.timeOfDayMinutes / 60))}:${pad(t.timeOfDayMinutes % 60)}"></div>
        <div class="f-field"><label class="f-label">AI Agent(AI任务)</label>${ddHTML('t_agent', [{ v: '', l: '无' }].concat((S.agents || []).map(a => ({ v: a.id, l: a.displayName }))), t.agentId)}</div>
      </div>
      <div class="f-field"><label class="f-label">负载内容</label><textarea class="f-input" id="t_payload" rows="3" placeholder="提醒文本 / 脚本 / 程序路径 / AI 提示词">${esc(t.payload)}</textarea></div>
      <div class="f-field"><label class="f-label">重复日(每周)</label><input class="f-input" id="t_week" value="${weekLabel(t.weekDays)}" placeholder="如：一、三、五"></div>
      <div class="f-switch-row"><label class="f-switch"><input type="checkbox" id="t_enabled" ${t.enabled ? 'checked' : ''}><span class="f-switch__track"></span></label><div><div class="f-strong">启用</div></div></div>`,
    onConfirm: async () => {
      const name = document.getElementById('t_name').value.trim();
      if (!name) { Folio.toast('名称不能为空', 'warn'); return false; }
      const schedule = document.getElementById('t_schedule').value;
      const tod = document.getElementById('t_tod').value || '09:00';
      const [hh, mm] = tod.split(':').map(Number);
      const mask = parseWeek(document.getElementById('t_week').value);
      const payload = {
        id: existing?.id || null, name, action: document.getElementById('t_action').value,
        payload: document.getElementById('t_payload').value, schedule,
        runAt: fromLocalInput(document.getElementById('t_runat').value),
        intervalMinutes: +document.getElementById('t_interval').value || 60,
        timeOfDayMinutes: hh * 60 + mm,
        weekDays: mask,
        enabled: document.getElementById('t_enabled').checked,
        agentId: document.getElementById('t_agent').value || null,
        rev: existing?.rev || 1, createdAt: existing?.createdAt || null,
      };
      await rpc('tasks.save', { task: payload });
      Folio.toast('已保存', 'ok'); refresh();
    },
  });
}

/* ---------- 便签编辑 ---------- */
function openNoteEditor(existing) {
  const n = existing || { content: '', pinned: false, tags: '' };
  Folio.modal({
    title: existing ? '编辑便签' : '新建便签', confirmText: '保存', cancelText: '取消',
    body: `
      <div class="f-field"><label class="f-label">内容</label><textarea class="f-input" id="n_content" rows="8" placeholder="随手记…">${esc(n.content)}</textarea></div>
      <div class="f-switch-row"><label class="f-switch"><input type="checkbox" id="n_pin" ${n.pinned ? 'checked' : ''}><span class="f-switch__track"></span></label><div><div class="f-strong">置顶</div></div></div>`,
    onConfirm: async () => {
      const content = document.getElementById('n_content').value;
      if (!content.trim()) { Folio.toast('内容不能为空', 'warn'); return false; }
      await rpc('notes.save', { note: { id: existing?.id || null, content, pinned: document.getElementById('n_pin').checked, tags: existing?.tags || '', rev: existing?.rev || 1, createdAt: existing?.createdAt || null } });
      Folio.toast('已保存', 'ok'); refresh();
    },
  });
}

/* ---------- 便签 AI 处理 ---------- */
async function noteAI(id) {
  const n = S.notes.find(x => x.id === id); if (!n) return;
  const choices = [['polish', '🪄 润色'], ['summarize', '📝 总结'], ['translate', '🌐 翻译']];
  Folio.modal({
    title: 'AI 处理便签', confirmText: '执行', cancelText: '取消',
    body: `<div class="f-field"><label class="f-label">操作</label>${ddHTML('ai_action', choices.map(([v, l]) => ({ v, l })), choices[0][0])}</div>
      <p class="inline-note">使用默认/绑定 Agent 处理选中文本，结果写回便签。</p>`,
    onConfirm: async () => {
      const action = document.getElementById('ai_action').value;
      const r = await rpc('ai.process', { text: n.content, action });
      await rpc('notes.save', { note: Object.assign({}, n, { content: r.text, rev: (n.rev || 1) + 1 }) });
      Folio.toast('已处理', 'ok'); refresh();
    },
  });
}

/* ---------- 全局刷新 ---------- */
let refreshing = false;
async function refresh() {
  if (refreshing) return; refreshing = true;
  try { const snap = await rpc('app.snapshot', null); applySnapshot(snap); }
  finally { refreshing = false; }
}

/* ---------- 事件委托（所有卡片按钮） ---------- */
document.getElementById('main').addEventListener('click', async (e) => {
  const btn = e.target.closest('[data-act]'); if (!btn) return;
  const id = btn.dataset.id; const act = btn.dataset.act;
  const todo = S.todos.find(x => x.id === id);
  const note = S.notes.find(x => x.id === id);
  switch (act) {
    case 'run': if (todo) { btn.classList.add('is-spinning'); await rpc('todos.run', { id }); refresh(); } break;
    case 'done': await rpc('todos.status', { id, status: 'Done' }); refresh(); break;
    case 'cancel': await rpc('todos.status', { id, status: 'Pending' }); refresh(); break;
    case 'reopen': await rpc('todos.status', { id, status: 'Pending' }); refresh(); break;
    case 'edit': if (todo) openTodoEditor(todo); break;
    case 'del':
      Folio.modal({ title: '删除待办', body: '确定删除「' + esc(todo?.title) + '」？', confirmText: '删除', cancelText: '取消', onConfirm: async () => { await rpc('todos.delete', { id }); refresh(); } });
      break;
    case 'taskrun': await rpc('tasks.runNow', { id }); refresh(); break;
    case 'tasktoggle': { const t = S.tasks.find(x => x.id === id); if (t) { await rpc('tasks.toggle', { id, enabled: !t.enabled }); refresh(); } break; }
    case 'taskedit': { const t = S.tasks.find(x => x.id === id); if (t) openTaskEditor(t); break; }
    case 'taskdel': { const t = S.tasks.find(x => x.id === id); Folio.modal({ title: '删除任务', body: '确定删除「' + esc(t?.name) + '」？', confirmText: '删除', cancelText: '取消', onConfirm: async () => { await rpc('tasks.delete', { id }); refresh(); } }); break; }
    case 'noteedit': if (note) openNoteEditor(note); break;
    case 'noteai': await noteAI(id); break;
    case 'notepin': if (note) { await rpc('notes.save', { note: Object.assign({}, note, { pinned: !note.pinned, rev: (note.rev || 1) + 1 }) }); refresh(); } break;
    case 'notedel': Folio.modal({ title: '删除便签', body: '确定删除？', confirmText: '删除', cancelText: '取消', onConfirm: async () => { await rpc('notes.delete', { id }); refresh(); } }); break;
    case 'clipcopy': await rpc('clipboard.copy', { id }); Folio.toast('已复制到剪贴板', 'ok'); break;
    case 'clipdel': await rpc('clipboard.delete', { id }); refresh(); break;
  }
});

/* ---------- 顶栏与标签 ---------- */
document.getElementById('tabs').addEventListener('click', e => { const b = e.target.closest('.tab'); if (b) setView(b.dataset.view); });
// 自定义下拉：开合 + 选中（事件委托，兼容弹窗/页面内所有 .f-dd）
function closeAllDD() { document.querySelectorAll('.f-dd.is-open').forEach(x => x.classList.remove('is-open')); }
function placeDD(dd) {
  const btn = dd.querySelector('.f-dd__btn'); const menu = dd.querySelector('.f-dd__menu');
  const r = btn.getBoundingClientRect();
  const mh = Math.min(menu.offsetHeight, 260); const mw = Math.max(r.width, 150);
  menu.style.minWidth = mw + 'px';
  const spaceBelow = window.innerHeight - r.bottom - 8; const spaceAbove = r.top - 8;
  const up = mh > spaceBelow && spaceAbove > spaceBelow;         // 往下不够且上面够 → 往上弹
  let left = Math.min(Math.max(8, r.left), window.innerWidth - mw - 8);
  menu.style.left = left + 'px';
  menu.style.top = (up ? (r.top - mh - 6) : (r.bottom + 6)) + 'px';
}
document.addEventListener('click', (e) => {
  const opt = e.target.closest('.f-dd__opt');
  const btn = e.target.closest('.f-dd__btn');
  if (opt) {
    const dd = opt.closest('.f-dd'); const inp = dd.querySelector('input[type=hidden]'); const b = dd.querySelector('.f-dd__btn .f-dd__lbl');
    inp.value = opt.dataset.v; b.textContent = opt.textContent;
    dd.querySelectorAll('.f-dd__opt').forEach(x => x.classList.toggle('is-active', x === opt));
    closeAllDD();
    inp.dispatchEvent(new Event('change', { bubbles: true }));
    return;
  }
  if (btn) {
    const dd = btn.closest('.f-dd'); const was = dd.classList.contains('is-open');
    closeAllDD();
    if (!was) { dd.classList.add('is-open'); placeDD(dd); }
    return;
  }
  closeAllDD();
});
window.addEventListener('scroll', closeAllDD, true);
window.addEventListener('resize', closeAllDD);
// （顶部主题切换按钮已移除；主题在「设置 > 界面与系统」切换）
document.getElementById('btnMin').onclick = () => rpc('window.min', null).catch(() => {});
document.getElementById('btnMax').onclick = () => rpc('window.max', null).catch(() => {});
document.getElementById('btnClose').onclick = () => rpc('window.close', null).catch(() => {});
document.getElementById('btnRefresh').onclick = () => { refresh(); Folio.toast('已刷新', 'info'); };
document.getElementById('btnAddTodo').onclick = () => openTodoEditor(null);
document.getElementById('btnAddTask').onclick = () => openTaskEditor(null);
document.getElementById('btnAddNote').onclick = () => openNoteEditor(null);
document.getElementById('btnClearClip').onclick = () => Folio.modal({ title: '清空剪贴板', body: '删除全部历史？', confirmText: '清空', cancelText: '取消', onConfirm: async () => { await rpc('clipboard.clear', null); refresh(); } });
document.getElementById('todosSearch').addEventListener('input', e => { S.todosSearch = e.target.value; renderTodos(); });
document.getElementById('todosFilter').addEventListener('change', e => { S.todosFilter = e.target.value; renderTodos(); });
document.getElementById('notesSearch').addEventListener('input', e => { S.notesSearch = e.target.value; renderNotes(); });

/* ---------- 宿主推送 ---------- */
Folio.onState((data) => { if (data && (data.todos || data.settings)) applySnapshot(data); });
Folio.onEvent((name, data) => { if (name === 'toast') Folio.toast(data.message, data.kind || 'ok'); });

/* ---------- 启动 ---------- */
(async function init() {
  Folio.theme.init();
  Folio.bindDrag(document.getElementById('dragbar'));
  bindToolbarDrag();
  document.getElementById('todosList').innerHTML = skeleton(4);
  const params = new URLSearchParams(location.search);
  const th0 = params.get('theme');
  if (th0) Folio.theme.set(th0 === 'dark' ? 'dark' : 'light');
  else Folio.theme.init();
  moveInk();
  try { const snap = await rpc('app.snapshot', null); applySnapshot(snap); }
  catch (e) { document.getElementById('todosList').innerHTML = emptyBlock('初始化失败：' + esc(e.message)); }
  const v = params.get('view');
  if (v) setView(v); else moveInk();
  const modal = params.get('modal');
  if (modal === 'todo') openTodoEditor(null);
  else if (modal === 'task') openTaskEditor(null);
  else if (modal === 'note') openNoteEditor(null);
  // 跟随系统主题变化
  if (window.matchMedia) matchMedia('(prefers-color-scheme: dark)').addEventListener?.('change', () => setThemeFromSettings());
  // 首帧后再定位一次，保证字体/布局稳定后 ink 精确
  requestAnimationFrame(moveInk);
})();
function skeleton(n) { return Array.from({ length: n }, () => '<div class="skel"></div>').join(''); }
function bindToolbarDrag() {
  const tb = document.querySelector('.f-toolbar'); if (!tb) return;
  tb.addEventListener('mousedown', (e) => {
    if (e.button !== 0) return;
    if (e.target.closest('button, input, select, textarea, a, .f-btn, .win-controls, .f-search, .f-card__name')) return;
    if (window.chrome && chrome.webview) chrome.webview.postMessage({ type: 'window.drag' });
  });
}
