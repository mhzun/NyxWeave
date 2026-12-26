package com.nyxweave.app

import android.content.Context

/** 非敏感设置（SharedPreferences）。workerUrl/workerSecret 属敏感项，仅存本机，不外发。 */
object Settings {
    var storageMode: String = "LocalFirstDualWrite"   // LocalOnly / CloudOnly / LocalFirstDualWrite
    var reminderLeadMinutes: Int = 30
    var syncOnStartup: Boolean = true
    var workerEnabled: Boolean = false
    var workerUrl: String = ""            // 例 https://nyx.mhzun.top
    var workerSecret: String = ""         // WORKER_SECRET
    var defaultAgentId: String? = null
    var themeMode: Int = 0

    private const val PREF = "nyx_prefs"
    fun load(ctx: Context) {
        val p = ctx.getSharedPreferences(PREF, Context.MODE_PRIVATE)
        storageMode = p.getString("storageMode", storageMode)!!
        reminderLeadMinutes = p.getInt("lead", reminderLeadMinutes)
        syncOnStartup = p.getBoolean("syncOnStartup", syncOnStartup)
        workerEnabled = p.getBoolean("workerEnabled", workerEnabled)
        workerUrl = p.getString("workerUrl", workerUrl)!!
        workerSecret = p.getString("workerSecret", workerSecret)!!
        defaultAgentId = p.getString("defaultAgentId", defaultAgentId)
        themeMode = p.getInt("themeMode", themeMode)
    }
    fun save(ctx: Context) {
        ctx.getSharedPreferences(PREF, Context.MODE_PRIVATE).edit()
            .putString("storageMode", storageMode).putInt("lead", reminderLeadMinutes)
            .putBoolean("syncOnStartup", syncOnStartup).putBoolean("workerEnabled", workerEnabled)
            .putString("workerUrl", workerUrl).putString("workerSecret", workerSecret)
            .putString("defaultAgentId", defaultAgentId).putInt("themeMode", themeMode).apply()
    }
}
