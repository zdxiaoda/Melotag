namespace Melotag.UI.Dialogs;

using Avalonia.Controls;
using Avalonia.Interactivity;
using Melotag.Core.Health;
using Melotag.UI.Localization;
using Melotag.UI.ViewModels;

/// <summary>标签体检：按问题类型列出受影响文件，并提供与现有流水线对接的一键修复。</summary>
public partial class HealthDialog : ModalView
{
    private readonly MainWindowViewModel _vm;
    private readonly IReadOnlyList<TrackRowViewModel> _rows;
    private IReadOnlyList<HealthRowResult> _results = [];
    private IReadOnlyList<KindItem> _kinds = [];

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
        Message.Text = Localizer.T("Health.Scanning");
        FixButton.IsEnabled = false;

        try
        {
            // 修复可能把行移出列表，扫描前先剔除已经不存在的行。
            var rows = _rows.Where(row => _vm.AllTracks.Contains(row)).ToList();
            _results = await _vm.ScanHealthAsync(rows, CoverSizeCheck.IsChecked == true);
            Rebuild();
            Message.Text = "";
        }
        catch (Exception ex)
        {
            Message.Text = ex.Message;
        }
    }

    private void Rebuild()
    {
        var withIssues = _results.Where(result => result.Issues.Count > 0).ToList();
        SummaryText.Text = withIssues.Count == 0
            ? Localizer.T("Health.NoIssues")
            : Localizer.F("Health.Summary", withIssues.Count, _results.Count);

        var kinds = new List<KindItem> { new(null, Localizer.T("Health.All")) };
        foreach (var kind in Enum.GetValues<HealthIssueKind>())
        {
            var count = withIssues.Count(result => result.Issues.Any(issue => issue.Kind == kind));
            if (count == 0) continue;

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

        var rows = new List<RowItem>();
        foreach (var result in _results)
        {
            foreach (var issue in result.Issues)
            {
                if (selected is not null && issue.Kind != selected) continue;
                rows.Add(new RowItem(result.Row.FileName, Describe(issue)));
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
                await _vm.FetchCoversAsync(rows);
                break;

            case HealthIssueKind.MissingLyrics:
                await _vm.FetchLyricsAsync(rows);
                break;

            case HealthIssueKind.TrackNumberGap:
                _vm.RenumberTracks(rows);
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

    /// <summary>重复项每组保留第一首，其余移出列表（不动磁盘文件）。</summary>
    private List<TrackRowViewModel> DuplicatesToRemove()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var remove = new List<TrackRowViewModel>();

        foreach (var result in _results)
        {
            if (!result.Issues.Any(issue => issue.Kind == HealthIssueKind.SuspectedDuplicate)) continue;

            var key = (result.Row.Title?.Trim().ToLowerInvariant() ?? "") +
                      "\u0001" +
                      (result.Row.Artist?.Trim().ToLowerInvariant() ?? "");

            if (seen.Add(key)) continue;
            remove.Add(result.Row);
        }

        return remove;
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Close(false);

    private sealed record KindItem(HealthIssueKind? Kind, string Label);

    private sealed record RowItem(string FileName, string Detail);
}
