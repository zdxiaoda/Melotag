namespace Melotag.UI.Dialogs;

using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Melotag.Core.Abstractions;
using Melotag.Core.Models;
using Melotag.Core.Rename;
using Melotag.UI.Localization;
using Melotag.UI.ViewModels;

public sealed record RenamePreviewRow(string Source, string Target, string Note);

public partial class RenameDialog : ModalView
{
    private sealed record FieldOption(string Name, FieldKey? Field);

    private static FieldOption[] CreateFieldOptions() =>
    [
        new(Localizer.T("Field.None"), null),
        new(Localizer.T("Field.Title"), FieldKey.Title),
        new(Localizer.T("Field.Artist"), FieldKey.Artist),
        new(Localizer.T("Field.Album"), FieldKey.Album),
        new(Localizer.T("Field.AlbumArtist"), FieldKey.AlbumArtist),
        new(Localizer.T("Field.Year"), FieldKey.Year),
        new(Localizer.T("Field.Track"), FieldKey.Track),
        new(Localizer.T("Field.Disc"), FieldKey.Disc),
        new(Localizer.T("Field.Genre"), FieldKey.Genre),
        new(Localizer.T("Field.Comment"), FieldKey.Comment),
        new(Localizer.T("Field.Lyricist"), FieldKey.Lyricist),
    ];

    private readonly IReadOnlyList<TrackRowViewModel> _rows = [];
    private readonly ISafeNamePolicy _policy = new PortableSafeNamePolicy();
    private readonly IHistoryStore? _history;
    private readonly RenameService _rename = new();
    private readonly List<(int Group, ComboBox Box)> _groupBoxes = [];
    private readonly DispatcherTimer _previewTimer = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private CancellationTokenSource? _applyCts;
    private bool _applying;
    private bool _detached;

    /// <summary>应用成功时写入的完成提示，供主窗口关闭对话框后同步到状态栏。</summary>
    public string? ResultMessage { get; private set; }

    public RenameDialog()
    {
        InitializeComponent();
        HookNarrowMode();
        _previewTimer.Tick += (_, _) => { _previewTimer.Stop(); RefreshPreview(); };
    }

    public RenameDialog(IReadOnlyList<TrackRowViewModel> rows, ISafeNamePolicy policy, IHistoryStore? history)
    {
        // 取快照：对话框打开期间列表仍可能被导入/重载并发修改，遍历活集合会抛“集合已修改”。
        _rows = rows.ToList();
        _policy = policy;
        _history = history;

        InitializeComponent();
        HookNarrowMode();
        _previewTimer.Tick += (_, _) => { _previewTimer.Stop(); RefreshPreview(); };

        PresetCombo.ItemsSource = RenamePresets.Defaults;
        BuildGroupRows();
        PatternBox.Text = RenamePresets.DefaultPattern;
        PresetCombo.SelectedItem = RenamePresets.DefaultPattern;
        RefreshPreview();
    }

    private void BuildGroupRows()
    {
        var fieldOptions = CreateFieldOptions();
        for (var group = 1; group <= 6; group++)
        {
            var panel = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 4, Margin = new Avalonia.Thickness(0, 0, 14, 4) };
            panel.Children.Add(new TextBlock { Text = Localizer.F("Rename.Group", group), VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center });
            var combo = new ComboBox { MinWidth = 132, ItemsSource = fieldOptions, SelectedIndex = 0 };
            panel.Children.Add(combo);
            GroupRows.Children.Add(panel);
            _groupBoxes.Add((group, combo));
        }
    }

    private void OnModeChanged(object? sender, RoutedEventArgs e)
    {
        if (PanelRename is null || PanelParse is null) return;
        _previewTimer.Stop();
        var renameMode = ModeRename.IsChecked == true;
        PanelRename.IsVisible = renameMode;
        PanelParse.IsVisible = !renameMode;
        RefreshPreview();
    }

    private void OnPresetChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (PresetCombo.SelectedItem is string pattern)
        {
            PatternBox.Text = pattern;
            _previewTimer.Stop();
            RefreshPreview();
        }
    }

    private void OnPatternChanged(object? sender, TextChangedEventArgs e)
    {
        _previewTimer.Stop();
        _previewTimer.Start();
    }

    private void RefreshPreview()
    {
        if (PreviewList is null || Message is null) return;

        var rows = new List<RenamePreviewRow>();

        if (ModeRename.IsChecked != false)
        {
            var pattern = PatternBox.Text ?? "";
            var errors = NamePattern.Validate(pattern, PatternDirection.Generate);
            if (errors.Count > 0)
            {
                Message.Text = Localizer.T($"PatternError.{errors[0]}");
                PreviewList.ItemsSource = rows;
                return;
            }

            var ready = 0;
            foreach (var row in _rows)
            {
                if (row.Source is not { } source)
                {
                    rows.Add(new RenamePreviewRow(row.FileName, "—", Localizer.T("Rename.NotRenameable")));
                    continue;
                }

                var preview = _rename.Preview(source, row.ToTags(includePictures: false), pattern, _policy);
                if (preview.IsValid) ready++;
                var note = preview.Error switch
                {
                    RenameService.EmptyNameError => Localizer.T("Rename.EmptyName"),
                    RenameService.NotRenameableError => Localizer.T("Rename.NotRenameable"),
                    null => preview.IsValid ? Localizer.T("Rename.Ready") : Localizer.T("Rename.NoChange"),
                    _ => preview.Error,
                };
                rows.Add(new RenamePreviewRow(preview.SourceName, preview.TargetName, note));
            }

            Message.Text = Localizer.F("Rename.FileCount", rows.Count, ready);
        }
        else
        {
            var plan = TryBuildPlan(out var error);
            if (plan is null)
            {
                Message.Text = error ?? Localizer.T("Rename.InvalidRegex");
                PreviewList.ItemsSource = rows;
                return;
            }

            var matched = 0;
            foreach (var row in _rows)
            {
                var fileName = row.Source?.FileNameWithoutExtension ?? Path.GetFileNameWithoutExtension(row.FileName);
                var tags = plan.Map(fileName);
                if (tags is null)
                {
                    rows.Add(new RenamePreviewRow(row.FileName, "—", Localizer.T("Rename.NoMatch")));
                    continue;
                }

                matched++;
                rows.Add(new RenamePreviewRow(row.FileName, DescribeTags(tags), Localizer.T("Rename.Parsed")));
            }

            Message.Text = Localizer.F("Rename.MatchCount", rows.Count, matched);
        }

        PreviewList.ItemsSource = rows;
    }

    private static string DescribeTags(TrackTags tags) => string.Join(" | ",
        new[] { tags.Title, tags.Artist, tags.Album, tags.Year?.ToString(), tags.Track?.ToString() }
            .Where(s => !string.IsNullOrWhiteSpace(s)));

    private RegexRenamePlan? TryBuildPlan(out string? error)
    {
        error = null;
        var pattern = RegexBox.Text ?? "";
        var map = new Dictionary<int, FieldKey>();
        foreach (var (group, box) in _groupBoxes)
        {
            if (box.SelectedItem is not FieldOption { Field: { } field }) continue;
            if (map.ContainsValue(field))
            {
                error = Localizer.T("Rename.DuplicateField");
                return null;
            }
            map[group] = field;
        }

        if (map.Count == 0)
        {
            error = Localizer.T("Rename.AtLeastOneGroup");
            return null;
        }

        try
        {
            return RegexRenamePlan.Create(pattern, map);
        }
        catch (ArgumentException)
        {
            error = Localizer.T("Rename.InvalidRegex");
            return null;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return null;
        }
    }

    private async void OnApply(object? sender, RoutedEventArgs e)
    {
        if (_applying) return;
        if (ModeRename.IsChecked != false)
            await ApplyRenameAsync();
        else
            ApplyParse();
    }

    private async Task ApplyRenameAsync()
    {
        _applying = true;
        _applyCts?.Dispose();
        _applyCts = new CancellationTokenSource();
        var token = _applyCts.Token;
        _previewTimer.Stop();
        try
        {
            var pattern = PatternBox.Text ?? "";
            var alsoLrc = AlsoLrc.IsChecked == true;
            var alsoPic = AlsoPic.IsChecked == true;
            var policy = _policy;
            var history = _history;
            var rows = _rows;

            // 文件移动与历史快照可能涉及大量磁盘/SAF 操作，放到后台线程执行，完成后再回 UI 写回新句柄。
            var outcome = await Task.Run(() =>
            {
                var service = new RenameService();
                var renamed = new List<(TrackRowViewModel Row, IFileHandle Handle)>();
                var appliedCount = 0;
                var failedCount = 0;
                var canceled = false;

                foreach (var row in rows)
                {
                    if (token.IsCancellationRequested)
                    {
                        canceled = true;
                        break;
                    }
                    if (row.Source is not { } source)
                    {
                        failedCount++;
                        continue;
                    }

                    var preview = service.Preview(source, row.ToTags(includePictures: false), pattern, policy);
                    if (!preview.IsValid)
                    {
                        failedCount++;
                        continue;
                    }

                    try
                    {
                        var tags = row.ToTags(includePictures: false);
                        var result = service.Apply(preview, alsoLrc, alsoPic);
                        renamed.Add((row, result.New));
                        try { history?.AddSnapshot(result.New.Key, tags); } catch { /* 历史失败不影响改名 */ }
                        appliedCount++;
                    }
                    catch (Exception)
                    {
                        failedCount++;
                    }
                }

                return (Renamed: renamed, Applied: appliedCount, Failed: failedCount, Canceled: canceled);
            });

            foreach (var (row, handle) in outcome.Renamed)
                if (!row.IsDisposed)
                    row.RenameTo(handle);

            if (_detached) return;
            if (outcome.Canceled)
            {
                Message.Text = Localizer.T("Search.Cancelled");
                return;
            }

            ResultMessage = Localizer.F("Rename.Applied", outcome.Applied, outcome.Failed);
            Message.Text = ResultMessage;
            if (outcome.Applied > 0) Close(true);
        }
        finally
        {
            _applying = false;
        }
    }

    protected override void OnDetachedFromVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        _detached = true;
        _applyCts?.Cancel();
        base.OnDetachedFromVisualTree(e);
    }

    private void ApplyParse()
    {
        var plan = TryBuildPlan(out var error);
        if (plan is null)
        {
            Message.Text = error ?? Localizer.T("Rename.InvalidRegex");
            return;
        }

        var applied = 0;
        foreach (var row in _rows)
        {
            if (row.Status is TrackStatus.Failed or TrackStatus.Skipped) continue;
            var fileName = row.Source?.FileNameWithoutExtension ?? Path.GetFileNameWithoutExtension(row.FileName);
            var fields = plan.MapFields(fileName);
            if (fields is null) continue;

            // 只覆盖本次正则实际映射并匹配到的字段，保留 Artist/Album/Year 等未映射字段。
            var changed = false;
            foreach (var (field, rawValue) in fields)
            {
                var value = rawValue;
                if (field is FieldKey.Year or FieldKey.Track or FieldKey.Disc)
                {
                    // 数值字段必须与正则 map 语义一致：非法数字跳过，前导零规范化。
                    if (!uint.TryParse(value, System.Globalization.NumberStyles.None,
                            System.Globalization.CultureInfo.InvariantCulture, out var number))
                        continue;
                    value = number.ToString(System.Globalization.CultureInfo.InvariantCulture);
                }
                changed |= row.SetFieldText(field, value);
            }
            if (changed) applied++;
        }

        ResultMessage = Localizer.F("Rename.TagsUpdated", applied);
        Message.Text = ResultMessage;
        if (applied > 0) Close(true);
    }

    private void OnCancel(object? sender, RoutedEventArgs e)
    {
        _applyCts?.Cancel();
        if (_applying)
        {
            // 立即关闭，后台在下一个取消检查点停止；已完成的改名会在任务结束时回写行。
            Close(false);
            return;
        }
        Close(false);
    }
}
