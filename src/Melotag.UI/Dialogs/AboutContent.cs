namespace Melotag.UI.Dialogs;

using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Melotag.UI.Localization;
using Melotag.UI.Views;

/// <summary>桌面与 Android 共用的“关于”内容，避免两套文案。</summary>
public static class AboutContent
{
    private static readonly string[] SourceIds =
    [
        "netease", "qq", "kugou", "kuwo", "musicbrainz", "acoustid", "coverart", "itunes", "lastfm", "lrclib",
    ];

    private static readonly Lazy<Avalonia.Media.Imaging.Bitmap> Logo = new(() =>
    {
        using var stream = Avalonia.Platform.AssetLoader.Open(new Uri("avares://Melotag.UI/Assets/melotag-logo.png"));
        return new Avalonia.Media.Imaging.Bitmap(stream);
    });

    /// <summary>品牌字体（ZCOOL QingKe HuangYou 子集），与顶栏、状态栏的「音签 Melotag」保持一致。</summary>
    private static readonly Lazy<FontFamily> BrandFont = new(() =>
        Application.Current?.TryFindResource("BrandFont", out var resource) == true &&
        resource is FontFamily font
            ? font
            : new FontFamily("avares://Melotag.UI/Assets/Fonts#ZCOOL QingKe HuangYou"));

    public static Control Create(TopLevel? owner, bool android = false)
    {
        var stack = new StackPanel { Spacing = 10 };

        // 用 Grid 而非水平 StackPanel：右列拿到剩余宽度，窄屏长描述才能正常换行。
        var header = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            ColumnSpacing = 14,
        };
        var logo = new Image
        {
            Source = Logo.Value,
            Width = 64,
            Height = 64,
        };
        header.Children.Add(logo);
        var headerText = new StackPanel
        {
            Spacing = 3,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock
                {
                    Text = $"{AppInfo.DisplayName} {AppInfo.Version}",
                    FontFamily = BrandFont.Value,
                    FontSize = 20,
                },
                new TextBlock
                {
                    Text = Localizer.T("App.Description"),
                    Opacity = 0.75,
                    TextWrapping = TextWrapping.Wrap,
                },
            },
        };
        Grid.SetColumn(headerText, 1);
        header.Children.Add(headerText);
        stack.Children.Add(header);

        stack.Children.Add(new TextBlock
        {
            Text = ProtectCjkRuns(Localizer.T("About.Features")),
            TextWrapping = TextWrapping.Wrap,
        });

        stack.Children.Add(new TextBlock
        {
            Text = ProtectCjkRuns(Localizer.T("About.Formats")),
            TextWrapping = TextWrapping.Wrap,
        });

        var sources = string.Join(" / ", SourceIds.Select(id => Localizer.SourceName(id, id)));
        stack.Children.Add(new TextBlock
        {
            Text = ProtectCjkRuns(Localizer.F("App.SourcesLine", sources)),
            TextWrapping = TextWrapping.Wrap,
        });

        if (android)
        {
            stack.Children.Add(new TextBlock
            {
                Text = ProtectCjkRuns(Localizer.T("App.AndroidNote")),
                TextWrapping = TextWrapping.Wrap,
            });
        }

        stack.Children.Add(new TextBlock
        {
            Text = Localizer.T("About.LicenseSummary"),
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.8,
        });

        stack.Children.Add(new TextBlock
        {
            Text = AppInfo.RepositoryUrl,
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.7,
            FontSize = 12,
        });

        var buttons = new WrapPanel { Orientation = Orientation.Horizontal };

        Button AddButton(string key)
        {
            var button = new Button
            {
                Content = Localizer.T(key),
                Margin = new Thickness(0, 0, 8, 6),
            };
            buttons.Children.Add(button);
            return button;
        }

        var repository = AddButton("About.Repository");
        repository.Click += async (_, _) =>
        {
            var top = TopLevel.GetTopLevel(repository) ?? owner;
            if (top?.Launcher is { } launcher)
                await launcher.LaunchUriAsync(new Uri(AppInfo.RepositoryUrl));
        };

        var checkUpdates = AddButton("About.CheckUpdates");
        checkUpdates.Click += async (_, _) =>
        {
            var top = TopLevel.GetTopLevel(checkUpdates) ?? owner;
            await new UpdateUi().ShowManualAsync(top);
        };

        var licenses = AddButton("About.Licenses");
        licenses.Click += async (_, _) =>
        {
            var top = TopLevel.GetTopLevel(licenses) ?? owner;
            var dialog = new InfoDialog(Localizer.T("About.Licenses"), LicenseContent.Create(top));
            await ModalHost.ShowAsync(top, dialog, Localizer.T("About.Licenses"), 560, 560);
        };

        stack.Children.Add(buttons);
        return new ScrollViewer
        {
            Content = stack,
            Padding = new Thickness(0, 0, 16, 0),
        };
    }

    private static string ProtectCjkRuns(string text)
    {
        if (!Localizer.Instance.CurrentLanguage.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
            return text;

        var builder = new System.Text.StringBuilder(text.Length * 2);
        for (var i = 0; i < text.Length; i++)
        {
            if (i > 0 && IsHan(text[i - 1]) && IsHan(text[i]))
                builder.Append('\u2060');
            builder.Append(text[i]);
        }

        return builder.ToString();
    }

    private static bool IsHan(char c) =>
        c is >= '\u3400' and <= '\u4DBF' or >= '\u4E00' and <= '\u9FFF';
}
