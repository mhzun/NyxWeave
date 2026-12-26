using System.IO;

namespace NyxWeave.App.Runtime;

/// <summary>本机数据目录布局：%LOCALAPPDATA%\NyxWeave\ 下的 db / web / clipboard / logs / 配置。
/// 设环境变量 NYXWEAVE_HOME 可覆盖根目录（用于便携/自测隔离）。</summary>
public static class AppPaths
{
    public static string Root { get; } = ResolveRoot();
    private static string ResolveRoot()
    {
        var env = Environment.GetEnvironmentVariable("NYXWEAVE_HOME");
        if (!string.IsNullOrWhiteSpace(env)) return env;
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NyxWeave");
    }

    public static string WebDir => Ensure(Path.Combine(Root, "web"));
    public static string DbPath => Path.Combine(Root, "nyxweave.db");
    public static string ClipboardImages => Ensure(Path.Combine(Root, "clipboard"));
    public static string Logs => Ensure(Path.Combine(Root, "logs"));
    public static string ConfigDir => Ensure(Root);

    private static string Ensure(string p) { Directory.CreateDirectory(p); return p; }
}
