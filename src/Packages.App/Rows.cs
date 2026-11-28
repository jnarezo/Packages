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
    private TaskState? operationState;
    private bool cancellationRequested;

    public PackageOperation? Operation { get; private set; }
    public bool IsInstalled { get; private set; }
    public bool IsRunning => operationState == TaskState.Running;
    public bool IsActive => operationState is TaskState.Queued or TaskState.Running;
    public bool CanCancel => IsActive && !cancellationRequested;
    public bool CanManage => Package.CanManage && !IsInstalled && !IsActive &&
        (Action == PackageAction.Install || operationState != TaskState.Succeeded);
    public Visibility PrimaryActionVisibility => Show(CanManage && Action != PackageAction.Uninstall);
    public Visibility RemoveActionVisibility => Show(CanManage && Action == PackageAction.Uninstall);
    public Visibility CancelActionVisibility => Show(IsActive);
    public Visibility InstalledVisibility => Show(IsInstalled && !IsActive);
    public Visibility FailureVisibility => Show(operationState == TaskState.Failed && !IsInstalled);
    public Visibility ProgressVisibility => Show(IsRunning);

    internal void RefreshOperation(PackageOperation? current, bool installed)
    {
        var state = current?.State == TaskState.Cancelled ? null : current?.State;
        var cancelling = current?.CancellationRequested ?? false;
        if (Operation == current && operationState == state && IsInstalled == installed && cancellationRequested == cancelling)
            return;

        Operation = current;
        operationState = state;
        IsInstalled = installed;
        cancellationRequested = cancelling;
        if (!CanManage)
            IsSelected = false;
        OnPropertyChanged(nameof(CanManage));
        OnPropertyChanged(nameof(IsRunning));
        OnPropertyChanged(nameof(CanCancel));
        OnPropertyChanged(nameof(PrimaryActionVisibility));
        OnPropertyChanged(nameof(RemoveActionVisibility));
        OnPropertyChanged(nameof(CancelActionVisibility));
        OnPropertyChanged(nameof(InstalledVisibility));
        OnPropertyChanged(nameof(FailureVisibility));
        OnPropertyChanged(nameof(ProgressVisibility));
        OnPropertyChanged(nameof(CardPadding));
    }

    private static Visibility Show(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;
    public Thickness CardPadding => new(Action == PackageAction.Update ? 42 : 12, 0,
        IsRunning || FailureVisibility == Visibility.Visible ? 144 : 104, 0);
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
