using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;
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
    public bool CanManage => Package.CanManage;
    public Thickness CardPadding => new(Action == PackageAction.Update ? 42 : 12, 0, 104, 0);
    public Visibility SelectionVisibility => Action == PackageAction.Update ? Visibility.Visible : Visibility.Collapsed;
    public string AccessibleSelection => $"Select {Name}";

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    public string Metadata => string.Join("  ·  ", new[]
    {
        Package.Provider,
        Package.Source.Equals(Package.Provider, StringComparison.OrdinalIgnoreCase) ? "" : Package.Source,
        Package.Id, Package.Scope,
        Package.AvailableVersion.Length == 0 || Action != PackageAction.Update
            ? Package.Version : $"{Package.Version} → {Package.AvailableVersion}"
    }.Where(value => value.Length > 0));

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
