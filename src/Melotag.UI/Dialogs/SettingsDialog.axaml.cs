namespace Melotag.UI.Dialogs;

using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Melotag.Core.Lyrics;
using Melotag.Core.Sources;
using Melotag.Storage;
using Melotag.UI.Localization;
using Melotag.UI.Views;

public partial class SettingsDialog : ModalView
{
    public sealed record LanguageOption(string Code, string Label);
    public sealed record ThemeOption(string Code, string Label);
    public sealed record CountryOption(string Code, string Display);
    public sealed record SourceIntroRow(string Name, string Description);

    private static readonly string[] SourceIntroIds =
    [
        "netease", "qq", "kugou", "kuwo", "musicbrainz", "acoustid",
        "coverart", "itunes", "lastfm", "lrclib",
    ];

    private readonly AppSettings _settings;
    private readonly Action? _onSaved;

    public SettingsDialog()
    {
        InitializeComponent();
        _settings = new AppSettings();
        LimitHeightToGoldenRatio = true;
        HookSettingsNarrowMode();
    }

    public SettingsDialog(AppSettings settings, IReadOnlyList<ITagSource>? sources = null, Action? onSaved = null)
    {
        _settings = settings;
        _onSaved = onSaved;

        InitializeComponent();
        LimitHeightToGoldenRatio = true;
        HookSettingsNarrowMode();

        ThreadsBox.Value = settings.Search.Threads;
        ItemsBox.Value = settings.Search.ItemsPerSource;
        AutoThreadsBox.Value = settings.Search.AutoMatchThreads;

        LastFmKeyBox.Text = settings.Sources.LastFmApiKey;
        ProxyBox.Text = settings.Sources.ProxyUrl;

        var countryCode = string.IsNullOrWhiteSpace(settings.Sources.ITunesCountry)
            ? "CN"
            : settings.Sources.ITunesCountry.Trim().ToUpperInvariant();
        var countries = CreateCountryOptions(countryCode);
        CountryBox.ItemsSource = countries;
        CountryBox.SelectedItem = countries.FirstOrDefault(o =>
            string.Equals(o.Code, countryCode, StringComparison.OrdinalIgnoreCase)) ?? countries[0];

        sources ??= [];
        TagSources.Load(sources, settings.Sources.Tags, SourceDefaults.Tags);
        CoverSources.Load(sources, settings.Sources.Pictures, SourceDefaults.Pictures);
        LyricSources.Load(sources, settings.Sources.Lyrics, SourceDefaults.Lyrics);

        SourceIntroList.ItemsSource = SourceIntroIds
            .Select(id => new SourceIntroRow(
                Localizer.SourceName(id, id),
                Localizer.T($"Source.Intro.{id}")))
            .ToList();

        ReformatBox.IsChecked = settings.Lyrics.ReformatTimeTags;
        RemoveTagsBox.IsChecked = settings.Lyrics.RemoveTimeTags;
        BlankBox.IsChecked = settings.Lyrics.DeleteBlankLines;
        HeadBox.IsChecked = settings.Lyrics.DeleteHeadTags;
        InstrumentBox.IsChecked = settings.Lyrics.DontDownloadLyricWithInstrumentInTitle;
        NormalizeBox.IsChecked = settings.Lyrics.NormalizeTimeTagsOnOpen;
        EncodingBox.ItemsSource = TextFile.EncodingChoices;
        EncodingBox.SelectedItem = settings.Lyrics.Encoding;
        SaveDirBox.Text = settings.Lyrics.SaveDirectory;
        LrcNameBox.Text = settings.Lyrics.FileNameFormat;

        OriginalCoverBox.IsChecked = settings.Pictures.KeepOriginal;
        PicSizeBox.Value = settings.Pictures.MaxSizeKb;
        PicWidthBox.Value = settings.Pictures.MaxWidth;
        PicHeightBox.Value = settings.Pictures.MaxHeight;
        UpdatePictureLimitsEnabled();

        Id3Box.ItemsSource = new[] { "2.3", "2.4" };
        Id3Box.SelectedItem = settings.Writing.Id3v2Version;
        KeepMtimeBox.IsChecked = settings.Writing.KeepModifiedTime;
        WriteLyricsBox.IsChecked = settings.Writing.WriteLyricsToTag;
        PreviewBox.IsChecked = settings.Writing.PreviewBeforeSave;

        var languageOptions = new List<LanguageOption>
        {
            new("auto", Localizer.T("Language.Auto")),
            new("zh-Hans", Localizer.T("Language.Chinese")),
            new("zh-Hant", "繁體中文"),
            new("ja", Localizer.T("Language.Japanese")),
            new("en", Localizer.T("Language.English")),
        };

        var currentLanguage = settings.Ui.Language switch
        {
            "zh-CHS" or "zh-CN" => "zh-Hans",
            "zh-CHT" or "zh-TW" or "zh-HK" or "zh-MO" => "zh-Hant",
            var other => other,
        };
        LanguageBox.ItemsSource = languageOptions;
        LanguageBox.SelectedItem = languageOptions.FirstOrDefault(o =>
            string.Equals(o.Code, currentLanguage, StringComparison.OrdinalIgnoreCase)) ?? languageOptions[0];

        var themeOptions = new List<ThemeOption>
        {
            new("System", Localizer.T("Settings.ThemeSystem")),
            new("Light", Localizer.T("Settings.ThemeLight")),
            new("Dark", Localizer.T("Settings.ThemeDark")),
        };
        var currentTheme = settings.Ui.Theme is "Light" or "Dark" ? settings.Ui.Theme : "System";
        ThemeBox.ItemsSource = themeOptions;
        ThemeBox.SelectedItem = themeOptions.First(o => o.Code == currentTheme);

        CheckUpdatesBox.IsChecked = settings.Ui.CheckForUpdatesOnStartup;
        var updatesAvailable = UpdateUi.IsAvailable;
        CheckUpdatesBox.IsEnabled = updatesAvailable;
        UpdateStoreHint.IsVisible = !updatesAvailable;

        CompactBox.IsChecked = settings.Ui.UseCompactRows;

        // 托盘只在桌面端存在（Android 是单视图应用，没有系统托盘）。
        TrayBox.IsChecked = settings.Ui.CloseToTray;
        var desktop = Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime;
        TrayRow.IsVisible = desktop;
    }

    /// <summary>窄屏（手机）下标签页改放顶部，并且标签头只保留图标。</summary>
    private void HookSettingsNarrowMode() => HookNarrowMode();

    protected override void OnNarrowChanged(bool narrow)
    {
        RootTabs.TabStripPlacement = narrow ? Dock.Top : Dock.Left;
        // 窄屏标签页只保留图标；文字仍通过 TabItem 的 AutomationProperties.Name 提供给读屏。
        SearchTabText.IsVisible = !narrow;
        SourcesTabText.IsVisible = !narrow;
        LyricsTabText.IsVisible = !narrow;
        CoversTabText.IsVisible = !narrow;
        WritingTabText.IsVisible = !narrow;
        UiTabText.IsVisible = !narrow;

        // 设置项输入控件：窄屏铺满卡片可用宽度，宽屏恢复固定 320。
        foreach (var control in new Control[]
                 {
                     ThreadsBox, ItemsBox, AutoThreadsBox, LastFmKeyBox, ProxyBox, CountryBox,
                     EncodingBox, SaveDirBox, LrcNameBox, PicSizeBox, PicWidthBox, PicHeightBox,
                     Id3Box, LanguageBox, ThemeBox,
                 })
        {
            control.Width = narrow ? double.NaN : 320;
            control.HorizontalAlignment = narrow
                ? Avalonia.Layout.HorizontalAlignment.Stretch
                : Avalonia.Layout.HorizontalAlignment.Left;
        }
    }

    private static List<CountryOption> CreateCountryOptions(string currentCode)
    {
        var options = CultureInfo.GetCultures(CultureTypes.SpecificCultures)
            .Select(culture =>
            {
                try
                {
                    return new RegionInfo(culture.Name);
                }
                catch (ArgumentException)
                {
                    return null;
                }
            })
            .Where(region => region is not null && region.TwoLetterISORegionName.Length == 2)
            .GroupBy(region => region!.TwoLetterISORegionName, StringComparer.OrdinalIgnoreCase)
            .Select(group => new CountryOption(
                group.Key,
                $"{group.Key} — {group.First()!.EnglishName}"))
            .OrderBy(option => option.Code, StringComparer.Ordinal)
            .ToList();

        if (options.All(option =>
                !string.Equals(option.Code, currentCode, StringComparison.OrdinalIgnoreCase)))
            options.Insert(0, new CountryOption(currentCode, currentCode));

        return options;
    }

    private void OnOriginalCoverChanged(object? sender, RoutedEventArgs e) => UpdatePictureLimitsEnabled();

    /// <summary>保留原图时，缩放/体积上限不生效。</summary>
    private void UpdatePictureLimitsEnabled()
    {
        var enabled = OriginalCoverBox.IsChecked != true;
        PicSizeBox.IsEnabled = enabled;
        PicWidthBox.IsEnabled = enabled;
        PicHeightBox.IsEnabled = enabled;
    }

    private void OnSave(object? sender, RoutedEventArgs e)
    {
        var proxy = ProxyBox.Text?.Trim() ?? "";
        if (!Http.TryConfigureProxy(proxy))
        {
            Message.Text = Localizer.T("Settings.ProxyInvalid");
            return;
        }

        _settings.Search.Threads = (int)(ThreadsBox.Value ?? 4);
        _settings.Search.ItemsPerSource = (int)(ItemsBox.Value ?? 10);
        _settings.Search.AutoMatchThreads = (int)(AutoThreadsBox.Value ?? 2);

        _settings.Sources.LastFmApiKey = LastFmKeyBox.Text?.Trim() ?? "";
        _settings.Sources.ProxyUrl = proxy;
        _settings.Sources.ITunesCountry = (CountryBox.SelectedItem as CountryOption)?.Code ?? "CN";

        _settings.Sources.Tags = TagSources.GetOrderedIds();
        _settings.Sources.Pictures = CoverSources.GetOrderedIds();
        _settings.Sources.Lyrics = LyricSources.GetOrderedIds();

        _settings.Lyrics.ReformatTimeTags = ReformatBox.IsChecked == true;
        _settings.Lyrics.RemoveTimeTags = RemoveTagsBox.IsChecked == true;
        _settings.Lyrics.DeleteBlankLines = BlankBox.IsChecked == true;
        _settings.Lyrics.DeleteHeadTags = HeadBox.IsChecked == true;
        _settings.Lyrics.DontDownloadLyricWithInstrumentInTitle = InstrumentBox.IsChecked == true;
        _settings.Lyrics.NormalizeTimeTagsOnOpen = NormalizeBox.IsChecked == true;
        _settings.Lyrics.Encoding = EncodingBox.SelectedItem as string ?? "utf-8";
        _settings.Lyrics.SaveDirectory = SaveDirBox.Text?.Trim() ?? "";
        _settings.Lyrics.FileNameFormat = LrcNameBox.Text?.Trim() ?? "";

        _settings.Pictures.KeepOriginal = OriginalCoverBox.IsChecked == true;
        _settings.Pictures.MaxSizeKb = (int)(PicSizeBox.Value ?? 1024);
        _settings.Pictures.MaxWidth = (int)(PicWidthBox.Value ?? 1200);
        _settings.Pictures.MaxHeight = (int)(PicHeightBox.Value ?? 1200);

        _settings.Writing.Id3v2Version = Id3Box.SelectedItem as string ?? "2.3";
        _settings.Writing.KeepModifiedTime = KeepMtimeBox.IsChecked == true;
        _settings.Writing.WriteLyricsToTag = WriteLyricsBox.IsChecked == true;
        _settings.Writing.PreviewBeforeSave = PreviewBox.IsChecked == true;

        _settings.Ui.UseCompactRows = CompactBox.IsChecked == true;
        _settings.Ui.CloseToTray = TrayBox.IsChecked == true;

        _settings.Ui.Theme = (ThemeBox.SelectedItem as ThemeOption)?.Code ?? "System";
        if (Application.Current is { } app)
        {
            app.RequestedThemeVariant = _settings.Ui.Theme switch
            {
                "Dark" => ThemeVariant.Dark,
                "Light" => ThemeVariant.Light,
                _ => ThemeVariant.Default,
            };
        }

        var language = (LanguageBox.SelectedItem as LanguageOption)?.Code ?? "auto";
        _settings.Ui.Language = language;
        Localizer.Instance.SetLanguage(language);
        _settings.Ui.CheckForUpdatesOnStartup = CheckUpdatesBox.IsChecked == true;

        _onSaved?.Invoke();
        Close(true);
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(false);
}
