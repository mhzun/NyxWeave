using NyxWeave.Core;

namespace NyxWeave.Storage;

/// <summary>
/// 同步编排：按设置构建各「已启用通道」的远端 provider，用 <see cref="SyncEngine"/> 与本地权威缓存做双向合并。
/// 每次同步按当前设置现建 provider、跑完即弃（连接对象不常驻）。本地 SQLite 始终为权威，
/// 通道失败互不影响、并保留本地数据。
/// </summary>
public sealed class SyncService
{
    private readonly IStorageProvider _local;
    private readonly Func<AppSettings> _settings;
    private readonly Func<SecureSettings> _secure;
    private readonly Action<string>? _log;
    private readonly SyncEngine _engine;

    /// <summary>上一次运行结果，供 UI 展示。</summary>
    public SyncRunResult? LastRun { get; private set; }

    public SyncService(IStorageProvider local, Func<AppSettings> settings, Func<SecureSettings> secure, Action<string>? log = null)
    {
        _local = local;
        _settings = settings;
        _secure = secure;
        _log = log;
        _engine = new SyncEngine(local, log);
    }

    /// <summary>构建当前启用且配置齐全的远端目标（每次新建，调用方负责 DisposeAsync）。</summary>
    public List<(SyncChannel channel, IStorageProvider remote)> BuildTargets()
    {
        var s = _settings();
        var sec = _secure();
        var list = new List<(SyncChannel, IStorageProvider)>();

        // 通道1 文件
        if (s.FileSyncEnabled && !string.IsNullOrWhiteSpace(s.FileSyncDir))
        {
            try { list.Add((SyncChannel.File, new FileSyncProvider(s.FileSyncDir!))); }
            catch (Exception ex) { _log?.Invoke("文件通道初始化失败：" + ex.Message); }
        }

        // 通道3 Worker（含登录管理台，桌面侧仍用共享密钥 RPC）
        if (s.WorkerSyncEnabled && !string.IsNullOrWhiteSpace(sec.WorkerBaseUrl))
            list.Add((SyncChannel.Worker, new CloudflareD1Provider(new CloudEndpoint
            {
                BaseUrl = sec.WorkerBaseUrl!,
                SharedSecret = sec.WorkerSharedSecret,
                TimeoutSeconds = s.CloudTimeoutSeconds,
                RetryCount = s.CloudRetryCount,
            })));

        // 通道5 自有服务器（同一份 worker.js，走 Worker 协议）
        if (s.SelfHostedSyncEnabled && !string.IsNullOrWhiteSpace(sec.SelfHostedUrl))
            list.Add((SyncChannel.SelfHosted, new CloudflareD1Provider(new CloudEndpoint
            {
                BaseUrl = sec.SelfHostedUrl!,
                SharedSecret = sec.SelfHostedSecret,
                TimeoutSeconds = s.CloudTimeoutSeconds,
                RetryCount = s.CloudRetryCount,
            })));

        // 通道4 直连 D1
        if (s.D1DirectEnabled && !string.IsNullOrWhiteSpace(sec.D1DirectApiToken) && !string.IsNullOrWhiteSpace(sec.D1DirectAccount))
        {
            var db = !string.IsNullOrWhiteSpace(sec.D1DirectDbUuid) ? sec.D1DirectDbUuid! : sec.D1DirectDbName;
            if (!string.IsNullOrWhiteSpace(db))
                list.Add((SyncChannel.D1Direct, new D1DirectProvider(sec.D1DirectApiToken!, sec.D1DirectAccount!, db!, s.CloudTimeoutSeconds)));
        }

        // 通道2 局域网（每个已配对 peer 一个目标）
        if (s.LanSyncEnabled && !string.IsNullOrWhiteSpace(sec.LanPin))
        {
            foreach (var peer in s.LanPeers)
            {
                if (string.IsNullOrWhiteSpace(peer)) continue;
                var url = peer.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? peer : "http://" + peer;
                list.Add((SyncChannel.Lan, new CloudflareD1Provider(new CloudEndpoint
                {
                    BaseUrl = url.TrimEnd('/') + "/",
                    SharedSecret = sec.LanPin,
                    TimeoutSeconds = Math.Max(3, s.CloudTimeoutSeconds),
                    RetryCount = s.CloudRetryCount,
                })));
            }
        }

        return list;
    }

    /// <summary>跑一次全通道同步，记录并返回结果。</summary>
    public async Task<SyncRunResult> SyncOnceAsync(CancellationToken ct = default)
    {
        var targets = BuildTargets();
        var run = new SyncRunResult();
        if (targets.Count == 0) { LastRun = run; return run; }

        try
        {
            run = await _engine.SyncAllAsync(targets, ct);
        }
        finally
        {
            foreach (var (_, p) in targets)
            {
                try { await p.DisposeAsync(); } catch { }
            }
        }
        LastRun = run;
        _log?.Invoke($"同步完成：拉取 {run.TotalPulled} 推送 {run.TotalPushed} 冲突 {run.TotalConflicts}（通道 {run.Reports.Count} 个，全部成功={run.AllOk}）");
        return run;
    }

    /// <summary>校验并解析直连 D1 的数据库名，返回 (uuid, found)。found=false 时不清除已存值。</summary>
    public static async Task<(string? uuid, bool found)> ValidateD1DirectAsync(string apiToken, string account, string dbName, CancellationToken ct = default)
        => await D1DirectProvider.ResolveDatabaseAsync(apiToken, account, dbName, ct);
}
