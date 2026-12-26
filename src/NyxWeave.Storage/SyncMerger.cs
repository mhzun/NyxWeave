using NyxWeave.Core;

namespace NyxWeave.Storage;

/// <summary>
/// 纯函数式双向合并器：把两份 <see cref="StorageSnapshot"/>（本地权威 + 对端）按 Id 合并成一份「新者胜」快照。
/// <para>裁决优先级：rev 大者胜 → rev 相等时 updatedAt(UTC) 晚者胜 → 仍相等时按 LastSource 稳定序（"ui" &gt; "engine" &gt; null）→ 再相等按 Id 字典序，保证幂等与确定性。</para>
/// <para>删除是墓碑（deleted=true + rev 自增），因此删除同样随 rev 传播；同一 Id 不会重复（以 Id 为主键去重）。</para>
/// <para>时间统一比较 UTC；文本经对象原样传递，编码由 UTF-8 的存储层负责，不在此处转换。</para>
/// </summary>
public static class SyncMerger
{
    /// <summary>合并两个快照，返回合并结果与统计（统计写入 <paramref name="report"/>）。</summary>
    public static StorageSnapshot Merge(StorageSnapshot local, StorageSnapshot remote, SyncReport? report = null)
    {
        var merged = new StorageSnapshot { ExportedAtUtc = DateTime.UtcNow };
        merged.Todos = MergeList(local.Todos, remote.Todos, report);
        merged.Notes = MergeList(local.Notes, remote.Notes, report);
        merged.Clipboard = MergeList(local.Clipboard, remote.Clipboard, report);
        merged.Tasks = MergeList(local.Tasks, remote.Tasks, report);
        if (report is not null) report.Merged = merged.Todos.Count + merged.Notes.Count + merged.Clipboard.Count + merged.Tasks.Count;
        return merged;
    }

    /// <summary>通用单集合合并：以 Id 去重，逐条按 rev-LWW 选主，统计 pulled/pushed/conflicts。</summary>
    private static List<T> MergeList<T>(IEnumerable<T> a, IEnumerable<T> b, SyncReport? report) where T : EntityBase
    {
        var da = a.Where(x => !string.IsNullOrEmpty(x.Id)).ToDictionary(x => x.Id, x => x);
        var db = b.Where(x => !string.IsNullOrEmpty(x.Id)).ToDictionary(x => x.Id, x => x);

        var outList = new List<T>();
        foreach (var id in da.Keys.Union(db.Keys))
        {
            da.TryGetValue(id, out var la);
            db.TryGetValue(id, out var rb);

            T winner;
            if (la is not null && rb is not null)
            {
                int cmp = Compare(la, rb);
                if (cmp == 0)
                {
                    winner = la; // 完全一致
                }
                else if (cmp > 0) // 本地更新
                {
                    winner = la;
                    if (report is not null) report.Pushed++;
                    if (!SameContent(la, rb) && report is not null) report.Conflicts++;
                }
                else // 对端更新
                {
                    winner = rb;
                    if (report is not null) report.Pulled++;
                    if (report is not null) report.Conflicts++;
                }
            }
            else if (la is not null)
            {
                winner = la; // 仅本地
                if (report is not null) report.Pushed++;
            }
            else
            {
                winner = rb!; // 仅对端
                if (report is not null) report.Pulled++;
            }
            outList.Add(winner);
        }
        return outList;
    }

    /// <summary>&gt;0：x 较新；&lt;0：y 较新；0：等价。rev 优先，其次 updatedAt，再 lastSource，最后 id。</summary>
    private static int Compare(EntityBase x, EntityBase y)
    {
        if (x.Rev != y.Rev) return x.Rev > y.Rev ? 1 : -1;
        var ux = x.UpdatedAt.ToUniversalTime();
        var uy = y.UpdatedAt.ToUniversalTime();
        int c = DateTime.Compare(ux, uy);
        if (c != 0) return c;
        int sx = SourceRank(x.LastSource), sy = SourceRank(y.LastSource);
        if (sx != sy) return sx.CompareTo(sy);
        return string.CompareOrdinal(x.Id, y.Id);
    }

    /// <summary>来源优先级：手工 UI 覆盖引擎自动，引擎覆盖空来源；使并发同 rev 时结果确定。</summary>
    private static int SourceRank(string? s) => s switch
    {
        "ui" => 3,
        "engine" => 2,
        "sync" => 1,
        null or "" => 0,
        _ => 1,
    };

    /// <summary>粗判两端同 Id 行内容是否不同（用于冲突计数）：以核心可编辑字段拼接比较。</summary>
    private static bool SameContent(EntityBase x, EntityBase y) => x switch
    {
        TodoItem a => a.Title == ((TodoItem)y).Title && a.Status == ((TodoItem)y).Status &&
                      a.Priority == ((TodoItem)y).Priority && a.Progress == ((TodoItem)y).Progress &&
                      a.Deleted == y.Deleted,
        NoteItem a => a.Content == ((NoteItem)y).Content && a.Pinned == ((NoteItem)y).Pinned && a.Deleted == y.Deleted,
        ClipboardEntry a => a.Text == ((ClipboardEntry)y).Text && a.Deleted == y.Deleted,
        ScheduledTaskItem a => a.Name == ((ScheduledTaskItem)y).Name && a.Enabled == ((ScheduledTaskItem)y).Enabled && a.Deleted == y.Deleted,
        _ => ReferenceEquals(x, y),
    };
}
