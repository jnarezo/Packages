using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Packages.Application;
using Packages.Core;
using Packages.Infrastructure;
using Packages.Platform.Windows;
using Packages.Providers.Chocolatey;
using Packages.Providers.Scoop;
using Packages.Providers.WinGet;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Launcher = Windows.System.Launcher;

namespace Packages.App;

public sealed partial class MainWindow : Window
{
    private static readonly TimeSpan DiscoverDebounce = TimeSpan.FromMilliseconds(350);
    private readonly CatalogService catalog;
    private readonly OperationQueue queue;
    private readonly DispatcherQueueTimer taskTimer;
    private readonly Dictionary<string, CatalogSnapshot> snapshots = new(StringComparer.Ordinal);
    private CancellationTokenSource? read;
    private Catalog? section;
    private string discoverText = "";
    private bool loading;
    private bool switching;
    private bool ready;
    private bool closed;
    private bool dialogOpen;

    private PackageRow[] packageRows = [];
    private Package[] allUpdates = [];
    private readonly Dictionary<(string Provider, string Id, string Source, string Scope), TaskRow> latestTasks = [];
    private readonly Dictionary<PackageOperation, TaskRow> operationRows = [];

    public MainWindow()
    {
        var runner = new ProcessRunner();
        var cachePath = Path.Combine(DataFolder, "cache.db");
        catalog = new([new WinGetProvider(runner), new ScoopProvider(runner), new ChocolateyProvider(runner)],
            new SqlitePackageCache(cachePath));
        queue = new(runner, catalog);
        queue.Changed += OnOperationChanged;

        InitializeComponent();
        InitializeSettings();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleBar);
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "Packages.ico"));
        UpdateCaptionTheme();
        AppWindow.Resize(new(1120, 760));
        AppWindow.Closing += OnClosing;
        Closed += OnClosed;
        Root.SizeChanged += (_, args) => HeroIcon.Visibility = Show(args.NewSize.Width >= 760);

        taskTimer = DispatcherQueue.CreateTimer();
        taskTimer.Interval = TimeSpan.FromMilliseconds(350);
        taskTimer.Tick += (_, _) => RefreshTaskDetails();

        ProviderFilter.SelectedIndex = 0;
        ready = true;
        Navigation.SelectedItem = HomeItem;
        _ = RefreshProvidersAsync();
    }

    private async Task RefreshProvidersAsync()
    {
        foreach (var provider in catalog.Providers)
        {
            var status = provider.Id switch { "WinGet" => WinGetStatus, "Scoop" => ScoopStatus, _ => ChocolateyStatus };
            try
            {
                status.Text = await Task.Run(() => provider.IsAvailableAsync(CancellationToken.None))
                    ? "Available" : "Unavailable";
            }
            catch (Exception)
            {
                status.Text = "Unavailable";
            }
            var settingsStatus = provider.Id switch
            {
                "WinGet" => WinGetSettingsStatus,
                "Scoop" => ScoopSettingsStatus,
                _ => ChocolateySettingsStatus
            };
            settingsStatus.Text = status.Text;
        }
    }

    private void OnNavigationChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (!ready)
            return;
        var item = args.SelectedItem as NavigationViewItem;

        if (section == Catalog.Discover)
            discoverText = SearchBox.Text;

        read?.Cancel();
        snapshots.Clear();
        packageRows = [];
        PackageList.Items.Clear();
        switching = true;
        section = (item?.Tag as string) switch
        {
            "Discover" => Catalog.Discover,
            "Installed" => Catalog.Installed,
            "Updates" => Catalog.Updates,
            _ => null
        };
        HomePage.Visibility = Show(item == HomeItem);
        CatalogPage.Visibility = Show(section.HasValue);
        TasksPage.Visibility = Show(item == TasksItem);
        SettingsPage.Visibility = Show(args.IsSettingsSelected);
        if (!args.IsSettingsSelected && !changingSource)
            ShowSettingsOverview();
        if (item == TasksItem)
            RefreshTaskDetails();
        else
            taskTimer.Stop();

        if (section is { } page)
        {
            CatalogTitle.Text = page.ToString();
            CatalogSubtitle.Text = page switch
            {
                Catalog.Discover => "Search your package managers by name or ID.",
                Catalog.Installed => "View and remove software on this PC.",
                _ => "Find newer versions and queue updates."
            };
            SearchBox.PlaceholderText = page == Catalog.Discover ? "Search packages" : "Filter packages";
            SearchBox.Text = page == Catalog.Discover ? discoverText : "";
            if (page == Catalog.Discover)
                SearchBox.Focus(FocusState.Programmatic);
        }
        UpdateUnmanagedFilter();
        switching = false;
        if (section.HasValue)
            _ = ReadCatalogAsync();
    }

    private void OnBrowse(object sender, RoutedEventArgs args) => Navigation.SelectedItem = DiscoverItem;

    private void OnShortcut(object sender, RoutedEventArgs args)
    {
        if (sender is not Button { Tag: string query })
            return;
        switching = true;
        ProviderFilter.SelectedIndex = 0;
        switching = false;
        discoverText = query;
        Navigation.SelectedItem = DiscoverItem;
    }

    private void OnSearchChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (switching || section is null || args.Reason != AutoSuggestionBoxTextChangeReason.UserInput)
            return;
        if (section == Catalog.Discover)
            _ = ReadCatalogAsync(debounce: true);
        else
            RenderCatalog();
    }

    private void OnSearchSubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        if (section == Catalog.Discover)
            _ = ReadCatalogAsync();
    }

    private void OnProviderFilterChanged(object sender, SelectionChangedEventArgs args)
    {
        if (!ready || switching)
            return;
        if (section == Catalog.Updates)
            RenderCatalog();
        else if (section.HasValue)
            _ = ReadCatalogAsync();
    }

    private string? ProviderSelection => (ProviderFilter.SelectedItem as ComboBoxItem)?.Content as string;

    private void OnRefresh(object sender, RoutedEventArgs args) => _ = ReadCatalogAsync(refresh: true);

    private async Task ReadCatalogAsync(bool refresh = false, bool debounce = false)
    {
        if (section is not { } page)
            return;

        read?.Cancel();
        var request = new CancellationTokenSource();
        read = request;
        var cancellationToken = request.Token;
        var query = page == Catalog.Discover ? SearchBox.Text.Trim() : "";
        if (query.Length > 160)
            query = query[..160];
        var filter = page == Catalog.Updates || ProviderFilter.SelectedIndex <= 0 ? null : ProviderSelection;
        if (filter == WinGetProvider.Unmanaged)
            filter = "WinGet";
        snapshots.Clear();
        loading = page != Catalog.Discover || query.Length != 0;
        RenderCatalog();
        try
        {
            if (!loading)
                return;
            if (debounce)
                await Task.Delay(DiscoverDebounce, cancellationToken);

            await catalog.ReadAsync(page, query, filter, refresh,
                snapshot => DispatcherQueue.TryEnqueue(() =>
                {
                    if (closed || read != request || cancellationToken.IsCancellationRequested)
                        return;
                    snapshots[snapshot.Provider] = snapshot;
                    RenderCatalog();
                }), cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        finally
        {
            if (read == request)
            {
                read = null;
                loading = false;
                if (!closed)
                    RenderCatalog();
            }
            request.Dispose();
        }
    }

    private void RenderCatalog()
    {
        if (section is not { } page)
            return;

        var filter = page == Catalog.Discover ? "" : SearchBox.Text.Trim();
        var action = page switch
        {
            Catalog.Discover => PackageAction.Install,
            Catalog.Installed => PackageAction.Uninstall,
            _ => PackageAction.Update
        };
        var catalogPackages = catalog.Providers.SelectMany(provider =>
                snapshots.TryGetValue(provider.Id, out var snapshot) ? snapshot.Results : [])
            .Select(package => page == Catalog.Installed ? WinGetProvider.ClassifyInstalledPackage(package) : package)
            .Where(package => package.Provider == WinGetProvider.Unmanaged
                ? UnmanagedToggle.IsOn && (ProviderFilter.SelectedIndex <= 0 || ProviderSelection == WinGetProvider.Unmanaged)
                : ProviderSelection != WinGetProvider.Unmanaged)
            .DistinctBy(PackageIdentity);
        allUpdates = page == Catalog.Updates ? catalogPackages.Where(package => package.CanManage).ToArray() : [];
        var packages = catalogPackages
            .Where(package => page != Catalog.Updates || ProviderFilter.SelectedIndex <= 0 || package.Provider == ProviderSelection)
            .Where(package => filter.Length == 0 || package.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                package.Id.Contains(filter, StringComparison.OrdinalIgnoreCase));
        if (page == Catalog.Discover)
        {
            var query = SearchBox.Text.Trim();
            var normalized = SearchName(query);
            packages = packages.OrderBy(package => SearchRank(package, query, normalized));
        }
        var shown = packages.ToArray();
        if (!packageRows.Select(row => row.Package).SequenceEqual(shown))
        {
            var selection = packageRows.Where(row => row.IsSelected).Select(row => PackageIdentity(row.Package)).ToHashSet();
            packageRows = shown.Select(package => new PackageRow(package, action)
                { IsSelected = package.CanManage && selection.Contains(PackageIdentity(package)) }).ToArray();
            PackageList.Items.Clear();
            foreach (var row in packageRows)
                PackageList.Items.Add(row);
        }

        var messages = snapshots.Values.Where(snapshot => snapshot.Error is not null || !snapshot.Available || snapshot.Cached)
            .Select(snapshot => snapshot.Error is { } error
                ? $"{snapshot.Provider}: {FirstLine(error)}{(snapshot.Cached ? " Showing saved results." : "")}"
                : !snapshot.Available ? $"{snapshot.Provider} is unavailable." : $"{snapshot.Provider}: showing saved results.");
        CatalogNotice.Message = string.Join("  ", messages);
        CatalogNotice.IsOpen = CatalogNotice.Message.Length != 0;
        RefreshButton.IsEnabled = !loading;
        CatalogProgress.IsActive = loading;
        CatalogProgress.Visibility = Show(loading);
        var count = packageRows.Length;
        RefreshButton.Visibility = Show(count > 0);
        var prompt = page == Catalog.Discover && string.IsNullOrWhiteSpace(SearchBox.Text);
        ResultCount.Text = count == 0 && loading ? "Searching package managers…" :
            count != 0 ? $"{count:N0} {(count == 1 ? "package" : "packages")}" : "";
        UpdateAllButton.Visibility = Show(page == Catalog.Updates);
        RefreshPackageOperations();
        CatalogEmpty.Visibility = Show(!loading && count == 0);
        CatalogEmptyTitle.Text = prompt ? "Search your package managers" : page switch
        {
            Catalog.Updates when filter.Length == 0 && !CatalogNotice.IsOpen => "You’re up to date",
            Catalog.Installed when filter.Length == 0 => "No installed packages to show",
            _ => "No packages found"
        };
        CatalogEmptyText.Text = prompt ? "Try an app name such as PowerToys or an ID such as 7zip.7zip." :
            CatalogNotice.IsOpen ? "Check the package manager status above." : filter.Length != 0 || page == Catalog.Discover
                ? "Try a different search or package manager." : "";
    }

    private static int SearchRank(Package package, string query, string normalized)
    {
        if (package.Id.Equals(query, StringComparison.OrdinalIgnoreCase) ||
            package.Name.Equals(query, StringComparison.OrdinalIgnoreCase))
            return 0;
        if (normalized.Length != 0 && SearchName(package.Name).Equals(normalized, StringComparison.OrdinalIgnoreCase))
            return 1;
        return 2;
    }

    private static string SearchName(string value) => new(value.Where(char.IsLetterOrDigit).ToArray());

    private static string FirstLine(string text)
    {
        var line = text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? text;
        return line.Length <= 180 ? line : line[..179] + "…";
    }

    private async void OnPackageAction(object sender, RoutedEventArgs args)
    {
        if (sender is Button { Tag: PackageRow row })
            await RunPackageActionAsync(row);
    }

    private async void OnPackageClicked(object sender, RoutedEventArgs args)
    {
        if (sender is Button { Tag: PackageRow row })
            await ShowPackageAsync(row);
    }

    private async Task RunPackageActionAsync(PackageRow row)
    {
        if (!row.CanManage)
            return;

        if (row.Action == PackageAction.Uninstall)
        {
            var agreement = row.Package.Provider == "WinGet"
                ? " Continuing accepts any source agreements required by WinGet for this task." : "";
            if (await DialogAsync("Remove package?", $"Do you want to remove {row.Name} using {row.Package.Provider}?{agreement}", "Remove")
                != ContentDialogResult.Primary)
                return;
        }

        await EnqueueAsync(row.Action, [row.Package]);
    }

    private async Task ShowPackageAsync(PackageRow row)
    {
        var details = new StackPanel { Spacing = 9 };
        foreach (var (label, value) in new[]
        {
            ("Package ID", row.Package.Id), ("Manager", row.Package.Provider), ("Source", row.Package.Source),
            ("Scope", row.Package.Scope), ("Version", row.Package.Version), ("Available version", row.Package.AvailableVersion)
        })
        {
            if (value.Length == 0)
                continue;
            details.Children.Add(new TextBlock { Text = $"{label}\n{value}", TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
        }
        if (!row.CanManage)
            details.Children.Add(new TextBlock
            {
                Text = row.Package.Provider == WinGetProvider.Unmanaged
                    ? "WinGet found no matching package in its sources."
                    : "This result has an incomplete package identifier.",
                TextWrapping = TextWrapping.Wrap
            });
        else if (row.Package.Provider == "WinGet" && row.Action != PackageAction.Uninstall)
            details.Children.Add(new TextBlock
            {
                Text = "Continuing accepts any license and source agreements required by WinGet for this task.",
                TextWrapping = TextWrapping.Wrap
            });

        if (await DialogAsync(row.Name, details, row.CanManage ? row.ActionLabel : null) == ContentDialogResult.Primary)
            await RunPackageActionAsync(row);
    }

    private static (string Provider, string Id, string Source, string Scope) PackageIdentity(Package package) =>
        (package.Provider, package.Id, package.Source, package.Scope);

    private static (string Provider, string Id, string Source, string Scope) OperationIdentity(Package package) =>
        (package.Provider, package.Id.ToUpperInvariant(), package.Source.ToUpperInvariant(), package.Scope);

    private void OnUpdateChecked(object sender, RoutedEventArgs args)
    {
        if (sender is CheckBox { Tag: PackageRow row } checkBox)
        {
            row.IsSelected = checkBox.IsChecked == true;
            RefreshUpdateSelection();
        }
    }

    private void OnSelectShownUpdates(object sender, RoutedEventArgs args)
    {
        var actionable = packageRows.Where(row => row.CanManage).ToArray();
        var select = !actionable.All(row => row.IsSelected);
        foreach (var row in actionable)
            row.IsSelected = select;
        RefreshUpdateSelection();
    }

    private void RefreshUpdateSelection()
    {
        var count = packageRows.Count(row => row.IsSelected);
        var selecting = section == Catalog.Updates && count != 0;
        ResultCount.Visibility = Show(!selecting);
        SelectShownUpdates.Visibility = Show(selecting);
        SelectShownUpdates.Content = $"{count:N0} of {packageRows.Length:N0} selected";
        SelectShownUpdates.IsChecked = count == 0 ? false : count == packageRows.Count(row => row.CanManage) ? true : null;
        UpdateSelectedButton.Visibility = Show(selecting);
        UpdateSelectedButton.IsEnabled = selecting && !loading;
        UpdateSelectedButton.Content = $"Update ({count:N0})";
    }

    private async void OnUpdateAll(object sender, RoutedEventArgs args) =>
        await ConfirmUpdatesAsync(allUpdates.Where(CanQueueUpdate).ToArray(), "Update all packages?");

    private async void OnUpdateSelected(object sender, RoutedEventArgs args) =>
        await ConfirmUpdatesAsync(packageRows.Where(row => row.IsSelected).Select(row => row.Package).ToArray(), "Update selected packages?");

    private async Task ConfirmUpdatesAsync(Package[] packages, string title)
    {
        var agreement = packages.Any(package => package.Provider == "WinGet")
            ? " Continuing accepts any license and source agreements required by WinGet for these updates." : "";
        if (packages.Length > 0 && await DialogAsync(title,
            $"Queue updates for {packages.Length:N0} {(packages.Length == 1 ? "package" : "packages")}?{agreement}", "Queue updates") ==
            ContentDialogResult.Primary)
            await EnqueueAsync(PackageAction.Update, packages);
    }

    private async Task EnqueueAsync(PackageAction action, IReadOnlyList<Package> packages)
    {
        if (changingSource)
        {
            await DialogAsync("Source change in progress", "Wait for the source change to finish before queuing a package task.");
            return;
        }
        TaskRow? first = null;
        var issues = new List<string>();
        foreach (var package in packages)
        {
            try
            {
                var operation = queue.Enqueue(action, package);
                if (operation is null)
                {
                    issues.Add($"{package.Name} already has an active task.");
                    continue;
                }
                var task = new TaskRow(operation);
                latestTasks[OperationIdentity(package)] = task;
                operationRows.Add(operation, task);
                TaskList.Items.Insert(0, task);
                first ??= task;
            }
            catch (Exception error)
            {
                issues.Add($"{package.Name} · {FirstLine(error.Message)}");
            }
        }
        if (first is not null)
        {
            TasksEmpty.Visibility = Visibility.Collapsed;
            TaskPanels.Visibility = Visibility.Visible;
            TaskList.SelectedItem = first;
            UpdateTasksBadge();
            RefreshPackageOperations();
        }
        if (issues.Count != 0)
            await DialogAsync("Package tasks", string.Join("\n", issues.Take(12)));
    }

    private PackageOperation? GetPackageOperation(Package package, PackageAction action)
    {
        var operation = latestTasks.GetValueOrDefault(OperationIdentity(package))?.Operation;
        if (operation is null)
            return null;
        if (operation.State is TaskState.Queued or TaskState.Running)
            return operation;
        return operation.Action == action &&
            (action != PackageAction.Update || operation.Package.AvailableVersion == package.AvailableVersion)
            ? operation : null;
    }

    private bool CanQueueUpdate(Package package) => GetPackageOperation(package, PackageAction.Update)?.State
        is not (TaskState.Queued or TaskState.Running or TaskState.Succeeded);

    private void RefreshPackageOperations()
    {
        foreach (var row in packageRows)
            row.RefreshOperation(GetPackageOperation(row.Package, row.Action));
        UpdateAllButton.IsEnabled = !loading && allUpdates.Any(CanQueueUpdate);
        RefreshUpdateSelection();
    }

    private async Task<ContentDialogResult> DialogAsync(string title, object content, string? action = null)
    {
        if (dialogOpen || closed)
            return ContentDialogResult.None;
        dialogOpen = true;
        try
        {
            var dialog = new ContentDialog
            {
                XamlRoot = Root.XamlRoot,
                Title = title,
                Content = content is string text
                    ? new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap }
                    : content,
                PrimaryButtonText = action ?? "",
                CloseButtonText = action is null ? "Close" : "Cancel",
                DefaultButton = action is null ? ContentDialogButton.Close : ContentDialogButton.None
            };
            if (action is not null)
            {
                dialog.PrimaryButtonStyle = (Style)Root.Resources["DialogActionButton"];
                dialog.CloseButtonStyle = (Style)Root.Resources["DialogCancelButton"];
            }
            return await dialog.ShowAsync();
        }
        finally
        {
            dialogOpen = false;
        }
    }

    private void UpdateTasksBadge()
    {
        var count = queue.ActiveCount;
        TasksBadge.Value = count;
        TasksBadge.Visibility = Show(count > 0);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(TasksItem,
            count == 0 ? "" : $"{count:N0} queued or running");
    }

    private void OnOperationChanged(PackageOperation operation) => DispatcherQueue.TryEnqueue(() =>
    {
        UpdateTasksBadge();
        var row = operationRows.GetValueOrDefault(operation);
        if (row?.Operation == operation)
            row.Refresh();
        if (section.HasValue)
            RefreshPackageOperations();
        if (TasksPage.Visibility == Visibility.Visible)
            RefreshTaskDetails();
    });

    private void OnTaskSelected(object sender, SelectionChangedEventArgs args) => RefreshTaskDetails();

    private void RefreshTaskDetails()
    {
        if (TaskList.SelectedItem is not TaskRow row)
        {
            taskTimer.Stop();
            return;
        }

        var operation = row.Operation;
        TaskTitle.Text = row.Title;
        TaskStatus.Text = row.Subtitle;
        TaskProgress.Visibility = Show(operation.State == TaskState.Running);
        TaskProgress.IsIndeterminate = operation.State == TaskState.Running;
        CancelTaskButton.IsEnabled = operation.State == TaskState.Queued;
        OpenLogButton.IsEnabled = File.Exists(operation.LogPath);
        var log = operation.Log;
        var text = log.Length == 0 ? operation.State == TaskState.Cancelled ? "Cancelled before starting." : "Waiting for the queue." : log;
        if (TaskLog.Text != text)
            TaskLog.Text = text;
        if (operation.State == TaskState.Running && TasksPage.Visibility == Visibility.Visible)
            taskTimer.Start();
        else
            taskTimer.Stop();
    }

    private void OnCancelTask(object sender, RoutedEventArgs args)
    {
        if (TaskList.SelectedItem is TaskRow row)
            queue.Cancel(row.Operation);
    }

    private void OnCopyCommand(object sender, RoutedEventArgs args)
    {
        if (TaskList.SelectedItem is not TaskRow row)
            return;
        var data = new DataPackage();
        data.SetText(row.Operation.Command.Display);
        Clipboard.SetContent(data);
    }

    private async void OnOpenLog(object sender, RoutedEventArgs args)
    {
        if (TaskList.SelectedItem is not TaskRow row)
            return;
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(row.Operation.LogPath);
            if (!await Launcher.LaunchFileAsync(file))
                await DialogAsync("Task log", row.Operation.LogPath);
        }
        catch (Exception error)
        {
            await DialogAsync("Task log", error.Message);
        }
    }

    private async void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (changingSource)
        {
            args.Cancel = true;
            await DialogAsync("Source change in progress", "Wait for the source change to finish before closing Packages.");
            return;
        }
        if (!queue.HasWork)
            return;
        args.Cancel = true;
        await DialogAsync("Package tasks are active", "Wait for the running task to finish. You can cancel tasks that are still queued.");
    }

    private void OnClosed(object sender, WindowEventArgs args)
    {
        closed = true;
        sourceRead?.Cancel();
        read?.Cancel();
        taskTimer.Stop();
        queue.Changed -= OnOperationChanged;
    }

    private static Visibility Show(bool value) => value ? Visibility.Visible : Visibility.Collapsed;
}
