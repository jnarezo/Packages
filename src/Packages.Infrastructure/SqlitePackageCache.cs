using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;
using Packages.Core;

namespace Packages.Infrastructure;

public sealed partial class SqlitePackageCache(string path) : IPackageCache
{
    static SqlitePackageCache() => SQLitePCL.raw.SetProvider(new SQLitePCL.SQLite3Provider_winsqlite3());
    private readonly object schemaLock = new();
    private bool initialized;

    public CacheEntry? Read(string provider, Catalog catalog, string query)
    {
        if (catalog != Catalog.Updates)
            return null;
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
        if (catalog != Catalog.Updates)
            return;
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

    public void RemoveLegacySnapshots()
    {
        if (File.Exists(path))
            Open().Dispose();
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
            lock (schemaLock)
            {
                if (initialized)
                    return connection;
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
                command.CommandText = """
                    CREATE TABLE IF NOT EXISTS package_details (
                        key TEXT PRIMARY KEY,
                        saved INTEGER NOT NULL,
                        accessed INTEGER NOT NULL,
                        payload TEXT NOT NULL
                    )
                    """;
                command.ExecuteNonQuery();
                command.CommandText = "DELETE FROM snapshots WHERE catalog IN (0, 1)";
                if (command.ExecuteNonQuery() > 0)
                {
                    command.CommandText = "VACUUM";
                    command.ExecuteNonQuery();
                }
                initialized = true;
            }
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
[JsonSerializable(typeof(PackageInspection))]
internal sealed partial class CacheJson : JsonSerializerContext;
