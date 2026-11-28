using Packages.Core;

namespace Packages.Application;

public sealed record CatalogSnapshot(string Provider, IReadOnlyList<Package> Results,
    bool Cached = false, bool Available = true, string? Error = null);

public sealed partial class CatalogService(IReadOnlyList<IPackageProvider> providers, IPackageCache cache)
{
    private readonly object cacheLock = new();
    private readonly Dictionary<string, long> generations = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Provider, string Query), CacheEntry> discoverCache = [];
    private readonly Dictionary<Package, Package> discoverSummaries = [];
    private const int MaxCachedResults = 250;
    private const int DiscoverBudget = 2_000;
    private static readonly TimeSpan UpdatesFreshness = TimeSpan.FromMinutes(30);

    public IReadOnlyList<IPackageProvider> Providers { get; } = providers;

    public Task ReadAsync(Catalog catalog, string query, string? providerFilter, bool refresh,
        Action<CatalogSnapshot> publish, CancellationToken cancellationToken) =>
        Task.WhenAll(Providers.Where(provider => providerFilter is null || provider.Id == providerFilter)
            .Select(provider => catalog == Catalog.Installed
                ? ReadInstalledAsync(provider, refresh, publish, cancellationToken)
                : Task.Run(() => ReadProviderAsync(provider, catalog, query, refresh, publish, cancellationToken), cancellationToken)));

    public Task InvalidateAsync(string provider) => Task.Run(() =>
    {
        lock (cacheLock)
        {
            generations[provider] = generations.GetValueOrDefault(provider) + 1;
            installedReads.Remove(provider);
            foreach (var key in discoverCache.Keys.Where(key => key.Provider == provider).ToArray())
                discoverCache.Remove(key);
            TrimDiscoverSummaries();
            TryCache(() => cache.Invalidate(provider));
        }
    });

    private async Task ReadProviderAsync(IPackageProvider provider, Catalog catalog, string query, bool refresh,
        Action<CatalogSnapshot> publish, CancellationToken cancellationToken)
    {
        var key = query.ToUpperInvariant();
        var searchKey = (provider.Id, key);
        var discover = catalog == Catalog.Discover;
        CacheEntry? entry = null;
        long generation;
        lock (cacheLock)
        {
            generation = generations.GetValueOrDefault(provider.Id);
            if (discover)
            {
                PruneDiscoverCache();
                discoverCache.TryGetValue(searchKey, out entry);
            }
            else if (catalog == Catalog.Updates)
                TryCache(() => entry = cache.Read(provider.Id, catalog, key));
        }

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (entry is not null)
            {
                var freshness = discover ? DiscoverFreshness(searchKey, entry) : UpdatesFreshness;
                var fresh = !refresh && DateTimeOffset.UtcNow - entry.SavedAt < freshness;
                publish(new(provider.Id, entry.Packages, Cached: !fresh));
                if (fresh)
                    return;
            }

            if (!await provider.IsAvailableAsync(cancellationToken).ConfigureAwait(false))
            {
                publish(new(provider.Id, entry?.Packages ?? [], Cached: entry is not null, Available: false));
                return;
            }

            var results = await provider.ReadAsync(catalog, query, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            lock (cacheLock)
            {
                if (generation == generations.GetValueOrDefault(provider.Id) && !cancellationToken.IsCancellationRequested)
                {
                    if (discover)
                        results = SaveDiscoverResults(searchKey, results);
                    else if (catalog == Catalog.Updates)
                        TryCache(() => cache.Write(provider.Id, catalog, key, results));
                }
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

    private void PruneDiscoverCache()
    {
        var now = DateTimeOffset.UtcNow;
        var count = discoverCache.Count;
        foreach (var (key, entry) in discoverCache)
        {
            if (now - entry.SavedAt >= TimeSpan.FromMinutes(5))
                discoverCache.Remove(key);
        }
        if (count != discoverCache.Count)
            TrimDiscoverSummaries();
    }

    private static TimeSpan DiscoverFreshness((string Provider, string Query) key, CacheEntry entry) =>
        TimeSpan.FromMinutes(entry.Packages.Count > 100 ? 1 : key.Provider == "Chocolatey" ? 3 : 2);

    private IReadOnlyList<Package> SaveDiscoverResults((string Provider, string Query) key, IReadOnlyList<Package> results)
    {
        discoverCache.Remove(key);
        if (results.Count > MaxCachedResults)
        {
            TrimDiscoverSummaries();
            return results;
        }

        PruneDiscoverCache();
        var total = discoverCache.Values.Sum(entry => Math.Max(1, entry.Packages.Count)) + Math.Max(1, results.Count);
        foreach (var oldest in discoverCache.OrderBy(entry => entry.Value.SavedAt).ToArray())
        {
            if (total <= DiscoverBudget)
                break;
            discoverCache.Remove(oldest.Key);
            total -= Math.Max(1, oldest.Value.Packages.Count);
        }
        var ordered = results.Select(package =>
        {
            if (!discoverSummaries.TryGetValue(package, out var summary))
                discoverSummaries.Add(package, summary = package);
            return summary;
        }).ToArray();
        discoverCache[key] = new(DateTimeOffset.UtcNow, ordered);
        TrimDiscoverSummaries();
        return ordered;
    }

    private void TrimDiscoverSummaries()
    {
        var retained = discoverCache.Values.SelectMany(entry => entry.Packages).ToHashSet();
        foreach (var summary in discoverSummaries.Keys)
            if (!retained.Contains(summary))
                discoverSummaries.Remove(summary);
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
