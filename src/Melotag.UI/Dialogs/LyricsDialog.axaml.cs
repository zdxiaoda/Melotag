namespace Melotag.UI.Dialogs;

using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Melotag.Core.Abstractions;
using Melotag.Core.Lyrics;
using Melotag.Core.Sources;
using Melotag.Storage;
using Melotag.UI.Localization;
using Melotag.UI.ViewModels;
using Melotag.UI.Views;

public partial class LyricsDialog : ModalView
{
    private readonly TagSearchService? _search;
    private readonly AppSettings? _settings;
    private readonly TrackRowViewModel? _row;
    private readonly List<TagCandidate> _results = [];
    private CancellationTokenSource? _cts;
    private int _searchVersion;

    public LyricsDialog()
    {
        InitializeComponent();
        Highlight.Target = Editor;
        HookNarrowMode();
    }

    public LyricsDialog(TagSearchService search, AppSettings settings, TrackRowViewModel row)
    {
        _search = search;
        _settings = settings;
        _row = row;

        InitializeComponent();
        Highlight.Target = Editor;
        HookNarrowMode();

        Editor.Text = row.Lyrics ?? "";
        if (settings.Lyrics.NormalizeTimeTagsOnOpen) NormalizeTimeTags();

        EncodingCombo.ItemsSource = TextFile.EncodingChoices;
        EncodingCombo.SelectedItem = settings.Lyrics.Encoding;

        Reformat.IsChecked = settings.Lyrics.ReformatTimeTags;
        DeleteBlank.IsChecked = settings.Lyrics.DeleteBlankLines;
        DeleteHead.IsChecked = settings.Lyrics.DeleteHeadTags;
    }

    protected override void OnNarrowChanged(bool narrow)
    {
        if (narrow)
        {
            JumpBar.ColumnDefinitions = new ColumnDefinitions("*");
            JumpBar.RowDefinitions = new RowDefinitions("Auto,Auto");
            JumpBar.RowSpacing = 6;
            Grid.SetRow(JumpGroup, 0);
            Grid.SetColumn(JumpGroup, 0);
            Grid.SetRow(WrapBox, 1);
            Grid.SetColumn(WrapBox, 0);
            WrapBox.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left;
        }
        else
        {
            JumpBar.ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto");
            JumpBar.RowDefinitions = new RowDefinitions("Auto");
            JumpBar.RowSpacing = 0;
            Grid.SetRow(JumpGroup, 0);
            Grid.SetColumn(JumpGroup, 0);
            Grid.SetRow(WrapBox, 0);
            Grid.SetColumn(WrapBox, 2);
            WrapBox.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch;
        }
    }

    public string? ResultLyrics { get; private set; }

    private async void OnSearch(object? sender, RoutedEventArgs e)
    {
        if (_search is null || _settings is null || _row is null) return;

        // 版本号守卫：迟到的旧搜索结果不能覆盖新一次搜索，进度条也只有最新一次能收起。
        var version = ++_searchVersion;
        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        var token = _cts.Token;

        Progress.IsVisible = true;
        Status.Text = Localizer.T("Search.LyricsSearching");
        ResultCombo.ItemsSource = null;
        _results.Clear();

        var query = new TagQuery
        {
            Title = _row.Title,
            Artist = _row.Artist,
            Album = _row.Album,
            FileName = _row.FileName,
            Duration = _row.Info?.Duration,
        };

        try
        {
            var results = await _search.SearchAsync(
                query,
                SourceCapability.Lyrics,
                _settings.Sources.Lyrics,
                _settings.Search.ItemsPerSource,
                _settings.Search.Threads,
                token);

            if (version != _searchVersion) return;

            _results.AddRange(results);
            ResultCombo.ItemsSource = results.Select(DescribeResult).ToList();
            if (results.Count > 0) ResultCombo.SelectedIndex = 0;
            var statusText = results.Count == 0
                ? Localizer.T("Search.LyricsNotFound")
                : Localizer.F("Search.LyricsCount", results.Count);
            Status.Text = $"{statusText} · {SourceStatusUi.Describe(_search, SourceCapability.Lyrics, _settings.Sources.Lyrics)}";
        }
        catch (OperationCanceledException)
        {
            if (version == _searchVersion)
                Status.Text = Localizer.T("Search.Cancelled");
        }
        catch (Exception ex)
        {
            if (version == _searchVersion)
                Status.Text = Localizer.F("Search.Failed", ex.Message);
        }
        finally
        {
            if (version == _searchVersion)
                Progress.IsVisible = false;
        }
    }

    private static string DescribeResult(TagCandidate candidate)
    {
        var parts = new[] { candidate.Title, candidate.Artist, candidate.Album }
            .Where(s => !string.IsNullOrWhiteSpace(s));
        var text = string.Join(" · ", parts);
        return string.IsNullOrWhiteSpace(text)
            ? $"{candidate.SourceId} · {candidate.Detail}"
            : $"{candidate.SourceId} · {text}";
    }

    private void OnResultChanged(object? sender, SelectionChangedEventArgs e)
    {
        var index = ResultCombo.SelectedIndex;
        if (index < 0 || index >= _results.Count) return;
        if (string.IsNullOrWhiteSpace(_results[index].LyricsText)) return;
        Editor.Text = _results[index].LyricsText;
    }

    private void OnWrapChanged(object? sender, RoutedEventArgs e)
    {
        if (Editor is null) return;
        Editor.TextWrapping = WrapBox.IsChecked == true ? TextWrapping.Wrap : TextWrapping.NoWrap;
    }

    private void OnOptionsToggled(object? sender, RoutedEventArgs e)
    {
        if (OptionsPanel is null) return;
        OptionsPanel.IsVisible = OptionsToggle.IsChecked == true;
    }

    private void OnJumpLine(object? sender, RoutedEventArgs e)
    {
        var text = Editor.Text ?? "";
        var lineCount = Math.Max(1, text.Count(c => c == '\n') + 1);
        var line = (int)(LineBox.Value ?? 1);
        if (line < 1 || line > lineCount)
        {
            LineStatus.Text = Localizer.T("Lyrics.LineOutOfRange");
            return;
        }

        var index = 0;
        for (var i = 1; i < line; i++)
            index = text.IndexOf('\n', index) + 1;

        Editor.Focus();
        Editor.SelectionStart = index;
        Editor.SelectionEnd = index;
        Editor.CaretIndex = index;
        LineStatus.Text = Localizer.F("Lyrics.JumpedToLine", line);
    }

    private void OnApplyOps(object? sender, RoutedEventArgs e)
    {
        var text = Editor.Text ?? "";
        if (text.Length == 0) return;

        var doc = LrcDocument.Parse(text);
        if (Reformat.IsChecked == true) doc.ReformatTimeTags();
        if (RemoveTags.IsChecked == true) doc.RemoveTimeTags();
        if (DeleteBlank.IsChecked == true) doc.RemoveBlankLines();
        if (DeleteHead.IsChecked == true) doc.RemoveHeadTags();

        var shift = (double)(ShiftBox.Value ?? 0);
        if (Math.Abs(shift) > 0.001) doc.Shift(TimeSpan.FromSeconds(shift));

        Editor.Text = doc.ToLrcText();
        Message.Text = Localizer.T("Lyrics.Applied");
    }

    private void OnNormalizeTimeTags(object? sender, RoutedEventArgs e) =>
        Message.Text = NormalizeTimeTags()
            ? Localizer.T("Lyrics.Normalized")
            : Localizer.T("Lyrics.NothingToNormalize");

    /// <summary>把时间戳统一成固定宽度，文本没变时返回 false。</summary>
    private bool NormalizeTimeTags()
    {
        var text = Editor.Text ?? "";
        var normalized = LrcDocument.NormalizeTimeTagWidths(text);
        if (normalized == text) return false;

        Editor.Text = normalized;
        return true;
    }

    private async void OnImport(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;

        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Localizer.T("Lyrics.ImportTitle"),
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType(Localizer.T("Lyrics.FileType")) { Patterns = ["*.lrc", "*.txt"] }],
        });

        if (files.Count == 0) return;

        await using var stream = await files[0].OpenReadAsync();
        var text = TextFile.ReadAllText(stream, out var encoding);
        Editor.Text = text;
        if (_settings?.Lyrics.NormalizeTimeTagsOnOpen == true) NormalizeTimeTags();
        Message.Text = Localizer.F("Lyrics.Imported", encoding);
    }

    private async void OnSaveLrc(object? sender, RoutedEventArgs e)
    {
        if (_settings is null) return;
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;

        var suggested = (_row?.FileName ?? "lyrics") + ".lrc";
        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = Localizer.T("Lyrics.SaveTitle"),
            SuggestedFileName = suggested,
            DefaultExtension = "lrc",
            FileTypeChoices = [new FilePickerFileType(Localizer.T("Lyrics.FileType")) { Patterns = ["*.lrc"] }],
        });

        if (file is null) return;

        var encoding = EncodingCombo.SelectedItem as string ?? _settings.Lyrics.Encoding;
        await using var stream = await file.OpenWriteAsync();
        TextFile.WriteAllText(stream, Editor.Text ?? "", encoding);
        Message.Text = Localizer.F("Lyrics.Saved", file.Name, encoding);
    }

    private void OnOk(object? sender, RoutedEventArgs e)
    {
        ResultLyrics = Editor.Text;
        Close(true);
    }

    private void OnCancel(object? sender, RoutedEventArgs e)
    {
        // 关闭后不再接受任何迟到的搜索结果。
        _searchVersion++;
        _cts?.Cancel();
        Close(false);
    }
}
