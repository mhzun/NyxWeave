# Android build rules: keep the JS-interface bridge methods (called reflectively by WebView).
-keepclassmembers class com.nyxweave.app.NyxBridge {
    public *;
}
-keep class com.nyxweave.app.** { *; }
