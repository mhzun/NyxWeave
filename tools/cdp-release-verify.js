// release 版：配置 Worker → 建本地待办 → 立即同步 → UI(新建/下拉/切页) 校验 + 截图
const http = require('node:http');
const fs = require('node:fs');
(async () => {
  const list = await new Promise((res, rej) => http.get('http://localhost:9222/json', r => { let b=''; r.on('data',d=>b+=d); r.on('end',()=>res(JSON.parse(b))); }).on('error',rej));
  const ws = new WebSocket(list.find(t=>t.type==='page').webSocketDebuggerUrl);
  await new Promise((r,j)=>{ws.addEventListener('open',r);ws.addEventListener('error',j)});
  let id=0; const pend=new Map(); const errors=[];
  ws.addEventListener('message', e=>{ const m=JSON.parse(e.data); if(m.id&&pend.has(m.id)){pend.get(m.id)(m);pend.delete(m.id);} else if(m.method==='Runtime.exceptionThrown') errors.push('EXC '+JSON.stringify(m.params.exceptionDetails).slice(0,160)); });
  const send=(met,par={})=>new Promise(r=>{const i=++id;pend.set(i,r);ws.send(JSON.stringify({id:i,method:met,params:par}))});
  const ev=async e=>{const r=await send('Runtime.evaluate',{expression:e,returnByValue:true,awaitPromise:true});return r.result&&r.result.result?r.result.result.value:('ERR '+(r.exceptionDetails?JSON.stringify(r.exceptionDetails).slice(0,160):'?'))};
  await send('Runtime.enable'); await send('Log.enable'); await send('Page.enable');
  const R={};

  // 配置 Worker
  await ev(`rpc('settings.secret',{workerBaseUrl:'https://nyx.mhzun.top', workerSharedSecret:'nyx-p9yzdc4ewqhrikvu5n2g1os306j8afbm7xtl'})`);
  await ev(`rpc('settings.save',{settings:{storageMode:'LocalFirstDualWrite', workerSyncEnabled:true, syncOnStartup:true, reminderLeadMinutes:30}})`);
  // 本地建一条待办（含 CJK）
  R.newTodo = await ev(`rpc('todos.save',{id:null,title:'DEVICE_LOCAL_release',description:'来自release设备☯',priority:2,tags:'rel',autoRun:false,dueAt:new Date(Date.now()+3600000).toISOString(),status:'Pending',agentId:''})`);
  // 立即同步（拉云端 seed + 推本地新建）
  R.sync = await ev(`rpc('sync.now',{})`);

  // UI 校验
  await ev('setView("notes");"ok"'); await new Promise(r=>setTimeout(r,300));
  R.notesView = await ev('!document.getElementById("view-notes").hidden');
  await ev('setView("todos");"ok"'); await new Promise(r=>setTimeout(r,300));
  await ev('document.querySelector(".f-dd__btn").click();"ok"'); await new Promise(r=>setTimeout(r,250));
  R.ddOpen = await ev('!!document.querySelector(".f-dd.is-open")');
  R.ddInView = await ev('(function(){var m=document.querySelector(".f-dd__menu");if(!m)return "none";var r=m.getBoundingClientRect();return "inView="+(r.bottom<=window.innerHeight&&r.top>=0)+" top="+Math.round(r.top)})()');
  await ev('document.querySelector(".f-dd__opt[data-v=done]").click();"ok"'); await new Promise(r=>setTimeout(r,200));
  R.filterVal = await ev('document.getElementById("todosFilter").value');
  await ev('document.getElementById("btnAddTodo").click();"ok"'); await new Promise(r=>setTimeout(r,300));
  R.modal = await ev('!!document.querySelector(".f-modal")');
  R.modalTitle = await ev('document.querySelector(".f-modal__title")?.textContent');
  R.modalDDs = await ev('document.querySelectorAll(".f-modal .f-dd").length');
  await ev('document.querySelector(".f-modal-mask")?.remove();"ok"');
  await ev('setView("settings");"ok"'); await new Promise(r=>setTimeout(r,400));
  R.sections = await ev('document.querySelectorAll("#settingsBody .f-section").length');
  R.cloudCfg = await ev('(function(){var c=document.getElementById("setBaseUrl");return c?"hasCloudInput":"no"})()');
  // 切回待办看两条数据都在（seed + 本地）
  await ev('setView("todos");"ok"'); await new Promise(r=>setTimeout(r,300));
  R.todoCount = await ev('document.querySelectorAll("#todosList .card").length');
  R.titleText = await ev('(document.querySelector("#todosList .card__name")||{}).textContent||""');

  const shot = await send('Page.captureScreenshot',{format:'png'});
  fs.writeFileSync('android/shots/release-verify.png', Buffer.from(shot.result.data,'base64'));
  console.log(JSON.stringify(R,null,2));
  console.log('errors:', errors.length?errors:'(none)');
  ws.close(); process.exit(errors.length?2:0);
})().catch(e=>{console.error('ERR',e);process.exit(3)});
