namespace Melotag.UI.Dialogs;

using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Melotag.UI.Localization;
using Melotag.UI.Views;

public static class LicenseContent
{
    private static readonly (string Name, string License)[] Components =
    [
        ("Avalonia / Avalonia.Desktop / Avalonia.Android", "MIT"),
        ("Avalonia.Themes.Fluent / Fluent2", "MIT"),
        ("Avalonia.Labs.Notifications", "MIT"),
        ("CommunityToolkit.Mvvm", "MIT"),
        ("TagLib#", "LGPL-2.1-only"),
        ("SkiaSharp", "MIT"),
        ("OpenCC", "MIT / Apache-2.0"),
        ("Microsoft.Data.Sqlite", "MIT"),
        ("AcoustID.NET", "LGPL-2.1"),
        ("NAudio", "MIT"),
        ("Tmds.DBus.Protocol", "MIT"),
        ("AndroidX Core / Core SplashScreen", "MIT AND Apache-2.0"),
    ];

    private static readonly (string Name, string License)[] Fonts =
    [
        ("ZCOOL QingKe HuangYou", "SIL OFL 1.1"),
        ("Maple Mono", "SIL OFL 1.1"),
    ];

    public static Control Create(TopLevel? owner)
    {
        var stack = new StackPanel { Spacing = 10 };

        stack.Children.Add(new TextBlock
        {
            Text = Localizer.T("About.AppLicense"),
            TextWrapping = TextWrapping.Wrap,
        });
        stack.Children.Add(new TextBlock
        {
            Text = Localizer.T("About.LicenseHint"),
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.75,
            FontSize = 12,
        });

        var fullLicense = new Button { Content = Localizer.T("About.ViewFullLicense") };
        fullLicense.Click += async (_, _) =>
        {
            var top = TopLevel.GetTopLevel(fullLicense) ?? owner;
            if (top?.Launcher is { } launcher)
                await launcher.LaunchUriAsync(new Uri(AppInfo.LicenseUrl));
        };
        stack.Children.Add(fullLicense);

        AddSection(stack, Localizer.T("About.ThirdParty"), Components);
        AddSection(stack, Localizer.T("About.Fonts"), Fonts);

        return new ScrollViewer
        {
            Content = stack,
            Padding = new Thickness(0, 0, 16, 0),
        };
    }

    private static void AddSection(
        StackPanel stack,
        string title,
        IReadOnlyList<(string Name, string License)> items)
    {
        stack.Children.Add(new TextBlock
        {
            Text = title,
            FontWeight = FontWeight.SemiBold,
            Margin = new Thickness(0, 4, 0, 0),
        });

        foreach (var (name, license) in items)
        {
            var row = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                ColumnSpacing = 12,
            };
            row.Children.Add(new TextBlock
            {
                Text = name,
                TextWrapping = TextWrapping.Wrap,
            });
            var licenseText = new TextBlock
            {
                Text = license,
                Opacity = 0.75,
                TextWrapping = TextWrapping.Wrap,
                HorizontalAlignment = HorizontalAlignment.Right,
            };
            Grid.SetColumn(licenseText, 1);
            row.Children.Add(licenseText);
            stack.Children.Add(row);
        }
    }
}
