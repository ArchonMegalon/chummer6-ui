using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using System.Reflection;

namespace Chummer.Avalonia;

internal sealed class DesktopAboutWindow : Window
{
    public DesktopAboutWindow()
    {
        AboutAssemblyProjection projection = BuildProjection();
        Title = $"About Chummer6 · {projection.Version}";
        Width = 784;
        Height = 561;
        MinWidth = 720;
        MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        Content = DesktopShellTheme.CreateWindowSurface(
            new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("0.35*,0.65*"),
                RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto,*,*"),
                ColumnSpacing = 12,
                RowSpacing = 8,
                Children =
                {
                    BuildLogoPanel(),
                    BuildTextBlock(projection.Product, fontSize: 18, fontWeight: FontWeight.SemiBold).At(0, 1),
                    new SelectableTextBlock
                    {
                        Name = "AboutVersion",
                        Text = $"Version {projection.Version}",
                        FontSize = 15,
                        FontWeight = FontWeight.SemiBold,
                        TextWrapping = TextWrapping.Wrap
                    }.At(1, 1),
                    BuildTextBlock(projection.Copyright).At(2, 1),
                    BuildTextBlock(projection.Company).At(3, 1),
                    BuildReadOnlyPanel(projection.Description).At(4, 1),
                    BuildReadOnlyPanel(projection.Disclaimer).At(5, 1),
                    BuildReadOnlyPanel(projection.Contributors).At(5, 0)
                }
            },
            padding: 12);
    }

    public static async Task ShowAsync(Window owner)
    {
        ArgumentNullException.ThrowIfNull(owner);

        DesktopAboutWindow dialog = new();
        if (owner.Icon is not null)
        {
            dialog.Icon = owner.Icon;
        }

        await dialog.ShowDialog(owner);
    }

    private static Control BuildLogoPanel()
    {
        Control content;
        try
        {
            using Stream stream = AssetLoader.Open(new Uri("avares://Chummer.Avalonia/Assets/chummer6-icon-preview.png"));
            content = new Image
            {
                Source = new Bitmap(stream),
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch
            };
        }
        catch
        {
            content = BuildTextBlock("Chummer6", fontSize: 26, fontWeight: FontWeight.Bold, horizontalAlignment: HorizontalAlignment.Center);
        }

        Border border = DesktopShellTheme.CreateUtilityPanel(content, padding: 12, cornerRadius: 6);

        Grid.SetColumn(border, 0);
        Grid.SetRow(border, 0);
        Grid.SetRowSpan(border, 5);
        return border;
    }

    private static TextBlock BuildTextBlock(
        string text,
        double fontSize = 13,
        FontWeight? fontWeight = null,
        HorizontalAlignment horizontalAlignment = HorizontalAlignment.Left)
        => new()
        {
            Text = text,
            FontSize = fontSize,
            FontWeight = fontWeight ?? FontWeight.Normal,
            TextWrapping = TextWrapping.Wrap,
            HorizontalAlignment = horizontalAlignment,
            VerticalAlignment = VerticalAlignment.Center
        };

    private static Control BuildReadOnlyPanel(string text)
        => DesktopShellTheme.CreateUtilityPanel(
            new TextBlock
            {
                Text = text,
                TextWrapping = TextWrapping.Wrap
            },
            padding: 8,
            cornerRadius: 4);

    private static AboutAssemblyProjection BuildProjection()
    {
        // The Avalonia project carries the release stamp even when a separate host launches it.
        Assembly assembly = typeof(DesktopAboutWindow).Assembly;
        string product = assembly.GetCustomAttribute<AssemblyProductAttribute>()?.Product?.Trim()
            ?? "Chummer6";
        string version = ResolveVersion(
            ReadAssemblyMetadata(assembly, "ChummerDesktopReleaseVersion"),
            assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion,
            assembly.GetName().Version);
        string? description = assembly.GetCustomAttribute<AssemblyDescriptionAttribute>()?.Description?.Trim();
        if (string.IsNullOrWhiteSpace(description))
        {
            description = "Chummer6 desktop preview focused on Chummer5a-faithful workflow parity.";
        }

        string? company = assembly.GetCustomAttribute<AssemblyCompanyAttribute>()?.Company?.Trim();
        if (string.IsNullOrWhiteSpace(company))
        {
            company = "ArchonMegalon";
        }

        string? copyright = assembly.GetCustomAttribute<AssemblyCopyrightAttribute>()?.Copyright?.Trim();
        if (string.IsNullOrWhiteSpace(copyright))
        {
            copyright = "Licensed GNU GPLv3";
        }

        return new AboutAssemblyProjection(
            Product: product,
            Version: version,
            Description: description,
            Company: company,
            Copyright: copyright,
            Contributors: "Thank you to all GitHub contributors, testers, and table crews keeping Chummer usable.",
            Disclaimer: "Chummer is community software. Shadowrun and related marks remain the property of their respective owners.");
    }

    internal static string ResolveVersion(string? release, string? informational, Version? assemblyVersion)
    {
        if (!string.IsNullOrWhiteSpace(release))
            return release.Trim();
        if (!string.IsNullOrWhiteSpace(informational))
            return informational.Trim();
        return assemblyVersion?.ToString() ?? "dev";
    }

    private static string? ReadAssemblyMetadata(Assembly assembly, string key)
        => assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(attribute => string.Equals(attribute.Key, key, StringComparison.Ordinal))
            ?.Value;

    private readonly record struct AboutAssemblyProjection(
        string Product,
        string Version,
        string Description,
        string Company,
        string Copyright,
        string Contributors,
        string Disclaimer);
}

internal static class DesktopAboutWindowLayoutExtensions
{
    public static T At<T>(this T control, int row, int column, int rowSpan = 1, int columnSpan = 1)
        where T : Control
    {
        Grid.SetRow(control, row);
        Grid.SetColumn(control, column);
        if (rowSpan > 1)
        {
            Grid.SetRowSpan(control, rowSpan);
        }

        if (columnSpan > 1)
        {
            Grid.SetColumnSpan(control, columnSpan);
        }

        return control;
    }
}
