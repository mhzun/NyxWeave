namespace NyxWeave.Core;

/// <summary>
/// 应用普通设置（非敏感）。存于 appsettings.json。敏感项（Token / Worker 密钥）另存加密库。
/// </summary>
public sealed class AppSettings
{
    // ---- 存储 ----
    public StorageMode StorageMode { get; set; } = StorageMode.LocalOnly;
    /// <summary>云端不可用时是否自动降级本地（双写/仅云模式下生效）。无人值守务必为真。</summary>
    public bool CloudFallbackToLocal { get; set; } = true;
    public int CloudTimeoutSeconds { get; set; } = 12;
    public int CloudRetryCount { get; set; } = 2;

    // ---- 调度 ----
    /// <summary>调度/巡检循环间隔（秒）。</summary>
    public int SchedulerIntervalSeconds { get; set; } = 15;
    /// <summary>“即将超时”提前量（分钟）。</summary>
    public int ReminderLeadMinutes { get; set; } = 30;
    /// <summary>是否启用 AI 自动推进。</summary>
    public bool AgentAutoRunEnabled { get; set; } = true;
    /// <summary>Agent 单次执行超时（秒）。</summary>
    public int AgentTimeoutSeconds { get; set; } = 180;
    /// <summary>失败重试次数（自动推进场景）。</summary>
    public int AgentRetryCount { get; set; } = 0;

    // ---- UI ----
    /// <summary>界面缩放百分比：80/100/120/0(跟随系统DPI)。</summary>
    public int UiScalePercent { get; set; } = 100;
    /// <summary>0=跟随系统, 1=浅色, 2=深色。</summary>
    public int ThemeMode { get; set; } = 0;

    // ---- 剪贴板 ----
    public bool ClipboardMonitorEnabled { get; set; } = true;
    public int ClipboardMaxItems { get; set; } = 200;
    public bool ClipboardKeepImages { get; set; } = true;

    // ---- 系统行为 ----
    /// <summary>开机自启。</summary>
    public bool AutoStart { get; set; } = false;
    /// <summary>启动时是否显示主窗口；false=后台常驻托盘。</summary>
    public bool ShowWindowOnStartup { get; set; } = true;

    /// <summary>默认绑定的 Agent Id。</summary>
    public string? DefaultAgentId { get; set; }

    // ---- 同步（多通道，本地 SQLite 永远是权威缓存；其余通道做双向合并） ----
    /// <summary>后台同步循环间隔（秒）。0=关闭自动同步，仅手动。</summary>
    public int SyncIntervalSeconds { get; set; } = 30;
    /// <summary>启动后立即跑一次同步。</summary>
    public bool SyncOnStartup { get; set; } = true;
    /// <summary>通道1：本地文件保存同步（离线，把权威快照镜像到一个目录的 JSON 文件，可被网盘/移动介质搬运）。开关。</summary>
    public bool FileSyncEnabled { get; set; } = false;
    /// <summary>通道1：文件同步目录（空=不启用）。写入 nyxweave.snapshot.json。</summary>
    public string? FileSyncDir { get; set; }
    /// <summary>通道2：局域网设备同步开关。本机内置 HTTP 服务，并对配置的 peers 做双向合并。</summary>
    public bool LanSyncEnabled { get; set; } = false;
    /// <summary>通道2：本机监听端口（同网段其它设备用 http://本机IP:此端口 配对）。</summary>
    public int LanSyncPort { get; set; } = 8790;
    /// <summary>通道2：已配对的对端地址列表，元素形如 "192.168.1.20:8790"。</summary>
    public List<string> LanPeers { get; set; } = new();
    /// <summary>通道3：Cloudflare Worker（含登录管理台）开关；连接参数在 SecureSettings.WorkerBaseUrl/WorkerSharedSecret。</summary>
    public bool WorkerSyncEnabled { get; set; } = false;
    /// <summary>通道4：直连 Cloudflare D1 开关（不经 Worker，需 API Token）。</summary>
    public bool D1DirectEnabled { get; set; } = false;
    /// <summary>通道5：自有服务器（跑同一份 worker.js 的 workerd/Docker 容器）开关；连接参数在 SecureSettings.SelfHostedUrl/SelfHostedSecret。</summary>
    public bool SelfHostedSyncEnabled { get; set; } = false;

    /// <summary>返回当前启用的同步通道（位掩码）。</summary>
    public SyncChannel EnabledChannels()
    {
        var c = SyncChannel.None;
        if (FileSyncEnabled && !string.IsNullOrWhiteSpace(FileSyncDir)) c |= SyncChannel.File;
        if (LanSyncEnabled) c |= SyncChannel.Lan;
        if (WorkerSyncEnabled) c |= SyncChannel.Worker;
        if (D1DirectEnabled) c |= SyncChannel.D1Direct;
        if (SelfHostedSyncEnabled) c |= SyncChannel.SelfHosted;
        return c;
    }
}

/// <summary>
/// 同步通道（位标志）。本地 SQLite 始终为权威缓存，此处描述与之双向合并的外部通道。
/// 通道3（Worker）与通道5（自有服务器）共用「Worker 协议」代码路径，仅 BaseUrl/密钥不同。
/// </summary>
[Flags]
public enum SyncChannel
{
    None = 0,
    File = 1,
    Lan = 2,
    Worker = 4,
    D1Direct = 8,
    SelfHosted = 16,
}

/// <summary>敏感配置（加密存储）。</summary>
public sealed class SecureSettings
{
    public string? CloudApiToken { get; set; }
    public string? WorkerSharedSecret { get; set; }

    /// <summary>非敏感但属于云连接的标识，随密文一起存以便整体读写。</summary>
    public string? CloudAccountId { get; set; }
    public string? CloudDatabaseId { get; set; }
    public string? WorkerBaseUrl { get; set; }

    // ---- 通道2：局域网配对密钥（一次性 PIN 交换后保存，作为 LAN RPC 的 Bearer） ----
    public string? LanPin { get; set; }

    // ---- 通道4：直连 Cloudflare D1（无前台）。Token 需具备目标 D1 库读写权限。 ----
    public string? D1DirectApiToken { get; set; }
    public string? D1DirectAccount { get; set; }
    /// <summary>数据库名（用户输入，保存并校验）。</summary>
    public string? D1DirectDbName { get; set; }
    /// <summary>校验通过后解析出的数据库 UUID（保存，后续直连用）。</summary>
    public string? D1DirectDbUuid { get; set; }

    // ---- 通道5：自有服务器（跑同一份 worker.js）。 ----
    public string? SelfHostedUrl { get; set; }
    public string? SelfHostedSecret { get; set; }
}

/// <summary>把敏感字符串加解密（本机 DPAPI 实现，测试用假实现）。</summary>
public interface ISecretProtector
{
    string Protect(string plaintext);
    string Unprotect(string ciphertext);
    bool IsAvailable { get; }
}

/// <summary>可注入时钟，便于测试调度/超时逻辑。</summary>
public interface IClock
{
    DateTime UtcNow { get; }
}

public sealed class SystemClock : IClock
{
    public DateTime UtcNow => DateTime.UtcNow;
}
