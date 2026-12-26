using System.Diagnostics;
using NyxWeave.Core;

namespace NyxWeave.Agents;

/// <summary>
/// WorkBuddy 桌面本体回退：当 CLI 不可用时，启动其本体（或自定义 URL 协议）把任务交给人机协作。
/// 无法捕获非交互输出，因此作为“已派发”的尽力回退；正常应以 <see cref="CodeBuddyAgent"/> 为主。
/// </summary>
public sealed class DesktopAppAgent : IAgent
{
    public string Id => "workbuddy-desktop";
    public string DisplayName => "WorkBuddy AI (桌面本体)";

    private readonly string? _exePath;
    private readonly string _deepLinkScheme;

    public DesktopAppAgent(string? exePath = null, string deepLinkScheme = "workbuddy-ai")
    {
        _exePath = exePath ?? AutoFindExe();
        _deepLinkScheme = deepLinkScheme;
    }

    private static string? AutoFindExe()
    {
        var candidates = new[]
        {
            @"E:\Program Files\WorkBuddyAI\WorkBuddyAI.exe",
            @"C:\Program Files\WorkBuddyAI\WorkBuddyAI.exe",
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\WorkBuddyAI\WorkBuddyAI.exe"),
        };
        foreach (var c in candidates) if (File.Exists(c)) return c;
        return null;
    }

    public Task<AgentProbeResult> ProbeAsync(CancellationToken ct = default) =>
        Task.FromResult(_exePath is not null || true
            ? AgentProbeResult.Ok(_exePath ?? ("协议 " + _deepLinkScheme), isCli: false)
            : AgentProbeResult.Bad("未找到 WorkBuddy 本体"));

    public Task<AgentRunResult> RunAsync(AgentRequest request, CancellationToken ct = default)
    {
        try
        {
            var start = Stopwatch.GetTimestamp();
            if (_exePath is not null && File.Exists(_exePath))
            {
                Process.Start(new ProcessStartInfo { FileName = _exePath, UseShellExecute = true });
            }
            else
            {
                // 退而求其次：通过 URL 协议唤起
                Process.Start(new ProcessStartInfo { FileName = $"{_deepLinkScheme}://", UseShellExecute = true });
            }
            var ms = (long)Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            return Task.FromResult(AgentRunResult.Success(
                "[已交由 WorkBuddy 桌面应用处理，结果需人工确认]", ms, 0, "[desktop-launch] dispatched"));
        }
        catch (Exception ex)
        {
            return Task.FromResult(AgentRunResult.Fail("启动桌面本体失败：" + ex.Message, 0));
        }
    }
}
