package com.nyxweave.app

import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.Context
import android.content.Intent
import android.os.Build
import android.util.Log
import androidx.core.app.NotificationCompat

object NotificationHelper {
    private const val CH = "nyx_reminder"

    fun ensureChannel(ctx: Context) {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
            val n = ctx.getSystemService(NotificationManager::class.java)
            if (n.getNotificationChannel(CH) == null) {
                val c = NotificationChannel(CH, "定时提醒", NotificationManager.IMPORTANCE_HIGH)
                c.description = "NyxWeave 定时任务提醒"; n.createNotificationChannel(c)
            }
        }
    }

    fun notify(ctx: Context, title: String, body: String) {
        ensureChannel(ctx)
        val n = ctx.getSystemService(NotificationManager::class.java)
        val pi = PendingIntent.getActivity(ctx, 0, Intent(ctx, MainActivity::class.java),
            PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT)
        val notif = NotificationCompat.Builder(ctx, CH)
            .setContentTitle(title).setContentText(body).setSmallIcon(R.drawable.ic_nyx)
            .setAutoCancel(true).setContentIntent(pi).build()
        try { n.notify((title + body).hashCode(), notif); Log.i("NyxRemind", "NOTIFY posted: [" + title + "] " + body) } catch (e: Exception) { Log.w("NyxRemind", "notify err " + e.message) }
    }
}
