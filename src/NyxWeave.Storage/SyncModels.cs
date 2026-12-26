using NyxWeave.Core;

namespace NyxWeave.Storage;

/// <summary>
/// 双向合并结果报告。所有计数均为「本次操作」内、相对本地权威缓存的增量。
/// </summary>
public sealed class SyncReport
{
    public SyncChannel Channel { get; init; }
    public bool Ok { get; set; } = true;
    public string? Error { get; set; }

    /// <summary>从对端拉回并写入本地的记录数（本地缺失或本地较旧）。</summary>
    public int Pulled { get; set; }
    /// <summary>推送到对端的记录数（对端缺失或对端较旧）。</summary>
    public int Pushed { get; set; }
    /// <summary>两端同 Id 但内容不同、需要按 rev 裁决的冲突数。</summary>
    public int Conflicts { get; set; }
    /// <summary>合并后该通道的记录总数（按实体累加）。</summary>
    public int Merged { get; set; }
    /// <summary>本地较新（推送）、对端较新（拉取）之外，判定为「对端落后被覆盖」的行数。</summary>
    public int SkippedStale { get; set; }

    public DateTime FinishedAtUtc { get; set; } = DateTime.UtcNow;

    public override string ToString() =>
        Ok ? $"[{Channel}] ok pulled={Pulled} pushed={Pushed} conflicts={Conflicts} merged={Merged}"
           : $"[{Channel}] FAILED {Error}";
}

/// <summary>一次「本地 ↔ 所有已启用通道」的同步汇总。</summary>
public sealed class SyncRunResult
{
    public List<SyncReport> Reports { get; } = new();
    public bool AllOk { get; set; } = true;
    public DateTime StartedAtUtc { get; set; } = DateTime.UtcNow;
    public int TotalPulled => Reports.Sum(r => r.Pulled);
    public int TotalPushed => Reports.Sum(r => r.Pushed);
    public int TotalConflicts => Reports.Sum(r => r.Conflicts);
}
