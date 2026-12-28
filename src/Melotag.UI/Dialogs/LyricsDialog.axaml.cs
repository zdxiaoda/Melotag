namespace Melotag.UI.Dialogs;

using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Melotag.Core.Abstractions;
using Melotag.Core.Models;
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
    private bool _settingEditor;
    private bool _editorTouched;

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

        Editor.TextChanged += (_, _) =>
        {
            if (!_settingEditor) _editorTouched = true;
        };
        SetEditorText(row.Lyrics ?? "");
        _editorTouched = !string.IsNullOrWhiteSpace(row.Lyrics);
        if (settings.Lyrics.NormalizeTimeTagsOnOpen) NormalizeTimeTags();

        EncodingCombo.ItemsSource = TextFile.EncodingChoices;
        EncodingCombo.SelectedItem = settings.Lyrics.Encoding;

        Reformat.IsChecked = settings.Lyrics.ReformatTimeTags;
        RemoveTags.IsChecked = settings.Lyrics.RemoveTimeTags;
        DeleteBlank.IsChecked = settings.Lyrics.DeleteBlankLines;
        DeleteHead.IsChecked = settings.Lyrics.DeleteHeadTags;
    }

    private void SetEditorText(string text)
    {
        _settingEditor = true;
        try { Editor.Text = text; }
        finally { _settingEditor = false; }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _searchVersion++;
        _cts?.Cancel();
        _cts = null;
        base.OnDetachedFromVisualTree(e);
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
            FileName = _row.FileNameWithoutExtension,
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

            var skipInstrumental = _settings.Lyrics.DontDownloadLyricWithInstrumentInTitle;
            _results.AddRange(results.Where(c => !skipInstrumental || !IsInstrumentalCandidate(c)));
            ResultCombo.ItemsSource = _results.Select(DescribeResult).ToList();
            // 用户已在编辑内容时不要用搜索结果自动覆盖，交给用户手动选择候选。
            if (_results.Count > 0 && !_editorTouched && ResultCombo.SelectedIndex != 0)
                ResultCombo.SelectedIndex = 0;
            var statusText = _results.Count == 0
                ? Localizer.T("Search.LyricsNotFound")
                : Localizer.F("Search.LyricsCount", _results.Count);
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
        var sourceName = Localizer.SourceName(candidate.SourceId, candidate.SourceId);
        return string.IsNullOrWhiteSpace(text)
            ? $"{sourceName} · {candidate.Detail}"
            : $"{sourceName} · {text}";
    }

    internal static bool IsInstrumentalCandidate(TagCandidate candidate)
    {
        var title = $"{candidate.Title} {candidate.Detail}";
        return title.Contains("伴奏", StringComparison.OrdinalIgnoreCase) ||
               title.Contains("纯音乐", StringComparison.OrdinalIgnoreCase) ||
               title.Contains("instrumental", StringComparison.OrdinalIgnoreCase) ||
               title.Contains("off vocal", StringComparison.OrdinalIgnoreCase) ||
               title.Contains("karaoke", StringComparison.OrdinalIgnoreCase);
    }

    private void OnResultChanged(object? sender, SelectionChangedEventArgs e)
    {
        var index = ResultCombo.SelectedIndex;
        if (index < 0 || index >= _results.Count) return;
        var lyrics = _results[index].LyricsText;
        if (string.IsNullOrWhiteSpace(lyrics)) return;
        if (_settings?.Lyrics.ReformatTimeTags == true)
        {
            var doc = LrcDocument.Parse(lyrics);
            doc.ReformatTimeTags();
            lyrics = doc.ToLrcText();
        }
        SetEditorText(lyrics);
        _editorTouched = false;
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
        // 先移除时间戳再重排，避免 [t1][t2] 被拆成两行重复歌词。
        if (RemoveTags.IsChecked == true) doc.RemoveTimeTags();
        if (Reformat.IsChecked == true) doc.ReformatTimeTags();
        if (DeleteBlank.IsChecked == true) doc.RemoveBlankLines();
        if (DeleteHead.IsChecked == true) doc.RemoveHeadTags();

        var shift = (double)(ShiftBox.Value ?? 0);
        if (Math.Abs(shift) > 0.001) doc.Shift(TimeSpan.FromSeconds(shift));

        SetEditorText(doc.ToLrcText());
        _editorTouched = true;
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

        SetEditorText(normalized);
        return true;
    }

    private async void OnImport(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;

        try
        {
            var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = Localizer.T("Lyrics.ImportTitle"),
                AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType(Localizer.T("Lyrics.FileType")) { Patterns = ["*.lrc", "*.txt"] }],
            });

            if (files.Count == 0) return;

            await using var stream = await files[0].OpenReadAsync();
            var text = TextFile.ReadAllText(stream, out var encoding);
            SetEditorText(text);
            _editorTouched = true;
            if (_settings?.Lyrics.NormalizeTimeTagsOnOpen == true) NormalizeTimeTags();
            Message.Text = Localizer.F("Lyrics.Imported", encoding);
        }
        catch (Exception ex)
        {
            Message.Text = Localizer.F("Lyrics.ImportFailed", ex.Message);
        }
    }

    private async void OnSaveLrc(object? sender, RoutedEventArgs e)
    {
        if (_settings is null) return;
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;

        try
        {
            var suggested = BuildSuggestedLrcName();
            IStorageFolder? startFolder = null;
            if (!string.IsNullOrWhiteSpace(_settings.Lyrics.SaveDirectory))
            {
                try { startFolder = await storage.TryGetFolderFromPathAsync(_settings.Lyrics.SaveDirectory); }
                catch { /* 无效目录回退到系统默认位置 */ }
            }

            var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = Localizer.T("Lyrics.SaveTitle"),
                SuggestedFileName = suggested,
                SuggestedStartLocation = startFolder,
                DefaultExtension = "lrc",
                FileTypeChoices = [new FilePickerFileType(Localizer.T("Lyrics.FileType")) { Patterns = ["*.lrc"] }],
            });

            if (file is null) return;

            var encoding = EncodingCombo.SelectedItem as string ?? _settings.Lyrics.Encoding;
            await using var stream = await file.OpenWriteAsync();
            TextFile.WriteAllText(stream, Editor.Text ?? "", encoding);
            Message.Text = Localizer.F("Lyrics.Saved", file.Name, encoding);
        }
        catch (Exception ex)
        {
            Message.Text = Localizer.F("Lyrics.SaveFailed", ex.Message);
        }
    }

    private string BuildSuggestedLrcName()
    {
        var format = _settings?.Lyrics.FileNameFormat?.Trim();
        if (string.IsNullOrEmpty(format)) format = "{title}";

        var title = TrackTags.Normalize(_row?.Title) ?? _row?.FileNameWithoutExtension ?? "lyrics";
        var name = format
            .Replace("{title}", title, StringComparison.OrdinalIgnoreCase)
            .Replace("{artist}", _row?.Artist ?? "", StringComparison.OrdinalIgnoreCase)
            .Replace("{album}", _row?.Album ?? "", StringComparison.OrdinalIgnoreCase)
            .Replace("{track}", _row?.TrackNumber?.ToString() ?? "", StringComparison.OrdinalIgnoreCase);

        var invalid = Path.GetInvalidFileNameChars();
        var builder = new System.Text.StringBuilder(name.Length);
        foreach (var ch in name)
            builder.Append(invalid.Contains(ch) || ch is '/' or '\\' ? '_' : ch);
        name = builder.ToString().Trim().TrimEnd('.');
        if (string.IsNullOrWhiteSpace(name)) name = _row?.FileNameWithoutExtension ?? "lyrics";
        return name.EndsWith(".lrc", StringComparison.OrdinalIgnoreCase) ? name : name + ".lrc";
    }

    private void OnOk(object? sender, RoutedEventArgs e)
    {
        _searchVersion++;
        _cts?.Cancel();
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
