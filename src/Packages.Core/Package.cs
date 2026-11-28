namespace Packages.Core;

public enum Catalog { Discover, Installed, Updates }
public enum PackageAction { Install, Update, Uninstall }
public enum TaskState { Queued, Running, Succeeded, Failed, Cancelled }

public sealed record Package(
    string Provider, string Id, string Name, string Version,
    string Source = "", string AvailableVersion = "", string Scope = "", bool CanManage = true)
{
    public string? RequestedVersion { get; init; }
    public string? RequestedArchitecture { get; init; }
    public string? RequestedScope { get; init; }
}

public sealed record Command(string File, IReadOnlyList<string> Arguments, string? ElevationLog = null,
    string? Label = null, bool RunElevated = false)
{
    public string Display => Label ?? "& " + string.Join(" ", new[] { File }.Concat(Arguments).Select(QuoteForPowerShell));

    private static string QuoteForPowerShell(string value) => "'" + value.Replace("'", "''") + "'";
}

public sealed record CommandResult(int ExitCode, string Output, string Error)
{
    public string Diagnostics => string.Join(Environment.NewLine, new[] { Error.Trim(), Output.Trim() }
        .Where(value => value.Length != 0));
}

public interface IPackageProvider
{
    string Id { get; }
    Task<bool> IsAvailableAsync(CancellationToken cancellationToken);
    Task<IReadOnlyList<Package>> ReadAsync(Catalog catalog, string query, CancellationToken cancellationToken);
    Command CreateOperation(PackageAction action, Package package);
    bool IsSuccessfulOperation(int exitCode) => exitCode == 0;
}

public sealed record CacheEntry(DateTimeOffset SavedAt, IReadOnlyList<Package> Packages);

public interface IPackageCache
{
    CacheEntry? Read(string provider, Catalog catalog, string query);
    void Write(string provider, Catalog catalog, string query, IReadOnlyList<Package> packages);
    void Invalidate(string provider);
}
