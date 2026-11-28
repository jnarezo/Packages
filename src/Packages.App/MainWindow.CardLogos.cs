using System.Security.Cryptography;
using System.Text;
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

        var identity = $"{package.Source.ToUpperInvariant()}\n{package.Id.ToUpperInvariant()}";
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
        return Path.Combine(DataFolder, "icons", "chocolatey", key + ".img");
    }

    private async void OnPackageCardLogoLoaded(object sender, RoutedEventArgs args)
    {
        if (sender is Image { Tag: PackageRow row } && row.CardLogo is null &&
            ChocolateyCardLogoPath(row.Package) is { } path && File.Exists(path))
            await LoadCachedCardLogoAsync(row, path);
    }

    private async Task CacheChocolateyCardLogoAsync(string sourcePath, string cardPath, CancellationToken token)
    {
        try
        {
            var bytes = await File.ReadAllBytesAsync(sourcePath, token);
            Directory.CreateDirectory(Path.GetDirectoryName(cardPath)!);
            var temporary = cardPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                await File.WriteAllBytesAsync(temporary, bytes, token);
                File.Move(temporary, cardPath, overwrite: true);
            }
            finally
            {
                File.Delete(temporary);
            }

            foreach (var row in packageRows.Where(row => ChocolateyCardLogoPath(row.Package) == cardPath).ToArray())
                await LoadCachedCardLogoAsync(row, cardPath);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Debug.WriteLine(error);
        }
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
