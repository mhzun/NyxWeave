using NyxWeave.Core;

namespace NyxWeave.Storage;

/// <summary>
/// 双向同步执行器：本地权威缓存 ↔ 若干外部通道。每个通道独立跑「导出两端 → 合并 → 写回两端」，
/// 依赖 provider 的 rev-LWW 幂等 upsert，保证「重复执行不产生重复、不漏对方较新行、删除墓碑正确传播」。
/// 单通道失败不影响其它通道，失败记录到 <see cref="SyncReport"/> 并回退（本地不受影响）。
/// </summary>
public sealed class SyncEngine
{
    private readonly IStorageProvider _local;
    private readonly Action<string>? _log;

    public SyncEngine(IStorageProvider local, Action<string>? log = null)
    {
        _local = local;
        _log = log;
    }

    /// <summary>把本地与单个远端通道做双向合并，返回该通道报告。</summary>
    public async Task<SyncReport> SyncChannelAsync(SyncChannel channel, IStorageProvider remote, CancellationToken ct = default)
    {
        var report = new SyncReport { Channel = channel };
        try
        {
            await _local.InitializeAsync(ct);
            await remote.InitializeAsync(ct);

            var localSnap = await _local.ExportAllAsync(ct);
            var remoteSnap = await remote.ExportAllAsync(ct);

            var merged = SyncMerger.Merge(localSnap, remoteSnap, report);

            // 写回两端：rev-LWW upsert，把合并结果（含对端较新行、本地较新行、墓碑）落到双方。
            await _local.ImportAllAsync(merged, ct);
            await remote.ImportAllAsync(merged, ct);

            report.Ok = true;
            _log?.Invoke(report.ToString());
        }
        catch (Exception ex)
        {
            report.Ok = false;
            report.Error = ex.Message;
            _log?.Invoke($"[{channel}] 同步失败：{ex.Message}");
        }
        report.FinishedAtUtc = DateTime.UtcNow;
        return report;
    }

    /// <summary>依次同步多个通道，聚合为一次运行结果。任一通道失败置 AllOk=false，但继续跑其余通道。</summary>
    public async Task<SyncRunResult> SyncAllAsync(IReadOnlyList<(SyncChannel channel, IStorageProvider remote)> targets, CancellationToken ct = default)
    {
        var run = new SyncRunResult();
        foreach (var (channel, remote) in targets)
        {
            ct.ThrowIfCancellationRequested();
            var r = await SyncChannelAsync(channel, remote, ct);
            run.Reports.Add(r);
            if (!r.Ok) run.AllOk = false;
        }
        return run;
    }
}
