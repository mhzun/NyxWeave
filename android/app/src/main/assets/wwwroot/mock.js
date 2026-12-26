/* =====================================================================
   mock.js —— 浏览器演示传输层（仅当运行在普通浏览器、无 WebView2 宿主时启用）。
   让 index.html 能在没有 C# 宿主的情况下渲染完整、可交互的界面，便于：
     - 视觉设计迭代与多分辨率截图
     - 交付一个可直接双击/网页打开预览的前端 Demo
   真 App（WebView2）里 Folio.host === 'webview2'，本文件不接管 transport。
   ===================================================================== */
(function () {
  if (typeof Folio === 'undefined' || Folio.host === 'webview2') return;

  const now = new Date();
  const iso = (d) => d.toISOString();
  const addMin = (m) => iso(new Date(Date.now() + m * 60000));
  let seq = 1;

  const db = {
    todos: [
      { id: 't' + seq++, title: '完成季度 OKR 复盘', description: '汇总三条 O 的 KR 进度，输出下季度建议', dueAt: addMin(25), priority: 2, status: 'SoonDue', agentId: 'codebuddy', autoRun: true, tags: '工作,复盘', progress: -1, agentResult: null, lastError: null, rev: 3, updatedAt: iso(now) },
      { id: 't' + seq++, title: '生成发布公告草稿', description: '基于 changelog 起草 NyxWeave v1.0 公告', dueAt: addMin(120), priority: 3, status: 'InProgress', agentId: 'codebuddy', autoRun: true, tags: '发布', progress: -1, agentResult: null, lastError: null, rev: 2, updatedAt: iso(now) },
      { id: 't' + seq++, title: '修复登录页 500 报错', description: '偶发，复现步骤见 issue #128', dueAt: addMin(-95), priority: 3, status: 'Overdue', agentId: 'codebuddy', autoRun: true, tags: 'bug', progress: -1, agentResult: null, lastError: 'Unavailable: CodeBuddy 未登录，请先在 WorkBuddy 内登录', rev: 5, updatedAt: iso(now) },
      { id: 't' + seq++, title: '整理上周会议纪要并归档', description: '', dueAt: addMin(-300), priority: 1, status: 'Done', agentId: 'codebuddy', autoRun: true, tags: '归档', progress: 100, agentResult: '已按 5 个主题归档到知识库，并生成 3 条待办。', lastError: null, rev: 8, updatedAt: iso(now) },
      { id: 't' + seq++, title: '约牙医（下周）', description: '洗牙', dueAt: addMin(60 * 24 * 5), priority: 0, status: 'Pending', agentId: null, autoRun: false, tags: '生活', progress: -1, agentResult: null, lastError: null, rev: 1, updatedAt: iso(now) },
      { id: 't' + seq++, title: '回复客户 A 的报价邮件', description: '含折扣方案', dueAt: addMin(8), priority: 2, status: 'SoonDue', agentId: 'mock', autoRun: true, tags: '销售', progress: -1, agentResult: null, lastError: null, rev: 1, updatedAt: iso(now) },
    ],
    notes: [
      { id: 'n' + seq++, content: '灵感：把剪贴板历史做成可搜索的时间线，支持一键回填。', pinned: true, tags: 'idea', color: 'default', rev: 1, updatedAt: iso(now) },
      { id: 'n' + seq++, content: '本周计划：\n1. 发布 v1.0\n2. 修复登录\n3. 用户回访 ×5', pinned: false, tags: '', color: 'default', rev: 1, updatedAt: iso(now) },
    ],
    clipboard: [
      { id: 'c' + seq++, kind: 'Text', text: 'curl -X POST https://api.example.com/v1/ingest -d @payload.json', hash: 'a1', preview: 'curl -X POST…', createdAt: iso(now) },
      { id: 'c' + seq++, kind: 'Text', text: '会议改到明天 10:30，地点 3 号楼 B201。', hash: 'a2', preview: '会议改到…', createdAt: iso(new Date(Date.now() - 120000)) },
      { id: 'c' + seq++, kind: 'Image', text: null, preview: '1920x1080', imagePath: 'demo.png', hash: 'a3', createdAt: iso(new Date(Date.now() - 300000)) },
    ],
    tasks: [
      { id: 'k' + seq++, name: '每日站会提醒', action: 'Reminder', payload: '该开站会了', schedule: 'Daily', timeOfDayMinutes: 570, enabled: true, nextRunAt: addMin(180), intervalMinutes: 60, weekDays: 127, runAt: null, rev: 2, agentId: null, lastError: null },
      { id: 'k' + seq++, name: '清理临时文件', action: 'RunScript', payload: 'Remove-Item $env:TEMP\\*.tmp', schedule: 'Interval', intervalMinutes: 120, enabled: true, nextRunAt: addMin(40), timeOfDayMinutes: 540, weekDays: 127, runAt: null, rev: 1, agentId: null, lastError: null },
      { id: 'k' + seq++, name: 'AI 周报草稿', action: 'AgentTask', payload: '汇总本周提交生成周报草稿', schedule: 'Weekly', weekDays: (1 << 5), timeOfDayMinutes: 1020, enabled: false, nextRunAt: null, intervalMinutes: 60, runAt: null, rev: 3, agentId: 'codebuddy', lastError: null },
    ],
    settings: {
      storageMode: 2, cloudFallbackToLocal: true, cloudTimeoutSeconds: 12, cloudRetryCount: 2,
      schedulerIntervalSeconds: 15, reminderLeadMinutes: 30, agentAutoRunEnabled: true, agentTimeoutSeconds: 180, agentRetryCount: 0,
      uiScalePercent: 100, themeMode: 0, clipboardMonitorEnabled: true, clipboardMaxItems: 200,
      clipboardKeepImages: true, autoStart: true, showWindowOnStartup: true, defaultAgentId: 'codebuddy',
    },
    agents: [
      { id: 'codebuddy', displayName: 'WorkBuddy AI (CodeBuddy CLI)', kind: 'cli', available: false, isCli: true, detail: 'node + …/cli/bin/codebuddy · 需登录' },
      { id: 'workbuddy-desktop', displayName: 'WorkBuddy AI (桌面本体)', kind: 'desktop', available: true, isCli: false, detail: 'E:\\Program Files\\WorkBuddyAI\\WorkBuddyAI.exe' },
      { id: 'mock', displayName: '演练 Agent（Mock）', kind: 'cli', available: true, isCli: true, detail: 'mock 就绪' },
    ],
    cloud: { baseUrl: 'https://nyxweave-d1-test.1828763805.workers.dev', accountId: '1effc2e4…', databaseId: '3f1baa32…', secretSet: true, configured: true },
    storageMode: 'local+d1',
  };

  const clone = (o) => JSON.parse(JSON.stringify(o));

  async function transport(type, data) {
    await new Promise(r => setTimeout(r, 60)); // 轻微延迟，呈现加载态
    const find = (arr, id) => arr.find(x => x.id === id);
    switch (type) {
      case 'app.snapshot':
        return clone({ todos: db.todos, notes: db.notes, clipboard: db.clipboard, tasks: db.tasks, agents: db.agents, settings: db.settings, cloud: db.cloud, storageMode: db.storageMode, health: { ok: true, provider: 'local+d1', message: 'cloud+local' }, serverNowUtc: iso(new Date()) });

      case 'todos.save': {
        const t = data && data.todo || {};
        if (t.id) { const e = find(db.todos, t.id); Object.assign(e, t, { rev: (e.rev || 1) + 1, updatedAt: iso(new Date()) }); return { ok: true, id: t.id }; }
        const nid = 't' + (seq++); db.todos.unshift(Object.assign({ id: nid, status: 'Pending', progress: -1, rev: 1, createdAt: iso(new Date()) }, t, { id: nid, updatedAt: iso(new Date()) })); return { ok: true, id: nid };
      }
      case 'todos.delete': { const e = find(db.todos, data.id); if (e) { db.todos = db.todos.filter(x => x.id !== data.id); } return { ok: true }; }
      case 'todos.status': { const e = find(db.todos, data.id); if (e) { e.status = data.status; e.rev++; e.progress = data.status === 'Done' ? 100 : -1; } return { ok: true }; }
      case 'todos.run': { const e = find(db.todos, data.id); if (e) { setTimeout(() => { e.status = 'Done'; e.progress = 100; e.agentResult = '[Mock] 已自动完成：' + e.title; e.rev++; notifyState(); }, 1600); e.status = 'InProgress'; e.progress = -1; e.rev++; } return { ok: true, status: 'Success' }; }

      case 'notes.save': { const n = data.note; if (n.id) { Object.assign(find(db.notes, n.id), n, { rev: (find(db.notes, n.id).rev || 1) + 1 }); } else db.notes.unshift(Object.assign({ id: 'n' + (seq++), pinned: false, rev: 1 }, n)); return { ok: true }; }
      case 'notes.delete': db.notes = db.notes.filter(x => x.id !== data.id); return { ok: true };

      case 'clipboard.delete': db.clipboard = db.clipboard.filter(x => x.id !== data.id); return { ok: true };
      case 'clipboard.clear': db.clipboard = []; return { ok: true };
      case 'clipboard.copy': return { ok: true };

      case 'tasks.save': { const k = data.task; if (k.id) Object.assign(find(db.tasks, k.id), k, { rev: (find(db.tasks, k.id).rev || 1) + 1 }); else db.tasks.unshift(Object.assign({ id: 'k' + (seq++), rev: 1 }, k)); return { ok: true }; }
      case 'tasks.delete': db.tasks = db.tasks.filter(x => x.id !== data.id); return { ok: true };
      case 'tasks.runNow': return { ok: true };
      case 'tasks.toggle': { const k = find(db.tasks, data.id); if (k) { k.enabled = data.enabled; } return { ok: true }; }

      case 'settings.save': db.settings = Object.assign(db.settings, data.settings || {}); db.storageMode = db.settings.storageMode === 1 ? 'cloud(d1)' : db.settings.storageMode === 2 ? 'local+d1' : 'local'; return { ok: true };
      case 'settings.secret': return { ok: true };
      case 'storage.mode': db.settings.storageMode = data.mode; return { ok: true, storageMode: db.storageMode };
      case 'storage.health': return { ok: true, provider: db.storageMode, message: 'ok' };
      case 'storage.migrate': return { ok: true, counts: { todos: db.todos.length, notes: db.notes.length, clipboard: db.clipboard.length, tasks: db.tasks.length } };
      case 'agents.list': return clone(db.agents);

      case 'ai.process': {
        const a = data.action;
        const t = data.text || '';
        const out = a === 'summarize' ? ('摘要：' + t.replace(/\s+/g, ' ').slice(0, 40) + '…')
          : a === 'translate' ? (t.slice(0, 60) + ' (translated)')
            : ('【润色】' + t.replace(/[，,]/g, '，').trim());
        return { ok: true, text: out };
      }

      case 'window.scale': return { ok: true };
      case 'window.min': case 'window.max': case 'window.close': return { ok: true };
      default: throw new Error('mock 未实现: ' + type);
    }
  }

  Folio.transport = transport;
  // 模拟宿主推送（todos.run 后刷新）
  function notifyState() {
    const payload = clone({ todos: db.todos, notes: db.notes, clipboard: db.clipboard, tasks: db.tasks, agents: db.agents, settings: db.settings, cloud: db.cloud, storageMode: db.storageMode, health: { ok: true, provider: db.storageMode, message: 'ok' }, serverNowUtc: iso(new Date()) });
    (Folio._stateListeners || []).forEach(fn => fn(payload));
  }
  window.__nyxDemo = db;
})();
