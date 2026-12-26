package com.nyxweave.app

import android.util.Log
import org.json.JSONObject
import java.io.BufferedReader
import java.io.InputStreamReader
import java.net.HttpURLConnection
import java.net.URL

/** 通过已部署的 Cloudflare Worker(nyx.mhzun.top) 读写 D1：POST /rpc {op,entity,id,record}，Bearer WORKER_SECRET。
 *  与桌面 WorkerClient 同契约；失败返回 {ok:false}。 */
class Worker(private val baseUrl: String, private val secret: String) {

    fun rpc(op: String, entity: String? = null, id: String? = null, record: JSONObject? = null): JSONObject {
        return try {
            val req = JSONObject().put("op", op)
            if (entity != null) req.put("entity", entity)
            if (id != null) req.put("id", id)
            if (record != null) req.put("record", record)
            var last: JSONObject? = null
            for (attempt in 0..3) {
                try {
                    val conn = URL(join(baseUrl, "rpc")).openConnection() as HttpURLConnection
                    conn.requestMethod = "POST"
                    conn.connectTimeout = 12000; conn.readTimeout = 20000
                    conn.setRequestProperty("content-type", "application/json")
                    if (secret.isNotEmpty()) conn.setRequestProperty("Authorization", "Bearer $secret")
                    conn.doOutput = true
                    conn.outputStream.use { it.write(req.toString().toByteArray(Charsets.UTF_8)) }
                    val code = conn.responseCode
                    val text = (if (code in 200..299) conn.inputStream else conn.errorStream)?.let {
                        BufferedReader(InputStreamReader(it, Charsets.UTF_8)).useLines { ls -> ls.joinToString("") }
                    } ?: "{}"
                    val json = JSONObject(text)
                    Log.i("NyxSync", "rpc op=$op entity=$entity http=$code ok=${json.optBoolean("ok")}")
                    if (code >= 500 || code == 429) { last = json; Thread.sleep(250L * (1L shl attempt)); continue }
                    return json
                } catch (e: Exception) {
                    last = JSONObject().put("ok", false).put("error", e.message ?: "net")
                    if (attempt < 3) Thread.sleep(250L * (1L shl attempt))
                }
            }
            last ?: JSONObject().put("ok", false).put("error", "unknown")
        } catch (e: Exception) {
            JSONObject().put("ok", false).put("error", e.message ?: "err")
        }
    }

    fun health(): JSONObject = rpc("health")
    fun init(): JSONObject = rpc("init")
    fun export(): JSONObject = rpc("export")
    fun importSnapshot(snap: JSONObject): JSONObject = rpc("import", record = snap)

    private fun join(base: String, path: String): String {
        var b = base.trimEnd('/')
        if (!b.startsWith("http")) b = "https://" + b
        return "$b/${path.trimStart('/')}"
    }
}
