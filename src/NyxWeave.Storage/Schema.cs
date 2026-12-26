using System.Text;

namespace NyxWeave.Storage;

/// <summary>
/// 两端（本地 SQLite / Cloudflare D1）共用的建表 DDL。D1 兼容 SQLite 语法，故同一份 SQL。
/// 保证“两端表结构一致”：本地初始化与云端 schema.sql 都从这里派生。
/// </summary>
public static class Schema
{
    public const string CreateTodos = """
        CREATE TABLE IF NOT EXISTS todos (
          id              TEXT PRIMARY KEY,
          title           TEXT NOT NULL DEFAULT '',
          description     TEXT NOT NULL DEFAULT '',
          due_at          TEXT,
          priority        INTEGER NOT NULL DEFAULT 1,
          status          INTEGER NOT NULL DEFAULT 0,
          agent_id        TEXT,
          auto_run        INTEGER NOT NULL DEFAULT 1,
          agent_result    TEXT,
          agent_log       TEXT,
          last_error      TEXT,
          progress        INTEGER NOT NULL DEFAULT -1,
          tags            TEXT NOT NULL DEFAULT '',
          soon_reminded   INTEGER NOT NULL DEFAULT 0,
          overdue_reminded INTEGER NOT NULL DEFAULT 0,
          auto_dispatched INTEGER NOT NULL DEFAULT 0,
          created_at      TEXT NOT NULL DEFAULT '',
          updated_at      TEXT NOT NULL DEFAULT '',
          rev             INTEGER NOT NULL DEFAULT 1,
          deleted         INTEGER NOT NULL DEFAULT 0,
          last_source     TEXT
        );
        """;

    public const string CreateNotes = """
        CREATE TABLE IF NOT EXISTS notes (
          id          TEXT PRIMARY KEY,
          content     TEXT NOT NULL DEFAULT '',
          color       TEXT NOT NULL DEFAULT 'default',
          pinned      INTEGER NOT NULL DEFAULT 0,
          tags        TEXT NOT NULL DEFAULT '',
          created_at  TEXT NOT NULL DEFAULT '',
          updated_at  TEXT NOT NULL DEFAULT '',
          rev         INTEGER NOT NULL DEFAULT 1,
          deleted     INTEGER NOT NULL DEFAULT 0,
          last_source TEXT
        );
        """;

    public const string CreateClipboard = """
        CREATE TABLE IF NOT EXISTS clipboard (
          id          TEXT PRIMARY KEY,
          kind        INTEGER NOT NULL DEFAULT 0,
          text        TEXT,
          hash        TEXT,
          image_path  TEXT,
          preview     TEXT,
          use_count   INTEGER NOT NULL DEFAULT 0,
          created_at  TEXT NOT NULL DEFAULT '',
          updated_at  TEXT NOT NULL DEFAULT '',
          rev         INTEGER NOT NULL DEFAULT 1,
          deleted     INTEGER NOT NULL DEFAULT 0,
          last_source TEXT
        );
        """;

    public const string CreateTasks = """
        CREATE TABLE IF NOT EXISTS tasks (
          id                  TEXT PRIMARY KEY,
          name                TEXT NOT NULL DEFAULT '',
          action              INTEGER NOT NULL DEFAULT 0,
          payload             TEXT NOT NULL DEFAULT '',
          schedule            INTEGER NOT NULL DEFAULT 0,
          run_at              TEXT,
          interval_minutes    INTEGER NOT NULL DEFAULT 60,
          time_of_day_minutes INTEGER NOT NULL DEFAULT 540,
          week_days           INTEGER NOT NULL DEFAULT 127,
          enabled             INTEGER NOT NULL DEFAULT 1,
          last_run_at         TEXT,
          next_run_at         TEXT,
          linked_todo_id      TEXT,
          agent_id            TEXT,
          last_error          TEXT,
          created_at          TEXT NOT NULL DEFAULT '',
          updated_at          TEXT NOT NULL DEFAULT '',
          rev                 INTEGER NOT NULL DEFAULT 1,
          deleted             INTEGER NOT NULL DEFAULT 0,
          last_source         TEXT
        );
        """;

    public static readonly string[] Statements =
    {
        CreateTodos, CreateNotes, CreateClipboard, CreateTasks,
        "CREATE INDEX IF NOT EXISTS ix_todos_status_due ON todos(status, due_at);",
        "CREATE INDEX IF NOT EXISTS ix_todos_updated ON todos(updated_at);",
        "CREATE INDEX IF NOT EXISTS ix_notes_updated ON notes(updated_at);",
        "CREATE INDEX IF NOT EXISTS ix_clipboard_created ON clipboard(created_at);",
        "CREATE INDEX IF NOT EXISTS ix_tasks_enabled_next ON tasks(enabled, next_run_at);",
    };

    /// <summary>用于写入 cloud/d1/schema.sql 的完整脚本。</summary>
    public static string BuildFullScript()
    {
        var sb = new StringBuilder();
        sb.AppendLine("-- NyxWeave D1 schema (与本地 SQLite 结构一致，由 Schema.cs 派生)");
        sb.AppendLine("-- 应用方式：wrangler d1 execute <DB> --file=./schema.sql");
        foreach (var s in Statements)
            sb.AppendLine(s.EndsWith(';') ? s : s + ";");
        return sb.ToString();
    }
}
