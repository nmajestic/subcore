using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Subcore.Core;

internal static class SqliteSchemaHelper
{
    public static SqliteConnection Open(string dbPath, bool readOnly = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dbPath);

        if (!readOnly)
        {
            var parentDir = Path.GetDirectoryName(dbPath);
            if (!string.IsNullOrEmpty(parentDir))
                Directory.CreateDirectory(parentDir);
        }

        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWriteCreate,
            Pooling = false
        };

        var conn = new SqliteConnection(builder.ToString());
        conn.Open();

        if (!readOnly)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "PRAGMA journal_mode = WAL; PRAGMA synchronous = NORMAL; PRAGMA temp_store = MEMORY;";
            cmd.ExecuteNonQuery();
        }

        return conn;
    }

    public static void Initialize(SqliteConnection conn, string schemaDdl, int schemaVersion)
    {
        ArgumentNullException.ThrowIfNull(conn);

        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = schemaDdl;
            cmd.ExecuteNonQuery();
        }

        SetMeta(conn, "schema_version", schemaVersion.ToString(CultureInfo.InvariantCulture));
    }

    public static void SetMeta(SqliteConnection conn, string key, string value)
    {
        ArgumentNullException.ThrowIfNull(conn);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(value);

        using var cmd = conn.CreateCommand();
        cmd.CommandText = "INSERT OR REPLACE INTO meta (key, value) VALUES ($key, $value);";
        cmd.Parameters.AddWithValue("$key", key);
        cmd.Parameters.AddWithValue("$value", value);
        cmd.ExecuteNonQuery();
    }

    public static string? GetMeta(SqliteConnection conn, string key)
    {
        ArgumentNullException.ThrowIfNull(conn);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT value FROM meta WHERE key = $key;";
        cmd.Parameters.AddWithValue("$key", key);
        return cmd.ExecuteScalar() as string;
    }
}
