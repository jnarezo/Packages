using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Packages.Application;
using Packages.Core;

namespace Packages.App;

public sealed partial class PackageRow : ObservableObject
{
    public PackageRow(Package package, PackageAction action)
    {
        Package = package;
        Action = action;
    }

    public Package Package { get; }
    public PackageAction Action { get; }
    public string Name => Package.Name;
    public string ActionLabel => Action == PackageAction.Uninstall ? "Remove" : Action.ToString();
    public string AccessibleAction => $"{ActionLabel} {Name}";
    private PackageOperation? operation;
    private TaskState? operationState;

    public bool CanManage => Package.CanManage && operationState is not (TaskState.Queued or TaskState.Running or TaskState.Succeeded);
    public bool IsRunning => operationState == TaskState.Running;
    public Visibility ActionVisibility => operationState is null or TaskState.Failed ? Visibility.Visible : Visibility.Collapsed;
    public Visibility StatusVisibility => operationState is null ? Visibility.Collapsed : Visibility.Visible;
    public Visibility ProgressVisibility => IsRunning ? Visibility.Visible : Visibility.Collapsed;

    public string OperationStatus => (operation?.Action, operationState) switch
    {
        (PackageAction.Install, TaskState.Queued) => "Install queued",
        (PackageAction.Uninstall, TaskState.Queued) => "Removal queued",
        (PackageAction.Update, TaskState.Queued) => "Update queued",
        (PackageAction.Install, TaskState.Running) => "Installing",
        (PackageAction.Uninstall, TaskState.Running) => "Removing",
        (PackageAction.Update, TaskState.Running) => "Updating",
        (PackageAction.Install, TaskState.Succeeded) => "Installed",
        (PackageAction.Uninstall, TaskState.Succeeded) => "Removed",
        (PackageAction.Update, TaskState.Succeeded) => "Updated",
        (_, TaskState.Failed) => "Failed",
        _ => ""
    };

    internal void RefreshOperation(PackageOperation? current)
    {
        var state = current?.State;
        if (state == TaskState.Cancelled)
            state = null;
        if (operation == current && operationState == state)
            return;

        operation = current;
        operationState = state;
        if (!CanManage)
            IsSelected = false;
        OnPropertyChanged(nameof(CanManage));
        OnPropertyChanged(nameof(IsRunning));
        OnPropertyChanged(nameof(ActionVisibility));
        OnPropertyChanged(nameof(StatusVisibility));
        OnPropertyChanged(nameof(ProgressVisibility));
        OnPropertyChanged(nameof(OperationStatus));
        OnPropertyChanged(nameof(CardPadding));
    }
    public Thickness CardPadding => new(Action == PackageAction.Update ? 42 : 12, 0, operationState is null ? 104 : 144, 0);
    public Visibility SelectionVisibility => Action == PackageAction.Update ? Visibility.Visible : Visibility.Collapsed;
    public string AccessibleSelection => $"Select {Name}";

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CardGlyphVisibility))]
    public partial ImageSource? CardLogo { get; set; }

    public Visibility CardGlyphVisibility => CardLogo is null ? Visibility.Visible : Visibility.Collapsed;

    public string Metadata => string.Join("  ·  ", new[]
    {
        Package.Provider,
        Package.Source.Equals(Package.Provider, StringComparison.OrdinalIgnoreCase) ? "" : Package.Source,
        Package.Id,
        Package.Provider == "Scoop" ? "" : Package.Scope
    }.Where(value => value.Length > 0));

    public string VersionLabel
    {
        get
        {
            var current = KnownVersion(Package.Version);
            var available = Action == PackageAction.Update ? KnownVersion(Package.AvailableVersion) : "";
            var version = current.Length > 0 && available.Length > 0 ? $"{current} → {available}" : current + available;
            var scope = Package.Provider == "Scoop" ? Package.Scope : "";
            return string.Join(" · ", new[] { scope, version }.Where(value => value.Length > 0));
        }
    }

    public string TitleVersion => VersionLabel is { Length: > 0 } version ? "\u2002" + version : "";
    public string AccessibleMetadata => VersionLabel is { Length: > 0 } version ? $"{Metadata} · {version}" : Metadata;

    private static string KnownVersion(string value) =>
        value.Trim().Equals("Unknown", StringComparison.OrdinalIgnoreCase) ? "" : value.Trim();

    public override string ToString() => Name;
}

public sealed partial class TaskRow(PackageOperation operation) : ObservableObject
{
    public PackageOperation Operation { get; } = operation;
    public string Title => $"{Operation.Action} {Operation.Package.Name}";
    public string Subtitle => $"{Operation.Package.Provider}  ·  {Operation.State}  ·  {Operation.CreatedAt:t}";

    public void Refresh() => OnPropertyChanged(nameof(Subtitle));
    public override string ToString() => Title;
}
