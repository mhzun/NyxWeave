package com.nyxweave.app

import android.util.Log
import org.json.JSONArray
import org.json.JSONObject

/** 双向合并：本地导出 ↔ 远端(Worker)导出 → 按 id + rev 新者胜合并 → 写回两端。
 *  与桌面 SyncEngine/SyncMerger 同语义（依赖两端 rev-LWW upsert 幂等）。 */
object Sync {

    fun syncOnce(db: Db, w: Worker): JSONObject {
        val report = JSONObject()
        try {
            w.init()
            val local = db.exportAll()
            val remResp = w.export()
            Log.i("NyxSync", "local todos=" + local.optJSONArray("todos")?.length() + " notes=" + local.optJSONArray("notes")?.length()
                + " tasks=" + local.optJSONArray("tasks")?.length() + " clip=" + local.optJSONArray("clipboard")?.length())
            if (!remResp.optBoolean("ok")) { Log.w("NyxSync", "remote export FAILED: " + remResp.optString("error")); report.put("ok", false).put("error", remResp.optString("error", "remote export failed")); return report }
            val remote = remResp.optJSONObject("data") ?: JSONObject()
            Log.i("NyxSync", "remote todos=" + remote.optJSONArray("todos")?.length() + " notes=" + remote.optJSONArray("notes")?.length()
                + " tasks=" + remote.optJSONArray("tasks")?.length() + " clip=" + remote.optJSONArray("clipboard")?.length())

            val merged = JSONObject()
            var pulled = 0; var pushed = 0; var conflicts = 0
            for (name in listOf("todos", "notes", "clipboard", "tasks")) {
                val res = mergeArr(local.optJSONArray(name), remote.optJSONArray(name))
                merged.put(name, res.arr)
                pulled += res.pulled; pushed += res.pushed; conflicts += res.conflicts
            }
            merged.put("exportedAtUtc", Db.nowIso())

            db.importAll(merged)
            w.importSnapshot(merged)
            Log.i("NyxSync", "SYNC RESULT ok=true pulled=$pulled pushed=$pushed conflicts=$conflicts mergedTotal=" +
                (merged.optJSONArray("todos")?.length() ?: 0) + "/" + (merged.optJSONArray("notes")?.length() ?: 0))
            report.put("ok", true).put("pulled", pulled).put("pushed", pushed).put("conflicts", conflicts)
        } catch (e: Exception) {
            report.put("ok", false).put("error", e.message ?: "sync err")
        }
        return report
    }

    private class R(val arr: JSONArray, var pulled: Int = 0, var pushed: Int = 0, var conflicts: Int = 0)

    private fun mergeArr(a: JSONArray?, b: JSONArray?): R {
        val da = LinkedHashMap<String, JSONObject>()
        val db = LinkedHashMap<String, JSONObject>()
        if (a != null) for (i in 0 until a.length()) { val o = a.getJSONObject(i); da[o.optString("id")] = o }
        if (b != null) for (i in 0 until b.length()) { val o = b.getJSONObject(i); db[o.optString("id")] = o }
        val out = JSONArray(); var pulled = 0; var pushed = 0; var conflicts = 0
        val ids = LinkedHashSet(da.keys).apply { addAll(db.keys) }
        for (id in ids) {
            val x = da[id]; val y = db[id]
            val winner: JSONObject
            when {
                x != null && y != null -> {
                    val c = cmp(x, y)
                    if (c >= 0) { winner = x; if (c < 0 || !same(x, y)) pushed++ }
                    else { winner = y; pulled++; conflicts++ }
                }
                x != null -> { winner = x; pushed++ }
                else -> { winner = y!!; pulled++ }
            }
            out.put(winner)
        }
        return R(out, pulled, pushed, conflicts)
    }

    private fun cmp(x: JSONObject, y: JSONObject): Int {
        val rx = x.optLong("rev", 0); val ry = y.optLong("rev", 0)
        if (rx != ry) return if (rx > ry) 1 else -1
        val ux = x.optString("updatedAt", ""); val uy = y.optString("updatedAt", "")
        if (ux != uy) return ux.compareTo(uy)
        return x.optString("id").compareTo(y.optString("id"))
    }
    private fun same(x: JSONObject, y: JSONObject): Boolean =
        x.optString("title") == y.optString("title") && x.optInt("status", -9) == y.optInt("status", -9) &&
        x.optBoolean("deleted") == y.optBoolean("deleted")
}
