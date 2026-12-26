package com.nyxweave.app

import android.annotation.SuppressLint
import android.os.Build
import android.os.Bundle
import android.os.Handler
import android.os.Looper
import android.util.Log
import android.webkit.WebChromeClient
import android.webkit.ConsoleMessage
import android.webkit.WebView
import android.webkit.WebViewClient
import androidx.appcompat.app.AppCompatActivity
import androidx.appcompat.app.AppCompatDelegate
import android.content.pm.PackageManager
import androidx.core.content.ContextCompat

class MainActivity : AppCompatActivity() {
    private lateinit var web: WebView
    private lateinit var db: Db
    private lateinit var bridge: NyxBridge
    private val main = Handler(Looper.getMainLooper())
    private var pageReady = false

    @SuppressLint("SetJavaScriptEnabled")
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        Settings.load(this)
        applyTheme(Settings.themeMode)
        db = Db(this)
        NotificationHelper.ensureChannel(this)
        askNotifPermission()

        val ui: (String) -> Unit = { js -> main.post { try { web.evaluateJavascript(js, null) } catch (e: Exception) {} } }
        bridge = NyxBridge(this, db, ui)

        web = WebView(this)
        WebView.setWebContentsDebuggingEnabled(true)   // 允许 CDP 远程调试 + Page.captureScreenshot
        web.settings.javaScriptEnabled = true
        web.settings.domStorageEnabled = true
        web.settings.allowFileAccess = true
        web.settings.allowContentAccess = true
        web.setBackgroundColor(0xFFF8FAFC.toInt())
        web.addJavascriptInterface(bridge, "NyxAndroid")
        web.webChromeClient = object : WebChromeClient() {
            override fun onConsoleMessage(cm: ConsoleMessage): Boolean {
                Log.i("NyxConsole", "[" + cm.messageLevel() + "] " + cm.message() + " @ " + cm.sourceId() + ":" + cm.lineNumber())
                return true
            }
        }
        web.webViewClient = object : WebViewClient() {
            override fun onPageFinished(view: WebView?, url: String?) {
                pageReady = true
                bridge.pushState()
                if (Settings.syncOnStartup && Settings.workerEnabled && Settings.workerUrl.isNotEmpty()) {
                    android.util.Log.i("NyxSync", "startup auto-sync -> " + Settings.workerUrl)
                    Thread { try { val r = Sync.syncOnce(db, Worker(Settings.workerUrl, Settings.workerSecret)); android.util.Log.i("NyxSync", "startup sync done ok=" + r.optBoolean("ok")); main.post { bridge.pushState() } } catch (e: Exception) { android.util.Log.w("NyxSync", "startup sync err " + e.message) } }.start()
                }
            }
        }
        setContentView(web)
        web.loadUrl("file:///android_asset/wwwroot/index.html")
        Reminder.schedule(this)
        Reminder.scheduleNext(this)
    }

    private fun applyTheme(mode: Int) {
        AppCompatDelegate.setDefaultNightMode(when (mode) {
            1 -> AppCompatDelegate.MODE_NIGHT_NO
            2 -> AppCompatDelegate.MODE_NIGHT_YES
            else -> AppCompatDelegate.MODE_NIGHT_FOLLOW_SYSTEM
        })
    }

    private fun askNotifPermission() {
        if (Build.VERSION.SDK_INT >= 33 && ContextCompat.checkSelfPermission(this, android.Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED) {
            try { requestPermissions(arrayOf(android.Manifest.permission.POST_NOTIFICATIONS), 100) } catch (e: Exception) {}
        }
    }

    override fun onBackPressed() {
        if (web.canGoBack()) web.goBack() else super.onBackPressed()
    }

    override fun onResume() {
        super.onResume()
        if (pageReady && ::bridge.isInitialized) bridge.pushState()
    }

    override fun onPause() { super.onPause() }
}
