using System.IO;

namespace NyxWeave.App.Runtime;

/// <summary>轻量文件日志器（含级别）。绝不抛异常打断宿主；写失败静默。</summary>
public sealed class Logger
{
    private static readonly object Gate = new();
    private readonly string _dir;
    private readonly bool _console;

    public Logger(string dir, bool console = false) { _dir = dir; _console = console; }

    public void Info(string m) => Write("INFO", m);
    public void Warn(string m) => Write("WARN", m);
    public void Error(string m, Exception? ex = null) => Write("ERR", ex is null ? m : $"{m} :: {ex.GetType().Name}: {ex.Message}");

    private void Write(string level, string message)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {message}";
        if (_console) Console.WriteLine(line);
        try
        {
            lock (Gate)
            {
                var day = DateTime.Now.ToString("yyyyMMdd");
                File.AppendAllText(Path.Combine(_dir, $"nyx-{day}.log"), line + Environment.NewLine);
            }
        }
        catch { /* 日志失败绝不影响运行 */ }
    }
}
