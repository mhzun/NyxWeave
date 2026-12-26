package com.nyxweave.app

import android.content.Context
import android.util.Log
import androidx.work.ExistingPeriodicWorkPolicy
import androidx.work.ExistingWorkPolicy
import androidx.work.OneTimeWorkRequestBuilder
import androidx.work.PeriodicWorkRequestBuilder
import androidx.work.WorkManager
import androidx.work.Worker
import androidx.work.WorkerParameters
import org.json.JSONObject
import java.text.SimpleDateFormat
import java.util.Locale
import java.util.concurrent.TimeUnit

object Reminder {
    private val ISO = SimpleDateFormat("yyyy-MM-dd'T'HH:mm:ss.SSS'Z'", Locale.US).apply { timeZone = java.util.TimeZone.getTimeZone("UTC") }
    private fun isoToMs(s: String?): Long = try { if (s.isNullOrEmpty() || s == "null") -1L else ISO.parse(s)?.time ?: -1L } catch (e: Exception) { -1L }

    fun schedule(ctx: Context) {
        val req = PeriodicWorkRequestBuilder<ReminderWorker>(15, TimeUnit.MINUTES).build()
        try { WorkManager.getInstance(ctx).enqueueUniquePeriodicWork("nyx-remind", ExistingPeriodicWorkPolicy.KEEP, req) } catch (e: Exception) {}
    }

    /** 为最近一个未来到期的提醒任务(Once/Daily/Weekly)排一次 one-shot，到点即弹。 */
    fun scheduleNext(ctx: Context) {
        try {
            val db = Db(ctx); val arr = db.listTasksJson(); val now = System.currentTimeMillis()
            var soonest = Long.MAX_VALUE
            for (i in 0 until arr.length()) {
                val t = arr.getJSONObject(i)
                if (!t.optBoolean("enabled", true)) continue
                if (t.optString("action") != "Reminder") continue
                val next = when (t.optString("schedule")) {
                    "Once" -> isoToMs(t.optString("runAt"))
                    "Daily", "Weekly" -> nextTimeOfDay(t.optInt("timeOfDayMinutes", 540))
                    else -> -1L
                }
                if (next > now && next < soonest) soonest = next
            }
            if (soonest == Long.MAX_VALUE) { Log.i("NyxRemind", "scheduleNext: no future reminder task"); return }
            val delay = Math.max(3L, kotlin.math.ceil((soonest - now) / 1000.0).toLong())
            val req = OneTimeWorkRequestBuilder<ReminderWorker>().setInitialDelay(delay, TimeUnit.SECONDS).build()
            try { WorkManager.getInstance(ctx).enqueueUniqueWork("nyx-remind-next", ExistingWorkPolicy.REPLACE, req) } catch (e: Exception) { try { WorkManager.getInstance(ctx).enqueue(req) } catch (e2: Exception) {} }
            Log.i("NyxRemind", "scheduleNext: one-shot in ${delay}s (runAt=" + ISO.format(soonest) + ")")
        } catch (e: Exception) { Log.w("NyxRemind", "scheduleNext err " + e.message) }
    }

    private fun nextTimeOfDay(minsOfDay: Int): Long {
        val c = java.util.Calendar.getInstance()
        c.set(java.util.Calendar.HOUR_OF_DAY, minsOfDay / 60); c.set(java.util.Calendar.MINUTE, minsOfDay % 60)
        c.set(java.util.Calendar.SECOND, 0); c.set(java.util.Calendar.MILLISECOND, 0)
        if (c.timeInMillis <= System.currentTimeMillis()) c.add(java.util.Calendar.DAY_OF_YEAR, 1)
        return c.timeInMillis
    }
}

class ReminderWorker(ctx: Context, p: WorkerParameters) : Worker(ctx, p) {
    private val ISO = SimpleDateFormat("yyyy-MM-dd'T'HH:mm:ss.SSS'Z'", Locale.US).apply { timeZone = java.util.TimeZone.getTimeZone("UTC") }
    private fun isoToMs(s: String?): Long = try { if (s.isNullOrEmpty() || s == "null") -1L else ISO.parse(s)?.time ?: -1L } catch (e: Exception) { -1L }

    override fun doWork(): Result {
        val db = Db(applicationContext)
        try {
            val arr = db.listTasksJson(); val now = System.currentTimeMillis()
            val day = SimpleDateFormat("yyyyMMdd", Locale.US).format(now)
            var rearm = false
            for (i in 0 until arr.length()) {
                val t = arr.getJSONObject(i)
                if (!t.optBoolean("enabled", true)) continue
                if (t.optString("action") != "Reminder") continue
                val runAt = isoToMs(t.optString("runAt"))
                if (runAt > now) rearm = true
                val due: Boolean = when (t.optString("schedule")) {
                    "Once" -> { val last = isoToMs(t.optString("lastRunAt")); runAt in 0..now && last < runAt }
                    "Daily", "Weekly" -> {
                        val c = java.util.Calendar.getInstance()
                        val mins = c.get(java.util.Calendar.HOUR_OF_DAY) * 60 + c.get(java.util.Calendar.MINUTE)
                        val last = isoToMs(t.optString("lastRunAt"))
                        mins >= t.optInt("timeOfDayMinutes", 540) && lastDay(last) != day
                    }
                    else -> false
                }
                if (due) {
                    NotificationHelper.notify(applicationContext, "定时提醒 · " + t.optString("name"), t.optString("payload", ""))
                    val patched = JSONObject(t.toString()).put("lastRunAt", Db.nowIso())
                    db.saveTask(patched, t.optString("id"))
                }
            }
            if (rearm) Reminder.scheduleNext(applicationContext)
        } catch (e: Exception) { Log.w("NyxRemind", "worker err " + e.message) }
        return Result.success()
    }

    private fun lastDay(ms: Long): String = if (ms <= 0) "" else SimpleDateFormat("yyyyMMdd", Locale.US).format(ms)
}
