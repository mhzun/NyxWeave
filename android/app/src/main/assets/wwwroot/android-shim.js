/* android-shim.js — 在 Android WebView 里伪造 window.chrome.webview，复用桌面 FolioUI 的 app.js。
   仅在 Android（没有原生 chrome.webview）时接管；桌面 WebView2 有原生 chrome.webview 会自动跳过。
   关键：__nyxHostMessage 必须始终定义，别因 NyxAndroid 未就绪就提前 return。 */
(function () {
  // 原生 WebView2（桌面）：已存在 chrome.webview 且无 NyxAndroid → 不覆盖
  if (window.chrome && window.chrome.webview && typeof window.chrome.webview.postMessage === 'function' && !window.NyxAndroid) return;
  if (window.chrome && window.chrome.webview && window.chrome.webview.__nyx) return; // 已注入

  var listeners = [];
  window.chrome = window.chrome || {};
  window.chrome.webview = {
    __nyx: true,
    postMessage: function (msg) {
      try { if (window.NyxAndroid) window.NyxAndroid.postMessage(typeof msg === 'string' ? msg : JSON.stringify(msg)); } catch (e) {}
    },
    addEventListener: function (type, fn) { if (type === 'message') listeners.push(fn); },
    removeEventListener: function (type, fn) { var i = listeners.indexOf(fn); if (i >= 0) listeners.splice(i, 1); },
  };
  // Android 通过 evaluateJavascript 调用本函数投递消息（json 为字符串化的对象）
  window.__nyxHostMessage = function (json) {
    var data;
    try { data = typeof json === 'string' ? JSON.parse(json) : json; } catch (e) { return; }
    listeners.forEach(function (fn) { try { fn({ data: data }); } catch (e) {} });
  };
})();
