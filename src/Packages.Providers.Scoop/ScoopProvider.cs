using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Packages.Core;
using Packages.Platform.Windows;

namespace Packages.Providers.Scoop;

public sealed partial class ScoopProvider(ProcessRunner runner) : IPackageSourceProvider
{
    private const string Marker = "PACKAGES_JSON:";
    private static string PowerShell => Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
    private static string? Shim => ProcessRunner.FindOnPath("scoop.ps1");

    public string Id => "Scoop";

    public Task<bool> IsAvailableAsync(CancellationToken cancellationToken) =>
        Task.FromResult(Shim is not null && File.Exists(PowerShell));

    public async Task<IReadOnlyList<Package>> ReadAsync(Catalog catalog, string query, CancellationToken cancellationToken)
    {
        if (catalog == Catalog.Discover)
        {
            var found = await ReadRowsAsync($"search {Literal(Regex.Escape(query))}", cancellationToken).ConfigureAwait(false);
            return found.Where(row => ValidName(row.Name) && ValidName(row.Source))
                .Select(row => new Package(Id, row.Name!, row.Name!, row.Version ?? "", row.Source!))
                .ToArray();
        }

        var installed = (await ReadRowsAsync("list", cancellationToken).ConfigureAwait(false))
            .Where(row => ValidName(row.Name) && !HasInfo(row, "Install failed"))
            .ToArray();

        if (catalog == Catalog.Installed)
            return installed.Select(row => Installed(row)).ToArray();

        var updates = await ReadRowsAsync("status --local", cancellationToken).ConfigureAwait(false);
        var results = new List<Package>();
        foreach (var update in updates.Where(row => !string.IsNullOrEmpty(row.Latest) && !HasInfo(row, "Held package")))
        {
            var matches = installed.Where(row => string.Equals(row.Name, update.Name, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(row.Version, update.Installed, StringComparison.Ordinal) && !HasInfo(row, "Held package"))
                .Take(2).ToArray();
            if (matches.Length == 1)
                results.Add(Installed(matches[0], update.Latest!));
        }
        return results;
    }

    public Command CreateOperation(PackageAction action, Package package)
    {
        if (!package.CanManage || !ValidName(package.Id))
            throw new ArgumentException("Scoop did not return a usable package ID.", nameof(package));

        var target = action == PackageAction.Install && ValidName(package.Source)
            ? $"{package.Source}/{package.Id}" : package.Id;
        var verb = action switch { PackageAction.Install => "install", PackageAction.Update => "update", _ => "uninstall" };
        var scope = package.Scope == "Global" ? " --global" : "";
        var elevationLog = scope.Length != 0 ? OperationLogs.NewPath() : null;
        var invocation = $"& {Literal(Shim ?? throw new InvalidOperationException("Scoop is unavailable."))} {verb} {Literal(target)}{scope}";
        var script = elevationLog is null
            ? invocation
            : $"{invocation} *> {Literal(elevationLog)}" + Environment.NewLine + "exit $LASTEXITCODE";
        return Script(script, elevationLog, $"scoop {verb} {target}{scope}");
    }

    private Package Installed(ScoopRow row, string available = "") =>
        new(Id, row.Name!, row.Name!, row.Version ?? "", row.Source ?? "", available,
            HasInfo(row, "Global install") ? "Global" : "User");

    public IReadOnlyList<SourceAction> SourceActions { get; } = [SourceAction.Add, SourceAction.Remove];

    public async Task<IReadOnlyList<PackageSource>> GetSourcesAsync(CancellationToken cancellationToken) =>
        (await ReadRowsAsync("bucket list", cancellationToken).ConfigureAwait(false))
            .Where(row => !string.IsNullOrEmpty(row.Name))
            .Select(row => new PackageSource(row.Name!, row.Source ?? "")).ToArray();

    public async Task ChangeSourceAsync(SourceAction action, PackageSource source, CancellationToken cancellationToken)
    {
        if (!SourceActions.Contains(action))
            throw new ArgumentOutOfRangeException(nameof(action));
        SourceValidation.Validate(source, action == SourceAction.Add, locationRequired: false);
        if (!ValidName(source.Name) || source.Name.EndsWith('.'))
            throw new ArgumentException("Use a bucket name with letters, numbers, underscores, dots, plus signs, or hyphens.");
        var shim = Shim ?? throw new InvalidOperationException("Scoop is unavailable.");
        var verb = action == SourceAction.Add ? "add" : "rm";
        var location = action == SourceAction.Add && source.Location.Length != 0 ? " " + Literal(source.Location) : "";
        var result = await runner.QueryAsync(Script($"& {Literal(shim)} bucket {verb} {Literal(source.Name)}{location} 6>&1"), cancellationToken)
            .ConfigureAwait(false);
        SourceValidation.CheckResult(result, Id);
    }

    private async Task<ScoopRow[]> ReadRowsAsync(string invocation, CancellationToken cancellationToken)
    {
        var shim = Shim ?? throw new InvalidOperationException("Scoop is unavailable.");
        var script = $$"""
            $rows = @(& {{Literal(shim)}} {{invocation}} 6>$null 3>&1)
            $code = $LASTEXITCODE
            $items = @($rows | Where-Object { $_ -is [pscustomobject] } | Select-Object Name, Version, Source, Info, 'Installed Version', 'Latest Version')
            if ($code -eq 1 -and ($rows -match "No matches found|aren't any apps installed")) { $code = 0 }
            if ($code -ne 0) { $rows | Out-String | Write-Output; exit $code }
            '{{Marker}}' + (ConvertTo-Json -InputObject $items -Compress)
            exit 0
            """;
        var result = await runner.QueryAsync(Script(script), cancellationToken).ConfigureAwait(false);
        var json = result.Output.Split('\n').LastOrDefault(line => line.StartsWith(Marker, StringComparison.Ordinal));
        if (result.ExitCode != 0 || json is null)
            throw new InvalidOperationException(result.Diagnostics.Length == 0 ? "Scoop returned no structured response." : result.Diagnostics);
        return JsonSerializer.Deserialize(json[Marker.Length..], ScoopJson.Default.ScoopRowArray) ?? [];
    }

    private static Command Script(string code, string? log = null, string? display = null)
    {
        var script = "[Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false)" + Environment.NewLine +
            code + Environment.NewLine + "if ($null -ne $LASTEXITCODE) { exit $LASTEXITCODE }";
        return new(PowerShell, ["-NoLogo", "-NoProfile", "-NonInteractive", "-EncodedCommand",
            Convert.ToBase64String(Encoding.Unicode.GetBytes(script))], log, display);
    }

    private static bool HasInfo(ScoopRow row, string text) =>
        row.Info?.Contains(text, StringComparison.OrdinalIgnoreCase) == true;

    private static string Literal(string value) => "'" + value.Replace("'", "''") + "'";
    private static bool ValidName(string? value) => value is not null && NamePattern().IsMatch(value);

    [GeneratedRegex(@"\A[A-Za-z0-9_][A-Za-z0-9_.+-]*\z")]
    private static partial Regex NamePattern();
}

internal sealed record ScoopRow(
    string? Name, string? Version, string? Source, string? Info,
    [property: JsonPropertyName("Installed Version")] string? Installed,
    [property: JsonPropertyName("Latest Version")] string? Latest);

[JsonSerializable(typeof(ScoopRow[]))]
internal sealed partial class ScoopJson : JsonSerializerContext;
