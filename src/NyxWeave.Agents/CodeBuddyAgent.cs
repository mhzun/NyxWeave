using System.Diagnostics;
using System.Text;
using NyxWeave.Core;

namespace NyxWeave.Agents;

/// <summary>CodeBuddy/WorkBuddy CLI 调用配置。</summary>
public sealed class CodeBuddyConfig
{
    public string NodePath { get; set; } = "node";
    /// <summary>cbc 入口脚本（node 执行的 bin/codebuddy）。</summary>
    public string CliScriptPath { get; set; } = "";
    /// <summary>额外参数（默认输出纯文本）。</summary>
    public string[] ExtraArgs { get; set; } = new[] { "--output-format", "text" };
    /// <summary>print 标志；默认 -p。</summary>
    public string PrintFlag { get; set; } = "-p";
    /// <summary>模型别名（如 fast-model）；空则用默认。</summary>
    public string Model { get; set; } = "";
    public string WorkDir { get; set; } = "";
}

/// <summary>
/// WorkBuddy / CodeBuddy CLI Agent —— 通过其自带的非交互 `cbc -p` 推进任务。
/// 自动探测安装路径（PATH 上的 cbc，或 WorkBuddy AI 安装目录内嵌的 cli/bin/codebuddy）。
/// </summary>
public sealed class CodeBuddyAgent : IAgent
{
    public string Id => "codebuddy";
    public string DisplayName => "WorkBuddy AI (CodeBuddy CLI)";

    private readonly CodeBuddyConfig _cfg;
    private readonly Func<string>? _log;

    public CodeBuddyAgent(CodeBuddyConfig? cfg = null, Func<string>? log = null)
    {
        _cfg = cfg ?? Detect() ?? new CodeBuddyConfig();
        _log = log;
    }

    /// <summary>探测候选 CLI 路径，返回首个可用配置；都不可用返回 null。</summary>
    public static CodeBuddyConfig? Detect()
    {
        // 1) PATH 上的 cbc/codebuddy（若存在 shim）
        foreach (var name in new[] { "cbc", "codebuddy", "codebuddy-code" })
        {
            var found = FindOnPath(name);
            if (found is not null)
                return new CodeBuddyConfig { NodePath = found, CliScriptPath = "" }; // 直接用 shim
        }

        // 2) WorkBuddy AI 安装目录内嵌的 cli/bin/codebuddy，用本机 node 执行
        var node = FindOnPath("node");
        if (node is null) return null;
        var script = FindWorkbuddyCli();
        if (script is null) return null;
        return new CodeBuddyConfig { NodePath = node, CliScriptPath = script, WorkDir = Path.GetDirectoryName(script) ?? "" };
    }

    private static string? FindOnPath(string exe)
    {
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                foreach (var ext in new[] { ".cmd", ".exe", ".ps1", "" })
                {
                    var candidate = Path.Combine(dir.TrimEnd('\\'), exe + ext);
                    if (File.Exists(candidate)) return candidate;
                }
            }
            catch { /* ignore malformed PATH entries */ }
        }
        return null;
    }

    private static string? FindWorkbuddyCli()
    {
        var roots = new[]
        {
            @"E:\Program Files\WorkBuddyAI\resources\app.asar.unpacked\cli\bin\codebuddy",
            @"C:\Program Files\WorkBuddyAI\resources\app.asar.unpacked\cli\bin\codebuddy",
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\WorkBuddyAI\resources\app.asar.unpacked\cli\bin\codebuddy"),
        };
        foreach (var r in roots) if (File.Exists(r)) return r;

        // 兜底：扫 Program Files 找 WorkBuddy
        foreach (var pf in new[] { @"C:\Program Files", @"C:\Program Files (x86)", @"E:\Program Files", @"D:\Program Files" })
        {
            if (!Directory.Exists(pf)) continue;
            try
            {
                foreach (var d in Directory.EnumerateDirectories(pf))
                {
                    if (!d.Contains("WorkBuddy", StringComparison.OrdinalIgnoreCase)) continue;
                    var p = Path.Combine(d, "resources", "app.asar.unpacked", "cli", "bin", "codebuddy");
                    if (File.Exists(p)) return p;
                }
            }
            catch { }
        }
        return null;
    }

    public Task<AgentProbeResult> ProbeAsync(CancellationToken ct = default)
    {
        var nodeOk = File.Exists(_cfg.NodePath) || FindOnPath(_cfg.NodePath) is not null || _cfg.NodePath is "node";
        if (!nodeOk)
            return Task.FromResult(AgentProbeResult.Bad("未找到 Node.js 运行时"));

        bool direct = string.IsNullOrEmpty(_cfg.CliScriptPath); // 走 PATH 上的 shim
        bool scriptOk = direct || File.Exists(_cfg.CliScriptPath);
        if (!scriptOk)
            return Task.FromResult(AgentProbeResult.Bad("未找到 CodeBuddy CLI（可在工作区设置里手动指定）"));

        return Task.FromResult(AgentProbeResult.Ok(
            direct ? "PATH 上的 CodeBuddy shim" : "node + " + _cfg.CliScriptPath, isCli: true));
    }

    public async Task<AgentRunResult> RunAsync(AgentRequest request, CancellationToken ct = default)
    {
        var start = Stopwatch.GetTimestamp();
        var probe = await ProbeAsync(ct);
        if (!probe.Available)
            return AgentRunResult.Unavailable(probe.Detail);

        var useScript = !string.IsNullOrEmpty(_cfg.CliScriptPath);
        var psi = new ProcessStartInfo
        {
            FileName = _cfg.NodePath,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = string.IsNullOrEmpty(request.WorkDir)
                ? (string.IsNullOrEmpty(_cfg.WorkDir) ? Environment.CurrentDirectory : _cfg.WorkDir)
                : request.WorkDir,
        };

        // 通过 node 执行 WorkBuddy 内嵌脚本时，必须走 lite-wb bundle（其它 bundle 不在包内）。
        if (useScript)
        {
            psi.EnvironmentVariables["CODEBUDDY_FORCE_LITE_WB_BUNDLE"] = "1";
        }
        // lite-wb bundle 的 setProxy 存在 bug（HTTP_PROXY 等代理变量会导致
        // "TypeError: Right-hand side of 'instanceof' is not callable"），进程内清除代理变量规避。
        foreach (var envName in new[] { "HTTP_PROXY", "HTTPS_PROXY", "ALL_PROXY", "http_proxy", "https_proxy", "all_proxy" })
            psi.EnvironmentVariables.Remove(envName);
        if (useScript) psi.ArgumentList.Add(_cfg.CliScriptPath);
        foreach (var a in _cfg.ExtraArgs) psi.ArgumentList.Add(a);
        psi.ArgumentList.Add(_cfg.PrintFlag);            // -p
        psi.ArgumentList.Add(request.Prompt);
        if (!string.IsNullOrEmpty(_cfg.Model)) { psi.ArgumentList.Add("--model"); psi.ArgumentList.Add(_cfg.Model); }

        var stdout = new StringBuilder();
        var stderr = new StringBuilder();

        try
        {
            using var proc = new Process { StartInfo = psi };
            proc.OutputDataReceived += (_, e) => { if (e.Data is not null) stdout.AppendLine(e.Data); };
            proc.ErrorDataReceived += (_, e) => { if (e.Data is not null) stderr.AppendLine(e.Data); };

            if (!proc.Start())
                return AgentRunResult.Fail("无法启动 CodeBuddy 进程", 0);

            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(Math.Max(10, request.TimeoutSeconds)));

            bool timedOut = false;
            try { await proc.WaitForExitAsync(timeoutCts.Token); }
            catch (OperationCanceledException)
            {
                timedOut = true;
                try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
            }

            var ms = (long)Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            var outText = stdout.ToString().Trim();
            var errText = stderr.ToString().Trim();
            var exitStr = proc.HasExited ? proc.ExitCode.ToString() : "?";
            var log = "[cbc exit=" + exitStr + "]" + (errText.Length > 0 ? "\nSTDERR:\n" + errText : "");

            // CodeBuddy CLI 未登录 → 给出可操作提示（不影响其它功能，可改用 Mock 演练）
            if (errText.Contains("Authentication required", StringComparison.OrdinalIgnoreCase)
                || errText.Contains("please use /login", StringComparison.OrdinalIgnoreCase))
            {
                return new AgentRunResult
                {
                    Status = AgentRunStatus.Unavailable,
                    // 该 CLI 无独立 login 子命令；登录需进入交互 TUI 用 /login 完成 OAuth，或经 WorkBuddy 服务端触发授权后在浏览器点完同意。
                    ErrorText = "CodeBuddy 未登录：请进入交互 TUI（node \"<WorkBuddy>\\cli\\bin\\codebuddy\"）后输入 /login，并在弹出的浏览器页面完成 WorkBuddy 账号授权；登录前也可在设置里改用 Mock 演练 Agent。",
                    DurationMs = ms, RawLog = log,
                };
            }

            if (timedOut)
                return new AgentRunResult { Status = AgentRunStatus.Timeout, OutputText = outText, ErrorText = "执行超时被中止", DurationMs = ms, RawLog = log };

            var exit = proc.HasExited ? proc.ExitCode : -1;
            if (exit == 0 && outText.Length > 0)
                return AgentRunResult.Success(outText, ms, exit, log);
            return AgentRunResult.Fail(FirstNonEmpty(errText, outText, "退出码 " + exit), ms, exit, log);
        }
        catch (Exception ex)
        {
            var ms = (long)Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            return AgentRunResult.Fail("启动失败：" + ex.Message, ms);
        }
    }

    private static string FirstNonEmpty(params string[] xs)
    {
        foreach (var x in xs) if (!string.IsNullOrWhiteSpace(x)) return x;
        return "";
    }
}
