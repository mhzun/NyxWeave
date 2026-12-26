package com.nyxweave.app

import android.content.Context
import android.database.sqlite.SQLiteDatabase
import android.database.sqlite.SQLiteOpenHelper
import org.json.JSONArray
import org.json.JSONObject
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale
import java.util.UUID

/**
 * 本地 SQLite（与桌面/Cloudflare D1 同构：snake 列名、rev 新者胜 upsert、删除用墓碑 deleted+rev++）。
 * 时间统一 UTC ISO-8601。JSON 对外用 camelCase（与 app.js 契约一致）。
 */
class Db(ctx: Context) : SQLiteOpenHelper(ctx, "nyxweave.db", null, 1) {

    companion object {
        private val ISO = SimpleDateFormat("yyyy-MM-dd'T'HH:mm:ss.SSS'Z'", Locale.US)
        init { ISO.timeZone = java.util.TimeZone.getTimeZone("UTC") }   // 关键：按 UTC 解析/格式化
        fun nowIso(): String = ISO.format(Date())
        fun newId(): String = UUID.randomUUID().toString().replace("-", "")

        val TODO_STATUS = listOf("Pending", "InProgress", "Done", "Overdue")
        val TASK_ACTION = listOf("Reminder", "RunScript", "LaunchProgram", "AgentTask")
        val SCHEDULE = listOf("Once", "Interval", "Daily", "Weekly")
        val CLIP_KIND = listOf("Text", "Image", "File")

        private fun statusName(i: Int) = TODO_STATUS.getOrElse(i) { "Pending" }
        private fun actionName(i: Int) = TASK_ACTION.getOrElse(i) { "Reminder" }
        private fun schedName(i: Int) = SCHEDULE.getOrElse(i) { "Once" }
        private fun clipName(i: Int) = CLIP_KIND.getOrElse(i) { "Text" }
        private fun statusIdx(n: String?, def: Int) = n?.let { TODO_STATUS.indexOf(it).let { x -> if (x >= 0) x else def } } ?: def
        private fun actionIdx(n: String?, def: Int) = n?.let { TASK_ACTION.indexOf(it).let { x -> if (x >= 0) x else def } } ?: def
        private fun schedIdx(n: String?, def: Int) = n?.let { SCHEDULE.indexOf(it).let { x -> if (x >= 0) x else def } } ?: def
        private fun clipIdx(n: String?, def: Int) = n?.let { CLIP_KIND.indexOf(it).let { x -> if (x >= 0) x else def } } ?: def
    }

    override fun onCreate(db: SQLiteDatabase) {
        db.execSQL("CREATE TABLE IF NOT EXISTS todos(id TEXT PRIMARY KEY,title TEXT NOT NULL DEFAULT '',description TEXT NOT NULL DEFAULT '',due_at TEXT,priority INTEGER NOT NULL DEFAULT 1,status INTEGER NOT NULL DEFAULT 0,agent_id TEXT,auto_run INTEGER NOT NULL DEFAULT 1,agent_result TEXT,agent_log TEXT,last_error TEXT,progress INTEGER NOT NULL DEFAULT -1,tags TEXT NOT NULL DEFAULT '',soon_reminded INTEGER NOT NULL DEFAULT 0,overdue_reminded INTEGER NOT NULL DEFAULT 0,auto_dispatched INTEGER NOT NULL DEFAULT 0,created_at TEXT NOT NULL DEFAULT '',updated_at TEXT NOT NULL DEFAULT '',rev INTEGER NOT NULL DEFAULT 1,deleted INTEGER NOT NULL DEFAULT 0,last_source TEXT);")
        db.execSQL("CREATE TABLE IF NOT EXISTS notes(id TEXT PRIMARY KEY,content TEXT NOT NULL DEFAULT '',color TEXT NOT NULL DEFAULT 'default',pinned INTEGER NOT NULL DEFAULT 0,tags TEXT NOT NULL DEFAULT '',created_at TEXT NOT NULL DEFAULT '',updated_at TEXT NOT NULL DEFAULT '',rev INTEGER NOT NULL DEFAULT 1,deleted INTEGER NOT NULL DEFAULT 0,last_source TEXT);")
        db.execSQL("CREATE TABLE IF NOT EXISTS clipboard(id TEXT PRIMARY KEY,kind INTEGER NOT NULL DEFAULT 0,text TEXT,hash TEXT,image_path TEXT,preview TEXT,use_count INTEGER NOT NULL DEFAULT 0,created_at TEXT NOT NULL DEFAULT '',updated_at TEXT NOT NULL DEFAULT '',rev INTEGER NOT NULL DEFAULT 1,deleted INTEGER NOT NULL DEFAULT 0,last_source TEXT);")
        db.execSQL("CREATE TABLE IF NOT EXISTS tasks(id TEXT PRIMARY KEY,name TEXT NOT NULL DEFAULT '',action INTEGER NOT NULL DEFAULT 0,payload TEXT NOT NULL DEFAULT '',schedule INTEGER NOT NULL DEFAULT 0,run_at TEXT,interval_minutes INTEGER NOT NULL DEFAULT 60,time_of_day_minutes INTEGER NOT NULL DEFAULT 540,week_days INTEGER NOT NULL DEFAULT 127,enabled INTEGER NOT NULL DEFAULT 1,last_run_at TEXT,next_run_at TEXT,linked_todo_id TEXT,agent_id TEXT,last_error TEXT,created_at TEXT NOT NULL DEFAULT '',updated_at TEXT NOT NULL DEFAULT '',rev INTEGER NOT NULL DEFAULT 1,deleted INTEGER NOT NULL DEFAULT 0,last_source TEXT);")
    }

    override fun onUpgrade(db: SQLiteDatabase, oldV: Int, newV: Int) { /* 单版本，保留数据 */ }

    private fun jstr(o: JSONObject, k: String): String? = if (o.has(k) && !o.isNull(k)) o.optString(k) else null
    private fun jint(o: JSONObject, k: String, def: Int): Int = if (o.has(k) && !o.isNull(k)) o.optInt(k, def) else def
    private fun jlng(o: JSONObject, k: String, def: Long): Long = if (o.has(k) && !o.isNull(k)) o.optLong(k, def) else def

    private fun upsert(table: String, cols: List<Pair<String, Any?>>) {
        val names = cols.joinToString(",") { it.first }
        val ph = cols.joinToString(",") { "?" }
        val updates = cols.filter { it.first != "id" }.joinToString(",") { "${it.first}=excluded.${it.first}" }
        val sql = "INSERT INTO $table($names) VALUES($ph) ON CONFLICT(id) DO UPDATE SET $updates WHERE excluded.rev >= $table.rev"
        writableDatabase.execSQL(sql, cols.map { it.second }.toTypedArray())
    }

    private fun rowToTodo(c: android.database.Cursor): JSONObject {
        val idx = HashMap<String, Int>(); for (i in 0 until c.columnCount) idx[c.getColumnName(i)] = i
        fun s(k: String) = idx[k]?.let { if (c.isNull(it)) null else c.getString(it) }
        fun i(k: String, d: Int = 0) = idx[k]?.let { if (c.isNull(it)) d else c.getInt(it) } ?: d
        return JSONObject().put("id", s("id")).put("title", s("title")).put("description", s("description"))
            .put("dueAt", s("due_at")).put("priority", i("priority", 1)).put("status", i("status"))
            .put("agentId", s("agent_id")).put("autoRun", i("auto_run", 1) != 0).put("agentResult", s("agent_result"))
            .put("agentLog", s("agent_log")).put("lastError", s("last_error")).put("progress", i("progress", -1))
            .put("tags", s("tags")).put("rev", i("rev", 1).toLong()).put("deleted", i("deleted") != 0)
            .put("createdAt", s("created_at")).put("updatedAt", s("updated_at"))
    }

    fun listTodosJson(): JSONArray {
        val arr = JSONArray(); val now = System.currentTimeMillis(); val lead = Settings.reminderLeadMinutes
        val c = readableDatabase.rawQuery("SELECT * FROM todos WHERE deleted=0", null)
        while (c.moveToNext()) {
            val o = rowToTodo(c); val name0 = statusName(o.getInt("status")); var name = name0
            if (name == "Pending") {
                val due = o.optString("dueAt", null)
                if (!due.isNullOrEmpty() && due != "null") {
                    val dt = parseIso(due)
                    if (dt in 0..now) name = "Overdue" else if (dt - now <= lead * 60000L) name = "SoonDue"
                }
            }
            o.put("status", name); arr.put(o)
        }
        c.close(); return arr
    }

    fun listNotesJson(includeDeleted: Boolean = false): JSONArray {
        val arr = JSONArray()
        val c = readableDatabase.rawQuery("SELECT * FROM notes" + (if (includeDeleted) "" else " WHERE deleted=0") + " ORDER BY pinned DESC, updated_at DESC", null)
        while (c.moveToNext()) {
            val idx = HashMap<String, Int>(); for (i in 0 until c.columnCount) idx[c.getColumnName(i)] = i
            arr.put(JSONObject().put("id", c.getString(idx["id"]!!)).put("content", c.getString(idx["content"]!!))
                .put("color", c.getString(idx["color"]!!)).put("pinned", c.getInt(idx["pinned"]!!) != 0)
                .put("tags", c.getString(idx["tags"]!!)).put("rev", c.getLong(idx["rev"]!!))
                .put("deleted", c.getInt(idx["deleted"]!!) != 0)
                .put("createdAt", c.getString(idx["created_at"]!!)).put("updatedAt", c.getString(idx["updated_at"]!!)))
        }
        c.close(); return arr
    }

    fun listClipboardJson(): JSONArray {
        val arr = JSONArray()
        val c = readableDatabase.rawQuery("SELECT * FROM clipboard WHERE deleted=0 ORDER BY created_at DESC LIMIT 200", null)
        while (c.moveToNext()) {
            val idx = HashMap<String, Int>(); for (i in 0 until c.columnCount) idx[c.getColumnName(i)] = i
            fun s(k: String) = idx[k]?.let { if (c.isNull(it)) "" else c.getString(it) } ?: ""
            arr.put(JSONObject().put("id", s("id")).put("kind", clipName(i2(c, idx, "kind"))).put("text", s("text"))
                .put("hash", s("hash")).put("imagePath", s("image_path")).put("preview", s("preview"))
                .put("createdAt", s("created_at")).put("rev", i2(c, idx, "rev").toLong()))
        }
        c.close(); return arr
    }

    private fun i2(c: android.database.Cursor, idx: Map<String, Int>, k: String): Int = idx[k]?.let { if (c.isNull(it)) 0 else c.getInt(it) } ?: 0

    fun listTasksJson(): JSONArray {
        val arr = JSONArray()
        val c = readableDatabase.rawQuery("SELECT * FROM tasks WHERE deleted=0 ORDER BY (next_run_at IS NULL), next_run_at", null)
        while (c.moveToNext()) {
            val idx = HashMap<String, Int>(); for (i in 0 until c.columnCount) idx[c.getColumnName(i)] = i
            fun s(k: String) = idx[k]?.let { if (c.isNull(it)) JSONObject.NULL else c.getString(it) } ?: JSONObject.NULL
            fun i(k: String, d: Int = 0) = idx[k]?.let { if (c.isNull(it)) d else c.getInt(it) } ?: d
            arr.put(JSONObject().put("id", c.getString(idx["id"]!!)).put("name", s("name")).put("action", actionName(i("action")))
                .put("payload", s("payload")).put("schedule", schedName(i("schedule"))).put("runAt", s("run_at"))
                .put("intervalMinutes", i("interval_minutes", 60)).put("timeOfDayMinutes", i("time_of_day_minutes", 540))
                .put("weekDays", i("week_days", 127)).put("enabled", i("enabled", 1) != 0).put("lastRunAt", s("last_run_at"))
                .put("nextRunAt", s("next_run_at")).put("linkedTodoId", s("linked_todo_id")).put("agentId", s("agent_id"))
                .put("lastError", s("last_error")).put("rev", i("rev", 1).toLong()))
        }
        c.close(); return arr
    }

    fun saveTodo(o: JSONObject, existingId: String?): String {
        val id = existingId ?: newId()
        val prev = existingId?.let { getTodoRaw(it) }
        val now = nowIso()
        upsert("todos", listOf(
            "id" to id, "title" to o.optString("title"), "description" to o.optString("description", ""),
            "due_at" to jstr(o, "dueAt"), "priority" to jint(o, "priority", 1),
            "status" to statusIdx(o.optString("status", null), prev?.optInt("status") ?: 0),
            "agent_id" to jstr(o, "agentId"), "auto_run" to (if (o.optBoolean("autoRun", true)) 1 else 0),
            "agent_result" to (prev?.optString("agentResult", null)), "agent_log" to null, "last_error" to (prev?.optString("lastError", null)),
            "progress" to (if (o.has("progress")) jint(o, "progress", -1) else prev?.optInt("progress", -1) ?: -1),
            "tags" to o.optString("tags", ""), "soon_reminded" to 0, "overdue_reminded" to 0, "auto_dispatched" to 0,
            "created_at" to (prev?.optString("createdAt")?.takeIf { it.isNotEmpty() && it != "null" } ?: jstr(o, "createdAt") ?: now),
            "updated_at" to now, "rev" to ((prev?.optLong("rev") ?: jlng(o, "rev", 0)) + 1), "deleted" to 0, "last_source" to "ui"))
        return id
    }

    private fun getTodoRaw(id: String): JSONObject? {
        val c = readableDatabase.rawQuery("SELECT * FROM todos WHERE id=?", arrayOf(id)); val o = if (c.moveToNext()) rowToTodo(c) else null; c.close(); return o
    }

    fun setStatus(id: String, name: String) {
        val prev = getTodoRaw(id) ?: return; val st = statusIdx(name, 0)
        upsert("todos", listOf("id" to id, "title" to prev.optString("title"), "description" to prev.optString("description"),
            "due_at" to prev.optString("dueAt", null), "priority" to prev.optInt("priority", 1), "status" to st,
            "agent_id" to prev.optString("agentId", null), "auto_run" to (if (prev.optBoolean("autoRun", true)) 1 else 0),
            "agent_result" to prev.optString("agentResult", null), "agent_log" to null, "last_error" to prev.optString("lastError", null),
            "progress" to (if (name == "Done") 100 else -1), "tags" to prev.optString("tags", ""), "soon_reminded" to 0, "overdue_reminded" to 0,
            "auto_dispatched" to 0, "created_at" to prev.optString("createdAt"), "updated_at" to nowIso(), "rev" to (prev.optLong("rev") + 1),
            "deleted" to 0, "last_source" to "ui"))
    }

    fun deleteTodo(id: String): Boolean {
        val prev = getTodoRaw(id) ?: return false
        upsert("todos", listOf("id" to id, "title" to prev.optString("title"), "description" to prev.optString("description"),
            "due_at" to prev.optString("dueAt", null), "priority" to prev.optInt("priority", 1), "status" to prev.optInt("status"),
            "agent_id" to prev.optString("agentId", null), "auto_run" to (if (prev.optBoolean("autoRun", true)) 1 else 0),
            "agent_result" to prev.optString("agentResult", null), "agent_log" to null, "last_error" to prev.optString("lastError", null),
            "progress" to prev.optInt("progress", -1), "tags" to prev.optString("tags", ""), "soon_reminded" to 0, "overdue_reminded" to 0,
            "auto_dispatched" to 0, "created_at" to prev.optString("createdAt"), "updated_at" to nowIso(), "rev" to (prev.optLong("rev") + 1),
            "deleted" to 1, "last_source" to "ui"))
        return true
    }

    fun saveNote(o: JSONObject, existingId: String?): String {
        val id = existingId ?: newId()
        val c = readableDatabase.rawQuery("SELECT rev,created_at FROM notes WHERE id=?", arrayOf(id))
        var rev = 0L; var created = nowIso(); if (c.moveToNext()) { rev = c.getLong(0); created = c.getString(1) }; c.close()
        upsert("notes", listOf("id" to id, "content" to o.optString("content", ""), "color" to o.optString("color", "default"),
            "pinned" to (if (o.optBoolean("pinned")) 1 else 0), "tags" to o.optString("tags", ""), "created_at" to created,
            "updated_at" to nowIso(), "rev" to (rev + 1), "deleted" to 0, "last_source" to "ui"))
        return id
    }

    fun deleteNote(id: String): Boolean {
        val c = readableDatabase.rawQuery("SELECT * FROM notes WHERE id=?", arrayOf(id))
        if (!c.moveToNext()) { c.close(); return false }
        val idx = HashMap<String, Int>(); for (i in 0 until c.columnCount) idx[c.getColumnName(i)] = i
        upsert("notes", listOf("id" to c.getString(idx["id"]!!), "content" to c.getString(idx["content"]!!), "color" to c.getString(idx["color"]!!),
            "pinned" to c.getInt(idx["pinned"]!!), "tags" to c.getString(idx["tags"]!!), "created_at" to c.getString(idx["created_at"]!!),
            "updated_at" to nowIso(), "rev" to (c.getLong(idx["rev"]!!) + 1), "deleted" to 1, "last_source" to "ui"))
        c.close(); return true
    }

    fun addClipboard(o: JSONObject): String {
        val text = o.optString("text", ""); val hash = o.optString("hash", if (text.isNotEmpty()) text.hashCode().toString(16) else "")
        val c = readableDatabase.rawQuery("SELECT id,rev,created_at FROM clipboard WHERE hash=? AND deleted=0 ORDER BY created_at DESC LIMIT 1", arrayOf(hash))
        var id: String; var rev: Long; var use = 1; var created = nowIso()
        if (c.moveToNext()) { id = c.getString(0); rev = c.getLong(1); use = c.getInt(2) + 1; created = c.getString(2.coerceAtMost(c.columnCount - 1)); created = c.getString(c.getColumnIndex("created_at")) } else { id = newId(); rev = 1 }
        c.close()
        upsert("clipboard", listOf("id" to id, "kind" to clipIdx(o.optString("kind", "Text"), 0), "text" to text, "hash" to hash,
            "image_path" to o.optString("imagePath", null), "preview" to o.optString("preview", text.take(60)),
            "use_count" to use, "created_at" to created, "updated_at" to nowIso(), "rev" to rev + 1, "deleted" to 0, "last_source" to "ui"))
        return id
    }

    fun deleteClipboard(id: String): Boolean { readableDatabase.execSQL("DELETE FROM clipboard WHERE id=?", arrayOf(id)); return true }
    fun clearClipboard() { readableDatabase.execSQL("DELETE FROM clipboard") }

    fun saveTask(o: JSONObject, existingId: String?): String {
        val id = existingId ?: newId()
        val c = readableDatabase.rawQuery("SELECT rev,created_at,last_run_at FROM tasks WHERE id=?", arrayOf(id))
        var rev = 0L; var created = nowIso(); var lastRun: String? = null
        if (c.moveToNext()) { rev = c.getLong(0); created = c.getString(1); lastRun = if (c.isNull(2)) null else c.getString(2) }
        c.close()
        val newLastRun = if (o.has("lastRunAt") && !o.isNull("lastRunAt") && o.optString("lastRunAt") != "null") o.optString("lastRunAt") else lastRun
        val newNextRun = if (o.has("nextRunAt") && !o.isNull("nextRunAt") && o.optString("nextRunAt") != "null") o.optString("nextRunAt") else null
        upsert("tasks", listOf("id" to id, "name" to o.optString("name", ""), "action" to actionIdx(o.optString("action", "Reminder"), 0),
            "payload" to o.optString("payload", ""), "schedule" to schedIdx(o.optString("schedule", "Once"), 0),
            "run_at" to jstr(o, "runAt"), "interval_minutes" to jint(o, "intervalMinutes", 60),
            "time_of_day_minutes" to jint(o, "timeOfDayMinutes", 540), "week_days" to jint(o, "weekDays", 127),
            "enabled" to (if (o.optBoolean("enabled", true)) 1 else 0), "last_run_at" to newLastRun, "next_run_at" to newNextRun,
            "linked_todo_id" to jstr(o, "linkedTodoId"), "agent_id" to jstr(o, "agentId"), "last_error" to null,
            "created_at" to created, "updated_at" to nowIso(), "rev" to rev + 1, "deleted" to 0, "last_source" to "ui"))
        return id
    }

    fun deleteTask(id: String): Boolean { readableDatabase.execSQL("DELETE FROM tasks WHERE id=?", arrayOf(id)); return true }

    fun exportAll(): JSONObject {
        val o = JSONObject()
        o.put("todos", exportTable("todos", mapOf("dueAt" to "due_at", "agentId" to "agent_id", "autoRun" to "auto_run", "agentResult" to "agent_result", "agentLog" to "agent_log", "lastError" to "last_error", "soonReminded" to "soon_reminded", "overdueReminded" to "overdue_reminded", "autoDispatched" to "auto_dispatched", "createdAt" to "created_at", "updatedAt" to "updated_at", "lastSource" to "last_source")))
        o.put("notes", exportTable("notes", mapOf("createdAt" to "created_at", "updatedAt" to "updated_at", "lastSource" to "last_source")))
        o.put("clipboard", exportTable("clipboard", mapOf("imagePath" to "image_path", "useCount" to "use_count", "createdAt" to "created_at", "updatedAt" to "updated_at", "lastSource" to "last_source")))
        o.put("tasks", exportTable("tasks", mapOf("runAt" to "run_at", "intervalMinutes" to "interval_minutes", "timeOfDayMinutes" to "time_of_day_minutes", "weekDays" to "week_days", "lastRunAt" to "last_run_at", "nextRunAt" to "next_run_at", "linkedTodoId" to "linked_todo_id", "agentId" to "agent_id", "lastError" to "last_error", "createdAt" to "created_at", "updatedAt" to "updated_at", "lastSource" to "last_source")))
        o.put("exportedAtUtc", nowIso())
        return o
    }

    private val intCols = setOf("priority","status","kind","use_count","progress","soon_reminded","overdue_reminded","auto_dispatched","action","schedule","interval_minutes","time_of_day_minutes","week_days")
    private val boolCols = setOf("auto_run","pinned","enabled","deleted","rev")

    private fun exportTable(table: String, camelToSnake: Map<String, String>): JSONArray {
        val arr = JSONArray(); val c = readableDatabase.rawQuery("SELECT * FROM $table", null)
        while (c.moveToNext()) {
            val o = JSONObject()
            for (i in 0 until c.columnCount) {
                val col = c.getColumnName(i); val jsonKey = (camelToSnake.entries.firstOrNull { it.value == col }?.key) ?: snakeToCamel(col)
                if (c.isNull(i)) { o.put(jsonKey, JSONObject.NULL) }
                else if (col == "rev") o.put(jsonKey, c.getLong(i))
                else if (intCols.contains(col)) o.put(jsonKey, c.getInt(i))
                else if (col == "deleted" || col == "auto_run" || col == "pinned" || col == "enabled") o.put(jsonKey, c.getInt(i) != 0)
                else o.put(jsonKey, c.getString(i))
            }
            arr.put(o)
        }
        c.close(); return arr
    }

    private fun snakeToCamel(s: String): String {
        if (!s.contains('_')) return s
        val p = s.split('_'); val sb = StringBuilder(p[0]); for (i in 1 until p.size) sb.append(p[i].replaceFirstChar { it.uppercase() }); return sb.toString()
    }

    fun importAll(snap: JSONObject) {
        mergeTable("todos", snap.optJSONArray("todos"), listOf("id","title","description","due_at","priority","status","agent_id","auto_run","agent_result","agent_log","last_error","progress","tags","soon_reminded","overdue_reminded","auto_dispatched","created_at","updated_at","rev","deleted","last_source"))
        mergeTable("notes", snap.optJSONArray("notes"), listOf("id","content","color","pinned","tags","created_at","updated_at","rev","deleted","last_source"))
        mergeTable("clipboard", snap.optJSONArray("clipboard"), listOf("id","kind","text","hash","image_path","preview","use_count","created_at","updated_at","rev","deleted","last_source"))
        mergeTable("tasks", snap.optJSONArray("tasks"), listOf("id","name","action","payload","schedule","run_at","interval_minutes","time_of_day_minutes","week_days","enabled","last_run_at","next_run_at","linked_todo_id","agent_id","last_error","created_at","updated_at","rev","deleted","last_source"))
    }

    private fun mergeTable(table: String, arr: JSONArray?, cols: List<String>) {
        if (arr == null) return; val db = writableDatabase
        for (k in 0 until arr.length()) {
            val o = arr.getJSONObject(k)
            val names = cols.joinToString(","); val ph = cols.joinToString(",") { "?" }
            val upd = cols.filter { it != "id" }.joinToString(",") { "$it=excluded.$it" }
            val sql = "INSERT INTO $table($names) VALUES($ph) ON CONFLICT(id) DO UPDATE SET $upd WHERE excluded.rev >= $table.rev"
            db.execSQL(sql, cols.map { colValueFromCamel(o, it) }.toTypedArray())
        }
    }

    private fun colValueFromCamel(o: JSONObject, col: String): Any? {
        val camel = snakeToCamel(col)
        if (!o.has(camel) || o.isNull(camel)) {
            return when (col) {
                "title","description","tags","created_at","updated_at","last_source" -> if (col == "last_source") null else ""
                "priority" -> 1; "auto_run" -> 1; "progress" -> -1; "enabled" -> 1; "pinned" -> 0
                else -> null
            }
        }
        return when (col) {
            "rev" -> o.optLong(camel, 1)
            "deleted","auto_run","pinned","enabled" -> if (o.optBoolean(camel, col != "pinned")) 1 else 0
            "priority","status","kind","use_count","progress","soon_reminded","overdue_reminded","auto_dispatched","action","schedule","interval_minutes","time_of_day_minutes","week_days" -> {
                val v = o.opt(camel); when (v) { is Boolean -> if (v) 1 else 0; is Number -> v.toInt(); is String -> v.toIntOrNull() ?: 0; else -> 0 }
            }
            else -> o.optString(camel)
        }
    }

    private fun parseIso(s: String): Long = try { if (s == "null") -1L else ISO.parse(s)?.time ?: -1L } catch (e: Exception) { try { Date(s).time } catch (e2: Exception) { -1L } }
}
