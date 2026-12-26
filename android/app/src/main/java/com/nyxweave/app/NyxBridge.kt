package com.nyxweave.app

import android.content.ClipData
import android.content.ClipboardManager
import android.content.Context
import android.webkit.JavascriptInterface
import org.json.JSONArray
import org.json.JSONObject

/** WebView JS 桥。app.js 通过 chrome.webview.postMessage({id,type,data}) 调用，这里路由后回 {id,ok,data,error}。 */
class NyxBridge(private val ctx: Context, private val db: Db, private val ui: (String) -> Unit) {

    private fun worker(): Worker = Worker(Settings.workerUrl, Settings.workerSecret)
    private fun workerUsable(): Boolean = Settings.workerEnabled && Settings.workerUrl.isNotEmpty() && Settings.workerSecret.isNotEmpty()

    @JavascriptInterface
    fun postMessage(raw: String) {
        var id = -1
        try {
            val msg = JSONObject(raw)
            id = if (msg.has("id")) msg.optInt("id") else -1
            val type = msg.optString("type")
            val data = if (msg.has("data")) msg.optJSONObject("data") ?: JSONObject() else JSONObject()
            val result = route(type, data)
            reply(id, true, result, null)
        } catch (e: Exception) {
            reply(id, false, JSONObject(), e.message ?: "error")
        }
    }

    private fun reply(id: Int, ok: Boolean, data: Any?, error: String?) {
        val o = JSONObject().put("id", id).put("ok", ok)
            .put("data", if (data == null) JSONObject.NULL else data)
            .put("error", error ?: JSONObject.NULL)
        ui("window.__nyxHostMessage(${JSONObject.quote(o.toString())})")
    }

    fun pushState() { pushJson(JSONObject().put("type", "state").put("data", snapshot())) }
    fun toast(kind: String, msg: String) { pushJson(JSONObject().put("type", "event").put("name", "toast").put("data", JSONObject().put("message", msg).put("kind", kind))) }
    private fun pushJson(o: JSONObject) { ui("window.__nyxHostMessage(${JSONObject.quote(o.toString())})") }

    private fun route(type: String, d: JSONObject): Any {
        when (type) {
            "app.snapshot" -> return snapshot()

            "todos.save" -> {
                val todo = d.optJSONObject("todo") ?: d
                val existId = todo.optString("id").takeIf { it.isNotEmpty() && it != "null" }
                val id = db.saveTodo(todo, existId)
                afterMutate(); return JSONObject().put("ok", true).put("id", id)
            }
            "todos.delete" -> { afterMutate(); return JSONObject().put("ok", db.deleteTodo(d.optString("id"))) }
            "todos.status" -> { db.setStatus(d.optString("id"), d.optString("status", "Pending")); afterMutate(); return JSONObject().put("ok", true) }
            "todos.run" -> return JSONObject().put("ok", false).put("status", "Failed").put("error", "移动端无本地 Agent")

            "notes.save" -> {
                val n = d.optJSONObject("note") ?: d
                val id = db.saveNote(n, n.optString("id").takeIf { it.isNotEmpty() && it != "null" })
                afterMutate(); return JSONObject().put("ok", true).put("id", id)
            }
            "notes.delete" -> { afterMutate(); return JSONObject().put("ok", db.deleteNote(d.optString("id"))) }

            "clipboard.delete" -> { db.deleteClipboard(d.optString("id")); afterMutate(); return JSONObject().put("ok", true) }
            "clipboard.clear" -> { db.clearClipboard(); afterMutate(); return JSONObject().put("ok", true) }
            "clipboard.copy" -> {
                try {
                    val cm = ctx.getSystemService(Context.CLIPBOARD_SERVICE) as ClipboardManager
                    cm.setPrimaryClip(ClipData.newPlainText("nyx", clipboardText(d.optString("id"))))
                } catch (e: Exception) {}
                return JSONObject().put("ok", true)
            }

            "tasks.save" -> {
                val t = d.optJSONObject("task") ?: d
                val id = db.saveTask(t, t.optString("id").takeIf { it.isNotEmpty() && it != "null" })
                afterMutate(); Reminder.schedule(ctx); Reminder.scheduleNext(ctx); return JSONObject().put("ok", true).put("id", id)
            }
            "tasks.delete" -> { afterMutate(); return JSONObject().put("ok", db.deleteTask(d.optString("id"))) }
            "tasks.runNow" -> { NotificationHelper.notify(ctx, "NyxWeave 定时任务", "任务已触发"); return JSONObject().put("ok", true) }
            "tasks.toggle" -> {
                val arr = db.listTasksJson(); var found: JSONObject? = null
                for (i in 0 until arr.length()) { val o = arr.getJSONObject(i); if (o.optString("id") == d.optString("id")) found = o }
                if (found != null) { found.put("enabled", d.optBoolean("enabled", !found.optBoolean("enabled"))); db.saveTask(found, found.optString("id")); afterMutate(); Reminder.schedule(ctx) }
                return JSONObject().put("ok", found != null)
            }

            "settings.save" -> {
                val s = d.optJSONObject("settings") ?: d
                if (s.has("storageMode")) Settings.storageMode = if (s.opt("storageMode") is Number)
                    listOf("LocalOnly", "CloudOnly", "LocalFirstDualWrite").getOrElse(s.getInt("storageMode")) { "LocalOnly" } else s.optString("storageMode", Settings.storageMode)
                if (s.has("reminderLeadMinutes")) Settings.reminderLeadMinutes = s.optInt("reminderLeadMinutes", Settings.reminderLeadMinutes)
                if (s.has("syncOnStartup")) Settings.syncOnStartup = s.optBoolean("syncOnStartup")
                if (s.has("workerSyncEnabled")) Settings.workerEnabled = s.optBoolean("workerSyncEnabled")
                if (s.has("themeMode")) Settings.themeMode = s.optInt("themeMode")
                Settings.save(ctx); return JSONObject().put("ok", true)
            }
            "settings.secret" -> {
                d.optString("workerBaseUrl").takeIf { it.isNotEmpty() }?.let { Settings.workerUrl = it }
                d.optString("workerSharedSecret").takeIf { it.isNotEmpty() }?.let { Settings.workerSecret = it }
                Settings.save(ctx); return JSONObject().put("ok", true)
            }

            "storage.mode" -> { Settings.storageMode = d.optString("mode", Settings.storageMode); Settings.save(ctx); return JSONObject().put("ok", true).put("storageMode", Settings.storageMode) }
            "storage.health" -> return JSONObject().put("ok", true).put("provider", "local(android)").put("message", "ok")
            "storage.migrate" -> {
                if (!workerUsable()) return JSONObject().put("ok", false).put("error", "未配置云端")
                val w = worker()
                if (d.optString("target", "cloud") == "cloud") { val r = w.importSnapshot(db.exportAll()); return JSONObject().put("ok", r.optBoolean("ok")) }
                else { val r = w.export(); if (r.optBoolean("ok")) db.importAll(r.optJSONObject("data") ?: JSONObject()); return JSONObject().put("ok", r.optBoolean("ok")) }
            }

            "agents.list" -> return JSONArray()
            "ai.process" -> return JSONObject().put("ok", false).put("text", d.optString("text")).put("error", "移动端未接入 AI")

            "sync.now" -> {
                if (!workerUsable()) return JSONObject().put("ok", true).put("pulled", 0).put("pushed", 0).put("conflicts", 0).put("reports", JSONArray())
                val r = Sync.syncOnce(db, worker())
                pushState()
                val rep = JSONArray().put(JSONObject().put("channel", "Worker").put("ok", r.optBoolean("ok"))
                    .put("pulled", r.optInt("pulled")).put("pushed", r.optInt("pushed")).put("conflicts", r.optInt("conflicts")).put("error", r.optString("error", "")))
                return JSONObject().put("ok", r.optBoolean("ok")).put("pulled", r.optInt("pulled")).put("pushed", r.optInt("pushed"))
                    .put("conflicts", r.optInt("conflicts")).put("reports", rep)
            }
            "sync.status" -> return JSONObject().put("ok", true).put("channels", if (workerUsable()) "Worker" else "None")
                .put("worker", workerUsable()).put("d1Direct", false).put("lan", false).put("file", false).put("selfHosted", false)
            "sync.validateD1" -> return JSONObject().put("ok", false).put("error", "移动端同步走 Worker，请在设置里填 Worker URL + 共享密钥后用「立即同步」")
            "sync.peerAdd" -> return JSONObject().put("ok", true)
            "sync.peerRemove" -> return JSONObject().put("ok", true)

            "window.min" -> { (ctx as? MainActivity)?.moveTaskToBack(true); return JSONObject().put("ok", true) }
            "window.max" -> return JSONObject().put("ok", true)
            "window.close" -> { (ctx as? MainActivity)?.moveTaskToBack(true); return JSONObject().put("ok", true) }
            "window.scale" -> return JSONObject().put("ok", true)

            else -> return JSONObject().put("ok", false).put("error", "未知 type: $type")
        }
    }

    private fun clipboardText(id: String): String {
        val arr = db.listClipboardJson()
        for (i in 0 until arr.length()) { val o = arr.getJSONObject(i); if (o.optString("id") == id) return o.optString("text") }
        return ""
    }

    private fun afterMutate() { pushState() }

    private fun snapshot(): JSONObject {
        return JSONObject()
            .put("todos", db.listTodosJson())
            .put("notes", db.listNotesJson())
            .put("clipboard", db.listClipboardJson())
            .put("tasks", db.listTasksJson())
            .put("agents", JSONArray())
            .put("settings", JSONObject().put("storageMode", Settings.storageMode).put("reminderLeadMinutes", Settings.reminderLeadMinutes)
                .put("syncOnStartup", Settings.syncOnStartup).put("workerSyncEnabled", Settings.workerEnabled).put("themeMode", Settings.themeMode)
                .put("clipboardMonitorEnabled", true).put("clipboardMaxItems", 200))
            .put("cloud", JSONObject().put("baseUrl", Settings.workerUrl).put("configured", Settings.workerUrl.isNotEmpty()).put("secretSet", Settings.workerSecret.isNotEmpty()))
            .put("health", JSONObject().put("ok", true).put("provider", "local(android)").put("message", "ok"))
            .put("storageMode", "local")
            .put("sync", JSONObject().put("channels", if (workerUsable()) "Worker" else "None").put("worker", workerUsable())
                .put("file", false).put("lan", false).put("d1Direct", false).put("selfHosted", false).put("interval", 30))
            .put("serverNowUtc", Db.nowIso())
    }
}
