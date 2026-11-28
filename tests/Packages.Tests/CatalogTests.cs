using Microsoft.Data.Sqlite;
using Packages.Application;
using Packages.Core;
using Packages.Infrastructure;
using Packages.Platform.Windows;
using Packages.Providers.Chocolatey;
using Packages.Providers.Scoop;
using Packages.Providers.WinGet;
using Xunit;

namespace Packages.Tests;

public sealed class CatalogTests
{
    [Fact]
    public void WinGetReadsNewlineDelimitedSourceExports()
    {
        const string output = """
            {"Name":"winget","Arg":"https://cdn.winget.microsoft.com/cache","Type":"Microsoft.PreIndexed.Package"}
            {"Name":"example","Arg":"https://example.org/api","Type":"Microsoft.Rest"}
            """;
        var sources = WinGetProvider.ParseSources(output);
        Assert.Equal(2, sources.Count);
        Assert.Equal(new PackageSource("example", "https://example.org/api", "Microsoft.Rest"), sources[1]);
    }

    [Fact]
    public void ChocolateyReadsDisabledSourceFlag()
    {
        const string output = """
            chocolatey|https://community.chocolatey.org/api/v2/|False|||0|False|False|False
            local|C:\Packages|True|||0|False|False|False
            """;
        var sources = ChocolateyProvider.ParseSources(output);
        Assert.Equal(2, sources.Count);
        Assert.True(sources[0].Enabled);
        Assert.False(sources[1].Enabled);
    }

    [Fact]
    public void WinGetSearchKeepsSourceWhenMatchColumnIsOmitted()
    {
        const string output = """
            Name      Id                  Version    Source
            ------------------------------------------------
            PowerToys Microsoft.PowerToys 0.102.3101 winget
            """;

        var package = Assert.Single(WinGetProvider.ParseTable(output, Catalog.Discover));
        Assert.Equal("Microsoft.PowerToys", package.Id);
        Assert.Equal("winget", package.Source);
        Assert.Equal("0.102.3101", package.Version);
    }

    [Theory]
    [InlineData(@"MSIX\Example", "", WinGetProvider.Unmanaged, false)]
    [InlineData(@"ARP\Example", "", WinGetProvider.Unmanaged, false)]
    [InlineData(@"ARP\Example", "winget", "WinGet", true)]
    [InlineData("Vendor.Example", "", "WinGet", true)]
    public void WinGetClassifiesUnmatchedInstalledPrograms(string id, string source, string provider, bool canManage)
    {
        var output = $"""
            Name      Id                  Version    Source
            ------------------------------------------------
            {"Example",-10}{id,-20}{"1.0",-11}{source}
            """;

        var package = Assert.Single(WinGetProvider.ParseTable(output, Catalog.Installed));
        Assert.Equal(provider, package.Provider);
        Assert.Equal(canManage, package.CanManage);
        Assert.Equal(source, package.Source);
        Assert.Empty(package.AvailableVersion);
    }

    [Fact]
    public void WinGetDisablesOperationsForTruncatedIds()
    {
        const string output = """
            Name            Id              Version Available Source
            -----------------------------------------------------------
            Example Utility Vendor.Utility… 1.0     2.0       winget
            1 upgrade available.
            """;

        var package = Assert.Single(WinGetProvider.ParseTable(output, Catalog.Updates));
        Assert.False(package.CanManage);
        Assert.Equal("2.0", package.AvailableVersion);
    }

    [Fact]
    public void ChocolateyOutdatedDropsPinnedEntries()
    {
        const string output = """
            example|1.0|2.0|false
            pinned-example|1.1|1.2|true
            Chocolatey has determined 2 package(s) are outdated.
            """;

        var package = Assert.Single(ChocolateyProvider.Parse(output, Catalog.Updates));
        Assert.Equal("example", package.Id);
        Assert.Equal("2.0", package.AvailableVersion);
    }

    [Fact]
    public void SqliteSeparatesProvidersAndQueries()
    {
        var path = Path.Combine(Path.GetTempPath(), $"Packages-tests-{Guid.NewGuid():N}.db");
        try
        {
            var cache = new SqlitePackageCache(path);
            var package = new Package("Scoop", "git", "git", "2.0", "main");
            cache.Write("Scoop", Catalog.Discover, "GIT", [package]);
            cache.Write("WinGet", Catalog.Discover, "GIT", []);
            Assert.Equal(package, Assert.Single(cache.Read("Scoop", Catalog.Discover, "GIT")!.Packages));
            Assert.Null(cache.Read("Scoop", Catalog.Discover, "VLC"));

            cache.Invalidate("Scoop");
            Assert.Null(cache.Read("Scoop", Catalog.Discover, "GIT"));
            Assert.Empty(cache.Read("WinGet", Catalog.Discover, "GIT")!.Packages);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            File.Delete(path);
        }
    }

    [Fact]
    public async Task QueueRunsACommandAndRecordsItsOutput()
    {
        var runner = new ProcessRunner();
        var provider = new TestProvider();
        var queue = new OperationQueue(runner, new CatalogService([provider], new TestCache()));
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        queue.Changed += operation =>
        {
            if (operation.State is TaskState.Succeeded or TaskState.Failed)
                completed.TrySetResult();
        };

        var task = queue.Enqueue(PackageAction.Install, new Package(provider.Id, "sample", "sample", "1"));
        Assert.NotNull(task);
        try
        {
            await completed.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(TaskState.Succeeded, task.State);
            Assert.Contains("test operation output", task.Log);
            Assert.Contains("Exit code 0", await File.ReadAllTextAsync(task.LogPath));
            Assert.False(queue.HasWork);
        }
        finally
        {
            File.Delete(task.LogPath);
        }
    }

    private sealed class TestProvider : IPackageProvider
    {
        public string Id => "Test";
        public Task<bool> IsAvailableAsync(CancellationToken cancellationToken) => Task.FromResult(true);
        public Task<IReadOnlyList<Package>> ReadAsync(Catalog catalog, string query, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Package>>([]);

        public Command CreateOperation(PackageAction action, Package package) =>
            new(Path.Combine(Environment.SystemDirectory, "cmd.exe"), ["/d", "/c", "echo", "test operation output"]);
    }

    private sealed class TestCache : IPackageCache
    {
        public CacheEntry? Read(string provider, Catalog catalog, string query) => null;
        public void Write(string provider, Catalog catalog, string query, IReadOnlyList<Package> packages) { }
        public void Invalidate(string provider) { }
    }
}
