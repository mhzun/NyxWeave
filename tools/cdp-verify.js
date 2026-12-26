// Drive NyxWeave Android WebView via CDP: verify tab / new / dropdown / settings render + capture screenshots.
const fs = require('node:fs');
const path = require('node:path');
const http = require('node:http');
const OUT = path.join(__dirname, '..', 'android', 'shots');
fs.mkdirSync(OUT, { recursive: true });

function getTargets() {
  return new Promise((res, rej) => {
    http.get('http://localhost:9222/json', r => {
      let b = ''; r.on('data', d => b += d); r.on('end', () => { try { res(JSON.parse(b)); } catch (e) { rej(e); } });
    }).on('error', rej);
  });
}

async function main() {
  const targets = await getTargets();
  const page = targets.find(t => t.type === 'page');
  if (!page) throw new Error('no page target');
  const ws = new WebSocket(page.webSocketDebuggerUrl);
  let idc = 0; const pending = new Map(); const errors = [];
  ws.addEventListener('message', ev => {
    const msg = JSON.parse(ev.data);
    if (msg.id && pending.has(msg.id)) { const r = pending.get(msg.id); pending.delete(msg.id); r(msg); }
    else if (msg.method === 'Runtime.exceptionThrown') errors.push('EXC ' + JSON.stringify(msg.params.exceptionDetails).slice(0, 200));
    else if (msg.method === 'Log.entryAdded' && msg.params.entry.level === 'error') errors.push('LOG ' + msg.params.entry.text.slice(0, 200));
  });
  await new Promise((r, j) => { ws.addEventListener('open', r); ws.addEventListener('error', j); });
  const send = (method, params = {}) => new Promise(res => { const id = ++idc; pending.set(id, res); ws.send(JSON.stringify({ id, method, params })); });
  const evalx = async (expr) => { const r = await send('Runtime.evaluate', { expression: expr, returnByValue: true, awaitPromise: true }); return r.result && r.result.result ? r.result.result.value : (r.exceptionDetails ? 'ERR:' + JSON.stringify(r.exceptionDetails).slice(0, 200) : undefined); };
  const shot = async (name) => { const r = await send('Page.captureScreenshot', { format: 'png' }); const b64 = r.result && r.result.data; fs.writeFileSync(path.join(OUT, name), Buffer.from(b64, 'base64')); return b64.length; };

  await send('Runtime.enable'); await send('Log.enable'); await send('Page.enable');

  const results = [];
  const check = async (label, expr) => { const v = await evalx(expr); results.push({ label, v }); return v; };

  // 1. 首屏：标题 / tabs / 视图
  await check('title', 'document.title');
  await check('tabs', 'Array.from(document.querySelectorAll(".tab")).map(t=>t.textContent.trim()).join(",")');
  await check('has-search', '!!document.getElementById("todosSearch")');
  await check('has-new-btn', '!!document.getElementById("btnAddTodo")');
  await check('dd-count', 'document.querySelectorAll(".f-dd").length');
  await shot('cdp-01-home.png');

  // 2. 切页：便签
  await evalx('setView("notes"); "ok"');
  await new Promise(r => setTimeout(r, 400));
  await check('view-notes-visible', '!document.getElementById("view-notes").hidden');
  await shot('cdp-02-notes.png');

  // 3. 打开自定义下拉
  await evalx('setView("todos"); "ok"');
  await new Promise(r => setTimeout(r, 400));
  await evalx('document.querySelector(".f-dd__btn").click(); "ok"');
  await new Promise(r => setTimeout(r, 250));
  await check('dd-open', '!!document.querySelector(".f-dd.is-open")');
  await check('dd-menu-pos-in-view', '(function(){var m=document.querySelector(".f-dd__menu");if(!m)return "none";var r=m.getBoundingClientRect();return "top="+Math.round(r.top)+" bottom="+Math.round(r.bottom)+" vh="+window.innerHeight;})()');
  await shot('cdp-03-dropdown.png');

  // 4. 选择下拉里的“已完成” → filter 生效
  await evalx('var o=document.querySelector(".f-dd__opt[data-v=done]"); o.click(); "ok"');
  await new Promise(r => setTimeout(r, 200));
  await check('filter-value', 'document.getElementById("todosFilter").value');
  await check('filter-label', 'document.querySelector(".f-dd__lbl").textContent');

  // 5. 打开新建弹窗（真实点击按钮）
  await evalx('document.getElementById("btnAddTodo").click(); "ok"');
  await new Promise(r => setTimeout(r, 300));
  await check('modal-open', '!!document.querySelector(".f-modal")');
  await check('modal-title', 'document.querySelector(".f-modal__title")?.textContent');
  await check('modal-has-prio-dd', 'document.querySelectorAll(".f-modal .f-dd").length');
  await shot('cdp-04-modal.png');

  // 6. 关闭弹窗
  await evalx('document.querySelector(".f-modal-mask")?.remove(); "ok"');
  await new Promise(r => setTimeout(r, 200));
  await check('modal-closed', '!document.querySelector(".f-modal")');

  // 7. 切到设置页
  await evalx('setView("settings"); "ok"');
  await new Promise(r => setTimeout(r, 400));
  await check('settings-sections', 'document.querySelectorAll("#settingsBody .f-section").length');
  await check('settings-view-visible', '!document.getElementById("view-settings").hidden');
  await shot('cdp-05-settings.png');

  // 8. 切到剪贴板
  await evalx('setView("clipboard"); "ok"');
  await new Promise(r => setTimeout(r, 400));
  await check('clip-view', '!document.getElementById("view-clipboard").hidden');
  await shot('cdp-06-clipboard.png');

  console.log('== CDP checks ==');
  results.forEach(r => console.log(r.label, '=>', typeof r.v === 'string' ? r.v.slice(0, 80) : r.v));
  console.log('== errors ==', errors.length ? errors : '(none)');

  ws.close();
  process.exit(errors.length ? 2 : 0);
}
main().catch(e => { console.error('ERR', e); process.exit(3); });
