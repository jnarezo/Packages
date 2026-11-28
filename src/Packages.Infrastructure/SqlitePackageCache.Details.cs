using System.Text;
using System.Text.Json;
using Packages.Core;

namespace Packages.Infrastructure;

public sealed partial class SqlitePackageCache
{
    private static readonly TimeSpan DetailsRetention = TimeSpan.FromDays(7);
    private const int DetailsBudget = 8 * 1024 * 1024;

    public (PackageInspection Details, DateTimeOffset SavedAt)? ReadDetails(string key)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        var now = DateTimeOffset.UtcNow;
        command.CommandText = "SELECT payload, saved FROM package_details WHERE key = $key AND saved > $expired";
        command.Parameters.AddWithValue("$key", key);
        command.Parameters.AddWithValue("$now", now.ToUnixTimeSeconds());
        command.Parameters.AddWithValue("$expired", (now - DetailsRetention).ToUnixTimeSeconds());
        string payload;
        DateTimeOffset saved;
        using (var reader = command.ExecuteReader())
        {
            if (!reader.Read())
                return null;
            payload = reader.GetString(0);
            saved = DateTimeOffset.FromUnixTimeSeconds(reader.GetInt64(1));
        }
        command.CommandText = "UPDATE package_details SET accessed = $now WHERE key = $key AND saved > $expired";
        command.ExecuteNonQuery();
        return JsonSerializer.Deserialize(payload, CacheJson.Default.PackageInspection) is { } details ? (details, saved) : null;
    }

    public void WriteDetails(string key, PackageInspection details)
    {
        var payload = JsonSerializer.Serialize(details, CacheJson.Default.PackageInspection);
        if (Encoding.UTF8.GetByteCount(payload) > 256 * 1024)
            return;
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        var now = DateTimeOffset.UtcNow;
        command.CommandText = """
            INSERT INTO package_details(key, saved, accessed, payload)
            VALUES ($key, $now, $now, $payload)
            ON CONFLICT(key) DO UPDATE SET saved = $now, accessed = $now, payload = $payload;
            DELETE FROM package_details WHERE saved <= $expired;
            DELETE FROM package_details WHERE key IN (
                SELECT key FROM (
                    SELECT key, row_number() OVER ordering AS position,
                        sum(length(CAST(payload AS BLOB))) OVER ordering AS bytes
                    FROM package_details
                    WINDOW ordering AS (ORDER BY accessed DESC, rowid DESC)
                ) WHERE position > 500 OR bytes > $budget
            );
            """;
        command.Parameters.AddWithValue("$key", key);
        command.Parameters.AddWithValue("$now", now.ToUnixTimeSeconds());
        command.Parameters.AddWithValue("$payload", payload);
        command.Parameters.AddWithValue("$expired", (now - DetailsRetention).ToUnixTimeSeconds());
        command.Parameters.AddWithValue("$budget", DetailsBudget);
        command.ExecuteNonQuery();
        transaction.Commit();
    }
}
