using HttpServer.Core.Domain;
using HttpServer.Core.Repositories;
using Microsoft.Data.Sqlite;

namespace HttpServer.Data;

public sealed class SqliteSiteRepository(SqliteDatabase db) : SqliteRepositoryBase<Site, int>(db), ISiteRepository
{
    protected override string Table => "sites";

    protected override Site Map(SqliteDataReader r) => new()
    {
        Id = r.GetInt32(r.GetOrdinal("id")),
        Name = r.GetString(r.GetOrdinal("name")),
        HostName = r.GetString(r.GetOrdinal("host_name")),
        RootPath = r.GetString(r.GetOrdinal("root_path")),
        DefaultDocument = r.GetString(r.GetOrdinal("default_document")),
        IsEnabled = r.GetInt64(r.GetOrdinal("is_enabled")) != 0,
        AllowDirectoryListing = r.GetInt64(r.GetOrdinal("allow_listing")) != 0,
        CreatedAt = FromDb(r.GetString(r.GetOrdinal("created_at"))),
    };

    public override int Add(Site s) => s.Id = (int)Insert(
        "INSERT INTO sites(name, host_name, root_path, default_document, is_enabled, allow_listing, created_at) " +
        "VALUES ($n, $h, $r, $d, $e, $l, $c)",
        ("$n", s.Name), ("$h", s.HostName.ToLowerInvariant()), ("$r", s.RootPath), ("$d", s.DefaultDocument),
        ("$e", s.IsEnabled ? 1 : 0), ("$l", s.AllowDirectoryListing ? 1 : 0), ("$c", ToDb(s.CreatedAt)));

    public override bool Update(Site s) => Execute(
        "UPDATE sites SET name=$n, host_name=$h, root_path=$r, default_document=$d, is_enabled=$e, allow_listing=$l WHERE id=$id",
        ("$n", s.Name), ("$h", s.HostName.ToLowerInvariant()), ("$r", s.RootPath), ("$d", s.DefaultDocument),
        ("$e", s.IsEnabled ? 1 : 0), ("$l", s.AllowDirectoryListing ? 1 : 0), ("$id", s.Id)) > 0;

    public Site? FindByHost(string host)
    {
        host = host.Split(':')[0].ToLowerInvariant();
        return QueryList("SELECT * FROM sites WHERE is_enabled = 1 AND host_name IN ($h, '*') " +
                         "ORDER BY CASE host_name WHEN '*' THEN 1 ELSE 0 END LIMIT 1", ("$h", host)).FirstOrDefault();
    }
}

public sealed class SqliteRedirectRuleRepository(SqliteDatabase db)
    : SqliteRepositoryBase<RedirectRule, int>(db), IRedirectRuleRepository
{
    protected override string Table => "redirect_rules";

    protected override RedirectRule Map(SqliteDataReader r) => new()
    {
        Id = r.GetInt32(r.GetOrdinal("id")),
        SiteId = r.GetInt32(r.GetOrdinal("site_id")),
        FromPath = r.GetString(r.GetOrdinal("from_path")),
        ToUrl = r.GetString(r.GetOrdinal("to_url")),
        StatusCode = r.GetInt32(r.GetOrdinal("status_code")),
    };

    public override int Add(RedirectRule x) => x.Id = (int)Insert(
        "INSERT INTO redirect_rules(site_id, from_path, to_url, status_code) VALUES ($s, $f, $t, $c)",
        ("$s", x.SiteId), ("$f", x.FromPath), ("$t", x.ToUrl), ("$c", x.StatusCode));

    public override bool Update(RedirectRule x) => Execute(
        "UPDATE redirect_rules SET site_id=$s, from_path=$f, to_url=$t, status_code=$c WHERE id=$id",
        ("$s", x.SiteId), ("$f", x.FromPath), ("$t", x.ToUrl), ("$c", x.StatusCode), ("$id", x.Id)) > 0;

    public IReadOnlyList<RedirectRule> GetBySite(int siteId) =>
        QueryList("SELECT * FROM redirect_rules WHERE site_id = $s ORDER BY from_path", ("$s", siteId));

    public RedirectRule? Find(int siteId, string path) =>
        QueryList("SELECT * FROM redirect_rules WHERE site_id = $s AND from_path = $p", ("$s", siteId), ("$p", path))
            .FirstOrDefault();
}

public sealed class SqliteRequestLogRepository(SqliteDatabase db)
    : SqliteRepositoryBase<RequestLogEntry, long>(db), IRequestLogRepository
{
    protected override string Table => "request_log";

    protected override RequestLogEntry Map(SqliteDataReader r) => new()
    {
        Id = r.GetInt64(r.GetOrdinal("id")),
        Timestamp = FromDb(r.GetString(r.GetOrdinal("timestamp"))),
        SiteId = r.IsDBNull(r.GetOrdinal("site_id")) ? null : r.GetInt32(r.GetOrdinal("site_id")),
        Method = r.GetString(r.GetOrdinal("method")),
        Path = r.GetString(r.GetOrdinal("path")),
        Query = Str(r, "query"),
        StatusCode = r.GetInt32(r.GetOrdinal("status_code")),
        BytesSent = r.GetInt64(r.GetOrdinal("bytes_sent")),
        DurationMs = r.GetDouble(r.GetOrdinal("duration_ms")),
        ClientAddress = r.GetString(r.GetOrdinal("client_address")),
        UserAgent = Str(r, "user_agent"),
        Handler = r.GetString(r.GetOrdinal("handler")),
    };

    public override long Add(RequestLogEntry e) => e.Id = Insert(
        "INSERT INTO request_log(timestamp, site_id, method, path, query, status_code, bytes_sent, duration_ms, " +
        "client_address, user_agent, handler) VALUES ($t, $s, $m, $p, $q, $c, $b, $d, $a, $u, $h)",
        ("$t", ToDb(e.Timestamp)), ("$s", e.SiteId), ("$m", e.Method), ("$p", e.Path), ("$q", e.Query),
        ("$c", e.StatusCode), ("$b", e.BytesSent), ("$d", e.DurationMs), ("$a", e.ClientAddress),
        ("$u", e.UserAgent), ("$h", e.Handler));

    public override bool Update(RequestLogEntry e) => Execute(
        "UPDATE request_log SET status_code=$c, bytes_sent=$b, duration_ms=$d, handler=$h WHERE id=$id",
        ("$c", e.StatusCode), ("$b", e.BytesSent), ("$d", e.DurationMs), ("$h", e.Handler), ("$id", e.Id)) > 0;

    public IReadOnlyList<RequestLogEntry> Query(RequestLogFilter f)
    {
        var (where, args) = Where(f.From, f.To);
        if (f.SiteId is { } site) { where.Add("site_id = $site"); args.Add(("$site", site)); }
        if (f.StatusCode is { } code) { where.Add("status_code = $code"); args.Add(("$code", code)); }
        if (!string.IsNullOrWhiteSpace(f.Method)) { where.Add("method = $m"); args.Add(("$m", f.Method.ToUpperInvariant())); }
        if (!string.IsNullOrWhiteSpace(f.PathContains)) { where.Add("path LIKE $p"); args.Add(("$p", $"%{f.PathContains}%")); }
        if (!string.IsNullOrWhiteSpace(f.ExcludeHandler)) { where.Add("handler <> $xh"); args.Add(("$xh", f.ExcludeHandler)); }
        args.Add(("$lim", Math.Clamp(f.Limit, 1, 10_000)));
        return QueryList($"SELECT * FROM request_log {Sql(where)} ORDER BY id DESC LIMIT $lim", args.ToArray());
    }

    public RequestStatistics GetStatistics(DateTime? from = null, DateTime? to = null)
    {
        var (where, args) = Where(from, to);
        var w = Sql(where);
        var a = args.ToArray();
        using var c = Db.Open();
        long total = 0, bytes = 0; double avg = 0, max = 0;
        using (var cmd = Command(c, $"SELECT COUNT(*), IFNULL(SUM(bytes_sent),0), IFNULL(AVG(duration_ms),0), " +
                                    $"IFNULL(MAX(duration_ms),0) FROM request_log {w}", a))
        using (var r = cmd.ExecuteReader())
        {
            r.Read();
            (total, bytes, avg, max) = (r.GetInt64(0), r.GetInt64(1), r.GetDouble(2), r.GetDouble(3));
        }
        return new RequestStatistics
        {
            TotalRequests = total, TotalBytes = bytes, AverageDurationMs = avg, MaxDurationMs = max,
            ByStatus = Group(c, $"SELECT status_code, COUNT(*) FROM request_log {w} GROUP BY status_code ORDER BY 1", a,
                             r => r.GetInt32(0)),
            ByMethod = Group(c, $"SELECT method, COUNT(*) FROM request_log {w} GROUP BY method ORDER BY 2 DESC", a,
                             r => r.GetString(0)),
            TopPaths = Group(c, $"SELECT path, COUNT(*) FROM request_log {w} GROUP BY path ORDER BY 2 DESC, 1 LIMIT 10", a,
                             r => r.GetString(0)).Select(p => (p.Key, p.Value)).ToList(),
        };
    }

    public int DeleteOlderThan(DateTime moment) =>
        Execute("DELETE FROM request_log WHERE timestamp < $t", ("$t", ToDb(moment)));

    private static (List<string>, List<(string, object?)>) Where(DateTime? from, DateTime? to)
    {
        var where = new List<string>();
        var args = new List<(string, object?)>();
        if (from is { } f) { where.Add("timestamp >= $from"); args.Add(("$from", ToDb(f))); }
        if (to is { } t) { where.Add("timestamp <= $to"); args.Add(("$to", ToDb(t))); }
        return (where, args);
    }

    private static string Sql(List<string> where) => where.Count == 0 ? "" : "WHERE " + string.Join(" AND ", where);

    private static Dictionary<TKey2, long> Group<TKey2>(SqliteConnection c, string sql, (string, object?)[] args,
                                                       Func<SqliteDataReader, TKey2> key) where TKey2 : notnull
    {
        using var cmd = Command(c, sql, args);
        using var r = cmd.ExecuteReader();
        var d = new Dictionary<TKey2, long>();
        while (r.Read()) d[key(r)] = r.GetInt64(1);
        return d;
    }
}

public sealed class SqlitePeerRepository(SqliteDatabase db) : SqliteRepositoryBase<PeerNode, int>(db), IPeerRepository
{
    protected override string Table => "peers";

    protected override PeerNode Map(SqliteDataReader r) => new()
    {
        Id = r.GetInt32(r.GetOrdinal("id")),
        Address = r.GetString(r.GetOrdinal("address")),
        Port = r.GetInt32(r.GetOrdinal("port")),
        NodeName = Str(r, "node_name"),
        LastSeen = Str(r, "last_seen") is { } s ? FromDb(s) : null,
        IsActive = r.GetInt64(r.GetOrdinal("is_active")) != 0,
    };

    public override int Add(PeerNode p) => p.Id = (int)Insert(
        "INSERT INTO peers(address, port, node_name, last_seen, is_active) VALUES ($a, $p, $n, $l, $i)",
        ("$a", p.Address), ("$p", p.Port), ("$n", p.NodeName), ("$l", p.LastSeen is { } t ? ToDb(t) : null),
        ("$i", p.IsActive ? 1 : 0));

    public override bool Update(PeerNode p) => Execute(
        "UPDATE peers SET address=$a, port=$p, node_name=$n, last_seen=$l, is_active=$i WHERE id=$id",
        ("$a", p.Address), ("$p", p.Port), ("$n", p.NodeName), ("$l", p.LastSeen is { } t ? ToDb(t) : null),
        ("$i", p.IsActive ? 1 : 0), ("$id", p.Id)) > 0;

    public PeerNode? Find(string address, int port) =>
        QueryList("SELECT * FROM peers WHERE address = $a AND port = $p", ("$a", address), ("$p", port)).FirstOrDefault();
}

public sealed class SqliteUserRepository(SqliteDatabase db) : SqliteRepositoryBase<AdminUser, int>(db), IUserRepository
{
    protected override string Table => "users";

    protected override AdminUser Map(SqliteDataReader r) => new()
    {
        Id = r.GetInt32(r.GetOrdinal("id")),
        Login = r.GetString(r.GetOrdinal("login")),
        PasswordHash = r.GetString(r.GetOrdinal("password_hash")),
        Role = Enum.Parse<UserRole>(r.GetString(r.GetOrdinal("role"))),
        IsActive = r.GetInt64(r.GetOrdinal("is_active")) != 0,
        CreatedAt = FromDb(r.GetString(r.GetOrdinal("created_at"))),
        LastLoginAt = Str(r, "last_login_at") is { } t ? FromDb(t) : null,
    };

    public override int Add(AdminUser u) => u.Id = (int)Insert(
        "INSERT INTO users(login, password_hash, role, is_active, created_at, last_login_at) VALUES ($l, $p, $r, $a, $c, $t)",
        ("$l", u.Login), ("$p", u.PasswordHash), ("$r", u.Role.ToString()), ("$a", u.IsActive ? 1 : 0),
        ("$c", ToDb(u.CreatedAt)), ("$t", u.LastLoginAt is { } t ? ToDb(t) : null));

    public override bool Update(AdminUser u) => Execute(
        "UPDATE users SET login=$l, password_hash=$p, role=$r, is_active=$a, last_login_at=$t WHERE id=$id",
        ("$l", u.Login), ("$p", u.PasswordHash), ("$r", u.Role.ToString()), ("$a", u.IsActive ? 1 : 0),
        ("$t", u.LastLoginAt is { } t ? ToDb(t) : null), ("$id", u.Id)) > 0;

    public AdminUser? FindByLogin(string login) =>
        QueryList("SELECT * FROM users WHERE login = $l", ("$l", login.Trim())).FirstOrDefault();

    public int Count()
    {
        using var c = Db.Open();
        using var cmd = Command(c, "SELECT COUNT(*) FROM users", []);
        return (int)(long)cmd.ExecuteScalar()!;
    }
}

public sealed class SqliteAccessRuleRepository(SqliteDatabase db)
    : SqliteRepositoryBase<AccessRule, int>(db), IAccessRuleRepository
{
    protected override string Table => "access_rules";

    protected override AccessRule Map(SqliteDataReader r) => new()
    {
        Id = r.GetInt32(r.GetOrdinal("id")),
        Pattern = r.GetString(r.GetOrdinal("pattern")),
        Action = Enum.Parse<AccessAction>(r.GetString(r.GetOrdinal("action"))),
        Priority = r.GetInt32(r.GetOrdinal("priority")),
        Comment = Str(r, "comment"),
        CreatedAt = FromDb(r.GetString(r.GetOrdinal("created_at"))),
    };

    public override int Add(AccessRule a) => a.Id = (int)Insert(
        "INSERT INTO access_rules(pattern, action, priority, comment, created_at) VALUES ($p, $a, $o, $c, $t)",
        ("$p", a.Pattern), ("$a", a.Action.ToString()), ("$o", a.Priority), ("$c", a.Comment), ("$t", ToDb(a.CreatedAt)));

    public override bool Update(AccessRule a) => Execute(
        "UPDATE access_rules SET pattern=$p, action=$a, priority=$o, comment=$c WHERE id=$id",
        ("$p", a.Pattern), ("$a", a.Action.ToString()), ("$o", a.Priority), ("$c", a.Comment), ("$id", a.Id)) > 0;

    public IReadOnlyList<AccessRule> GetOrdered() => QueryList("SELECT * FROM access_rules ORDER BY priority, id");
}

/// <summary>Усі SQLite-репозиторії сервера над однією БД (для застосунку і тестів).</summary>
public static class SqliteServices
{
    public static Core.Server.ServerServices Create(SqliteDatabase db) => new(
        new SqliteSiteRepository(db), new SqliteRedirectRuleRepository(db), new SqliteRequestLogRepository(db),
        new SqlitePeerRepository(db), new SqliteSettingsRepository(db), new SqliteUserRepository(db),
        new SqliteAccessRuleRepository(db));
}

public sealed class SqliteSettingsRepository(SqliteDatabase db) : ISettingsRepository
{
    public string? Get(string key)
    {
        using var c = db.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT value FROM settings WHERE key = $k";
        cmd.Parameters.AddWithValue("$k", key);
        return cmd.ExecuteScalar() as string;
    }

    public void Set(string key, string value)
    {
        using var c = db.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "INSERT INTO settings(key, value) VALUES ($k, $v) ON CONFLICT(key) DO UPDATE SET value = $v";
        cmd.Parameters.AddWithValue("$k", key);
        cmd.Parameters.AddWithValue("$v", value);
        cmd.ExecuteNonQuery();
    }

    public IReadOnlyDictionary<string, string> GetAll()
    {
        using var c = db.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT key, value FROM settings ORDER BY key";
        using var r = cmd.ExecuteReader();
        var d = new Dictionary<string, string>();
        while (r.Read()) d[r.GetString(0)] = r.GetString(1);
        return d;
    }
}
