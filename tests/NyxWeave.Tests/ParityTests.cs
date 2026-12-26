using NyxWeave.Storage;

namespace NyxWeave.Tests;

/// <summary>
/// 两端结构一致性：校验 cloud/d1/schema.sql 与 cloud/worker/worker.js 是否镜像 C# 的 Schema.cs / WorkerProtocol。
/// 不部署真库也能给出结构对齐证据（真机读写另有 CloudContractTests 覆盖客户端契约）。
/// </summary>
public class ParityTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "NyxWeave.slnx")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
    }

    private static string Read(string rel) => File.ReadAllText(Path.Combine(RepoRoot(), rel));

    [Theory]
    [InlineData("todos")]
    [InlineData("notes")]
    [InlineData("clipboard")]
    [InlineData("tasks")]
    public void SchemaSql_Has_Table_And_Columns(string table)
    {
        var sql = Read(Path.Combine("cloud", "d1", "schema.sql"));
        Assert.Contains($"CREATE TABLE IF NOT EXISTS {table}", sql);
        Assert.Contains($"CREATE TABLE IF NOT EXISTS {table}", string.Join("\n", Schema.Statements));

        // 从 C# Schema 中抽该表的列名，逐一要求出现在 schema.sql 里
        var csharpDdl = Schema.Statements.First(s => s.Contains($"CREATE TABLE IF NOT EXISTS {table}"));
        var cols = System.Text.RegularExpressions.Regex.Matches(csharpDdl, @"(?m)^\s*([a-z_]+)\s+(TEXT|INTEGER)");
        Assert.True(cols.Count > 3, $"{table} 列过少？");
        foreach (System.Text.RegularExpressions.Match m in cols)
            Assert.Contains(" " + m.Groups[1].Value + " ", sql + " ");
    }

    [Fact]
    public void WorkerJs_References_All_Protocol_Ops()
    {
        var js = Read(Path.Combine("cloud", "worker", "worker.js"));
        foreach (var op in new[] { WorkerProtocol.OpInit, WorkerProtocol.OpHealth, WorkerProtocol.OpUpsert, WorkerProtocol.OpGet, WorkerProtocol.OpList, WorkerProtocol.OpRemove, WorkerProtocol.OpClear, WorkerProtocol.OpExport, WorkerProtocol.OpImport })
            Assert.Contains($"\"{op}\"", js);
    }

    [Fact]
    public void WorkerJs_Maps_All_Entity_Tables_And_CamelKeys()
    {
        var js = Read(Path.Combine("cloud", "worker", "worker.js"));
        foreach (var t in new[] { "todos", "notes", "clipboard", "tasks" })
            Assert.Contains(t, js);
        // camel↔snake 映射证据：抽查几个关键字段
        Assert.Contains("[\"dueAt\", \"due_at\"", js);
        Assert.Contains("[\"overdueReminded\", \"overdue_reminded\"", js);
        Assert.Contains("[\"timeOfDayMinutes\", \"time_of_day_minutes\"", js);
    }

    [Fact]
    public void WorkerJs_Uses_Same_Binding_And_Secret_Names()
    {
        var js = Read(Path.Combine("cloud", "worker", "worker.js"));
        var toml = Read(Path.Combine("cloud", "worker", "wrangler.toml"));
        Assert.Contains("env.DB", js);
        Assert.Contains("WORKER_SECRET", js);
        Assert.Contains("binding = \"DB\"", toml);
        Assert.Contains("WORKER_SECRET", toml);
    }

    // ---- 同步通道 / 登录管理台的结构对齐 ----

    [Fact]
    public void WorkerJs_Has_Login_And_AdminApi()
    {
        var js = Read(Path.Combine("cloud", "worker", "worker.js"));
        Assert.Contains("/api/login", js);
        Assert.Contains("/api/logout", js);
        Assert.Contains("/api/me", js);
        Assert.Contains("/api/rpc", js);
        Assert.Contains("PBKDF2", js);
        Assert.Contains("nyx_session", js);
        // 需要 users/sessions 表
        Assert.Contains("CREATE TABLE IF NOT EXISTS users", js);
        Assert.Contains("CREATE TABLE IF NOT EXISTS sessions", js);
    }

    [Fact]
    public void Wrangler_Has_Admin_Assets_Binding()
    {
        var toml = Read(Path.Combine("cloud", "worker", "wrangler.toml"));
        Assert.Contains("binding = \"ASSETS\"", toml);
        Assert.Contains("../admin", toml);
    }

    [Theory]
    [InlineData("cloud/admin/index.html")]
    [InlineData("cloud/admin/admin.js")]
    [InlineData("cloud/admin/folio.css")]
    [InlineData("cloud/admin/folio.js")]
    public void Admin_Spa_Files_Exist(string rel)
    {
        var full = Path.Combine(RepoRoot(), rel.Replace('/', Path.DirectorySeparatorChar));
        Assert.True(File.Exists(full), "缺少管理台文件: " + rel);
    }

    [Fact]
    public void Admin_Spa_Hits_Api_Endpoints()
    {
        var js = Read(Path.Combine("cloud", "admin", "admin.js"));
        Assert.Contains("/api/login", js);
        Assert.Contains("/api/rpc", js);
        Assert.Contains("/api/me", js);
    }

    [Fact]
    public void D1DirectAndSyncEngine_Present_And_Mirror_WorkerSemantics()
    {
        // 直连 D1 与 Worker 必须同 schema、同 rev-LWW 新者胜，保证互读无损
        var d1 = Read(Path.Combine("src", "NyxWeave.Storage", "D1DirectProvider.cs"));
        Assert.Contains("ON CONFLICT(id) DO UPDATE SET", d1);
        Assert.Contains("excluded.rev >=", d1);
        Assert.Contains("overdue_reminded", d1);
        Assert.Contains("time_of_day_minutes", d1);
        // 合并引擎按 rev 新者胜
        var merger = Read(Path.Combine("src", "NyxWeave.Storage", "SyncMerger.cs"));
        Assert.Contains("x.Rev > y.Rev", merger);
        Assert.Contains("Deleted", merger); // 删除墓碑参与合并
    }

    [Fact]
    public void SelfHost_Container_Config_Exists()
    {
        var root = RepoRoot();
        Assert.True(File.Exists(Path.Combine(root, "cloud", "selfhost", "Dockerfile")), "缺少 selfhost Dockerfile");
        var dockerfile = File.ReadAllText(Path.Combine(root, "cloud", "selfhost", "Dockerfile"));
        Assert.Contains("workerd", dockerfile);
    }
}
