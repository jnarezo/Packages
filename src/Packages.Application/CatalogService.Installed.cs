using Packages.Core;

namespace Packages.Application;

public sealed partial class CatalogService
{
    private sealed record InstalledInventory(CatalogSnapshot Snapshot, ILookup<string, Package> ById);

    private readonly Dictionary<string, InstalledInventory> installed = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Task<CatalogSnapshot>> installedReads = new(StringComparer.Ordinal);

    public event Action<CatalogSnapshot>? InstalledChanged;

    public bool IsInstalled(Package package)
    {
        lock (cacheLock)
            return installed.TryGetValue(package.Provider, out var inventory) &&
                inventory.ById[package.Id].Any(item => package.Provider == "Scoop" || SameSource(item.Source, package.Source));
    }

    private static bool SameSource(string first, string second) => first.Length == 0 || second.Length == 0 ||
        first.Equals(second, StringComparison.OrdinalIgnoreCase);

    private async Task ReadInstalledAsync(IPackageProvider provider, bool refresh, Action<CatalogSnapshot> publish,
        CancellationToken token)
    {
        CatalogSnapshot? cached;
        Task<CatalogSnapshot>? pending;
        lock (cacheLock)
        {
            cached = installed.GetValueOrDefault(provider.Id)?.Snapshot;
            pending = refresh || cached is null ? StartInstalledRead(provider) : installedReads.GetValueOrDefault(provider.Id);
        }
        token.ThrowIfCancellationRequested();
        if (cached is not null)
            publish(cached with { Cached = pending is not null });
        if (pending is not null)
            publish(await pending.WaitAsync(token).ConfigureAwait(false));
    }

    private Task<CatalogSnapshot> StartInstalledRead(IPackageProvider provider)
    {
        if (installedReads.TryGetValue(provider.Id, out var pending))
            return pending;
        var generation = generations.GetValueOrDefault(provider.Id);
        return installedReads[provider.Id] = Task.Run(async () =>
        {
            CatalogSnapshot snapshot;
            try
            {
                var available = await provider.IsAvailableAsync(CancellationToken.None).ConfigureAwait(false);
                var rows = available
                    ? await provider.ReadAsync(Catalog.Installed, "", CancellationToken.None).ConfigureAwait(false) : [];
                snapshot = new(provider.Id, rows, Available: available);
            }
            catch (Exception error)
            {
                snapshot = new(provider.Id, [], Error: error.Message);
            }

            lock (cacheLock)
            {
                if (generations.GetValueOrDefault(provider.Id) != generation)
                    return installed.GetValueOrDefault(provider.Id)?.Snapshot ?? snapshot;
                installedReads.Remove(provider.Id);
                if (snapshot.Error is null && snapshot.Available)
                    SetInventory(snapshot);
                else if (installed.TryGetValue(provider.Id, out var previous))
                    snapshot = snapshot with { Results = previous.Snapshot.Results, Cached = true };
            }
            InstalledChanged?.Invoke(snapshot);
            return snapshot;
        });
    }

    private void SetInventory(CatalogSnapshot snapshot) =>
        installed[snapshot.Provider] = new(snapshot, snapshot.Results.ToLookup(row => row.Id, StringComparer.OrdinalIgnoreCase));

    internal async Task ReconcileInstalledAsync(IPackageProvider provider, PackageAction action, Package package, bool succeeded)
    {
        CatalogSnapshot? optimistic = null;
        if (succeeded)
        {
            lock (cacheLock)
            {
                var inventory = installed.GetValueOrDefault(provider.Id);
                if (inventory is not null || action != PackageAction.Uninstall)
                {
                    var rows = inventory?.Snapshot.Results.ToList() ?? [];
                    var position = rows.FindIndex(row => row.Id.Equals(package.Id, StringComparison.OrdinalIgnoreCase) &&
                        SameSource(row.Source, package.Source) &&
                        (package.Provider != "Scoop" || row.Scope.Equals(
                            package.Scope.Length == 0 ? "User" : package.Scope, StringComparison.OrdinalIgnoreCase)));
                    if (action == PackageAction.Uninstall)
                    {
                        if (position >= 0)
                            rows.RemoveAt(position);
                    }
                    else
                    {
                        var existing = position >= 0 ? rows[position] : package;
                        var version = package.RequestedVersion ??
                            (action == PackageAction.Update && package.AvailableVersion.Length > 0 ? package.AvailableVersion : package.Version);
                        var installedPackage = existing with
                        {
                            Version = version, AvailableVersion = "", RequestedVersion = null,
                            RequestedArchitecture = null, RequestedScope = null,
                            Scope = package.Provider == "Scoop" && existing.Scope.Length == 0 ? "User" : existing.Scope
                        };
                        if (position >= 0)
                            rows[position] = installedPackage;
                        else
                            rows.Add(installedPackage);
                    }
                    optimistic = new(provider.Id, rows);
                    SetInventory(optimistic);
                }
            }
        }

        if (optimistic is not null)
            InstalledChanged?.Invoke(optimistic);

        Task<CatalogSnapshot> pending;
        lock (cacheLock)
            pending = StartInstalledRead(provider);
        await pending.ConfigureAwait(false);
    }
}
