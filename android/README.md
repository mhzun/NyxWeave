# NyxWeave 安卓版（WebView 复用现有 FolioUI）

Kotlin + WebView 壳，**直接复用桌面端 FolioUI 网页前端**（`app/src/main/assets/wwwroot`），
用一个 `chrome.webview` 垫片（`android-shim.js`）+ JS 桥（`NyxBridge`）接上原生能力，
数据走 **本地 SQLite + 云同步（现有 Cloudflare Worker `nyx.mhzun.top`）**。minSdk 26，个人侧载自用。

## 模块
- 待办管理 / 便签 / 定时提醒（WorkManager 15 分钟巡检发系统通知）/ 剪贴板历史（前台时）。
- 本地为主，开启「Cloudflare Worker 同步」后可与桌面/云双向合并（rev 新者胜、删除墓碑、UTC、UTF-8，和桌面同一套引擎思路）。
- 说明：AI 自动推进（CodeBuddy CLI）是 Windows 专属，安卓端不提供；如需 AI 再接云端接口。

## 已在本机产出 APK
- 工具链：JDK 17（winget Microsoft.OpenJDK.17）+ Android SDK（`tools/setup-android-sdk.ps1` 从腾讯镜像装 android-35/build-tools 34/platform-tools/cmdline-tools）+ Gradle 8.9。
- 依赖仓库指向**国内可达镜像**（`settings.gradle.kts` 里 maven.aliyun google/central），绕开被墙的 dl.google.com。
- 产物：仓库根 `NyxWeave-Android-debug.apk`（debug 自签名，可直接侧载）。

## 手动构建/重编（本机）
```powershell
$env:JAVA_HOME='C:\Program Files\Microsoft\jdk-17.0.21.103-hotspot'
$env:ANDROID_HOME='G:\android-sdk'
G:\gradle\gradle-8.9\bin\gradle.bat -p android :app:assembleDebug --no-daemon
# 产物：android/app/build/outputs/apk/debug/app-debug.apk
```
或直接在 Android Studio 里 `Open` 这个 `android/` 目录点 Run。

## 安装到手机（adb）
```powershell
$env:PATH += ';G:\android-sdk\platform-tools'
adb devices                 # 手机开“USB 调试”连电脑
adb install -r NyxWeave-Android-debug.apk
```
或把 APK 传到手机直接点安装（允许“未知来源”）。

## 配置云同步（关键）
应用内 **设置 → 同步通道 → Cloudflare Worker**：
- Worker URL：`https://nyx.mhzun.top`
- 共享密钥：填和 Worker `WORKER_SECRET` 一致的那串（见对话记录）
- 打开「启用 Worker 同步」→「立即同步」。
之后与桌面端/Cloudflare D1 双向合并，互读无损。

## 已知限制
- 本机无手机/模拟器，**未在真机点验**（构建 + `aapt` 校验通过；UI 复用桌面 app.js，逻辑经桌面同套验证）。首次真机运行请留意 WebView 桥时序。
- 剪贴板历史在 Android 上只能在前台读取（系统限制），非全局后台监听。
- debug APK 自签名；上架需生成正式签名 release。
