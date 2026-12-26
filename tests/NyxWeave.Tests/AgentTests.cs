using NyxWeave.Core;
using NyxWeave.Agents;
using NyxWeave.Tests.Support;

namespace NyxWeave.Tests;

public class AgentTests
{
    [Fact]
    public async Task MockAgent_Success()
    {
        var a = new MockAgent("mock", mode: "success");
        var r = await a.RunAsync(new AgentRequest { Prompt = "hello" });
        Assert.True(r.IsSuccess);
        Assert.Contains("hello", r.OutputText);
    }

    [Fact]
    public async Task MockAgent_Fail()
    {
        var a = new MockAgent("mock", mode: "fail");
        var r = await a.RunAsync(new AgentRequest { Prompt = "x" });
        Assert.Equal(AgentRunStatus.Failure, r.Status);
        Assert.False(r.IsSuccess);
    }

    [Fact]
    public async Task MockAgent_Timeout_RespectsRequest()
    {
        var a = new MockAgent("mock", mode: "timeout");
        var r = await a.RunAsync(new AgentRequest { Prompt = "x" });
        Assert.Equal(AgentRunStatus.Timeout, r.Status);
    }

    [Fact]
    public async Task MockAgent_Delay_Cancellable()
    {
        var a = new MockAgent("mock", mode: "success", delayMs: 5000);
        using var cts = new CancellationTokenSource(50);
        var r = await a.RunAsync(new AgentRequest { Prompt = "x" }, cts.Token);
        Assert.Equal(AgentRunStatus.Timeout, r.Status);
    }

    [RequiresWorkbuddy]
    public void CodeBuddy_Detect_Finds_Workbuddy_On_ThisMachine()
    {
        // 本机装有 WorkBuddy AI（含内嵌 cbc CLI）与 node —— Detect 应能定位
        var cfg = CodeBuddyAgent.Detect();
        Assert.NotNull(cfg);
    }

    [Fact]
    public async Task CodeBuddy_Probe_Available()
    {
        var agent = new CodeBuddyAgent();
        var p = await agent.ProbeAsync();
        Assert.True(p.Available);
        Assert.True(p.IsCli);
    }

    [Fact]
    public async Task CodeBuddy_WithBadConfig_Unavailable_Not_Crash()
    {
        var agent = new CodeBuddyAgent(new CodeBuddyConfig { NodePath = "definitely-not-a-real-node-xyz", CliScriptPath = "Z:\\nope\\codebuddy" });
        var p = await agent.ProbeAsync();
        Assert.False(p.Available);
        var r = await agent.RunAsync(new AgentRequest { Prompt = "x", TimeoutSeconds = 10 });
        Assert.Equal(AgentRunStatus.Unavailable, r.Status);
    }

    [Fact]
    public async Task Registry_Resolves_And_Describes()
    {
        var reg = new AgentRegistry();
        reg.Register(new MockAgent("mock"));
        reg.Register(new DesktopAppAgent(exePath: null));
        reg.DefaultAgentId = "mock";

        Assert.NotNull(reg.Resolve(null)); // null → default
        Assert.NotNull(reg.Resolve("mock"));
        var descs = await reg.DescribeAsync();
        Assert.Contains(descs, d => d.Id == "mock");
        Assert.Contains(descs, d => d.Available);
    }

    [Fact]
    public async Task ProcessCommandRunner_LaunchMissingProgram_Fails_Gracefully()
    {
        var runner = new ProcessCommandRunner();
        var (ok, _) = await runner.LaunchProgramAsync("Z:\\no\\such\\app.exe", null, CancellationToken.None);
        Assert.False(ok);
    }

    [Fact]
    public async Task ProcessCommandRunner_RunEchoScript_Succeeds()
    {
        var runner = new ProcessCommandRunner { ScriptTimeoutSeconds = 30 };
        var (ok, detail) = await runner.RunScriptAsync("Write-Output 123", null, CancellationToken.None);
        Assert.True(ok);
        Assert.Contains("123", detail);
    }
}

public class SettingsStoreTests
{
    [Fact]
    public void Settings_Roundtrip()
    {
        var dir = Path.Combine(Path.GetTempPath(), "nyx_cfg_" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new SettingsStore(dir, new PlainSecretProtector());
            var s = store.LoadSettings();
            s.StorageMode = StorageMode.LocalFirstDualWrite;
            s.ReminderLeadMinutes = 45;
            s.UiScalePercent = 120;
            store.SaveSettings(s);

            var reloaded = new SettingsStore(dir, new PlainSecretProtector()).LoadSettings();
            Assert.Equal(StorageMode.LocalFirstDualWrite, reloaded.StorageMode);
            Assert.Equal(45, reloaded.ReminderLeadMinutes);
            Assert.Equal(120, reloaded.UiScalePercent);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public void Secrets_Roundtrip_Through_Protector()
    {
        var dir = Path.Combine(Path.GetTempPath(), "nyx_sec_" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new SettingsStore(dir, new PlainSecretProtector());
            store.SaveSecrets(new SecureSettings { CloudApiToken = "tok-123", WorkerSharedSecret = "sec-abc", WorkerBaseUrl = "https://w.test" });
            var back = new SettingsStore(dir, new PlainSecretProtector()).LoadSecrets();
            Assert.Equal("tok-123", back.CloudApiToken);
            Assert.Equal("sec-abc", back.WorkerSharedSecret);
            Assert.Equal("https://w.test", back.WorkerBaseUrl);

            // 密文文件里不应出现明文 token
            var raw = File.ReadAllText(Path.Combine(dir, "secure.bin"));
            Assert.DoesNotContain("tok-123", raw);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public void LoadSettings_CorruptFile_FallsBack_Default()
    {
        var dir = Path.Combine(Path.GetTempPath(), "nyx_cor_" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "appsettings.json"), "{ this is not valid json ");
            var store = new SettingsStore(dir, new PlainSecretProtector());
            var s = store.LoadSettings();
            Assert.Equal(StorageMode.LocalOnly, s.StorageMode); // 默认值，未崩溃
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }
}

/// <summary>
/// 真机探测类测试：仅在本机能定位到 WorkBuddy/CodeBuddy CLI 时运行；
/// 探测不到则自动标记为「跳过」，避免在未装 WorkBuddy 的机器上假红。
/// </summary>
public sealed class RequiresWorkbuddyAttribute : FactAttribute
{
    public RequiresWorkbuddyAttribute()
    {
        if (CodeBuddyAgent.Detect() is null)
            Skip = "未在本机探测到 WorkBuddy/CodeBuddy CLI，跳过真机探测测试";
    }
}
