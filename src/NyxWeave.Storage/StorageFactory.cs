using NyxWeave.Core;

namespace NyxWeave.Storage;

/// <summary>按设置构建 provider 树，并提供迁移能力（模式切换 / 一键建表迁移）。</summary>
public static class StorageFactory
{
    public static LocalSqliteProvider CreateLocal(string dbPath) => new(dbPath);

    public static CloudflareD1Provider? TryCreateCloud(SecureSettings? secure, AppSettings settings)
    {
        if (secure is null || string.IsNullOrWhiteSpace(secure.WorkerBaseUrl)) return null;
        var ep = new CloudEndpoint
        {
            BaseUrl = secure.WorkerBaseUrl!,
            SharedSecret = secure.WorkerSharedSecret,
            AccountId = secure.CloudAccountId,
            DatabaseId = secure.CloudDatabaseId,
            TimeoutSeconds = settings.CloudTimeoutSeconds,
            RetryCount = settings.CloudRetryCount,
        };
        return new CloudflareD1Provider(ep);
    }

    public static DualWriteProvider Build(LocalSqliteProvider local, SecureSettings? secure, AppSettings settings, Action<string>? log = null)
    {
        var cloud = TryCreateCloud(secure, settings);
        return new DualWriteProvider(local, cloud, () => settings, log);
    }

    /// <summary>把 from 的全量数据导入 to（保留 rev，按新者胜合并）。用于本地↔云迁移。</summary>
    public static async Task<(int todos, int notes, int clipboard, int tasks)> MigrateAsync(
        IStorageProvider from, IStorageProvider to, CancellationToken ct = default)
    {
        await to.InitializeAsync(ct);
        var snap = await from.ExportAllAsync(ct);
        await to.ImportAllAsync(snap, ct);
        return (snap.Todos.Count, snap.Notes.Count, snap.Clipboard.Count, snap.Tasks.Count);
    }
}
