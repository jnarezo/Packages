using Packages.Core;
using Packages.Platform.Windows;
using Packages.Providers.Chocolatey;
using Packages.Providers.Scoop;
using Packages.Providers.WinGet;
using Xunit;

namespace Packages.Tests;

public sealed class ProviderSmokeTests
{
    [Fact]
    public async Task ChocolateyReadsTheCommunityCatalog()
    {
        if (Environment.GetEnvironmentVariable("PACKAGES_LIVE_CHOCOLATEY") != "1")
            return;
        var provider = new ChocolateyProvider(new ProcessRunner());
        Assert.NotEmpty(await provider.GetSourcesAsync(CancellationToken.None));
        var packages = await provider.ReadAsync(Catalog.Discover, "7zip", CancellationToken.None);
        var package = Assert.Single(packages, package => package.Id == "7zip");
        var details = await provider.InspectAsync(package, InspectionTab.Overview, CancellationToken.None);
        Assert.Contains(details.Fields, field => field.Label == "Description" && field.Origin == MetadataOrigin.CommunityRepository);
        await provider.ReadAsync(Catalog.Installed, "", CancellationToken.None);
        await provider.ReadAsync(Catalog.Updates, "", CancellationToken.None);
    }

    [Fact]
    public async Task WinGetFindsPowerToys()
    {
        if (Environment.GetEnvironmentVariable("PACKAGES_LIVE_TESTS") != "1")
            return;
        var provider = new WinGetProvider(new ProcessRunner());
        Assert.NotEmpty(await provider.GetSourcesAsync(CancellationToken.None));
        var packages = await provider.ReadAsync(Catalog.Discover, "Microsoft.PowerToys", CancellationToken.None);
        var package = Assert.Single(packages, package => package.Id == "Microsoft.PowerToys" && package.Source == "winget");
        var versions = await provider.InspectAsync(package, InspectionTab.Versions, CancellationToken.None);
        Assert.Contains(versions.Fields, field => field.Value == package.Version);
        var details = await provider.InspectAsync(package, InspectionTab.Overview, CancellationToken.None);
        Assert.Contains(details.Fields, field => field.Label == "Publisher" && field.Value.Contains("Microsoft", StringComparison.Ordinal));
        await provider.ReadAsync(Catalog.Installed, "", CancellationToken.None);
        await provider.ReadAsync(Catalog.Updates, "", CancellationToken.None);
    }

    [Fact]
    public async Task ScoopReadsLocalCatalog()
    {
        if (Environment.GetEnvironmentVariable("PACKAGES_LIVE_TESTS") != "1")
            return;
        var provider = new ScoopProvider(new ProcessRunner());
        Assert.Contains(await provider.GetSourcesAsync(CancellationToken.None), source => source.Name == "main");
        var packages = await provider.ReadAsync(Catalog.Discover, "7zip", CancellationToken.None);
        var package = Assert.Single(packages, package => package.Id == "7zip" && package.Source == "main");
        var details = await provider.InspectAsync(package, InspectionTab.Manifest, CancellationToken.None);
        Assert.NotNull(details.Document);
        Assert.Contains(package.Version, details.Document, StringComparison.Ordinal);
        await provider.ReadAsync(Catalog.Installed, "", CancellationToken.None);
        await provider.ReadAsync(Catalog.Updates, "", CancellationToken.None);
    }
}
