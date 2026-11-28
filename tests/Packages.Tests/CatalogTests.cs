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
            cache.Write("Scoop", Catalog.Updates, "GIT", [package]);
            cache.Write("WinGet", Catalog.Updates, "GIT", []);
            Assert.Equal(package, Assert.Single(cache.Read("Scoop", Catalog.Updates, "GIT")!.Packages));
            Assert.Null(cache.Read("Scoop", Catalog.Updates, "VLC"));
            cache.Write("Scoop", Catalog.Discover, "GIT", [package]);
            cache.Write("Scoop", Catalog.Installed, "", [package]);
            Assert.Null(cache.Read("Scoop", Catalog.Discover, "GIT"));
            Assert.Null(cache.Read("Scoop", Catalog.Installed, ""));

            var details = PackageInspection.From(MetadataOrigin.PackageCatalog, [("Description", "Git")]);
            cache.WriteDetails("git", details);
            Assert.Equal(Assert.Single(details.Fields), Assert.Single(cache.ReadDetails("git")!.Value.Details.Fields));

            cache.Invalidate("Scoop");
            Assert.Null(cache.Read("Scoop", Catalog.Updates, "GIT"));
            Assert.Empty(cache.Read("WinGet", Catalog.Updates, "GIT")!.Packages);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            File.Delete(path);
        }
    }

    [Fact]
    public async Task CatalogCachesOnlyUpdatesOnDiskAndPublishesStaleResultsFirst()
    {
        var installedPackage = new Package("Test", "git", "Git", "2.0");
        var provider = new TestProvider
        {
            Results = (section, _) => section == Catalog.Installed ? [installedPackage] : []
        };
        var persisted = new TestCache();
        var service = new CatalogService([provider], persisted);
        var snapshots = new List<CatalogSnapshot>();

        Task ReadAsync(Catalog section, string query = "", bool refresh = false) =>
            service.ReadAsync(section, query, null, refresh, snapshots.Add, CancellationToken.None);

        await ReadAsync(Catalog.Installed);
        Assert.True(service.IsInstalled(installedPackage));
        snapshots.Clear();
        await ReadAsync(Catalog.Installed);
        Assert.Equal(installedPackage, Assert.Single(Assert.Single(snapshots).Results));
        Assert.Equal(1, provider.Reads);
        await ReadAsync(Catalog.Installed, refresh: true);
        await ReadAsync(Catalog.Discover, "git");
        await ReadAsync(Catalog.Discover, "GIT");
        Assert.Equal(3, provider.Reads);
        Assert.Equal(0, persisted.Reads);
        Assert.Equal(0, persisted.Writes);

        snapshots.Clear();
        await ReadAsync(Catalog.Discover, "git", refresh: true);
        Assert.Collection(snapshots, stale => Assert.True(stale.Cached), fresh => Assert.False(fresh.Cached));

        snapshots.Clear();
        persisted.Entry = new(DateTimeOffset.UtcNow.AddMinutes(-31), []);
        await ReadAsync(Catalog.Updates);
        Assert.Collection(snapshots, stale => Assert.True(stale.Cached), fresh => Assert.False(fresh.Cached));
        Assert.Equal(1, persisted.Writes);

        snapshots.Clear();
        await ReadAsync(Catalog.Updates);
        Assert.False(Assert.Single(snapshots).Cached);
        Assert.Equal(5, provider.Reads);
        Assert.Equal(1, persisted.Writes);
    }

    [Fact]
    public async Task DiscoverReusesSummariesAndPreservesEachQueryOrder()
    {
        var first = new Package("Test", "first", "First", "1");
        var second = new Package("Test", "second", "Second", "2");
        var provider = new TestProvider
        {
            Results = (_, query) => query == "one" ? [first, second] : [second with { }, first with { }]
        };
        var service = new CatalogService([provider], new TestCache());
        var snapshots = new List<CatalogSnapshot>();
        await service.ReadAsync(Catalog.Discover, "one", null, false, snapshots.Add, CancellationToken.None);
        await service.ReadAsync(Catalog.Discover, "two", null, false, snapshots.Add, CancellationToken.None);
        Assert.Same(snapshots[0].Results[0], snapshots[1].Results[1]);
        Assert.Same(snapshots[0].Results[1], snapshots[1].Results[0]);
    }

    [Fact]
    public async Task QueueCanCancelRunningPackageCommand()
    {
        var provider = new TestProvider { CommandArguments = ["/d", "/c", "ping -n 30 127.0.0.1 >nul"] };
        var queue = new OperationQueue(new ProcessRunner(), new CatalogService([provider], new TestCache()));
        var running = new TaskCompletionSource<PackageOperation>(TaskCreationOptions.RunContinuationsAsynchronously);
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        queue.Changed += operation =>
        {
            if (operation.State == TaskState.Running)
                running.TrySetResult(operation);
            if (operation.State == TaskState.Cancelled)
                completed.TrySetResult();
        };
        var task = queue.Enqueue(PackageAction.Install, new Package(provider.Id, "sample", "sample", "1"));
        Assert.NotNull(task);
        try
        {
            await running.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await Task.Delay(150);
            queue.Cancel(task);
            await completed.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(task.CancellationRequested);
            Assert.False(queue.HasWork);
        }
        finally
        {
            queue.Cancel(task);
            File.Delete(task.LogPath);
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
        public int Reads { get; private set; }
        public Func<Catalog, string, IReadOnlyList<Package>> Results { get; init; } = (_, _) => [];
        public string[] CommandArguments { get; init; } = ["/d", "/c", "echo", "test operation output"];
        public string Id => "Test";
        public Task<bool> IsAvailableAsync(CancellationToken cancellationToken) => Task.FromResult(true);
        public Task<IReadOnlyList<Package>> ReadAsync(Catalog catalog, string query, CancellationToken cancellationToken)
        {
            Reads++;
            return Task.FromResult(Results(catalog, query));
        }

        public Command CreateOperation(PackageAction action, Package package) =>
            new(Path.Combine(Environment.SystemDirectory, "cmd.exe"), CommandArguments);
    }

    private sealed class TestCache : IPackageCache
    {
        public CacheEntry? Entry { get; set; }
        public int Reads { get; private set; }
        public int Writes { get; private set; }
        public CacheEntry? Read(string provider, Catalog catalog, string query)
        {
            Reads++;
            return Entry;
        }
        public void Write(string provider, Catalog catalog, string query, IReadOnlyList<Package> packages)
        {
            Writes++;
            Entry = new(DateTimeOffset.UtcNow, packages);
        }
        public void Invalidate(string provider) { }
    }
}
