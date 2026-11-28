using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Packages.Core;

namespace Packages.App;

public sealed partial class MainWindow
{
    private void RenderPackageOverview(StackPanel panel, PackageRow row, Package package, PackageInspection data, TextBlock publisher)
    {
        InspectionField? Find(string label) => data.Fields.FirstOrDefault(field =>
            field.Label.Equals(label, StringComparison.OrdinalIgnoreCase));

        var publisherField = Find("Publisher");
        publisher.Text = publisherField?.Value ?? "";
        publisher.Visibility = Show(publisherField is not null);
        if (publisherField is not null)
            SetProvenance(publisher, publisherField);

        var description = Find("Description");
        if (description is not null)
        {
            panel.Children.Add(InspectionHeading("Description"));
            var text = InspectionText(description.Value);
            SetProvenance(text, description);
            panel.Children.Add(text);
        }

        var facts = new Grid { ColumnSpacing = 8, RowSpacing = 8 };
        facts.ColumnDefinitions.Add(new ColumnDefinition());
        facts.ColumnDefinitions.Add(new ColumnDefinition());
        var factCount = 0;

        void AddFact(string label, string value, InspectionField? field = null)
        {
            if (string.IsNullOrWhiteSpace(value))
                return;
            var caption = InspectionText(label);
            caption.Style = (Style)Root.Resources["SecondaryText"];
            var card = new Border
            {
                Style = (Style)Root.Resources["Card"], Padding = new Thickness(12, 8, 12, 8),
                Child = new StackPanel { Spacing = 4, Children = { caption, InspectionText(value) } }
            };
            if (field is not null)
                SetProvenance(card, field);
            if (factCount % 2 == 0)
                facts.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(card, factCount / 2);
            Grid.SetColumn(card, factCount % 2);
            facts.Children.Add(card);
            factCount++;
        }

        var factLabels = new[] { "License", "Architecture", "Installer type" };
        AddFact("Package Manager", string.IsNullOrEmpty(package.Source) ||
            package.Source.Equals(package.Provider, StringComparison.OrdinalIgnoreCase)
            ? package.Provider : $"{package.Provider} / {package.Source}");
        foreach (var label in new[] { "License", "Architecture" })
            if (Find(label) is { } field)
                AddFact(label, field.Value, field);
        AddFact(row.Action == PackageAction.Install ? "Catalog version" : "Installed version", package.Version);
        if (Find("Installer type") is { } installerType)
            AddFact("Installer type", installerType.Value, installerType);
        AddFact("Available version", package.AvailableVersion);
        AddFact("Selected version", package.RequestedVersion ?? "");
        AddFact("Scope", package.Scope);
        panel.Children.Add(facts);

        if (data.Links.Count > 0)
        {
            panel.Children.Add(InspectionHeading("Resources"));
            var resources = new StackPanel { Spacing = 6 };
            foreach (var link in data.Links)
            {
                var label = InspectionLinkLabel(link.Label);
                var content = new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 8,
                    Children = { new FontIcon { Glyph = "\uE774", FontSize = 14 }, new TextBlock { Text = label } }
                };
                var linkButton = new HyperlinkButton
                {
                    Content = content, NavigateUri = link.Address, HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(12, 8, 12, 8)
                };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(linkButton, label);
                resources.Children.Add(new Border { Style = (Style)Root.Resources["Card"], Child = linkButton });
            }
            panel.Children.Add(resources);
        }

        foreach (var field in data.Fields.Where(field => field != publisherField && field != description &&
            !factLabels.Contains(field.Label, StringComparer.OrdinalIgnoreCase) &&
            !field.Label.Equals("Version", StringComparison.OrdinalIgnoreCase)))
            AddInspectionSection(panel, field);
    }

    private static void AddInspectionSection(Panel panel, InspectionField field)
    {
        var heading = InspectionText(field.Label);
        heading.FontSize = 15;
        heading.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        var value = InspectionText(field.Value);
        SetProvenance(value, field);
        panel.Children.Add(new StackPanel { Spacing = 4, Children = { heading, value } });
    }

    private static string InspectionLinkLabel(string label) =>
        label.EndsWith(" Url", StringComparison.OrdinalIgnoreCase) ? label[..^4] : label;

    private TextBlock InspectionHeading(string value)
    {
        var heading = InspectionText(value);
        heading.Style = (Style)Root.Resources["SectionTitle"];
        return heading;
    }

    private static void SetProvenance(FrameworkElement element, InspectionField field) =>
        ToolTipService.SetToolTip(element, $"{field.Origin} · Retrieved {field.RetrievedAt.ToLocalTime():g}");
}
