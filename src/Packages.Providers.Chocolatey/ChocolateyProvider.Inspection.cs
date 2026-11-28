using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;
using Packages.Core;

namespace Packages.Providers.Chocolatey;

public sealed partial class ChocolateyProvider : IPackageInspector
{
    private const string Community = "https://community.chocolatey.org";
    private static readonly HttpClient InspectionClient = new() { Timeout = TimeSpan.FromSeconds(20) };

    public async Task<PackageInspection> InspectAsync(Package package, InspectionTab tab, CancellationToken cancellationToken)
    {
        var file = Executable ?? throw new InvalidOperationException("Chocolatey is unavailable.");
        var root = Path.GetDirectoryName(Path.GetDirectoryName(file))!;
        if (!NamePattern().IsMatch(package.Id) || package.Id is "." or "..")
            return PackageInspection.From(MetadataOrigin.PackageCatalog, []);

        var folder = Path.Combine(root, "lib", package.Id);
        var manifest = Path.Combine(folder, package.Id + ".nuspec");
        var version = package.RequestedVersion ?? (package.AvailableVersion.Length == 0 ? package.Version : package.AvailableVersion);
        var local = File.Exists(manifest) && package.AvailableVersion.Length == 0 && package.Scope == "Installed";
        var page = $"{Community}/packages/{Uri.EscapeDataString(package.Id)}/{Uri.EscapeDataString(version)}";
        if (tab == InspectionTab.Versions)
        {
            var result = await runner.QueryAsync(new(file,
                ["search", package.Id, "--exact", "--all-versions", "--limit-output", "--no-progress"]), cancellationToken).ConfigureAwait(false);
            if (result.ExitCode is not (0 or 2))
                throw new InvalidOperationException(result.Diagnostics);
            return PackageInspection.From(MetadataOrigin.PackageCatalog, Parse(result.Output, Catalog.Discover)
                .Where(entry => entry.Id.Equals(package.Id, StringComparison.OrdinalIgnoreCase))
                .Select(entry => ("Available version", (string?)entry.Version)));
        }

        // The CLI result does not identify its feed when searching multiple configured sources.
        var sources = local ? [] : await GetSourcesAsync(cancellationToken).ConfigureAwait(false);
        var community = sources.Count(source => source.Enabled) == 1 && sources.Any(source => source.Enabled &&
            string.Equals(source.Location.TrimEnd('/'), Community + "/api/v2", StringComparison.OrdinalIgnoreCase));
        if (!local && !community)
            return PackageInspection.From(MetadataOrigin.PackageCatalog, []);

        var origin = local ? MetadataOrigin.InstalledPackage : MetadataOrigin.CommunityRepository;
        var verification = PackageInspection.From(origin, []);
        if ((tab is InspectionTab.Overview or InspectionTab.Security) && community)
        {
            var key = Uri.EscapeDataString($"Id='{package.Id}',Version='{version.Replace("'", "''")}'");
            using var response = await InspectionClient.GetAsync($"{Community}/api/v2/Packages({key})", cancellationToken).ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
            {
                var xml = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                using var feedReader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings
                {
                    DtdProcessing = DtdProcessing.Prohibit,
                    MaxCharactersInDocument = 2_000_000
                });
                var feed = XDocument.Load(feedReader);
                var properties = feed.Descendants().FirstOrDefault(element => element.Name.LocalName == "properties");
                if (properties is not null)
                {
                    string? FeedValue(string name) => properties.Elements().FirstOrDefault(element => element.Name.LocalName == name)?.Value;
                    if (tab == InspectionTab.Overview)
                        return PackageInspection.From(origin,
                        [("Title", FeedValue("Title")),
                         ("Authors", feed.Descendants().FirstOrDefault(element => element.Name.LocalName == "author")?
                            .Elements().FirstOrDefault(element => element.Name.LocalName == "name")?.Value),
                         ("Maintainers", FeedValue("Owners")),
                         ("Description", FeedValue("Description")), ("Tags", FeedValue("Tags")), ("Release notes", FeedValue("ReleaseNotes")),
                         ("Published", FeedValue("Published")), ("Total downloads", FeedValue("DownloadCount")),
                         ("Version downloads", FeedValue("VersionDownloadCount")), ("Package archive bytes", FeedValue("PackageSize"))],
                        links: [("Homepage", FeedValue("ProjectUrl")), ("License", FeedValue("LicenseUrl")),
                                ("Source code", FeedValue("ProjectSourceUrl")), ("Documentation", FeedValue("DocsUrl")),
                                ("Issues", FeedValue("BugTrackerUrl")), ("Community package", page)],
                        icon: FeedValue("IconUrl"));
                    verification = PackageInspection.From(origin,
                        [("Moderation status", FeedValue("PackageStatus")), ("Verification test status", FeedValue("PackageTestResultStatus")),
                         ("Validation status", FeedValue("PackageValidationResultStatus")), ("Scan status", FeedValue("PackageScanStatus")),
                         ("Scan flags", FeedValue("PackageScanFlagResult")), ("Package archive hash", FeedValue("PackageHash")),
                         ("Hash algorithm", FeedValue("PackageHashAlgorithm"))],
                        links: [("Verification test results", FeedValue("PackageTestResultUrl")), ("Community moderation and verification", page)]);
                }
            }
        }
        if (tab == InspectionTab.Installation)
            return PackageInspection.From(origin, [], directory: local ? folder : null,
                links: community ? [("Community package", page)] : null);

        if (tab == InspectionTab.Security)
        {
            var scripts = new List<string>();
            if (local)
            {
                foreach (var name in ScriptNames)
                {
                    var script = Path.Combine(folder, "tools", name);
                    if (File.Exists(script))
                        scripts.Add($"# {name}\n" + await File.ReadAllTextAsync(script, cancellationToken).ConfigureAwait(false));
                }
            }
            else
            {
                using var archive = await ReadArchiveAsync(package.Id, version, cancellationToken).ConfigureAwait(false);
                foreach (var name in ScriptNames)
                    if (archive.GetEntry("tools/" + name) is { } entry)
                        scripts.Add($"# {name}\n" + await ReadEntryAsync(entry, cancellationToken).ConfigureAwait(false));
            }
            return verification with { Document = string.Join("\n\n", scripts), Directory = local ? folder : null };
        }

        string raw;
        if (local)
            raw = await File.ReadAllTextAsync(manifest, cancellationToken).ConfigureAwait(false);
        else
        {
            using var archive = await ReadArchiveAsync(package.Id, version, cancellationToken).ConfigureAwait(false);
            var entry = archive.Entries.FirstOrDefault(entry => entry.FullName.Equals(package.Id + ".nuspec", StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidDataException("The archive has no package manifest.");
            raw = await ReadEntryAsync(entry, cancellationToken).ConfigureAwait(false);
        }

        if (tab == InspectionTab.Manifest)
            return PackageInspection.From(origin, [], raw);
        using var reader = XmlReader.Create(new StringReader(raw), new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            MaxCharactersInDocument = 2_000_000
        });
        var metadata = XDocument.Load(reader).Descendants().First(element => element.Name.LocalName == "metadata");
        string? Value(string key) => metadata.Elements().FirstOrDefault(element => element.Name.LocalName == key)?.Value;
        if (tab == InspectionTab.Dependencies)
            return PackageInspection.From(origin, metadata.Descendants().Where(element => element.Name.LocalName == "dependency")
                .Select(element => ((string?)element.Attribute("id") ?? "Dependency", (string?)((string?)element.Attribute("version") ?? "Any version"))));

        return PackageInspection.From(origin,
            [("Title", Value("title")), ("Authors", Value("authors")), ("Maintainers", Value("owners")),
             ("Description", Value("description")), ("Tags", Value("tags")), ("Release notes", Value("releaseNotes")),
             ("Copyright", Value("copyright"))],
            links: [("Homepage", Value("projectUrl")), ("License", Value("licenseUrl")), ("Source code", Value("projectSourceUrl")),
                    ("Issues", Value("bugTrackerUrl")), ("Community package", community ? page : null)],
            icon: Value("iconUrl"));
    }

    private static readonly string[] ScriptNames =
        ["chocolateyInstall.ps1", "chocolateyUninstall.ps1", "chocolateyBeforeModify.ps1", "VERIFICATION.txt"];

    private static async Task<ZipArchive> ReadArchiveAsync(string id, string version, CancellationToken cancellationToken)
    {
        using var response = await InspectionClient.GetAsync(
            $"{Community}/api/v2/package/{Uri.EscapeDataString(id)}/{Uri.EscapeDataString(version)}",
            HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        await using var input = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
        var buffer = new MemoryStream();
        try
        {
            var bytes = new byte[81920];
            int count;
            while ((count = await input.ReadAsync(bytes, timeout.Token).ConfigureAwait(false)) != 0)
            {
                if (buffer.Length + count > 32 * 1024 * 1024)
                    throw new InvalidDataException("The package archive exceeds the inspection limit.");
                buffer.Write(bytes, 0, count);
            }
            buffer.Position = 0;
            return new ZipArchive(buffer, ZipArchiveMode.Read);
        }
        catch
        {
            buffer.Dispose();
            throw;
        }
    }

    private static async Task<string> ReadEntryAsync(ZipArchiveEntry entry, CancellationToken cancellationToken)
    {
        if (entry.Length > 2_000_000)
            throw new InvalidDataException("The archive entry exceeds the inspection limit.");
        using var reader = new StreamReader(entry.Open());
        var buffer = new char[2_000_001];
        var count = await reader.ReadBlockAsync(buffer, cancellationToken).ConfigureAwait(false);
        if (count == buffer.Length)
            throw new InvalidDataException("The archive entry exceeds the inspection limit.");
        return new string(buffer, 0, count);
    }
}
