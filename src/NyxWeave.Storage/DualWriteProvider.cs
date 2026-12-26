using NyxWeave.Core;

namespace NyxWeave.Storage;

/// <summary>
/// 存储门面：按 <see cref="StorageMode"/> 在「本地」与「云端 D1」之间路由，并实现云端失败自动降级。
/// 上层始终只依赖一个 <see cref="IStorageProvider"/>，切换模式或增删 provider 不影响调用方。
/// </summary>
public sealed class DualWriteProvider : IStorageProvider
{
    private readonly IStorageProvider _local;
    private IStorageProvider? _cloud;
    private readonly Func<AppSettings> _settings;
    private readonly Action<string>? _log;

    public DualWriteProvider(IStorageProvider local, IStorageProvider? cloud, Func<AppSettings> settings, Action<string>? log = null)
    {
        _local = local;
        _cloud = cloud;
        _settings = settings;
        _log = log;
    }

    /// <summary>运行期原位替换云端 provider（凭据/超时变更时），不改变本实例引用，避免上层持有旧引用。</summary>
    public void SetCloud(IStorageProvider? cloud)
    {
        var old = _cloud;
        if (!ReferenceEquals(old, cloud))
        {
            _cloud = cloud;
            if (old is not null) { try { old.DisposeAsync().AsTask().GetAwaiter().GetResult(); } catch { } }
        }
    }

    public string Kind => _settings().StorageMode switch
    {
        StorageMode.CloudOnly => "cloud(d1)",
        StorageMode.LocalFirstDualWrite => "local+d1",
        _ => "local",
    };

    private StorageMode Mode => _settings().StorageMode;
    private bool Fallback => _settings().CloudFallbackToLocal;
    private bool CloudUsable => _cloud is not null && Mode != StorageMode.LocalOnly;

    /// <summary>写入：按模式选主写；双写模式尽力同步云端（失败不影响本地成功）。</summary>
    private async Task<T> WriteAsync<T>(Func<IStorageProvider, Task<T>> op, CancellationToken ct)
    {
        if (Mode == StorageMode.CloudOnly && _cloud is not null)
        {
            try { return await op(_cloud); }
            catch (WorkerException ex) when (Fallback)
            {
                _log?.Invoke("云端写失败，降级本地：" + ex.Message);
                return await op(_local);
            }
        }

        var result = await op(_local);
        if (Mode == StorageMode.LocalFirstDualWrite && _cloud is not null)
        {
            try { await op(_cloud); }
            catch (Exception ex) { _log?.Invoke("双写云端失败（本地已存）：" + ex.Message); }
        }
        return result;
    }

    /// <summary>读取：仅云模式读云端（失败可回退本地）；其余读本地。</summary>
    private async Task<T> ReadAsync<T>(Func<IStorageProvider, Task<T>> op, CancellationToken ct)
    {
        if (Mode == StorageMode.CloudOnly && _cloud is not null)
        {
            try { return await op(_cloud); }
            catch (WorkerException ex) when (Fallback)
            {
                _log?.Invoke("云端读失败，降级本地：" + ex.Message);
                return await op(_local);
            }
        }
        return await op(_local);
    }

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        await _local.InitializeAsync(ct);
        if (CloudUsable)
        {
            try { await _cloud!.InitializeAsync(ct); }
            catch (Exception ex) { _log?.Invoke("云端初始化失败（继续本地）：" + ex.Message); }
        }
    }

    public Task<ProviderInfo> GetInfoAsync(CancellationToken ct = default) => ReadAsync(p => p.GetInfoAsync(ct), ct);

    public async Task<StorageHealth> HealthAsync(CancellationToken ct = default)
    {
        var local = await _local.HealthAsync(ct);
        if (Mode == StorageMode.CloudOnly && _cloud is not null)
        {
            var cloud = await _cloud.HealthAsync(ct);
            return new StorageHealth(cloud.Ok || Fallback, $"{local.Provider}+{cloud.Provider}",
                cloud.Ok ? "cloud+local" : $"cloud失败({cloud.Message}){(Fallback ? "，本地兜底ok=" + local.Ok : "")}",
                DateTime.UtcNow);
        }
        return local;
    }

    public Task<TodoItem> UpsertTodoAsync(TodoItem item, CancellationToken ct = default) => WriteAsync(p => p.UpsertTodoAsync(item, ct), ct);
    public Task<bool> DeleteTodoAsync(string id, CancellationToken ct = default) => WriteAsync(p => p.DeleteTodoAsync(id, ct), ct);
    public Task<TodoItem?> GetTodoAsync(string id, CancellationToken ct = default) => ReadAsync(p => p.GetTodoAsync(id, ct), ct);
    public Task<IReadOnlyList<TodoItem>> ListTodosAsync(TodoQuery query, CancellationToken ct = default) => ReadAsync(p => p.ListTodosAsync(query, ct), ct);

    public Task<NoteItem> UpsertNoteAsync(NoteItem item, CancellationToken ct = default) => WriteAsync(p => p.UpsertNoteAsync(item, ct), ct);
    public Task<bool> DeleteNoteAsync(string id, CancellationToken ct = default) => WriteAsync(p => p.DeleteNoteAsync(id, ct), ct);
    public Task<IReadOnlyList<NoteItem>> ListNotesAsync(string? search = null, bool includeDeleted = false, CancellationToken ct = default) => ReadAsync(p => p.ListNotesAsync(search, includeDeleted, ct), ct);

    public Task<ClipboardEntry> AddClipboardAsync(ClipboardEntry entry, CancellationToken ct = default) => WriteAsync(p => p.AddClipboardAsync(entry, ct), ct);
    public Task<bool> DeleteClipboardAsync(string id, CancellationToken ct = default) => WriteAsync(p => p.DeleteClipboardAsync(id, ct), ct);
    public Task ClearClipboardAsync(CancellationToken ct = default) => WriteAsync<object?>(async p => { await p.ClearClipboardAsync(ct); return null; }, ct);
    public Task<IReadOnlyList<ClipboardEntry>> ListClipboardAsync(int limit = 200, CancellationToken ct = default) => ReadAsync(p => p.ListClipboardAsync(limit, ct), ct);

    public Task<ScheduledTaskItem> UpsertTaskAsync(ScheduledTaskItem item, CancellationToken ct = default) => WriteAsync(p => p.UpsertTaskAsync(item, ct), ct);
    public Task<bool> DeleteTaskAsync(string id, CancellationToken ct = default) => WriteAsync(p => p.DeleteTaskAsync(id, ct), ct);
    public Task<IReadOnlyList<ScheduledTaskItem>> ListTasksAsync(bool includeDisabled = true, CancellationToken ct = default) => ReadAsync(p => p.ListTasksAsync(includeDisabled, ct), ct);

    public Task<StorageSnapshot> ExportAllAsync(CancellationToken ct = default) => ReadAsync(p => p.ExportAllAsync(ct), ct);
    public Task ImportAllAsync(StorageSnapshot snapshot, CancellationToken ct = default) => WriteAsync<object?>(async p => { await p.ImportAllAsync(snapshot, ct); return null; }, ct);

    public async ValueTask DisposeAsync()
    {
        await _local.DisposeAsync();
        if (_cloud is not null) await _cloud.DisposeAsync();
    }
}
