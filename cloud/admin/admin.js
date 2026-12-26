/* NyxWeave 管理台 SPA —— 通过 /api 登录并管理数据。零构建，直接 fetch。 */
(function () {
  const STATUS = { 0: "待办", 1: "进行中", 2: "已完成", 3: "已超时" };
  const PRIORITY = { 0: "最低", 1: "低", 2: "中", 3: "高", 4: "紧急" };
  let view = "todos";

  // ---------- 传输 ----------
  async function api(path, opts) {
    const res = await fetch(path, Object.assign({ credentials: "same-origin", headers: { "content-type": "application/json" } }, opts));
    let j; try { j = await res.json(); } catch (e) { j = { ok: false, error: "响应解析失败 HTTP " + res.status }; }
    return j;
  }
  async function rpc(op, entity, id, record) {
    const j = await api("/api/rpc", { method: "POST", body: JSON.stringify({ op, entity, id, record }) });
    if (!j.ok) throw new Error(j.error || "RPC 失败");
    return j.data;
  }

  // ---------- 视图切换 ----------
  const $ = (id) => document.getElementById(id);
  function show(login) {
    $("loginView").hidden = !login;
    $("appView").hidden = login;
  }

  // ---------- 登录 ----------
  async function tryLogin() {
    const username = $("li_user").value.trim();
    const password = $("li_pass").value;
    const setupKey = $("li_setup").value.trim() || undefined;
    $("loginMsg").textContent = "登录中…";
    const j = await api("/api/login", { method: "POST", body: JSON.stringify({ username, password, setupKey }) });
    if (j.ok) { $("loginMsg").textContent = ""; await boot(j.user); }
    else {
      $("loginMsg").textContent = j.error || "登录失败";
      if (/setupKey|首次/.test(j.error || "")) $("setupField").hidden = false;
    }
  }
  async function boot(user) {
    $("whoami").textContent = "登录：" + (user || "");
    show(false);
    await render();
  }

  // ---------- 通用渲染 ----------
  function card(inner) { const d = document.createElement("div"); d.className = "f-card f-card--hover"; d.innerHTML = inner; return d; }
  function esc(s) { return (s == null ? "" : String(s)).replace(/[&<>"]/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;" }[c])); }

  async function render() {
    const list = $("list"); list.innerHTML = "";
    if (view === "todos") return renderTodos(list);
    if (view === "notes") return renderNotes(list);
    if (view === "clipboard") return renderClipboard(list);
    if (view === "tasks") return renderTasks(list);
  }

  async function renderTodos(list) {
    const rows = (await rpc("list", "todos")).filter((x) => !x.deleted);
    $("stat").textContent = rows.length + " 项待办";
    if (!rows.length) return empty(list);
    for (const t of rows) {
      const c = card(`
        <div class="f-card__main">
          <div class="f-card__title">${esc(t.title)}</div>
          <div class="f-card__desc">${esc(t.description || "")}</div>
          <div class="f-card__meta"><span class="f-badge f-badge--neutral">${STATUS[t.status] || t.status}</span>
            <span class="f-badge f-badge--info">P${t.priority}</span>
            ${t.dueAt ? `<span class="f-badge f-badge--warn">至 ${esc(String(t.dueAt).slice(0, 16).replace("T", " "))}</span>` : ""}
            ${t.tags ? `<span class="f-badge f-badge--neutral">${esc(t.tags)}</span>` : ""}</div>
        </div>
        <div class="row-actions" style="margin-top:10px">
          <button class="f-btn f-btn--sm" data-act="status">推进状态</button>
          <button class="f-btn f-btn--sm" data-act="edit">编辑</button>
          <button class="f-btn f-btn--sm f-btn--danger" data-act="del">删除</button>
        </div>`);
      c.querySelector('[data-act=edit]').onclick = () => editTodo(t);
      c.querySelector('[data-act=del]').onclick = async () => { await softDelete("todos", t); Folio.toast("已删除", "ok"); render(); };
      c.querySelector('[data-act=status]').onclick = async () => { t.status = (t.status + 1) % 4; if (t.status === 2) t.progress = 100; await saveRecord("todos", t); Folio.toast("状态更新", "ok"); render(); };
      list.appendChild(c);
    }
  }

  async function renderNotes(list) {
    const rows = (await rpc("list", "notes")).filter((x) => !x.deleted);
    $("stat").textContent = rows.length + " 条便签";
    if (!rows.length) return empty(list);
    for (const n of rows) {
      const c = card(`<div class="f-card__main"><div class="f-card__title">${n.pinned ? "📌 " : ""}${esc((n.content || "").slice(0, 60))}</div>
        <div class="f-card__meta"><span class="f-badge f-badge--neutral">${esc(n.color || "default")}</span></div></div>
        <div class="row-actions" style="margin-top:10px">
          <button class="f-btn f-btn--sm" data-act="pin">${n.pinned ? "取消置顶" : "置顶"}</button>
          <button class="f-btn f-btn--sm" data-act="edit">编辑</button>
          <button class="f-btn f-btn--sm f-btn--danger" data-act="del">删除</button></div>`);
      c.querySelector('[data-act=pin]').onclick = async () => { n.pinned = !n.pinned; await saveRecord("notes", n); render(); };
      c.querySelector('[data-act=edit]').onclick = () => editNote(n);
      c.querySelector('[data-act=del]').onclick = async () => { await softDelete("notes", n); render(); };
      list.appendChild(c);
    }
  }

  async function renderClipboard(list) {
    const rows = (await rpc("list", "clipboard")).filter((x) => !x.deleted);
    $("stat").textContent = rows.length + " 条剪贴板";
    if (!rows.length) return empty(list);
    for (const cb of rows) {
      const c = card(`<div class="f-card__main"><div class="f-card__desc">${esc(cb.text || cb.preview || "(图片/文件)")}</div>
        <div class="f-card__meta"><span class="f-badge f-badge--neutral">${esc(String(cb.createdAt || "").slice(0, 16).replace("T", " "))}</span></div></div>
        <div class="row-actions" style="margin-top:10px"><button class="f-btn f-btn--sm f-btn--danger" data-act=del>删除</button></div>`);
      c.querySelector('[data-act=del]').onclick = async () => { await rpc("remove", "clipboard", cb.id); render(); };
      list.appendChild(c);
    }
  }

  async function renderTasks(list) {
    const rows = (await rpc("list", "tasks")).filter((x) => !x.deleted);
    $("stat").textContent = rows.length + " 个定时任务";
    if (!rows.length) return empty(list);
    for (const k of rows) {
      const c = card(`<div class="f-card__main"><div class="f-card__title">${esc(k.name)}</div>
        <div class="f-card__meta"><span class="f-badge ${k.enabled ? "f-badge--success" : "f-badge--neutral"}">${k.enabled ? "启用" : "停用"}</span></div></div>
        <div class="row-actions" style="margin-top:10px"><button class="f-btn f-btn--sm" data-act=tgl>${k.enabled ? "停用" : "启用"}</button>
        <button class="f-btn f-btn--sm f-btn--danger" data-act=del>删除</button></div>`);
      c.querySelector('[data-act=tgl]').onclick = async () => { k.enabled = !k.enabled; await saveRecord("tasks", k); render(); };
      c.querySelector('[data-act=del]').onclick = async () => { await rpc("remove", "tasks", k.id); render(); };
      list.appendChild(c);
    }
  }

  function empty(list) { list.innerHTML = '<div class="empty">暂无数据</div>'; }

  // ---------- 保存（rev 自增，updatedAt UTC ISO） ----------
  async function saveRecord(entity, rec) {
    rec.rev = (rec.rev || 0) + 1;
    rec.updatedAt = new Date().toISOString();
    rec.lastSource = "ui";
    await rpc("upsert", entity, null, rec);
  }
  async function softDelete(entity, rec) {
    rec.deleted = true; await saveRecord(entity, rec); Folio.toast("已删除", "ok");
  }
  function newRec(entity) {
    const now = new Date().toISOString();
    const base = { id: randId(), createdAt: now, updatedAt: now, rev: 1, deleted: false, lastSource: "ui" };
    if (entity === "todos") return Object.assign(base, { title: "", description: "", priority: 1, status: 0, progress: -1, autoRun: false, tags: "" });
    if (entity === "notes") return Object.assign(base, { content: "", color: "default", pinned: false, tags: "" });
    return base;
  }
  function randId() { return (crypto.randomUUID ? crypto.randomUUID() : "x" + Math.random().toString(36).slice(2) + Date.now().toString(36)).replace(/-/g, ""); }

  // ---------- 表单弹窗 ----------
  function editTodo(t) {
    Folio.modal({
      title: t.title ? "编辑待办" : "新建待办",
      body: `<div class="f-field"><label class="f-label">标题</label><input class="f-input" id="m_title" value="${esc(t.title)}"></div>
        <div class="f-field"><label class="f-label">描述</label><textarea class="f-input" id="m_desc" rows="3">${esc(t.description)}</textarea></div>
        <div class="grid2"><div class="f-field"><label class="f-label">优先级</label>
          <select class="f-input" id="m_pri">${Object.entries(PRIORITY).map(([v, n]) => `<option value="${v}" ${+v === t.priority ? "selected" : ""}>${n}</option>`).join("")}</select></div>
        <div class="f-field"><label class="f-label">状态</label>
          <select class="f-input" id="m_st">${Object.entries(STATUS).map(([v, n]) => `<option value="${v}" ${+v === t.status ? "selected" : ""}>${n}</option>`).join("")}</select></div></div>
        <div class="f-field"><label class="f-label">截止（可选）</label><input class="f-input" id="m_due" type="datetime-local" value="${t.dueAt ? String(t.dueAt).slice(0, 16) : ""}"></div>`,
      confirmText: "保存",
      onConfirm() {
        const src = document.getElementById("m_title").closest(".f-modal");
        t.title = src.querySelector("#m_title").value.trim() || "(无标题)";
        t.description = src.querySelector("#m_desc").value;
        t.priority = +src.querySelector("#m_pri").value;
        t.status = +src.querySelector("#m_st").value;
        const due = src.querySelector("#m_due").value;
        t.dueAt = due ? new Date(due).toISOString() : null;
        (async () => { await saveRecord("todos", t); await render(); })();
        return true;
      },
    });
  }
  function editNote(n) {
    Folio.modal({
      title: n.content ? "编辑便签" : "新建便签",
      body: `<div class="f-field"><label class="f-label">内容</label><textarea class="f-input" id="m_content" rows="6">${esc(n.content)}</textarea></div>`,
      confirmText: "保存",
      onConfirm() {
        const src = document.querySelector(".f-modal");
        n.content = src.querySelector("#m_content").value;
        (async () => { await saveRecord("notes", n); await render(); })();
        return true;
      },
    });
  }

  function onAdd() {
    if (view === "todos") { const t = newRec("todos"); editTodo(t); }
    else if (view === "notes") { const n = newRec("notes"); editNote(n); }
    else Folio.toast("该视图请在桌面端新增", "info");
  }

  // ---------- 初始化 ----------
  async function init() {
    Folio.theme.init();
    $("btnLogin").onclick = tryLogin;
    $("li_pass").addEventListener("keydown", (e) => { if (e.key === "Enter") tryLogin(); });
    $("btnLogout").onclick = async () => { await api("/api/logout", { method: "POST" }); location.reload(); };
    $("btnTheme").onclick = () => Folio.theme.toggle();
    $("btnAdd").onclick = onAdd;
    document.querySelectorAll("#tabs button").forEach((b) => {
      b.onclick = () => {
        view = b.dataset.view;
        document.querySelectorAll("#tabs button").forEach((x) => x.classList.toggle("is-active", x === b));
        render();
      };
    });
    const me = await api("/api/me");
    if (me.ok) await boot(me.user);
    else {
      show(true);
      // 探测是否需要首次设置
      const probe = await api("/api/login", { method: "POST", body: JSON.stringify({ username: "__probe__", password: "x" }) });
      if (/setupKey|首次/.test(probe.error || "")) $("setupField").hidden = false;
    }
  }
  document.addEventListener("DOMContentLoaded", init);
})();
