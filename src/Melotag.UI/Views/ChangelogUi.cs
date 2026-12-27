namespace Melotag.UI.Views;

using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Melotag.Core;
using Melotag.UI.Dialogs;
using Melotag.UI.Localization;
using Melotag.UI.ViewModels;

/// <summary>
/// 启动后弹一次当前版本的更新内容：升级和新装都会提示，记录在
/// <see cref="Melotag.Storage.UiSettings.LastSeenVersion"/>，同一版本不再重复。
/// </summary>
internal static class ChangelogUi
{
    private static bool _shown;

    public static async Task ShowIfNeededAsync(TopLevel? owner, MainWindowViewModel viewModel)
    {
        if (_shown || owner is null) return;
        _shown = true;

        var version = AppInfo.Version;
        if (string.Equals(viewModel.Settings.Ui.LastSeenVersion, version, StringComparison.OrdinalIgnoreCase))
            return;

        var notes = Changelog.ForVersion(version);
        if (string.IsNullOrWhiteSpace(notes))
        {
            MarkSeen(viewModel, version);
            return;
        }

        var content = new StackPanel { Spacing = 10 };
        content.Children.Add(BuildBanner(version));
        content.Children.Add(ReleaseNotesView.Build(notes));
        content.Children.Add(BuildOpenReleaseButton(version));

        var title = Localizer.F("Update.WhatsNew", version);
        var dialog = new InfoDialog(title, content);
        await ModalHost.ShowAsync(owner, dialog, title, 620, 500);

        MarkSeen(viewModel, version);
    }

    /// <summary>品牌渐变横幅：LOGO 同款多色渐变 + 品牌字体，大版本的仪式感。</summary>
    private static Control BuildBanner(string version)
    {
        var app = Application.Current;
        var gradient = app is not null &&
                       app.TryFindResource("BrandGradientBrush", app.ActualThemeVariant, out var brush) &&
                       brush is IBrush background
            ? background
            : Brushes.DodgerBlue;

        var brandFont = app is not null &&
                        app.TryFindResource("BrandFont", app.ActualThemeVariant, out var font) &&
                        font is FontFamily family
            ? family
            : FontFamily.Default;

        return new Border
        {
            Background = gradient,
            CornerRadius = new CornerRadius(12),
            Child = new Border
            {
                // 多色渐变上有亮黄/薄荷色区域，叠一层半透明暗色保证白色文字在所有色段都清晰。
                Background = new SolidColorBrush(Color.FromArgb(0x80, 0x14, 0x0C, 0x2E)),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(18, 14),
                Child = new StackPanel
                {
                    Spacing = 2,
                    Children =
                    {
                        new TextBlock
                        {
                            Text = Localizer.T("App.Name"),
                            FontFamily = brandFont,
                            FontSize = 22,
                            Foreground = Brushes.White,
                        },
                        new TextBlock
                        {
                            Text = $"{version} · {Localizer.T("WhatsNew.Tagline")}",
                            FontSize = 12,
                            Foreground = Brushes.White,
                            Opacity = 0.92,
                        },
                    },
                },
            },
        };
    }

    private static Button BuildOpenReleaseButton(string version)
    {
        var button = new Button { Content = Localizer.T("Update.OpenRelease"), Classes = { "accent" } };
        button.Click += async (_, _) =>
        {
            if (TopLevel.GetTopLevel(button)?.Launcher is { } launcher)
                await launcher.LaunchUriAsync(new Uri($"{ProductInfo.RepositoryUrl}/releases/tag/v{version}"));
        };
        return button;
    }

    private static void MarkSeen(MainWindowViewModel viewModel, string version)
    {
        viewModel.Settings.Ui.LastSeenVersion = version;
        try
        {
            // Android 不在退出时保存设置，这里立即落盘。
            viewModel.SaveSettings();
        }
        catch (Exception)
        {
            // 只读数据目录不应阻止启动，最多下次再提示。
        }
    }
}
