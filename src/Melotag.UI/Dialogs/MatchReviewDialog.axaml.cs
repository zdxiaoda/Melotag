namespace Melotag.UI.Dialogs;

using System.Collections.ObjectModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using CommunityToolkit.Mvvm.ComponentModel;
using Melotag.Core.Merge;
using Melotag.Core.Models;
using Melotag.UI.Localization;
using Melotag.UI.ViewModels;

/// <summary>低置信度候选的确认队列：逐条对比字段差异，决定采纳还是跳过。</summary>
public partial class MatchReviewDialog : ModalView
{
    private readonly MainWindowViewModel? _vm;
    private readonly ObservableCollection<MatchReviewRow> _rows = [];
    private bool _busy;

    public MatchReviewDialog()
    {
        InitializeComponent();
        HookNarrowMode();
        RowList.ItemsSource = _rows;
    }

    public MatchReviewDialog(MainWindowViewModel vm) : this()
    {
        _vm = vm;
        foreach (var result in vm.ReviewQueue)
            _rows.Add(new MatchReviewRow(result, vm.ReviewRule));

        UpdateSummary();
    }

    private async void OnApply(object? sender, RoutedEventArgs e)
    {
        if (_busy) return;
        _busy = true;

        try
        {
            await ApplyAsync(RowOf(sender), bulk: false);
        }
        finally
        {
            _busy = false;
        }
    }

    private void OnSkip(object? sender, RoutedEventArgs e)
    {
        if (_busy) return;
        Remove(RowOf(sender));
    }

    private async void OnApplyAll(object? sender, RoutedEventArgs e)
    {
        if (_busy) return;
        _busy = true;

        try
        {
            foreach (var row in _rows.ToList())
                await ApplyAsync(row, bulk: true);

            _vm?.RefreshSort();
        }
        finally
        {
            _busy = false;
        }
    }

    private void OnSkipAll(object? sender, RoutedEventArgs e)
    {
        if (_busy) return;

        foreach (var row in _rows.ToList())
            Remove(row);
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Close(false);

    private async Task ApplyAsync(MatchReviewRow? row, bool bulk)
    {
        if (row is null || _vm is null) return;
        if (_vm.IsBusy)
        {
            Message.Text = Localizer.T("Status.Busy");
            return;
        }

        try
        {
            if (bulk)
            {
                // 批量采纳时封面暂存到磁盘、列表排序留到最后统一刷新，避免整批原图常驻内存。
                await _vm.ApplyCandidateAsync(
                    row.Result.Row,
                    row.Result.Candidate,
                    row.BuildOptions(),
                    includeCover: row.Result.IncludeCover,
                    resort: false,
                    spoolCoverToDisk: true);
            }
            else
            {
                await _vm.ApplyCandidateAsync(
                    row.Result.Row,
                    row.Result.Candidate,
                    row.BuildOptions(),
                    includeCover: row.Result.IncludeCover);
            }
        }
        catch (Exception ex)
        {
            Message.Text = Localizer.F("MatchReview.ApplyFailed", ex.Message);
            return;
        }

        Remove(row);
    }

    private void Remove(MatchReviewRow? row)
    {
        if (row is null || !_rows.Remove(row)) return;

        _vm?.RemoveFromReviewQueue(row.Result);
        UpdateSummary();
    }

    private void UpdateSummary() =>
        Summary.Text = _rows.Count == 0
            ? Localizer.T("MatchReview.Empty")
            : Localizer.F("MatchReview.Summary", _rows.Count);

    private static MatchReviewRow? RowOf(object? sender) =>
        sender is Control { DataContext: MatchReviewRow row } ? row : null;
}

/// <summary>确认队列里的一行：候选信息、字段级差异与覆盖规则。</summary>
public sealed partial class MatchReviewRow : ObservableObject
{
    private const int MaxValueLength = 120;

    [ObservableProperty]
    private int ruleIndex;

    public MatchReviewRow(MatchResult result, OverwriteRule defaultRule)
    {
        Result = result;
        FileName = result.Row.FileName;
        Meta = $"{Localizer.T("MatchReview.Source")} {Localizer.SourceName(result.Candidate.SourceId, result.Candidate.SourceId)}";
        RuleOptions =
        [
            Localizer.T("Merge.FillEmptyOnly"),
            Localizer.T("Merge.Replace"),
            Localizer.T("Merge.KeepExisting"),
        ];
        RuleIndex = RuleIndexOf(defaultRule);
        // 默认规则为「只填充空字段」时 ruleIndex 仍是 0（字段默认值），OnRuleIndexChanged 不会触发，这里显式算一次差异。
        RebuildChanges();
    }

    public MatchResult Result { get; }

    public string FileName { get; }

    public string Meta { get; }

    /// <summary>置信度百分比（不带文字前缀，颜色由 XAML 色阶样式负责）。</summary>
    public string ScoreText => $"{Math.Round(Result.Score * 100)}%";

    /// <summary>色阶分档：≥85% 绿、50–85% 琥珀、&lt;50% 红（与自动应用阈值语义一致）。</summary>
    public bool IsScoreHigh => Result.Score >= 0.85;

    public bool IsScoreMid => Result.Score is >= 0.5 and < 0.85;

    public bool IsScoreLow => Result.Score < 0.5;

    /// <summary>
    /// 按当前覆盖规则应用后会真正变化的字段；与 <see cref="MainWindowViewModel.ApplyCandidateAsync"/>
    /// 用同一套 <see cref="TagMerger"/> 合并逻辑算出，规则切换时重算，保证所见即所得。
    /// </summary>
    public IReadOnlyList<string> Changes { get; private set; } = [];

    public IReadOnlyList<string> RuleOptions { get; }

    public OverwriteRule Rule => RuleIndex switch
    {
        0 => OverwriteRule.FillEmptyOnly,
        2 => OverwriteRule.KeepExisting,
        _ => OverwriteRule.Replace,
    };

    /// <summary>用户在确认队列里改的覆盖规则只替换默认规则；批量匹配时的字段筛选（Ignore）保持不变。</summary>
    public OverwriteOptions BuildOptions()
    {
        var options = new OverwriteOptions { Default = Rule, PicturesRule = Rule };
        foreach (var pair in Result.Overwrite.PerField)
            options.PerField[pair.Key] = pair.Value;
        return options;
    }

    partial void OnRuleIndexChanged(int value)
    {
        RebuildChanges();
        OnPropertyChanged(nameof(Changes));
    }

    private void RebuildChanges()
    {
        var current = Result.Row.ToTags(includePictures: false);
        var merged = TagMerger.Merge(current, Result.Candidate.ToTags(), BuildOptions());

        var changes = new List<string>();
        foreach (var field in Enum.GetValues<FieldKey>())
        {
            var before = FieldText(current, field);
            var after = FieldText(merged, field);
            if (string.Equals(TrackTags.Normalize(before), TrackTags.Normalize(after), StringComparison.Ordinal)) continue;

            changes.Add($"{Localizer.T($"Field.{field}")}: {Show(before)} → {Show(after)}");
        }

        Changes = changes;
    }

    private static string? FieldText(TrackTags tags, FieldKey field) => field switch
    {
        FieldKey.Title => tags.Title,
        FieldKey.Artist => tags.Artist,
        FieldKey.Album => tags.Album,
        FieldKey.AlbumArtist => tags.AlbumArtist,
        FieldKey.Year => tags.Year?.ToString(),
        FieldKey.Track => tags.Track?.ToString(),
        FieldKey.Disc => tags.Disc?.ToString(),
        FieldKey.Genre => tags.Genre,
        FieldKey.Comment => tags.Comment,
        FieldKey.Composer => tags.Composer,
        FieldKey.Lyricist => tags.Lyricist,
        FieldKey.Lyrics => tags.Lyrics,
        _ => null,
    };

    private static int RuleIndexOf(OverwriteRule rule) => rule switch
    {
        OverwriteRule.FillEmptyOnly => 0,
        OverwriteRule.KeepExisting => 2,
        _ => 1,
    };

    private static string Show(string? value)
    {
        if (string.IsNullOrEmpty(value)) return Localizer.T("SavePreview.Empty");

        var flat = value.ReplaceLineEndings(" ⏎ ");
        return flat.Length <= MaxValueLength ? flat : flat[..MaxValueLength] + "…";
    }
}