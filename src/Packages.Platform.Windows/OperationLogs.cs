namespace Packages.Platform.Windows;

public static class OperationLogs
{
    public static string NewPath() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Packages", "Logs", $"{Guid.NewGuid():N}.log");
}
