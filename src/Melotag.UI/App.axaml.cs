namespace Melotag.UI;

using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using Avalonia.Threading;
using Melotag.Core.Abstractions;
using Melotag.Storage;
using Melotag.Tags;
using Melotag.UI.Localization;
using Melotag.UI.ViewModels;
using Melotag.UI.Views;

/// <summary>
/// 组合根：桌面（Classic）与 Android（单视图）共用同一份服务装配。
/// 平台差异只通过 Melotag.UI.Platform.PlatformServices 注入。
/// </summary>
public partial class App : Application
{
    /// <summary>桌面"打开方式"传入的路径，由 Program 在启动前设置。</summary>
    public static IReadOnlyList<string> StartupPaths { get; set; } = [];

    public MainWindowViewModel? ViewModel { get; private set; }

    public override void OnFrameworkInitializationCompleted()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

        var settingsStore = new JsonSettingsStore();
        var settings = settingsStore.Load();

        Localizer.Instance.SetLanguage(Localizer.ResolveLanguage(settings.Ui.Language));
        ApplyUiFont();
        ApplyPlatformStrings();
        Localizer.Instance.LanguageChanged += ApplyUiFont;
        Localizer.Instance.LanguageChanged += ApplyPlatformStrings;

        ApplyTheme(settings.Ui.Theme);

        var tagStore = new TagLibTagStore();
        IHistoryStore historyStore;
        try
        {
            var sqliteHistory = new SqliteHistoryStore();
            sqliteHistory.Initialize();
            historyStore = sqliteHistory;
        }
        catch
        {
            // 历史记录是辅助功能，数据库不可用时降级为空历史，不能阻断启动。
            historyStore = new NullHistoryStore();
        }

        Core.Sources.Http.TryConfigureProxy(settings.Sources.ProxyUrl);

        var searchService = new Core.Sources.TagSearchService(
        [
            new Core.Sources.NeteaseSource(),
            new Core.Sources.QQMusicSource(),
            new Core.Sources.KugouSource(),
            new Core.Sources.KuwoSource(),
            new Core.Sources.MusicBrainzSource(),
            new Core.Sources.CoverArtArchiveSource(),
            new Core.Sources.ITunesSource(() => settings.Sources.ITunesCountry),
            new Core.Sources.LastFmSource(() => settings.Sources.LastFmApiKey),
            new Core.Sources.LrclibSource(),
            new Core.Sources.AcoustIdSource(Platform.PlatformServices.Fingerprinter),
        ]);

        var coverService = new Core.Services.CoverService();

        var viewModel = new MainWindowViewModel(
            tagStore, searchService, coverService, historyStore, settingsStore, settings,
            Platform.PlatformServices.Host);
        ViewModel = viewModel;

        switch (ApplicationLifetime)
        {
            case IClassicDesktopStyleApplicationLifetime desktop:
            {
                var window = new MainWindow { DataContext = viewModel };
                window.Opened += (_, _) => Dispatcher.UIThread.Post(
                    () => _ = ChangelogUi.ShowIfNeededAsync(window, viewModel),
                    DispatcherPriority.Background);
                desktop.MainWindow = window;
                desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
                break;
            }

            case IActivityApplicationLifetime activity:
            {
                // Android 每次重建 Activity 都应创建新的 MainView；复用旧视图会丢失新 TopLevel 的返回键订阅。
                activity.MainViewFactory = () => CreateMobileView(viewModel);
                break;
            }

            case ISingleViewApplicationLifetime single:
            {
                single.MainView = CreateMobileView(viewModel);
                break;
            }
        }

        if (settings.Ui.CheckForUpdatesOnStartup && UpdateUi.IsAvailable)
            _ = new UpdateUi().CheckOnStartupAsync(viewModel);

        if (StartupPaths.Count > 0)
            _ = viewModel.AddPathsAsync(StartupPaths);

        base.OnFrameworkInitializationCompleted();
    }

    private static MobileShellView CreateMobileView(MainWindowViewModel viewModel)
    {
        var view = new MobileShellView { DataContext = viewModel };
        view.Loaded += (_, _) =>
        {
            Platform.PlatformServices.NotifyContentReady?.Invoke();
            Dispatcher.UIThread.Post(
                () => _ = ChangelogUi.ShowIfNeededAsync(TopLevel.GetTopLevel(view), viewModel),
                DispatcherPriority.Background);
        };
        return view;
    }

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    /// <summary>应用界面主题偏好，并同步给平台（Android 据此匹配系统启动画面）。</summary>
    public void ApplyTheme(string? theme)
    {
        RequestedThemeVariant = theme switch
        {
            "Dark" => ThemeVariant.Dark,
            "Light" => ThemeVariant.Light,
            _ => ThemeVariant.Default,
        };

        Platform.PlatformServices.ApplySystemTheme?.Invoke(theme switch
        {
            "Dark" => true,
            "Light" => false,
            _ => null,
        });
    }

    /// <summary>界面字体随语言切换：中日英各自用当前平台上显示效果最好的系统字体。</summary>
    private void ApplyUiFont()
    {
        Resources["UiFontFamily"] = Platform.PlatformFonts.For(Localizer.Instance.CurrentLanguage);
    }

    /// <summary>覆盖 Fluent2 主题内置的文本选择菜单文案（剪切/复制/粘贴），跟随应用语言。</summary>
    private void ApplyPlatformStrings()
    {
        Resources["StringTextFlyoutCutText"] = Localizer.T("TextFlyout.Cut");
        Resources["StringTextFlyoutCopyText"] = Localizer.T("TextFlyout.Copy");
        Resources["StringTextFlyoutPasteText"] = Localizer.T("TextFlyout.Paste");
    }
}
