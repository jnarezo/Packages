using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;
using Packages.Core;

namespace Packages.Infrastructure;

public sealed class SqlitePackageCache(string path) : IPackageCache
{
    static SqlitePackageCache() => SQLitePCL.raw.SetProvider(new SQLitePCL.SQLite3Provider_winsqlite3());

    public CacheEntry? Read(string provider, Catalog catalog, string query)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        SetKey(command, provider, catalog, query);
        command.CommandText = """
            SELECT saved, payload FROM snapshots
            WHERE provider = $provider AND catalog = $catalog AND query = $query
            """;
        using var reader = command.ExecuteReader();
        if (!reader.Read())
            return null;
        var packages = JsonSerializer.Deserialize(reader.GetString(1), CacheJson.Default.PackageArray);
        return packages is null ? null : new(DateTimeOffset.FromUnixTimeSeconds(reader.GetInt64(0)), packages);
    }

    public void Write(string provider, Catalog catalog, string query, IReadOnlyList<Package> packages)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        SetKey(command, provider, catalog, query);
        command.Parameters.AddWithValue("$saved", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        command.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(packages.ToArray(), CacheJson.Default.PackageArray));
        command.CommandText = """
            INSERT INTO snapshots(provider, catalog, query, saved, payload)
            VALUES ($provider, $catalog, $query, $saved, $payload)
            ON CONFLICT(provider, catalog, query) DO UPDATE SET saved = $saved, payload = $payload;
            DELETE FROM snapshots WHERE rowid IN
                (SELECT rowid FROM snapshots WHERE catalog = 0 ORDER BY saved DESC, rowid DESC LIMIT -1 OFFSET 240);
            """;
        command.ExecuteNonQuery();
        transaction.Commit();
    }

    public void Invalidate(string provider)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.Parameters.AddWithValue("$provider", provider);
        command.CommandText = "DELETE FROM snapshots WHERE provider = $provider";
        command.ExecuteNonQuery();
    }

    private SqliteConnection Open()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            DefaultTimeout = 2
        }.ToString());
        try
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE IF NOT EXISTS snapshots (
                    provider TEXT NOT NULL,
                    catalog INTEGER NOT NULL,
                    query TEXT NOT NULL,
                    saved INTEGER NOT NULL,
                    payload TEXT NOT NULL,
                    PRIMARY KEY(provider, catalog, query)
                )
                """;
            command.ExecuteNonQuery();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private static void SetKey(SqliteCommand command, string provider, Catalog catalog, string query)
    {
        command.Parameters.AddWithValue("$provider", provider);
        command.Parameters.AddWithValue("$catalog", (int)catalog);
        command.Parameters.AddWithValue("$query", query);
    }
}

[JsonSerializable(typeof(Package[]))]
internal sealed partial class CacheJson : JsonSerializerContext;
