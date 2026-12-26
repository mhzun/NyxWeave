namespace NyxWeave.App.Runtime;

/// <summary>全局日志入口（组合根启动时初始化）。未初始化时写日志静默。</summary>
public static class AppLog
{
    public static Logger? Log { get; set; }

    public static void Info(string m) => Log?.Info(m);
    public static void Warn(string m) => Log?.Warn(m);
    public static void Error(string m, Exception? ex = null) => Log?.Error(m, ex);
}
