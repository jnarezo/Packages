using Packages.Core;

namespace Packages.Providers.WinGet;

public sealed partial class WinGetProvider : IPackageInspector
{
    private static readonly HttpClient ManifestClient = new() { Timeout = TimeSpan.FromSeconds(15) };

    public async Task<PackageInspection> InspectAsync(Package package, InspectionTab tab, CancellationToken cancellationToken)
    {
        if (!package.CanManage || !IsFullIdentifier(package.Id))
            return PackageInspection.From(MetadataOrigin.PackageCatalog, []);

        var version = package.RequestedVersion ?? (package.AvailableVersion.Length > 0 ? package.AvailableVersion : package.Version);
        if (tab == InspectionTab.Manifest)
        {
            if (!package.Source.Equals("winget", StringComparison.OrdinalIgnoreCase) || !IsFullIdentifier(version))
                return PackageInspection.From(MetadataOrigin.PackageManifest, []);
            var id = package.Id;
            var parts = id.Split('.');
            if (parts.Any(part => part.Length == 0 || part.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not ('-' or '_'))) ||
                version is "." or ".." || version.IndexOfAny(['/', '\\', '?', '#', '%']) >= 0)
                return PackageInspection.From(MetadataOrigin.PackageManifest, []);
            var path = $"manifests/{char.ToLowerInvariant(id[0])}/{string.Join("/", parts)}/{Uri.EscapeDataString(version)}";
            var repository = $"https://github.com/microsoft/winget-pkgs/tree/master/{path}";
            var documents = new List<string>();
            foreach (var suffix in new[] { "", ".installer", ".locale.en-US" })
            {
                var file = id + suffix + ".yaml";
                using var response = await ManifestClient.GetAsync(
                    $"https://raw.githubusercontent.com/microsoft/winget-pkgs/master/{path}/{file}", cancellationToken).ConfigureAwait(false);
                if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
                    continue;
                response.EnsureSuccessStatusCode();
                documents.Add($"# {file}\n" + await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
            }
            return PackageInspection.From(MetadataOrigin.PackageManifest, [], string.Join("\n\n", documents),
                links: [("WinGet manifest directory", repository)]);
        }

        var args = new List<string> { "show", "--id", package.Id, "--exact", "--disable-interactivity" };
        if (IsFullIdentifier(package.Source))
            args.AddRange(["--source", package.Source]);
        if (tab == InspectionTab.Versions)
            args.Add("--versions");
        else if (IsFullIdentifier(version))
            args.AddRange(["--version", version]);
        if (tab != InspectionTab.Versions && package.RequestedArchitecture is { } architecture)
            args.AddRange(["--architecture", architecture]);
        if (tab != InspectionTab.Versions && package.RequestedScope is { } scope)
            args.AddRange(["--scope", scope]);
        var result = await runner.QueryAsync(new(Executable ?? throw new InvalidOperationException("WinGet is unavailable."), args),
            cancellationToken).ConfigureAwait(false);
        if (result.ExitCode != 0)
            throw new InvalidOperationException(result.Diagnostics);

        if (tab == InspectionTab.Versions)
        {
            var lines = result.Output.Split('\n').Select(line => line.Trim()).ToArray();
            var separator = Array.FindIndex(lines, line => line.Length > 0 && line.All(character => character == '-'));
            return PackageInspection.From(MetadataOrigin.PackageCatalog, separator < 0 ? [] :
                lines.Skip(separator + 1).Where(IsFullIdentifier).Select(line => ("Available version", (string?)line)));
        }

        var fields = ParseShow(result.Output);
        var installer = new[] { "Installer Type", "Installer Url", "Installer Locale", "Architecture",
            "Scope", "Installer Switches", "Release Date", "Offline Distribution Supported" };
        var security = new[] { "Installer SHA256", "Signature SHA256", "Elevation Requirement" };
        bool Matches(string label, string[] names) => names.Contains(label, StringComparer.OrdinalIgnoreCase);
        var links = fields.Where(field => PackageInspection.WebAddress(field.Value) is not null);
        return PackageInspection.From(MetadataOrigin.PackageCatalog, tab switch
        {
            InspectionTab.Installation => fields.Where(field => Matches(field.Label, installer)),
            InspectionTab.Security => fields.Where(field => Matches(field.Label, security)),
            InspectionTab.Dependencies => fields.Where(field => field.Label.Contains("dependenc", StringComparison.OrdinalIgnoreCase)),
            _ => fields.Where(field => (!Matches(field.Label, installer) ||
                Matches(field.Label, ["Installer Type", "Architecture"])) && !Matches(field.Label, security) &&
                PackageInspection.WebAddress(field.Value) is null)
        }, document: tab == InspectionTab.Installation ? result.Output.Trim() : null,
            links: tab == InspectionTab.Overview ? links : null);
    }

    private static List<(string Label, string? Value)> ParseShow(string output)
    {
        var fields = new List<(string, string?)>();
        foreach (var line in output.Split('\n'))
        {
            var cleaned = TerminalEscape().Replace(line, "");
            var value = cleaned.Trim();
            var colon = value.IndexOf(':');
            if (colon > 0 && !value[..colon].Contains('/') && value[colon..] != "://" &&
                !value.AsSpan(colon).StartsWith("://", StringComparison.Ordinal))
                fields.Add((value[..colon], value[(colon + 1)..].Trim()));
            else if (value.Length > 0 && fields.Count > 0 && char.IsWhiteSpace(cleaned[0]))
            {
                var field = fields[^1];
                fields[^1] = (field.Item1, (field.Item2 + "\n" + value).Trim());
            }
        }
        return fields;
    }
}
