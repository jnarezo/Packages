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
        Assert.Contains(packages, package => package.Id == "7zip");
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
        Assert.Contains(packages, package => package.Id == "Microsoft.PowerToys" && package.Source == "winget");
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
        Assert.Contains(packages, package => package.Id == "7zip" && package.Source == "main");
        await provider.ReadAsync(Catalog.Installed, "", CancellationToken.None);
        await provider.ReadAsync(Catalog.Updates, "", CancellationToken.None);
    }
}
