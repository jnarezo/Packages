using System.Text.RegularExpressions;
using Packages.Core;
using Packages.Platform.Windows;

namespace Packages.Providers.Chocolatey;

public sealed partial class ChocolateyProvider(ProcessRunner runner) : IPackageSourceProvider
{
    public string Id => "Chocolatey";

    private static string? Executable
    {
        get
        {
            var root = Environment.GetEnvironmentVariable("ChocolateyInstall", EnvironmentVariableTarget.Machine)
                ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "chocolatey");
            var file = Path.Combine(root, "bin", "choco.exe");
            return Path.IsPathFullyQualified(file) && File.Exists(file) ? file : null;
        }
    }

    public Task<bool> IsAvailableAsync(CancellationToken cancellationToken) =>
        Task.FromResult(Executable is not null);

    public async Task<IReadOnlyList<Package>> ReadAsync(Catalog catalog, string query, CancellationToken cancellationToken)
    {
        var file = Executable ?? throw new InvalidOperationException("Chocolatey is unavailable.");
        string[] args;
        if (catalog == Catalog.Discover)
        {
            // The CLI treats a leading dash as an option even when it is a single argument.
            if (query.StartsWith('-'))
                return [];
            args = ["search", query, "--limit-output", "--page-size=75", "--no-progress"];
        }
        else if (catalog == Catalog.Updates)
            args = ["outdated", "--limit-output", "--ignore-pinned", "--no-progress"];
        else
        {
            var version = await runner.QueryAsync(new(file, ["--version"]), cancellationToken).ConfigureAwait(false);
            if (version.ExitCode != 0)
                throw new InvalidOperationException(version.Diagnostics);
            args = version.Output.TrimStart().StartsWith("1.", StringComparison.Ordinal)
                ? ["list", "--local-only", "--limit-output"]
                : ["list", "--limit-output"];
        }

        var result = await runner.QueryAsync(new(file, args), cancellationToken).ConfigureAwait(false);
        if (result.ExitCode == 2)
            return [];
        if (result.ExitCode != 0 && !(catalog == Catalog.Updates && result.ExitCode == 100))
            throw new InvalidOperationException(result.Diagnostics);
        return Parse(result.Output, catalog);
    }

    public static IReadOnlyList<Package> Parse(string output, Catalog catalog)
    {
        var packages = new List<Package>();
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var cells = line.Trim().Split('|');
            if (cells.Length < 2 || !NamePattern().IsMatch(cells[0]) || cells[1].Length == 0)
                continue;
            if (catalog == Catalog.Updates && (cells.Length < 3 || cells[2].Length == 0 ||
                (cells.Length >= 4 && cells[3].Equals("true", StringComparison.OrdinalIgnoreCase))))
                continue;
            packages.Add(new("Chocolatey", cells[0], cells[0], cells[1],
                AvailableVersion: catalog == Catalog.Updates ? cells[2] : ""));
        }
        return packages;
    }

    public Command CreateOperation(PackageAction action, Package package)
    {
        if (!package.CanManage || !NamePattern().IsMatch(package.Id))
            throw new ArgumentException("Chocolatey did not return a usable package ID.", nameof(package));

        var verb = action switch { PackageAction.Install => "install", PackageAction.Update => "upgrade", _ => "uninstall" };
        var log = OperationLogs.NewPath();
        var args = new List<string> { verb, package.Id, "--yes", "--no-progress", $"--log-file={log}" };
        if (action == PackageAction.Install && package.RequestedVersion is { Length: > 0 } version)
            args.Add($"--version={version}");
        return new(Executable ?? throw new InvalidOperationException("Chocolatey is unavailable."), args, log);
    }

    public bool IsSuccessfulOperation(int exitCode) => exitCode is 0 or 1641 or 3010;

    [GeneratedRegex(@"\A[A-Za-z0-9_][A-Za-z0-9_.-]*\z")]
    private static partial Regex NamePattern();
}
