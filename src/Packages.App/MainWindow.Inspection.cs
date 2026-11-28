using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Packages.Core;
using Packages.Providers.WinGet;
using Windows.ApplicationModel.DataTransfer;

namespace Packages.App;

public sealed partial class MainWindow
{
    private CancellationTokenSource? detailsLifetime;
    private Action? detachDetails;
    private PackageRow? detailsRow;

    private void ClosePackageDetails()
    {
        detailsLifetime?.Cancel();
        detailsLifetime?.Dispose();
        detailsLifetime = null;
        detachDetails?.Invoke();
        detachDetails = null;
        detailsRow = null;
        PackageDetailsPage.Content = null;
        PackageDetailsPage.Visibility = Visibility.Collapsed;
    }

    private async Task ShowPackageAsync(PackageRow row)
    {
        if (dialogOpen || closed)
            return;
        var package = row.Package;
        var provider = catalog.Providers.FirstOrDefault(item => item.Id == package.Provider);
        var inspector = provider as IPackageInspector;
        var target = package.Provider == "Chocolatey" && row.Action != PackageAction.Install
            ? package with { Scope = "Installed" } : package;
        ClosePackageDetails();
        detailsRow = row;
        var lifetime = detailsLifetime = new CancellationTokenSource();
        var pageToken = lifetime.Token;
        CancellationTokenSource? active = null;
        var loaded = new Dictionary<InspectionTab, PackageInspection>();
        var back = new Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 8,
                Children = { new FontIcon { Glyph = "\uE72B", FontSize = 12 }, new TextBlock { Text = $"{section} / Package details" } }
            }
        };
        back.Click += (_, _) =>
        {
            ClosePackageDetails();
            CatalogPage.Visibility = Visibility.Visible;
            PackageList.Focus(FocusState.Programmatic);
        };

        var icon = new Image { Width = 84, Height = 84, Visibility = Visibility.Collapsed, Stretch = Microsoft.UI.Xaml.Media.Stretch.Uniform };
        var fallback = new FontIcon { Glyph = "\uE7B8", FontSize = 34 };
        var placeholder = new Border
        {
            Width = 84, Height = 84, VerticalAlignment = VerticalAlignment.Center,
            Style = (Style)Root.Resources["Card"],
            Child = fallback
        };
        var iconSlot = new Grid { Width = 84, Height = 84, Children = { placeholder, icon } };
        var title = InspectionText(row.Name);
        title.FontSize = 30;
        title.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        var publisher = InspectionText("");
        publisher.Visibility = Visibility.Collapsed;
        var id = InspectionText($"{package.Provider} | {package.Id}");
        id.Style = (Style)Root.Resources["SecondaryText"];
        var header = new Grid { ColumnSpacing = 16 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition());
        var action = new Button
        {
            Content = row.ActionLabel,
            Style = (Style)Root.Resources["DialogActionButton"],
            IsEnabled = row.CanManage,
            Visibility = Show(package.CanManage && !row.IsInstalled),
            VerticalAlignment = VerticalAlignment.Top,
            MinWidth = 96
        };
        var heading = new Grid { ColumnSpacing = 16, VerticalAlignment = VerticalAlignment.Center };
        heading.ColumnDefinitions.Add(new ColumnDefinition());
        heading.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        heading.Children.Add(new StackPanel { Spacing = 3, Children = { title, publisher, id } });
        Grid.SetColumn(action, 1);
        heading.Children.Add(action);
        Grid.SetColumn(heading, 1);
        header.Children.Add(iconSlot);
        header.Children.Add(heading);

        var tabs = new SelectorBar();
        foreach (var tab in Enum.GetValues<InspectionTab>())
        {
            if (package.Provider == WinGetProvider.Unmanaged && tab != InspectionTab.Overview ||
                package.Provider == "WinGet" && tab == InspectionTab.Dependencies)
                continue;
            tabs.Items.Add(new SelectorBarItem { Text = tab.ToString(), Tag = tab });
        }
        tabs.SelectedItem = tabs.Items[0];
        var tabStrip = new ScrollViewer
        {
            Content = tabs,
            HorizontalScrollMode = ScrollMode.Enabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollMode = ScrollMode.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        var view = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };

        var page = new Grid { MaxWidth = 1280, Margin = new Thickness(36, 24, 36, 0), RowSpacing = 12 };
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.RowDefinitions.Add(new RowDefinition());
        var toolbar = new StackPanel { Spacing = 18, Children = { back, header } };
        if (package.CanManage && package.Provider == "WinGet" && row.Action != PackageAction.Uninstall)
            ToolTipService.SetToolTip(action, "This action accepts any package license and source agreements required by WinGet.");
        page.Children.Add(toolbar);
        Grid.SetRow(tabStrip, 1);
        page.Children.Add(tabStrip);
        Grid.SetRow(view, 2);
        page.Children.Add(view);

        async Task LoadAsync()
        {
            if (pageToken.IsCancellationRequested ||
                tabs.SelectedItem is not SelectorBarItem { Tag: InspectionTab tab })
                return;
            active?.Cancel();
            using var request = CancellationTokenSource.CreateLinkedTokenSource(pageToken);
            active = request;
            var token = request.Token;
            var panel = new StackPanel { Spacing = 12, Padding = new Thickness(0, 8, 12, 24) };
            view.Content = panel;
            view.ChangeView(null, 0, null, disableAnimation: true);
            void ChangeOptions(Package selected)
            {
                package = selected;
                target = selected;
                foreach (var cachedTab in loaded.Keys.Where(key => key != InspectionTab.Versions).ToArray())
                    loaded.Remove(cachedTab);
            }

            if (tab == InspectionTab.Installation && row.CanManage && provider is not null)
            {
                try
                {
                    if (row.Action == PackageAction.Install && package.Provider == "WinGet")
                    {
                        panel.Children.Add(InspectionChoice("Architecture", package.RequestedArchitecture,
                            ["x64", "x86", "arm64", "arm"], value =>
                            {
                                ChangeOptions(package with { RequestedArchitecture = value });
                                _ = LoadAsync();
                            }));
                        panel.Children.Add(InspectionChoice("Scope", package.RequestedScope, ["user", "machine"], value =>
                        {
                            ChangeOptions(package with { RequestedScope = value });
                            _ = LoadAsync();
                        }));
                    }
                    var command = provider.CreateOperation(row.Action, package).Display;
                    AddInspectionText(panel, "Command preview", command);
                    panel.Children.Add(CopyButton("Copy command", command));
                }
                catch (Exception error) when (error is InvalidOperationException or ArgumentException)
                {
                    panel.Children.Add(InspectionText(error.Message));
                }
            }

            var results = new StackPanel { Spacing = 12 };
            panel.Children.Add(results);
            bool showingCachedResults = false;

            async Task RenderResultsAsync(PackageInspection data)
            {
                token.ThrowIfCancellationRequested();
                results.Children.Clear();
                if (tab == InspectionTab.Overview)
                    RenderPackageOverview(results, row, package, data, publisher);

                var canSelectVersion = tab == InspectionTab.Versions && row.Action == PackageAction.Install &&
                    row.CanManage && package.Provider is "WinGet" or "Chocolatey";
                var versions = data.Fields.Where(field => field.Label == "Available version").Select(field => field.Value)
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                if (canSelectVersion && versions.Length > 0)
                    results.Children.Add(InspectionChoice("Install version", package.RequestedVersion, versions,
                        value => ChangeOptions(package with { RequestedVersion = value })));

                foreach (var field in tab == InspectionTab.Overview ? Array.Empty<InspectionField>() : canSelectVersion ? data.Fields.Where(field => field.Label != "Available version") : data.Fields)
                {
                    if (tab == InspectionTab.Dependencies && package.Provider == "Scoop")
                        AddInspectionSection(results, field);
                    else
                        SetProvenance(AddInspectionText(results, field.Label, field.Value), field);
                }
                foreach (var link in tab == InspectionTab.Overview ? Array.Empty<InspectionLink>() : data.Links)
                    results.Children.Add(new HyperlinkButton { Content = InspectionLinkLabel(link.Label), NavigateUri = link.Address });
                if (!string.IsNullOrWhiteSpace(data.Document))
                {
                    var document = InspectionText(data.Document);
                    document.FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Consolas");
                    results.Children.Add(CopyButton("Copy text", data.Document));
                    results.Children.Add(document);
                }
                if (data.Directory is { } directory && tab == InspectionTab.Security)
                    AddSignatureCheck(results, directory, pageToken);
                if (data.Directory is { } directoryPath && tab == InspectionTab.Installation)
                {
                    AddInspectionText(results, "Installation directory", directoryPath);
                    results.Children.Add(CopyButton("Copy directory", directoryPath));
                    results.Children.Add(new HyperlinkButton { Content = "Open installation directory", NavigateUri = new Uri(directoryPath) });
                    var bytes = await Task.Run(() => MeasureDirectory(directoryPath, token), token);
                    token.ThrowIfCancellationRequested();
                    var size = AddInspectionText(results, "Directory size", $"{bytes:N0} bytes");
                    ToolTipService.SetToolTip(size, "Local filesystem · Reparse points excluded");
                }
                if (tab == InspectionTab.Overview)
                    AddGitHubCheck(results, data.Links, pageToken);
                if (tab == InspectionTab.Installation)
                {
                    var download = data.Fields.Where(field => field.Label.Equals("Installer Url", StringComparison.OrdinalIgnoreCase) ||
                            field.Label.Equals("url", StringComparison.OrdinalIgnoreCase))
                        .Select(field => PackageInspection.WebAddress(field.Value)).FirstOrDefault(uri => uri?.Scheme == "https");
                    if (download is not null)
                        AddInspectionAction(results, "Check installer download size", pageToken, async cancellation =>
                        {
                            using var request = new HttpRequestMessage(HttpMethod.Head, download);
                            using var response = await IconClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation)
                                .ConfigureAwait(false);
                            response.EnsureSuccessStatusCode();
                            return response.Content.Headers.ContentLength is { } length
                                ? $"{length:N0} bytes · HTTP response" : "The server did not report a download size.";
                        });
                }
                if (data.Icon is { Scheme: "https" } address && tab == InspectionTab.Overview)
                {
                    try
                    {
                        await ReadPackageIconAsync(package, address, async path =>
                        {
                            token.ThrowIfCancellationRequested();
                            var bitmap = new BitmapImage { DecodePixelWidth = 88 };
                            using var stream = File.OpenRead(path);
                            using var bitmapStream = System.IO.WindowsRuntimeStreamExtensions.AsRandomAccessStream(stream);
                            await bitmap.SetSourceAsync(bitmapStream);
                            token.ThrowIfCancellationRequested();
                            icon.Source = bitmap;
                            placeholder.Visibility = Visibility.Collapsed;
                            icon.Visibility = Visibility.Visible;
                            if (ChocolateyCardLogoPath(package) is { } cardPath)
                                await CacheChocolateyCardLogoAsync(path, cardPath, token);
                        }, token);
                    }
                    catch (Exception error) when (IsPackageCacheError(error) ||
                        error is HttpRequestException or System.Runtime.InteropServices.COMException or ArgumentException ||
                        (error is OperationCanceledException && !token.IsCancellationRequested))
                    {
                        System.Diagnostics.Debug.WriteLine(error);
                    }
                }
                if (data.Fields.Count == 0 && data.Links.Count == 0 && string.IsNullOrWhiteSpace(data.Document) && data.Directory is null)
                    results.Children.Add(InspectionText("No metadata is available for this section."));
            }

            var progress = new ProgressRing { IsActive = true, Width = 24, Height = 24, HorizontalAlignment = HorizontalAlignment.Left };
            try
            {
                if (inspector is null)
                {
                    if (tab == InspectionTab.Overview)
                        RenderPackageOverview(panel, row, package, PackageInspection.From(MetadataOrigin.PackageCatalog, []), publisher);
                    return;
                }
                if (!loaded.TryGetValue(tab, out var data))
                {
                    panel.Children.Add(progress);
                    data = await ReadPackageInspectionAsync(inspector, target, tab, row.Action == PackageAction.Install,
                        async cached =>
                        {
                            showingCachedResults = true;
                            await RenderResultsAsync(cached);
                        }, token);
                    token.ThrowIfCancellationRequested();
                    loaded.Add(tab, data);
                }

                await RenderResultsAsync(data);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception error)
            {
                if (!token.IsCancellationRequested)
                {
                    if (tab == InspectionTab.Overview && !showingCachedResults && !loaded.ContainsKey(tab))
                        RenderPackageOverview(panel, row, package, PackageInspection.From(MetadataOrigin.PackageCatalog, []), publisher);
                    panel.Children.Add(InspectionText(FirstLine(error.Message)));
                }
            }
            finally
            {
                panel.Children.Remove(progress);
                if (ReferenceEquals(active, request))
                    active = null;
            }
        }

        action.Click += async (_, _) =>
        {
            action.IsEnabled = false;
            try
            {
                if (row.Action == PackageAction.Install)
                    await EnqueueAsync(row.Action, [package]);
                else
                    await RunPackageActionAsync(row);
            }
            finally
            {
                action.IsEnabled = row.CanManage;
            }
        };
        void OnRowChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
        {
            if (args.PropertyName == nameof(PackageRow.CanManage))
            {
                action.IsEnabled = row.CanManage;
                action.Visibility = Show(package.CanManage && !row.IsInstalled);
            }
        }

        row.PropertyChanged += OnRowChanged;
        detachDetails = () => row.PropertyChanged -= OnRowChanged;
        CatalogPage.Visibility = Visibility.Collapsed;
        PackageDetailsPage.Content = page;
        PackageDetailsPage.Visibility = Visibility.Visible;
        tabs.SelectionChanged += async (_, _) => await LoadAsync();
        await LoadAsync();
    }

    private static ComboBox InspectionChoice(string label, string? selected, string[] choices, Action<string?> changed)
    {
        var control = new ComboBox { Header = label };
        control.Items.Add(new ComboBoxItem { Content = "Automatic" });
        foreach (var choice in choices)
            control.Items.Add(new ComboBoxItem { Content = choice });
        control.SelectedIndex = Array.IndexOf(choices, selected) + 1;
        control.SelectionChanged += (_, _) => changed(control.SelectedIndex > 0
            ? (control.SelectedItem as ComboBoxItem)?.Content as string : null);
        return control;
    }

    private static TextBlock InspectionText(string text) => new()
    {
        Text = text, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true
    };

    private static TextBlock AddInspectionText(Panel panel, string label, string value)
    {
        var text = InspectionText(label + "\n" + value);
        if (!string.IsNullOrWhiteSpace(value))
            panel.Children.Add(text);
        return text;
    }

    private static Button CopyButton(string label, string value)
    {
        var button = new Button { Content = label };
        button.Click += (_, _) =>
        {
            var data = new DataPackage();
            data.SetText(value);
            Clipboard.SetContent(data);
        };
        return button;
    }

    private static long MeasureDirectory(string path, CancellationToken token)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint,
            IgnoreInaccessible = false, MaxRecursionDepth = 128 };
        long bytes = 0;
        foreach (var file in new DirectoryInfo(path).EnumerateFiles("*", options))
        {
            token.ThrowIfCancellationRequested();
            bytes += file.Length;
        }
        return bytes;
    }

    private static readonly HttpClient IconClient = new() { Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = 512 * 1024 };

    private static void AddSignatureCheck(Panel panel, string directory, CancellationToken token)
    {
        AddInspectionAction(panel, "Check installed executable signatures", token, async cancellation =>
        {
            var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint,
                IgnoreInaccessible = false, MaxRecursionDepth = 8 };
            var files = Directory.EnumerateFiles(directory, "*.exe", options).Take(11).ToArray();
            if (files.Length == 0)
                return "No executable files were found.";
            var paths = string.Join(", ", files.Take(10).Select(path => "'" + path.Replace("'", "''") + "'"));
            var script = $"Get-AuthenticodeSignature -LiteralPath @({paths}) | ForEach-Object {{ '{0}: {1}' -f $_.Path, $_.Status }}";
            var encoded = Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script));
            var shell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
            var result = await new Packages.Platform.Windows.ProcessRunner().QueryAsync(
                new(shell, ["-NoProfile", "-NonInteractive", "-EncodedCommand", encoded]), cancellation).ConfigureAwait(false);
            if (result.ExitCode != 0 || string.IsNullOrWhiteSpace(result.Output))
                throw new InvalidOperationException(result.Diagnostics);
            return result.Output.Trim() + (files.Length > 10 ? "\nShowing the first ten executables." : "");
        });
    }

    private static void AddGitHubCheck(Panel panel, IReadOnlyList<InspectionLink> links, CancellationToken token)
    {
        var repository = links.Select(link => link.Address).FirstOrDefault(uri => uri.Host == "github.com" && uri.Segments.Length == 3 &&
            uri.Segments.Skip(1).All(segment => segment.TrimEnd('/').All(character =>
                char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.')));
        if (repository is null)
            return;
        AddInspectionAction(panel, "Load GitHub repository information", token, async cancellation =>
        {
            using var request = new HttpRequestMessage(HttpMethod.Get,
                "https://api.github.com/repos/" + repository.AbsolutePath.Trim('/'));
            request.Headers.UserAgent.ParseAdd("WinPackages/1.0");
            using var response = await IconClient.SendAsync(request, cancellation).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            using var document = System.Text.Json.JsonDocument.Parse(
                await response.Content.ReadAsStringAsync(cancellation).ConfigureAwait(false));
            var data = document.RootElement;
            var values = new List<string>();
            if (data.TryGetProperty("stargazers_count", out var stars) && stars.TryGetInt32(out var count))
                values.Add($"Stars · {count:N0}");
            if (data.TryGetProperty("pushed_at", out var pushed) && pushed.ValueKind == System.Text.Json.JsonValueKind.String &&
                pushed.TryGetDateTimeOffset(out var date))
                values.Add($"Last push · {date.ToLocalTime():g}");
            return string.Join("\n", values);
        });
    }

    private static void AddInspectionAction(Panel panel, string label, CancellationToken token,
        Func<CancellationToken, Task<string>> action)
    {
        var button = new Button { Content = label };
        var result = InspectionText("");
        panel.Children.Add(button);
        panel.Children.Add(result);
        button.Click += async (_, _) =>
        {
            button.IsEnabled = false;
            result.Text = "Loading…";
            try
            {
                result.Text = await Task.Run(() => action(token), token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception error)
            {
                result.Text = FirstLine(error.Message);
            }
            finally
            {
                button.IsEnabled = !token.IsCancellationRequested;
            }
        };
    }

    private static async Task ReadPackageIconAsync(Package package, Uri uri, Func<string, Task> showIcon, CancellationToken token)
    {
        var key = CacheHash(uri.AbsoluteUri);
        var path = Path.Combine(PackageCacheFolder(package), key + ".img");
        var legacy = Path.Combine(DataFolder, "icons", key + ".img");
        var cached = File.Exists(path) ? path : File.Exists(legacy) ? legacy : null;
        if (cached is not null)
        {
            try
            {
                await showIcon(cached);
                if (DateTime.UtcNow - File.GetLastWriteTimeUtc(cached) < IconFreshness)
                {
                    if (cached != path)
                        await CopyPackageIconAsync(cached, path, token);
                    return;
                }
            }
            catch (Exception error) when (IsPackageCacheError(error) ||
                error is System.Runtime.InteropServices.COMException or ArgumentException)
            {
                System.Diagnostics.Debug.WriteLine(error);
            }
        }

        using var response = await IconClient.GetAsync(uri, token);
        if (!response.IsSuccessStatusCode || response.RequestMessage?.RequestUri?.Scheme != "https" ||
            response.Content.Headers.ContentType?.MediaType is not ("image/png" or "image/jpeg" or "image/x-icon" or "image/vnd.microsoft.icon"))
            return;
        var bytes = await response.Content.ReadAsByteArrayAsync(token);
        await WritePackageCacheFileAsync(path, bytes, token);
        await showIcon(path);
    }
}
