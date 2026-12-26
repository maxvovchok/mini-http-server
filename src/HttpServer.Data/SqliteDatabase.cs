using Microsoft.Data.Sqlite;

namespace HttpServer.Data;

/// <summary>
/// Підключення до файлу SQLite і створення схеми БД. Кожна операція репозиторію відкриває
/// власне з'єднання (пул з'єднань SQLite робить це дешевим), тому репозиторії безпечні
/// для одночасного використання з кількох потоків сервера.
/// </summary>
public sealed class SqliteDatabase
{
    public string ConnectionString { get; }

    public SqliteDatabase(string fileOrConnectionString)
    {
        ConnectionString = fileOrConnectionString.Contains('=')
            ? fileOrConnectionString
            : new SqliteConnectionStringBuilder { DataSource = fileOrConnectionString }.ToString();
    }

    public SqliteConnection Open()
    {
        var c = new SqliteConnection(ConnectionString);
        c.Open();
        using var pragma = c.CreateCommand();
        pragma.CommandText = "PRAGMA foreign_keys = ON; PRAGMA busy_timeout = 5000;";
        pragma.ExecuteNonQuery();
        return c;
    }

    /// <summary>Схема БД (3НФ): сайти, правила перенаправлення, журнал запитів, вузли P2P, налаштування,
    /// користувачі адмін-панелі, правила доступу за IP.</summary>
    public const string Schema = """
        CREATE TABLE IF NOT EXISTS sites (
            id               INTEGER PRIMARY KEY AUTOINCREMENT,
            name             TEXT    NOT NULL,
            host_name        TEXT    NOT NULL UNIQUE,
            root_path        TEXT    NOT NULL,
            default_document TEXT    NOT NULL DEFAULT 'index.chtml',
            is_enabled       INTEGER NOT NULL DEFAULT 1,
            allow_listing    INTEGER NOT NULL DEFAULT 0,
            created_at       TEXT    NOT NULL
        );
        CREATE TABLE IF NOT EXISTS redirect_rules (
            id          INTEGER PRIMARY KEY AUTOINCREMENT,
            site_id     INTEGER NOT NULL REFERENCES sites(id) ON DELETE CASCADE,
            from_path   TEXT    NOT NULL,
            to_url      TEXT    NOT NULL,
            status_code INTEGER NOT NULL DEFAULT 301 CHECK (status_code IN (301, 302, 307, 308)),
            UNIQUE (site_id, from_path)
        );
        CREATE TABLE IF NOT EXISTS request_log (
            id             INTEGER PRIMARY KEY AUTOINCREMENT,
            timestamp      TEXT    NOT NULL,
            site_id        INTEGER REFERENCES sites(id) ON DELETE SET NULL,
            method         TEXT    NOT NULL,
            path           TEXT    NOT NULL,
            query          TEXT,
            status_code    INTEGER NOT NULL,
            bytes_sent     INTEGER NOT NULL DEFAULT 0,
            duration_ms    REAL    NOT NULL DEFAULT 0,
            client_address TEXT    NOT NULL,
            user_agent     TEXT,
            handler        TEXT    NOT NULL DEFAULT ''
        );
        CREATE INDEX IF NOT EXISTS ix_request_log_time ON request_log(timestamp);
        CREATE INDEX IF NOT EXISTS ix_request_log_site ON request_log(site_id);
        CREATE TABLE IF NOT EXISTS peers (
            id        INTEGER PRIMARY KEY AUTOINCREMENT,
            address   TEXT    NOT NULL,
            port      INTEGER NOT NULL,
            node_name TEXT,
            last_seen TEXT,
            is_active INTEGER NOT NULL DEFAULT 1,
            UNIQUE (address, port)
        );
        CREATE TABLE IF NOT EXISTS settings (
            key   TEXT PRIMARY KEY,
            value TEXT NOT NULL
        );
        CREATE TABLE IF NOT EXISTS users (
            id            INTEGER PRIMARY KEY AUTOINCREMENT,
            login         TEXT    NOT NULL UNIQUE COLLATE NOCASE,
            password_hash TEXT    NOT NULL,
            role          TEXT    NOT NULL DEFAULT 'Admin' CHECK (role IN ('Admin', 'Viewer')),
            is_active     INTEGER NOT NULL DEFAULT 1,
            created_at    TEXT    NOT NULL,
            last_login_at TEXT
        );
        CREATE TABLE IF NOT EXISTS access_rules (
            id         INTEGER PRIMARY KEY AUTOINCREMENT,
            pattern    TEXT    NOT NULL,
            action     TEXT    NOT NULL CHECK (action IN ('Allow', 'Deny')),
            priority   INTEGER NOT NULL DEFAULT 100,
            comment    TEXT,
            created_at TEXT    NOT NULL
        );
        """;

    /// <summary>
    /// Міграції для БД, створених попередніми версіями сервера: додавання стовпців, яких там ще немає.
    /// </summary>
    private static readonly (string Table, string Column, string Ddl)[] Migrations =
    [
        ("sites", "allow_listing", "ALTER TABLE sites ADD COLUMN allow_listing INTEGER NOT NULL DEFAULT 0"),
    ];

    public void EnsureCreated()
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = Schema;
        cmd.ExecuteNonQuery();
        foreach (var (table, column, ddl) in Migrations)
        {
            cmd.CommandText = $"SELECT COUNT(*) FROM pragma_table_info('{table}') WHERE name = '{column}'";
            if ((long)cmd.ExecuteScalar()! == 0)
            {
                cmd.CommandText = ddl;
                cmd.ExecuteNonQuery();
            }
        }
        // WAL: читання журналу не блокується записом нових запитів з інших потоків
        if (!ConnectionString.Contains(":memory:"))
        {
            cmd.CommandText = "PRAGMA journal_mode = WAL;";
            cmd.ExecuteNonQuery();
        }
    }
}
