using System.Security.Cryptography;
using System.Text;
using Packages.Core;

namespace Packages.App;

public sealed partial class MainWindow
{
    private static readonly TimeSpan DetailsFreshness = TimeSpan.FromHours(24);
    private static readonly TimeSpan IconFreshness = TimeSpan.FromDays(7);
    private const long PackageFileBudget = 32 * 1024 * 1024;
    private static readonly SemaphoreSlim PackageFileLock = new(1, 1);
    private static string PackageCacheRoot => Path.Combine(DataFolder, "cache", "packages");

    private static string PackageCacheFolder(Package package)
    {
        var identity = $"{package.Provider.ToUpperInvariant()}\n{package.Source.ToUpperInvariant()}\n{package.Id.ToUpperInvariant()}";
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(identity));
        hash[6] = (byte)((hash[6] & 0x0F) | 0x80);
        hash[8] = (byte)((hash[8] & 0x3F) | 0x80);
        var id = new Guid(hash.AsSpan(0, 16), bigEndian: true);
        return Path.Combine(PackageCacheRoot, id.ToString("D"));
    }

    private static string CacheHash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private async Task<PackageInspection> ReadPackageInspectionAsync(IPackageInspector inspector, Package package,
        InspectionTab tab, bool catalogDetails, Func<PackageInspection, Task> showStale, CancellationToken token)
    {
        if (!catalogDetails && tab != InspectionTab.Manifest)
            return await Task.Run(() => inspector.InspectAsync(package, tab, token), token);

        var key = CacheHash(string.Join('\n', PackageCacheFolder(package), package.Version, package.AvailableVersion,
            package.RequestedVersion, package.Scope, package.RequestedScope, package.RequestedArchitecture, tab.ToString()));
        var manifestPath = Path.Combine(PackageCacheFolder(package), $"manifest-{key}.txt");
        async Task<(PackageInspection Details, DateTimeOffset SavedAt)?> ReadCachedAsync()
        {
            try
            {
                token.ThrowIfCancellationRequested();
                if (packageCache.ReadDetails(key) is not { } cached)
                    return null;
                if (tab != InspectionTab.Manifest)
                    return cached;
                if (File.Exists(manifestPath))
                {
                    var document = await File.ReadAllTextAsync(manifestPath, token).ConfigureAwait(false);
                    return (cached.Details with { Document = document }, cached.SavedAt);
                }
            }
            catch (Exception error) when (IsPackageCacheError(error))
            {
                System.Diagnostics.Debug.WriteLine(error);
            }
            return null;
        }

        var cached = await Task.Run(ReadCachedAsync, token);
        token.ThrowIfCancellationRequested();
        if (cached is { } stored && DateTimeOffset.UtcNow - stored.SavedAt < DetailsFreshness)
            return stored.Details;

        var refresh = Task.Run(() => RefreshPackageInspectionAsync(inspector, package, tab, key, manifestPath, token), token);
        if (cached is { } stale)
        {
            try
            {
                await showStale(stale.Details);
            }
            finally
            {
                await refresh;
            }
        }
        return await refresh;
    }

    private async Task<PackageInspection> RefreshPackageInspectionAsync(IPackageInspector inspector, Package package,
        InspectionTab tab, string key, string manifestPath, CancellationToken token)
    {
        var data = await inspector.InspectAsync(package, tab, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (data.Fields.Count == 0 && data.Links.Count == 0 && data.Icon is null &&
            string.IsNullOrWhiteSpace(data.Document) && data.Directory is null)
            return data;

        try
        {
            if (tab != InspectionTab.Manifest)
                packageCache.WriteDetails(key, data);
            else if (!string.IsNullOrWhiteSpace(data.Document) && Encoding.UTF8.GetByteCount(data.Document) <= 2_000_000)
            {
                await WritePackageCacheFileAsync(manifestPath, Encoding.UTF8.GetBytes(data.Document), token).ConfigureAwait(false);
                packageCache.WriteDetails(key, data with { Document = null });
            }
        }
        catch (Exception error) when (IsPackageCacheError(error))
        {
            System.Diagnostics.Debug.WriteLine(error);
        }
        return data;
    }

    private static bool IsPackageCacheError(Exception error) => error is IOException or UnauthorizedAccessException or
        System.Data.Common.DbException or System.Text.Json.JsonException;

    private static async Task WritePackageCacheFileAsync(string path, byte[] bytes, CancellationToken token)
    {
        await PackageFileLock.WaitAsync(token).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                await File.WriteAllBytesAsync(temporary, bytes, token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                File.Move(temporary, path, overwrite: true);
            }
            finally
            {
                File.Delete(temporary);
            }
            TrimPackageCacheFiles(path);
        }
        finally
        {
            PackageFileLock.Release();
        }
    }

    private static void TrimPackageCacheFiles(string savedPath)
    {
        try
        {
            var options = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 1,
                AttributesToSkip = FileAttributes.ReparsePoint };
            var files = new DirectoryInfo(PackageCacheRoot).EnumerateFiles("*", options)
                .Where(file => file.Extension is ".img" or ".txt")
                .OrderByDescending(file => file.FullName.Equals(savedPath, StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(file => file.LastWriteTimeUtc);
            var retained = 0L;
            var oldest = DateTime.UtcNow.AddDays(-30);
            foreach (var file in files)
            {
                var length = file.Length;
                if (file.LastWriteTimeUtc < oldest || retained + length > PackageFileBudget)
                    file.Delete();
                else
                    retained += length;
            }
        }
        catch (Exception error) when (IsPackageCacheError(error))
        {
            System.Diagnostics.Debug.WriteLine(error);
        }
    }

    private async Task RemoveLegacyCatalogCacheAsync()
    {
        try
        {
            await Task.Run(packageCache.RemoveLegacySnapshots);
        }
        catch (Exception error) when (IsPackageCacheError(error))
        {
            System.Diagnostics.Debug.WriteLine(error);
        }
    }
}
