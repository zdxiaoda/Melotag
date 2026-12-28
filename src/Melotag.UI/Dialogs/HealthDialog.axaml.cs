namespace Melotag.UI.Dialogs;

using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Melotag.Core.Health;
using Melotag.Core.Models;
using Melotag.UI.Localization;
using Melotag.UI.ViewModels;

/// <summary>标签体检：按问题类型列出受影响文件，并提供与现有流水线对接的一键修复。</summary>
public partial class HealthDialog : ModalView
{
    private readonly MainWindowViewModel _vm;
    private readonly IReadOnlyList<TrackRowViewModel> _rows;
    private IReadOnlyList<HealthRowResult> _results = [];
    private IReadOnlyList<KindItem> _kinds = [];
    private CancellationTokenSource? _scanCts;

    public HealthDialog()
    {
        InitializeComponent();
        HookNarrowMode();
        _vm = null!;
        _rows = [];
    }

    public HealthDialog(MainWindowViewModel vm, IReadOnlyList<TrackRowViewModel> rows)
    {
        InitializeComponent();
        HookNarrowMode();

        _vm = vm;
        _rows = rows;
        _ = ScanAsync();
    }

    /// <summary>用户选择「用在线匹配补全」时带回来的行；由调用方打开自动匹配对话框。</summary>
    public IReadOnlyList<TrackRowViewModel>? AutoMatchRows { get; private set; }

    /// <summary>用户选择打开乱码修复；由调用方接手。</summary>
    public bool OpenMojibake { get; private set; }

    private async Task ScanAsync()
    {
        _scanCts?.Cancel();
        _scanCts?.Dispose();
        var cts = new CancellationTokenSource();
        _scanCts = cts;

        Message.Text = Localizer.T("Health.Scanning");
        FixButton.IsEnabled = false;

        try
        {
            // 修复可能把行移出列表，扫描前先剔除已经不存在的行；用 HashSet 避免每行 O(N) 查找。
            var existing = _vm.AllTracks.ToHashSet();
            var rows = _rows.Where(existing.Contains).ToList();
            var results = await _vm.ScanHealthAsync(rows, CoverSizeCheck.IsChecked == true, cts.Token);
            if (cts.IsCancellationRequested || !ReferenceEquals(_scanCts, cts)) return;
            _results = results;
            Rebuild();
            Message.Text = "";
            _scanCts = null;
            cts.Dispose();
        }
        catch (OperationCanceledException)
        {
            // 被更新的扫描取代。
        }
        catch (Exception ex)
        {
            if (!cts.IsCancellationRequested && ReferenceEquals(_scanCts, cts))
                Message.Text = ex.Message;
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _scanCts?.Cancel();
        _scanCts?.Dispose();
        _scanCts = null;
        base.OnDetachedFromVisualTree(e);
    }

    private void Rebuild()
    {
        var withIssues = _results.Where(result => result.Issues.Count > 0).ToList();
        SummaryText.Text = withIssues.Count == 0
            ? Localizer.T("Health.NoIssues")
            : Localizer.F("Health.Summary", withIssues.Count, _results.Count);

        var counts = new Dictionary<HealthIssueKind, int>();
        foreach (var result in withIssues)
        {
            foreach (var issue in result.Issues)
                counts[issue.Kind] = counts.GetValueOrDefault(issue.Kind) + 1;
        }
        var kinds = new List<KindItem> { new(null, Localizer.T("Health.All")) };
        foreach (var kind in Enum.GetValues<HealthIssueKind>())
        {
            if (!counts.TryGetValue(kind, out var count) || count == 0) continue;
            kinds.Add(new KindItem(kind, $"{Localizer.T($"Health.Kind.{kind}")} ({count})"));
        }

        _kinds = kinds;
        KindCombo.ItemsSource = kinds.Select(kind => kind.Label).ToList();

        // 默认选中第一个具体问题，修复入口一开始就能看到；「全部问题」只用来总览。
        KindCombo.SelectedIndex = kinds.Count > 1 ? 1 : 0;
        ShowRows();
    }

    private void ShowRows()
    {
        var index = KindCombo.SelectedIndex;
        var selected = index >= 0 && index < _kinds.Count ? _kinds[index].Kind : null;

        var rows = new List<HealthRowItem>();
        foreach (var result in _results)
        {
            foreach (var issue in result.Issues)
            {
                if (selected is not null && issue.Kind != selected) continue;
                rows.Add(new HealthRowItem(result.Row.FileName, Describe(issue)));
            }
        }

        RowList.ItemsSource = rows;

        // 「全部问题」没有统一动作，隐藏修复按钮；其余类型给出对应的修复入口。
        FixButton.IsVisible = selected is not null;
        FixButton.IsEnabled = selected is not null && rows.Count > 0;
        FixButton.Content = selected switch
        {
            HealthIssueKind.MissingCover or HealthIssueKind.SmallCover => Localizer.T("Health.Fix.FetchCovers"),
            HealthIssueKind.MissingLyrics => Localizer.T("Health.Fix.FetchLyrics"),
            HealthIssueKind.TrackNumberGap => Localizer.T("Health.Fix.Renumber"),
            HealthIssueKind.SuspectedDuplicate => Localizer.T("Health.Fix.RemoveDuplicates"),
            HealthIssueKind.Mojibake => Localizer.T("Health.Fix.OpenMojibake"),
            null => "",
            _ => Localizer.T("Health.Fix.AutoMatch"),
        };
    }

    private static string Describe(HealthIssue issue)
    {
        var text = Localizer.T($"Health.Kind.{issue.Kind}");

        // 只有乱码需要说明是哪个字段；「缺 X」这类问题的字段已经写在标题里。
        if (issue.Kind == HealthIssueKind.Mojibake && issue.Field is { } field)
            text += " · " + Localizer.T($"Field.{field}");

        if (!string.IsNullOrWhiteSpace(issue.Detail)) text += " · " + issue.Detail;
        return text;
    }

    private void OnKindChanged(object? sender, SelectionChangedEventArgs e) => ShowRows();

    private void OnOptionChanged(object? sender, RoutedEventArgs e) => _ = ScanAsync();

    private void OnRescan(object? sender, RoutedEventArgs e) => _ = ScanAsync();

    private async void OnFix(object? sender, RoutedEventArgs e)
    {
        var index = KindCombo.SelectedIndex;
        if (index < 0 || index >= _kinds.Count || _kinds[index].Kind is not { } kind) return;

        var rows = RowsFor(kind);
        if (rows.Count == 0) return;

        FixButton.IsEnabled = false;

        switch (kind)
        {
            case HealthIssueKind.MissingCover:
            case HealthIssueKind.SmallCover:
            {
                var task = _vm.FetchCoversAsync(rows);
                if (_vm.Progress.IsActive)
                    await TrackDialogs.ShowProgressAsync(TopLevel.GetTopLevel(this), _vm);
                await task;
                break;
            }

            case HealthIssueKind.MissingLyrics:
            {
                var task = _vm.FetchLyricsAsync(rows);
                if (_vm.Progress.IsActive)
                    await TrackDialogs.ShowProgressAsync(TopLevel.GetTopLevel(this), _vm);
                await task;
                break;
            }

            case HealthIssueKind.TrackNumberGap:
                _vm.RenumberTracks(TrackGapGroups(rows));
                break;

            case HealthIssueKind.SuspectedDuplicate:
                _vm.RemoveRange(DuplicatesToRemove());
                break;

            case HealthIssueKind.Mojibake:
                OpenMojibake = true;
                Close(true);
                return;

            default:
                AutoMatchRows = rows;
                Close(true);
                return;
        }

        await ScanAsync();
    }

    private List<TrackRowViewModel> RowsFor(HealthIssueKind kind) =>
        _results
            .Where(result => result.Issues.Any(issue => issue.Kind == kind))
            .Select(result => result.Row)
            .ToList();

    /// <summary>修复音轨跳号必须重排整个专辑/碟号分组，只重排跳号后的行会制造重复编号。</summary>
    private List<TrackRowViewModel> TrackGapGroups(IReadOnlyList<TrackRowViewModel> gapRows)
    {
        var keys = gapRows
            .Where(r => !string.IsNullOrWhiteSpace(r.Album))
            .Select(r => TagGroupKeys.AlbumDisc(TagsOf(r)))
            .ToHashSet(StringComparer.Ordinal);

        return _results
            .Select(result => result.Row)
            .Where(r => !string.IsNullOrWhiteSpace(r.Album) && keys.Contains(TagGroupKeys.AlbumDisc(TagsOf(r))))
            .ToList();
    }

    private static TrackTags TagsOf(TrackRowViewModel row) => new()
    {
        Album = row.Album,
        AlbumArtist = row.AlbumArtist,
        Disc = row.DiscNumber,
    };

    /// <summary>
    /// 重复项按标题+艺术家分组后，用时长的 ≤2 秒条件贪心保留第一首、移除其余；
    /// 同标题的现场版/录音室版不会互相误删（不动磁盘文件）。
    /// </summary>
    private List<TrackRowViewModel> DuplicatesToRemove()
    {
        var remove = new List<TrackRowViewModel>();
        var candidates = _results
            .Where(result => result.Issues.Any(issue => issue.Kind == HealthIssueKind.SuspectedDuplicate))
            .Select(result => result.Row);

        foreach (var group in candidates.GroupBy(row => TagGroupKeys.TitleArtist(row.ToTags(includePictures: false))))
        {
            var kept = new List<TrackRowViewModel>();
            foreach (var row in group)
            {
                var duration = row.Info?.Duration;
                var duplicate = kept.Any(other =>
                    duration is { } a && other.Info?.Duration is { } b &&
                    a > TimeSpan.Zero && b > TimeSpan.Zero &&
                    Math.Abs((a - b).TotalSeconds) <= 2);
                if (duplicate) remove.Add(row);
                else kept.Add(row);
            }
        }

        return remove;
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Close(false);

    private sealed record KindItem(HealthIssueKind? Kind, string Label);
}

public sealed record HealthRowItem(string FileName, string Detail);
