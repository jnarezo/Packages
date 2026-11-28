using System.ComponentModel;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Packages.Core;
using Packages.Providers.WinGet;
using Microsoft.UI.Xaml.Controls.Primitives;
using Windows.Storage;
using Windows.System;

namespace Packages.App;

public sealed partial class MainWindow
{
    private static string DataFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages");
    private static string ThemePath => Path.Combine(DataFolder, "theme.txt");
    private static string UnmanagedPreferencePath => Path.Combine(DataFolder, "show-unmanaged.txt");
    private readonly ComboBoxItem unmanagedFilter = new() { Content = WinGetProvider.Unmanaged };
    private CancellationTokenSource? sourceRead;
    private bool changingSource;
    private bool initializingTheme;
    private bool sourceManagerAvailable;

    private IPackageSourceProvider? SelectedSourceManager { get; set; }
    private PackageSource? SelectedSource => (SourceList.SelectedItem as SourceRow)?.Source;
    private string SourceNoun => SelectedSourceManager?.Id == "Scoop" ? "bucket" : "source";

    private void InitializeSettings()
    {
        initializingTheme = true;
        try
        {
            var value = File.Exists(ThemePath) ? File.ReadAllText(ThemePath).Trim() : "";
            ThemePicker.SelectedIndex = value switch { "Light" => 1, "Dark" => 2, _ => 0 };
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ThemePicker.SelectedIndex = 0;
        }
        finally
        {
            initializingTheme = false;
        }

        try
        {
            UnmanagedToggle.IsOn = File.Exists(UnmanagedPreferencePath) &&
                bool.TryParse(File.ReadAllText(UnmanagedPreferencePath), out var showUnmanaged) && showUnmanaged;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            UnmanagedToggle.IsOn = false;
        }

        ApplyTheme();
        Root.ActualThemeChanged += (_, _) => UpdateCaptionTheme();
    }

    private void ApplyTheme() => Root.RequestedTheme = ThemePicker.SelectedIndex switch
    {
        1 => ElementTheme.Light,
        2 => ElementTheme.Dark,
        _ => ElementTheme.Default
    };

    private void UpdateCaptionTheme()
    {
        if (!Microsoft.UI.Windowing.AppWindowTitleBar.IsCustomizationSupported())
            return;
        var titleBar = AppWindow.TitleBar;
        var useSystem = Root.RequestedTheme == ElementTheme.Default || new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast;
        titleBar.ButtonForegroundColor = useSystem ? null : Root.ActualTheme == ElementTheme.Dark ? Colors.White : Colors.Black;
    }

    private async void OnThemeChanged(object sender, SelectionChangedEventArgs args)
    {
        if (initializingTheme || !ready || ThemePicker.SelectedIndex < 0)
            return;
        ApplyTheme();
        UpdateCaptionTheme();
        try
        {
            Directory.CreateDirectory(DataFolder);
            File.WriteAllText(ThemePath, Root.RequestedTheme.ToString());
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            await DialogAsync("Theme preference", "The theme was applied for this session. " + error.Message);
        }
    }

    private void UpdateUnmanagedFilter()
    {
        if (section == Catalog.Installed && UnmanagedToggle.IsOn)
        {
            if (!ProviderFilter.Items.Contains(unmanagedFilter))
                ProviderFilter.Items.Add(unmanagedFilter);
        }
        else if (ProviderFilter.Items.Contains(unmanagedFilter))
        {
            if (ReferenceEquals(ProviderFilter.SelectedItem, unmanagedFilter))
                ProviderFilter.SelectedIndex = 0;
            ProviderFilter.Items.Remove(unmanagedFilter);
        }
    }

    private async void OnUnmanagedToggled(object sender, RoutedEventArgs args)
    {
        if (!ready)
            return;

        UpdateUnmanagedFilter();
        try
        {
            Directory.CreateDirectory(DataFolder);
            File.WriteAllText(UnmanagedPreferencePath, UnmanagedToggle.IsOn.ToString());
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            await DialogAsync("Show Unmanaged Programs", "The preference was applied for this session. " + error.Message);
        }
    }

    private async void OnOpenCacheFolder(object sender, RoutedEventArgs args)
    {
        try
        {
            Directory.CreateDirectory(DataFolder);
            var folder = await StorageFolder.GetFolderFromPathAsync(DataFolder);
            if (!await Launcher.LaunchFolderAsync(folder))
                await DialogAsync("Package cache", DataFolder);
        }
        catch (Exception error)
        {
            await DialogAsync("Package cache", error.Message);
        }
    }

    private async void OnRedetectManagers(object sender, RoutedEventArgs args)
    {
        RedetectButton.IsEnabled = false;
        WinGetSettingsStatus.Text = ScoopSettingsStatus.Text = ChocolateySettingsStatus.Text = "Checking…";
        try
        {
            await RefreshProvidersAsync();
        }
        finally
        {
            RedetectButton.IsEnabled = true;
        }
    }

    private void OnOpenManager(object sender, RoutedEventArgs args)
    {
        if (changingSource || sender is not ButtonBase { Tag: string id })
            return;
        SelectedSourceManager = catalog.Providers.OfType<IPackageSourceProvider>().FirstOrDefault(provider => provider.Id == id);
        if (SelectedSourceManager is null)
            return;

        ManagerTitle.Text = id;
        SourceSectionTitle.Text = id == "Scoop" ? "Buckets" : "Sources";
        AddSourceButton.Content = $"Add {SourceNoun}";
        RemoveSourceButton.Content = $"Remove {SourceNoun}";
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(SourceList, $"Configured {SourceNoun}s");
        SettingsOverview.Visibility = Visibility.Collapsed;
        ManagerSettings.Visibility = Visibility.Visible;
        SettingsPage.ChangeView(null, 0, null, disableAnimation: true);
        ManagerBackButton.Focus(FocusState.Programmatic);
        _ = ReloadSourcesAsync();
    }

    private void OnBackToSettings(object sender, RoutedEventArgs args)
    {
        var id = SelectedSourceManager?.Id;
        ShowSettingsOverview();
        SettingsOverview.Children.OfType<ButtonBase>().FirstOrDefault(button => button.Tag as string == id)
            ?.Focus(FocusState.Programmatic);
    }

    private void ShowSettingsOverview()
    {
        sourceRead?.Cancel();
        SelectedSourceManager = null;
        ManagerSettings.Visibility = Visibility.Collapsed;
        SettingsOverview.Visibility = Visibility.Visible;
    }

    private void OnReloadSources(object sender, RoutedEventArgs args) => _ = ReloadSourcesAsync();

    private async Task ReloadSourcesAsync()
    {
        if (changingSource || SelectedSourceManager is not { } provider)
            return;

        sourceRead?.Cancel();
        using var request = new CancellationTokenSource();
        sourceRead = request;
        sourceManagerAvailable = false;
        SourceList.Items.Clear();
        SourceStatus.Text = $"Loading {SourceNoun}s…";
        UpdateSourceButtons();
        try
        {
            if (!await provider.IsAvailableAsync(request.Token))
            {
                if (sourceRead == request && !request.IsCancellationRequested)
                    SourceStatus.Text = $"{provider.Id} is unavailable.";
                return;
            }
            var sources = await provider.GetSourcesAsync(request.Token);
            if (closed || sourceRead != request || request.IsCancellationRequested)
                return;
            foreach (var source in sources.OrderBy(source => source.Name, StringComparer.CurrentCultureIgnoreCase))
                SourceList.Items.Add(new SourceRow(source));
            SourceStatus.Text = sources.Count == 0 ? $"No configured {SourceNoun}s." : "";
            SourceStatus.Visibility = Show(sources.Count == 0);
            sourceManagerAvailable = provider.SourceActions.Contains(SourceAction.Add);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!closed && sourceRead == request && !request.IsCancellationRequested)
                SourceStatus.Text = $"{provider.Id}: {FirstLine(error.Message)}";
        }
        finally
        {
            if (sourceRead == request)
            {
                sourceRead = null;
                if (!closed)
                    UpdateSourceButtons();
            }
        }
    }

    private void UpdateSourceButtons()
    {
        var provider = SelectedSourceManager;
        var source = SelectedSource;
        var canChange = !changingSource && sourceRead is null;
        SourceStatus.Visibility = Show(SourceStatus.Text.Length != 0);
        ManagerBackButton.IsEnabled = !changingSource;
        ReloadSourcesButton.IsEnabled = !changingSource;
        AddSourceButton.IsEnabled = canChange && sourceManagerAvailable;
        UpdateSourceButton.Visibility = Show(provider?.SourceActions.Contains(SourceAction.Update) == true);
        ToggleSourceButton.Visibility = Show(provider?.SourceActions.Contains(SourceAction.Enable) == true);
        ToggleSourceButton.Content = source?.Enabled == false ? "Enable source" : "Disable source";
        UpdateSourceButton.IsEnabled = ToggleSourceButton.IsEnabled = RemoveSourceButton.IsEnabled = canChange && source is not null;
    }

    private void OnSourceSelectionChanged(object sender, SelectionChangedEventArgs args) => UpdateSourceButtons();

    private async void OnAddSource(object sender, RoutedEventArgs args)
    {
        if (SelectedSourceManager is not { } provider)
            return;
        var name = new TextBox { Header = "Name", MaxLength = 100 };
        var location = new TextBox { Header = provider.Id == "Scoop" ? "Repository URL or path (optional for known buckets)" : "Source URL or path",
            MaxLength = 2048 };
        var fields = new StackPanel { Spacing = 10, Children = { name, location } };
        var type = new ComboBox { Header = "Source type", Items = { "Pre-indexed package feed", "REST API" }, SelectedIndex = 0 };
        if (provider.Id == "WinGet")
        {
            fields.Children.Add(type);
            fields.Children.Add(new TextBlock
            {
                Text = "Adding this source accepts any source agreements required by WinGet.",
                TextWrapping = TextWrapping.Wrap
            });
        }
        var noun = SourceNoun;
        if (await DialogAsync($"Add {provider.Id} {noun}", fields, $"Add {noun}") != ContentDialogResult.Primary)
            return;

        var source = new PackageSource(name.Text.Trim(), location.Text.Trim(),
            provider.Id == "WinGet" && type.SelectedIndex == 1 ? "Microsoft.Rest" : "");
        if (SourceList.Items.OfType<SourceRow>().Any(row => string.Equals(row.Name, source.Name, StringComparison.OrdinalIgnoreCase)))
        {
            await DialogAsync($"{provider.Id} {noun}", $"{source.Name} is already configured.");
            return;
        }
        await ChangeSourceAsync(provider, SourceAction.Add, source);
    }

    private async void OnRemoveSource(object sender, RoutedEventArgs args)
    {
        if (SelectedSourceManager is { } provider && SelectedSource is { } source &&
            await DialogAsync($"Remove {SourceNoun}", $"Remove {source.Name} from {provider.Id}?", $"Remove {SourceNoun}") == ContentDialogResult.Primary)
            await ChangeSourceAsync(provider, SourceAction.Remove, source);
    }

    private async void OnUpdateSource(object sender, RoutedEventArgs args)
    {
        if (SelectedSourceManager is { } provider && SelectedSource is { } source)
            await ChangeSourceAsync(provider, SourceAction.Update, source);
    }

    private async void OnToggleSource(object sender, RoutedEventArgs args)
    {
        if (SelectedSourceManager is { } provider && SelectedSource is { } source)
            await ChangeSourceAsync(provider, source.Enabled ? SourceAction.Disable : SourceAction.Enable, source);
    }

    private async Task ChangeSourceAsync(IPackageSourceProvider provider, SourceAction action, PackageSource source)
    {
        if (changingSource)
            return;
        if (queue.HasWork)
        {
            await DialogAsync("Package tasks are active", "Wait for package tasks to finish before changing sources.");
            return;
        }

        sourceRead?.Cancel();
        changingSource = true;
        SourceStatus.Text = $"Updating {SourceNoun} configuration…";
        UpdateSourceButtons();
        string? errorMessage = null;
        try
        {
            await provider.ChangeSourceAsync(action, source, CancellationToken.None);
        }
        catch (Win32Exception error) when (error.NativeErrorCode == 1223)
        {
            errorMessage = "The Windows elevation request was cancelled.";
        }
        catch (Exception error)
        {
            errorMessage = FirstLine(error.Message);
        }
        finally
        {
            await catalog.InvalidateAsync(provider.Id);
            _ = catalog.ReadAsync(Catalog.Installed, "", provider.Id, true, _ => { }, CancellationToken.None);
            changingSource = false;
            UpdateSourceButtons();
        }

        if (SettingsPage.Visibility == Visibility.Visible)
        {
            await ReloadSourcesAsync();
            if (errorMessage is not null && SelectedSourceManager == provider)
            {
                SourceStatus.Text = errorMessage;
                SourceStatus.Visibility = Visibility.Visible;
            }
        }
        else
        {
            ShowSettingsOverview();
            if (section.HasValue)
                _ = ReadCatalogAsync(refresh: true);
        }
    }
}

public sealed class SourceRow(PackageSource source)
{
    public PackageSource Source { get; } = source;
    public string Name => Source.Name;
    public string Description => Source.Description;
    public override string ToString() => Name;
}
