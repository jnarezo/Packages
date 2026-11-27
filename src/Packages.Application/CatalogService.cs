using Packages.Core;

namespace Packages.Application;

public sealed record CatalogSnapshot(string Provider, IReadOnlyList<Package> Results,
    bool Cached = false, bool Available = true, string? Error = null);

public sealed class CatalogService(IReadOnlyList<IPackageProvider> providers, IPackageCache cache)
{
    private readonly object cacheLock = new();
    private readonly Dictionary<string, long> generations = new(StringComparer.Ordinal);

    public IReadOnlyList<IPackageProvider> Providers { get; } = providers;

    public Task ReadAsync(Catalog catalog, string query, string? providerFilter, bool refresh,
        Action<CatalogSnapshot> publish, CancellationToken cancellationToken) =>
        Task.WhenAll(Providers.Where(provider => providerFilter is null || provider.Id == providerFilter)
            .Select(provider => Task.Run(() => ReadProviderAsync(provider, catalog, query, refresh, publish, cancellationToken), cancellationToken)));

    public Task InvalidateAsync(string provider) => Task.Run(() =>
    {
        lock (cacheLock)
        {
            generations[provider] = generations.GetValueOrDefault(provider) + 1;
            TryCache(() => cache.Invalidate(provider));
        }
    });

    private async Task ReadProviderAsync(IPackageProvider provider, Catalog catalog, string query, bool refresh,
        Action<CatalogSnapshot> publish, CancellationToken cancellationToken)
    {
        var key = query.ToUpperInvariant();
        CacheEntry? entry = null;
        long generation;
        lock (cacheLock)
        {
            generation = generations.GetValueOrDefault(provider.Id);
            TryCache(() => entry = cache.Read(provider.Id, catalog, key));
        }

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!await provider.IsAvailableAsync(cancellationToken).ConfigureAwait(false))
            {
                publish(new(provider.Id, [], Available: false));
                return;
            }

            if (entry is not null)
            {
                var fresh = !refresh && DateTimeOffset.UtcNow - entry.SavedAt <
                    (catalog == Catalog.Discover ? TimeSpan.FromMinutes(15) : TimeSpan.FromMinutes(2));
                publish(new(provider.Id, entry.Packages, Cached: !fresh));
                if (fresh)
                    return;
            }

            var results = await provider.ReadAsync(catalog, query, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            lock (cacheLock)
            {
                if (generation == generations.GetValueOrDefault(provider.Id))
                    TryCache(() => cache.Write(provider.Id, catalog, key, results));
            }
            publish(new(provider.Id, results));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error)
        {
            var detail = string.IsNullOrWhiteSpace(error.Message) ? "The command failed." : error.Message.Trim();
            publish(new(provider.Id, entry?.Packages ?? [], Cached: entry is not null, Error: detail));
        }
    }

    private static void TryCache(Action action)
    {
        try { action(); }
        catch (Exception error) when (error is System.Data.Common.DbException or IOException or
            UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            System.Diagnostics.Debug.WriteLine(error);
        }
    }
}
