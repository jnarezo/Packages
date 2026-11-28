using System.Text.Json;
using Packages.Core;

namespace Packages.Providers.Scoop;

public sealed partial class ScoopProvider : IPackageInspector
{
    public async Task<PackageInspection> InspectAsync(Package package, InspectionTab tab, CancellationToken cancellationToken)
    {
        if (!ValidName(package.Id))
            return PackageInspection.From(MetadataOrigin.PackageManifest, []);

        var userHome = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var shimRoot = Shim is { } shim ? Path.GetDirectoryName(Path.GetDirectoryName(shim)) : null;
        var configHome = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") ?? Path.Combine(userHome, ".config");
        var configFile = Path.Combine(configHome, "scoop", "config.json");
        if (shimRoot is not null && File.Exists(Path.Combine(shimRoot, "config.json")))
            configFile = Path.Combine(shimRoot, "config.json");
        using var config = File.Exists(configFile)
            ? JsonDocument.Parse(await File.ReadAllTextAsync(configFile, cancellationToken).ConfigureAwait(false)) : null;
        var root = Environment.GetEnvironmentVariable("SCOOP") ?? Value(config?.RootElement ?? default, "root_path")
            ?? shimRoot ?? Path.Combine(userHome, "scoop");
        var global = Environment.GetEnvironmentVariable("SCOOP_GLOBAL") ?? Value(config?.RootElement ?? default, "global_path")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "scoop");
        var installedRoot = package.Scope == "Global" ? global : root;
        var current = Path.Combine(installedRoot, "apps", package.Id, "current");
        var installed = package.Scope.Length == 0 ? null : new[] { "scoop-manifest.json", "manifest.json" }
            .Select(file => Path.Combine(current, file)).FirstOrDefault(File.Exists);
        var bucket = ValidName(package.Source) ? Path.Combine(root, "buckets", package.Source) : null;
        var available = bucket is null ? null : new[] { Path.Combine(bucket, "bucket"), bucket }
            .Select(folder => Path.Combine(folder, package.Id + ".json")).FirstOrDefault(File.Exists);

        if (tab == InspectionTab.Versions)
        {
            var versions = new List<(string, string?)>();
            if (available is not null)
            {
                using var manifest = JsonDocument.Parse(await File.ReadAllTextAsync(available, cancellationToken).ConfigureAwait(false));
                versions.Add(("Bucket version", Value(manifest.RootElement, "version")));
            }
            var result = PackageInspection.From(MetadataOrigin.PackageManifest, versions);
            var folder = Path.GetDirectoryName(current)!;
            if (installed is not null && Directory.Exists(folder))
            {
                var saved = Directory.EnumerateDirectories(folder).Select(Path.GetFileName)
                    .Where(name => !string.Equals(name, "current", StringComparison.OrdinalIgnoreCase));
                result = result with { Fields = [..result.Fields, ..PackageInspection.From(MetadataOrigin.LocalFileSystem,
                    saved.Select(name => ("Local version directory", name))).Fields] };
            }
            return result;
        }

        var file = installed ?? available;
        if (file is null)
            return PackageInspection.From(MetadataOrigin.PackageManifest, []);
        var raw = await File.ReadAllTextAsync(file, cancellationToken).ConfigureAwait(false);
        using var json = JsonDocument.Parse(raw);
        var data = json.RootElement;
        var origin = installed is null ? MetadataOrigin.PackageManifest : MetadataOrigin.InstalledPackage;
        IEnumerable<(string, string?)> Fields(JsonElement entry, params string[] keys) =>
            keys.Select(key => (key, Value(entry, key)));
        var architectures = Property(data, "architecture");
        var variants = architectures.ValueKind == JsonValueKind.Object ? architectures.EnumerateObject().ToArray() : [];
        return tab switch
        {
            InspectionTab.Overview => PackageInspection.From(origin,
                Fields(data, "description", "version", "license", "notes"),
                links: [("Homepage", Value(data, "homepage")), ("License", Value(Property(data, "license"), "url"))]),
            InspectionTab.Installation => PackageInspection.From(origin,
                Fields(data, "url", "bin", "shortcuts", "persist", "env_add_path", "env_set", "extract_dir", "installer")
                    .Concat(variants.SelectMany(variant => Fields(variant.Value, "url", "bin", "shortcuts", "env_set", "env_add_path", "installer")
                        .Select(field => ($"{variant.Name} · {field.Item1}", field.Item2)))),
                directory: installed is null ? null : current),
            InspectionTab.Dependencies => PackageInspection.From(origin,
                [("Required", string.Join("\n", DependencyNames(Property(data, "depends")))),
                 ("Suggested", SuggestedDependencies(Property(data, "suggest")))]),
            InspectionTab.Security => PackageInspection.From(origin,
                Fields(data, "hash", "pre_install", "post_install", "pre_uninstall", "post_uninstall", "installer", "uninstaller")
                    .Concat(variants.SelectMany(variant => Fields(variant.Value, "hash", "pre_install", "post_install",
                        "pre_uninstall", "post_uninstall", "installer", "uninstaller")
                        .Select(field => ($"{variant.Name} · {field.Item1}", field.Item2)))),
                directory: installed is null ? null : current),
            _ => PackageInspection.From(origin, [("Manifest file", file)], raw)
        };
    }

    private static IEnumerable<string> DependencyNames(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String when value.GetString() is { } name && !string.IsNullOrWhiteSpace(name) => [name],
        JsonValueKind.Array => value.EnumerateArray().Where(entry => entry.ValueKind == JsonValueKind.String)
            .Select(entry => entry.GetString()!).Where(name => !string.IsNullOrWhiteSpace(name)),
        _ => []
    };

    private static string? SuggestedDependencies(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object)
            return null;
        return string.Join("\n", value.EnumerateObject().Select(group => (group.Name, Names: DependencyNames(group.Value).ToArray()))
            .Where(group => group.Names.Length > 0)
            .Select(group => $"{group.Name}: {string.Join(", ", group.Names)}"));
    }

    private static JsonElement Property(JsonElement element, string key) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(key, out var value) ? value : default;

    private static string? Value(JsonElement element, string key)
    {
        var value = Property(element, key);
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Undefined or JsonValueKind.Null => null,
            _ => value.GetRawText()
        };
    }
}
