namespace Packages.Core;

public enum SourceAction { Add, Remove, Update, Enable, Disable }

public sealed record PackageSource(string Name, string Location, string Detail = "", bool Enabled = true)
{
    public string Description => string.Join("  ·  ", new[] { Location, Detail, Enabled ? "" : "Disabled" }
        .Where(value => value.Length != 0));
    public override string ToString() => Name;
}

public interface IPackageSourceProvider : IPackageProvider
{
    IReadOnlyList<SourceAction> SourceActions { get; }
    Task<IReadOnlyList<PackageSource>> GetSourcesAsync(CancellationToken cancellationToken);
    Task ChangeSourceAsync(SourceAction action, PackageSource source, CancellationToken cancellationToken);
}

public static class SourceValidation
{
    public static void Validate(PackageSource source, bool adding, bool locationRequired = true)
    {
        if (string.IsNullOrWhiteSpace(source.Name) || source.Name.StartsWith('-') || source.Name.Any(char.IsControl))
            throw new ArgumentException("Enter a valid source name.");
        if (!adding || (!locationRequired && source.Location.Length == 0))
            return;

        if (source.Location.Any(char.IsControl) ||
            !(Path.IsPathFullyQualified(source.Location) ||
              (Uri.TryCreate(source.Location, UriKind.Absolute, out var uri) &&
               uri.Scheme is "http" or "https" && string.IsNullOrEmpty(uri.UserInfo))))
            throw new ArgumentException("Enter an HTTP or HTTPS URL or a full filesystem path.");
    }

    public static void CheckResult(CommandResult result, string manager)
    {
        if (result.ExitCode != 0)
            throw new InvalidOperationException(result.Diagnostics.Length > 0
                ? result.Diagnostics : $"{manager} returned exit code 0x{result.ExitCode:X8}.");
    }
}
