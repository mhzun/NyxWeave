using System.Diagnostics;
using System.Text;
using NyxWeave.Core;

namespace NyxWeave.Agents;

/// <summary>本地脚本 / 程序执行器（ICommandRunner 的桌面实现）。带超时与异常兜底。</summary>
public sealed class ProcessCommandRunner : ICommandRunner
{
    public int ScriptTimeoutSeconds { get; set; } = 120;

    public async Task<(bool ok, string detail)> RunScriptAsync(string content, string? workDir, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(content)) return (false, "脚本为空");
        try
        {
            var tmp = Path.Combine(Path.GetTempPath(), "nyxweave_script_" + Guid.NewGuid().ToString("N") + ".ps1");
            await File.WriteAllTextAsync(tmp, content, new UTF8Encoding(false), ct);
            var psi = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = string.IsNullOrEmpty(workDir) ? Environment.CurrentDirectory : workDir,
            };
            psi.ArgumentList.Add("-NoProfile");
            psi.ArgumentList.Add("-ExecutionPolicy");
            psi.ArgumentList.Add("Bypass");
            psi.ArgumentList.Add("-File");
            psi.ArgumentList.Add(tmp);

            var (ok, detail) = await RunWithTimeout(psi, ScriptTimeoutSeconds, ct);
            try { File.Delete(tmp); } catch { }
            return (ok, detail);
        }
        catch (Exception ex) { return (false, "脚本执行异常：" + ex.Message); }
    }

    public Task<(bool ok, string detail)> LaunchProgramAsync(string path, string? args, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(path)) return Task.FromResult((false, "程序路径为空"));
        try
        {
            var psi = new ProcessStartInfo { FileName = path, UseShellExecute = true };
            if (!string.IsNullOrWhiteSpace(args)) psi.Arguments = args;
            Process.Start(psi);
            return Task.FromResult((true, "已启动"));
        }
        catch (Exception ex) { return Task.FromResult((false, "启动失败：" + ex.Message)); }
    }

    private static async Task<(bool, string)> RunWithTimeout(ProcessStartInfo psi, int timeoutSec, CancellationToken ct)
    {
        using var proc = new Process { StartInfo = psi };
        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        proc.OutputDataReceived += (_, e) => { if (e.Data is not null) stdout.AppendLine(e.Data); };
        proc.ErrorDataReceived += (_, e) => { if (e.Data is not null) stderr.AppendLine(e.Data); };
        if (!proc.Start()) return (false, "无法启动进程");
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(Math.Max(5, timeoutSec)));
        try { await proc.WaitForExitAsync(cts.Token); }
        catch (OperationCanceledException)
        {
            try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
            return (false, "执行超时被中止");
        }
        var outText = stdout.ToString().Trim();
        var errText = stderr.ToString().Trim();
        var exit = proc.HasExited ? proc.ExitCode : -1;
        var detail = outText.Length > 0 ? outText : errText;
        return (exit == 0, $"[exit={exit}] {(string.IsNullOrWhiteSpace(detail) ? "" : detail)}");
    }
}
