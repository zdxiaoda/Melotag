namespace Melotag.UI.Views;

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Melotag.Core.Services;
using Melotag.UI.Dialogs;
using Melotag.UI.Localization;
using Melotag.UI.Platform;
using Melotag.UI.ViewModels;

/// <summary>GitHub Releases 更新检查：启动静默提示 + 手动检查对话框。</summary>
public sealed class UpdateUi
{
    private readonly UpdateService _service = new();

    /// <summary>Microsoft Store 安装版本禁用应用内更新检查，由商店负责更新。</summary>
    public static bool IsAvailable => !Platform.PlatformServices.UpdatesDisabledByStore;

    public async Task CheckOnStartupAsync(MainWindowViewModel viewModel)
    {
        if (!IsAvailable) return;

        var info = await _service.CheckLatestAsync(AppInfo.Version, CancellationToken.None);
        if (info is not { IsNewer: true }) return;

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            var message = Localizer.F("Update.AvailableStatus", info.Version);
            viewModel.StatusText = message;
            viewModel.Notify(Localizer.T("Notify.UpdateTitle"), message, PlatformNotificationSeverity.Info);
        });
    }

    public async Task ShowManualAsync(TopLevel? owner)
    {
        if (!IsAvailable)
        {
            var note = new TextBlock
            {
                Text = Localizer.T("Update.StoreManaged"),
                TextWrapping = TextWrapping.Wrap,
            };
            var infoDialog = new InfoDialog(Localizer.T("Menu.Help.CheckUpdates"), note);
            await ModalHost.ShowAsync(owner, infoDialog, Localizer.T("Menu.Help.CheckUpdates"), 520, 260);
            return;
        }

        var info = await _service.CheckLatestAsync(AppInfo.Version, CancellationToken.None);

        var content = new StackPanel { Spacing = 10 };
        var message = info is null
            ? Localizer.T("Update.Failed")
            : info.IsNewer
                ? Localizer.F("Update.NewVersion", info.Version, AppInfo.Version)
                : Localizer.F("Update.Latest", AppInfo.Version);

        content.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap });

        Button? openRelease = null;
        if (info is { IsNewer: true })
        {
            content.Children.Add(string.IsNullOrWhiteSpace(info.Notes)
                ? new TextBlock { Text = Localizer.T("Update.NoNotes"), TextWrapping = TextWrapping.Wrap }
                : ReleaseNotesView.Build(info.Notes, scrollable: false));

            var open = new Button { Content = Localizer.T("Update.OpenRelease"), Classes = { "accent" } };
            open.Click += async (_, _) =>
            {
                // 只允许打开本仓库的 GitHub Release 页面，避免被篡改的响应诱导打开任意 URI scheme。
                if (!Uri.TryCreate(info.Url, UriKind.Absolute, out var uri) ||
                    uri.Scheme != Uri.UriSchemeHttps ||
                    !string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase) ||
                    !uri.AbsolutePath.StartsWith("/zdxiaoda/Melotag/", StringComparison.OrdinalIgnoreCase))
                    return;
                var top = TopLevel.GetTopLevel(open) ?? owner;
                if (top?.Launcher is { } launcher)
                    await launcher.LaunchUriAsync(uri);
            };
            openRelease = open;
        }
        else if (info is not null && !string.IsNullOrWhiteSpace(info.Notes))
        {
            // 已是最新：把当前版本的更新日志一并展示（来源为内置 CHANGELOG）。
            content.Children.Add(new TextBlock
            {
                Text = Localizer.F("Update.WhatsNew", AppInfo.Version),
                FontWeight = FontWeight.SemiBold,
            });
            content.Children.Add(ReleaseNotesView.Build(info.Notes, scrollable: false));
        }

        var scroller = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(0, 0, 16, 0),
            Content = content,
        };
        var dialog = new InfoDialog(Localizer.T("Menu.Help.CheckUpdates"), scroller)
        {
            FooterAction = openRelease,
        };
        await ModalHost.ShowAsync(owner, dialog, Localizer.T("Menu.Help.CheckUpdates"), 560, 420);
    }
}
