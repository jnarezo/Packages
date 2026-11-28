using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Packages.Core;

namespace Packages.App;

public sealed partial class MainWindow
{
    private static string? ChocolateyCardLogoPath(Package package)
    {
        if (package.Provider != "Chocolatey")
            return null;

        return Path.Combine(PackageCacheFolder(package), "logo.img");
    }

    private async void OnPackageCardLogoLoaded(object sender, RoutedEventArgs args)
    {
        if (sender is Image { Tag: PackageRow row } && row.CardLogo is null &&
            ChocolateyCardLogoPath(row.Package) is { } path)
        {
            if (!File.Exists(path))
            {
                var key = CacheHash($"{row.Package.Source.ToUpperInvariant()}\n{row.Package.Id.ToUpperInvariant()}");
                path = Path.Combine(DataFolder, "icons", "chocolatey", key + ".img");
            }
            if (File.Exists(path) && DateTime.UtcNow - File.GetLastWriteTimeUtc(path) < TimeSpan.FromDays(30))
                await LoadCachedCardLogoAsync(row, path);
        }
    }

    private async Task CacheChocolateyCardLogoAsync(string sourcePath, string cardPath, CancellationToken token)
    {
        try
        {
            if (!await CopyPackageIconAsync(sourcePath, cardPath, token))
                return;

            foreach (var row in packageRows.Where(row => ChocolateyCardLogoPath(row.Package) == cardPath).ToArray())
                await LoadCachedCardLogoAsync(row, cardPath);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Debug.WriteLine(error);
        }
    }

    private static async Task<bool> CopyPackageIconAsync(string sourcePath, string destination, CancellationToken token)
    {
        var saved = File.GetLastWriteTimeUtc(sourcePath);
        if (File.Exists(destination) && File.GetLastWriteTimeUtc(destination) == saved)
            return false;
        await WritePackageCacheFileAsync(destination, await File.ReadAllBytesAsync(sourcePath, token), token);
        File.SetLastWriteTimeUtc(destination, saved);
        return true;
    }

    private static async Task LoadCachedCardLogoAsync(PackageRow row, string path)
    {
        try
        {
            await using var file = File.OpenRead(path);
            using var stream = System.IO.WindowsRuntimeStreamExtensions.AsRandomAccessStream(file);
            var bitmap = new BitmapImage { DecodePixelWidth = 48 };
            await bitmap.SetSourceAsync(stream);
            row.CardLogo = bitmap;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException or ArgumentException)
        {
            System.Diagnostics.Debug.WriteLine(error);
        }
    }
}
