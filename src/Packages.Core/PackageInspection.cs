namespace Packages.Core;

public enum InspectionTab { Overview, Versions, Installation, Dependencies, Security, Manifest }

public enum MetadataOrigin { PackageCatalog, PackageManifest, InstalledPackage, LocalFileSystem, CommunityRepository, UpstreamRepository, HttpResponse }

public sealed record InspectionField(string Label, string Value, MetadataOrigin Origin, DateTimeOffset RetrievedAt);

public sealed record InspectionLink(string Label, Uri Address);

public sealed record PackageInspection(
    IReadOnlyList<InspectionField> Fields,
    IReadOnlyList<InspectionLink> Links,
    string? Document = null,
    string? Directory = null,
    Uri? Icon = null)
{
    public static PackageInspection From(MetadataOrigin origin, IEnumerable<(string Label, string? Value)> values,
        string? document = null, string? directory = null, IEnumerable<(string Label, string? Address)>? links = null,
        string? icon = null)
    {
        var now = DateTimeOffset.UtcNow;
        return new(values.Where(value => !string.IsNullOrWhiteSpace(value.Value))
            .Select(value => new InspectionField(value.Label, value.Value!, origin, now)).ToArray(),
            links?.Select(link => (link.Label, Address: WebAddress(link.Address)))
                .Where(link => link.Address is not null)
                .Select(link => new InspectionLink(link.Label, link.Address!)).ToArray() ?? [],
            document, directory, WebAddress(icon));
    }

    public static Uri? WebAddress(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http" &&
        uri.UserInfo.Length == 0 ? uri : null;
}

public interface IPackageInspector
{
    Task<PackageInspection> InspectAsync(Package package, InspectionTab tab, CancellationToken cancellationToken);
}
