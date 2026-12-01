using System.Globalization;
using HttpServer.Core.Repositories;
using Microsoft.Data.Sqlite;

namespace HttpServer.Data;

/// <summary>
/// Спільна частина SQLite-репозиторіїв: GetById / GetAll / Delete та допоміжні методи.
/// Похідний клас задає таблицю, відображення рядка в сутність і SQL для вставки та оновлення.
/// </summary>
public abstract class SqliteRepositoryBase<TEntity, TKey> : IRepository<TEntity, TKey>
{
    protected readonly SqliteDatabase Db;
    protected SqliteRepositoryBase(SqliteDatabase db) => Db = db;

    protected abstract string Table { get; }
    protected abstract TEntity Map(SqliteDataReader r);
    public abstract TKey Add(TEntity entity);
    public abstract bool Update(TEntity entity);

    public TEntity? GetById(TKey id) =>
        QueryList($"SELECT * FROM {Table} WHERE id = $id", ("$id", id)).FirstOrDefault();

    public IReadOnlyList<TEntity> GetAll() => QueryList($"SELECT * FROM {Table} ORDER BY id");

    public bool Delete(TKey id) => Execute($"DELETE FROM {Table} WHERE id = $id", ("$id", id)) > 0;

    // ---------------------------------------------------------------- допоміжні методи
    protected List<TEntity> QueryList(string sql, params (string Name, object? Value)[] args)
    {
        using var c = Db.Open();
        using var cmd = Command(c, sql, args);
        using var r = cmd.ExecuteReader();
        var list = new List<TEntity>();
        while (r.Read()) list.Add(Map(r));
        return list;
    }

    protected int Execute(string sql, params (string Name, object? Value)[] args)
    {
        using var c = Db.Open();
        using var cmd = Command(c, sql, args);
        return cmd.ExecuteNonQuery();
    }

    /// <summary>INSERT ... ; повертає id доданого рядка.</summary>
    protected long Insert(string sql, params (string Name, object? Value)[] args)
    {
        using var c = Db.Open();
        using var cmd = Command(c, sql + "; SELECT last_insert_rowid();", args);
        return (long)cmd.ExecuteScalar()!;
    }

    protected static SqliteCommand Command(SqliteConnection c, string sql, (string Name, object? Value)[] args)
    {
        var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return cmd;
    }

    // Дати зберігаються як текст ISO 8601 (UTC) – так їх можна порівнювати рядками в SQL.
    protected static string ToDb(DateTime t) => t.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
    protected static DateTime FromDb(string s) =>
        DateTime.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);
    protected static string? Str(SqliteDataReader r, string col) => r.IsDBNull(r.GetOrdinal(col)) ? null : r.GetString(r.GetOrdinal(col));
}
