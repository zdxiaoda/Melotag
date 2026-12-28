namespace Melotag.UI.Dialogs;

using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Melotag.Core.Merge;
using Melotag.Core.Sources;
using Melotag.Storage;
using Melotag.UI.Localization;
using Melotag.UI.ViewModels;
using Melotag.UI.Views;

/// <summary>结果列表的展示行：空字段自动省略，来源显示为本地化名称。</summary>
public sealed record TagSearchResultRow(
    TagCandidate Candidate,
    string Title,
    string Meta,
    string SourceLabel,
    string Detail);

public partial class TagSearchDialog : ModalView
{
    private readonly TagSearchService? _search;
    private readonly AppSettings? _settings;
    private readonly TrackRowViewModel? _row;
    private readonly Dictionary<string, string> _sourceNames = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<TagCandidate> _allResults = [];
    private bool _updatingFilter;
    private bool _searched;
    private CancellationTokenSource? _cts;
    private int _searchVersion;

    private sealed record SourceFilterOption(string? Id, string Label)
    {
        public override string ToString() => Label;
    }

    public TagSearchDialog()
    {
        InitializeComponent();
        HookNarrowMode();
    }

    public TagSearchDialog(TagSearchService search, AppSettings settings, TrackRowViewModel row,
        IReadOnlyList<ITagSource>? sources = null)
    {
        _search = search;
        _settings = settings;
        _row = row;

        InitializeComponent();
        HookNarrowMode();

        TitleBox.Text = row.Title;
        ArtistBox.Text = row.Artist;
        AlbumBox.Text = row.Album;

        // 只用于结果筛选下拉的显示名；搜索本身仍按全局设置的源顺序。
        if (sources is { Count: > 0 })
        {
            foreach (var source in sources)
                _sourceNames[source.Id] = Localizer.SourceName(source.Id, source.DisplayName);
        }

        UpdateFilterOptions([]);

        RuleCombo.ItemsSource = new[]
        {
            Localizer.T("Merge.FillEmptyOnly"),
            Localizer.T("Merge.Replace"),
            Localizer.T("Merge.KeepExisting"),
        };
        RuleCombo.SelectedIndex = 1;
    }

    protected override void OnNarrowChanged(bool narrow)
    {
        if (narrow)
        {
            ConditionsGrid.ColumnDefinitions = new ColumnDefinitions("*");
            ConditionsGrid.RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto");
            ConditionsGrid.ColumnSpacing = 0;
            ConditionsGrid.RowSpacing = 8;

            Place(TitleField, 0, 0);
            Place(ArtistField, 1, 0);
            Place(AlbumField, 2, 0);
            Place(SearchButton, 3, 0);
            SearchButton.Margin = new Thickness(0, 2, 0, 0);

            BottomBar.ColumnDefinitions = new ColumnDefinitions("*");
            BottomBar.RowDefinitions = new RowDefinitions("Auto,Auto");
            BottomBar.RowSpacing = 8;
            Grid.SetColumn(RuleRow, 0);
            Grid.SetRow(RuleRow, 0);
            Grid.SetColumn(BottomButtons, 0);
            Grid.SetRow(BottomButtons, 1);
            BottomButtons.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right;
        }
        else
        {
            ConditionsGrid.ColumnDefinitions = new ColumnDefinitions("*,*,*,Auto");
            ConditionsGrid.RowDefinitions = new RowDefinitions("Auto");
            ConditionsGrid.ColumnSpacing = 12;
            ConditionsGrid.RowSpacing = 0;

            Place(TitleField, 0, 0);
            Place(ArtistField, 0, 1);
            Place(AlbumField, 0, 2);
            Place(SearchButton, 0, 3);
            SearchButton.Margin = default;

            BottomBar.ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto");
            BottomBar.RowDefinitions = new RowDefinitions("Auto");
            BottomBar.RowSpacing = 0;
            Grid.SetColumn(RuleRow, 0);
            Grid.SetRow(RuleRow, 0);
            Grid.SetColumn(BottomButtons, 2);
            Grid.SetRow(BottomButtons, 0);
        }

        static void Place(Control control, int row, int column)
        {
            Grid.SetRow(control, row);
            Grid.SetColumn(control, column);
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _searchVersion++;
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
        base.OnDetachedFromVisualTree(e);
    }

    public TagCandidate? Selected { get; private set; }

    public OverwriteRule Rule => RuleCombo.SelectedIndex switch
    {
        0 => OverwriteRule.FillEmptyOnly,
        2 => OverwriteRule.KeepExisting,
        _ => OverwriteRule.Replace,
    };

    private async void OnSearch(object? sender, RoutedEventArgs e)
    {
        if (_search is null || _settings is null) return;

        // 每次搜索拿一个新的版本号；迟到的旧结果直接丢弃，进度条也只有最新一次能收起。
        var version = ++_searchVersion;
        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        var token = _cts.Token;

        Progress.IsVisible = true;
        Status.Text = Localizer.T("Search.Searching");
        ResultsList.ItemsSource = null;
        _allResults = [];
        _searched = true;
        EmptyHint.IsVisible = false;

        var query = new TagQuery
        {
            Title = TitleBox.Text,
            Artist = ArtistBox.Text,
            Album = AlbumBox.Text,
            FileName = _row?.FileNameWithoutExtension,
            Duration = _row?.Info?.Duration,
            // 携带文件句柄让 AcoustID 指纹源参与单曲识别。
            File = _row?.Source,
        };

        try
        {
            var results = await _search.SearchAsync(
                query,
                SourceCapability.Tags | SourceCapability.Cover | SourceCapability.Lyrics,
                _settings.Sources.Tags,
                _settings.Search.ItemsPerSource,
                _settings.Search.Threads,
                token);

            if (version != _searchVersion) return;

            _allResults = results;
            UpdateFilterOptions(results);
            ApplyFilter();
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

    /// <summary>按结果里实际出现的来源重建筛选项；保留当前选择（仍在结果中时）。</summary>
    private void UpdateFilterOptions(IReadOnlyList<TagCandidate> results)
    {
        _updatingFilter = true;
        try
        {
            var previous = (SourceFilterBox.SelectedItem as SourceFilterOption)?.Id;
            var options = new List<SourceFilterOption> { new(null, Localizer.T("Search.AllSources")) };
            foreach (var id in results.Select(r => r.SourceId)
                         .Where(id => !string.IsNullOrEmpty(id))
                         .Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var label = _sourceNames.TryGetValue(id!, out var name) ? name : id;
                options.Add(new SourceFilterOption(id, label));
            }

            SourceFilterBox.ItemsSource = options;
            SourceFilterBox.SelectedItem = previous is { } previousId
                && options.FirstOrDefault(o =>
                    string.Equals(o.Id, previousId, StringComparison.OrdinalIgnoreCase)) is { } current
                    ? current
                    : options[0];
        }
        finally
        {
            _updatingFilter = false;
        }
    }

    private void OnSourceFilterChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_updatingFilter) ApplyFilter();
    }

    /// <summary>按当前筛选显示候选；状态栏跟随显示可见条数。</summary>
    private void ApplyFilter()
    {
        var filter = (SourceFilterBox.SelectedItem as SourceFilterOption)?.Id;
        IReadOnlyList<TagCandidate> visible = filter is null
            ? _allResults
            : _allResults
                .Where(r => string.Equals(r.SourceId, filter, StringComparison.OrdinalIgnoreCase))
                .ToList();

        var rows = visible.Select(ToRow).OrderByDescending(r => r.Candidate.EffectiveScore).ToList();
        ResultsList.ItemsSource = rows;
        // 搜索后无结果由状态行统一说明，列表区不再重复显示“输入关键词开始搜索”。
        EmptyHint.IsVisible = rows.Count == 0 && !_searched;
        if (rows.Count > 0) ResultsList.SelectedItem = rows[0];

        var status = rows.Count == 0
            ? Localizer.T("Search.NoResults")
            : Localizer.F("Search.CandidateCount", rows.Count);
        if (_search is not null && _settings is not null)
        {
            var sourceStatus = SourceStatusUi.Describe(
                _search,
                SourceCapability.Tags | SourceCapability.Cover | SourceCapability.Lyrics,
                _settings.Sources.Tags);
            status = $"{status} · {sourceStatus}";
        }

        Status.Text = status;
    }

    private TagSearchResultRow ToRow(TagCandidate candidate)
    {
        var meta = string.Join(" · ", new[]
        {
            candidate.Artist,
            candidate.Album,
            candidate.Year?.ToString(),
        }.Where(s => !string.IsNullOrWhiteSpace(s)));

        var source = _sourceNames.TryGetValue(candidate.SourceId, out var name)
            ? name
            : candidate.SourceId;

        // 所有来源都展示置信度：指纹源有服务端真实分数，文本源是 MatchScore 的启发分。
        var confidence = $"{Math.Round(candidate.EffectiveScore * 100)}%";
        var detail = candidate.Detail;
        var detailText = string.IsNullOrWhiteSpace(detail) || detail == confidence
            ? confidence
            : $"{confidence} · {detail}";

        return new TagSearchResultRow(candidate, candidate.Title, meta, source, detailText);
    }

    private void OnApply(object? sender, RoutedEventArgs e)
    {
        if (ResultsList.SelectedItem is not TagSearchResultRow row)
        {
            Status.Text = Localizer.T("Search.SelectCandidate");
            return;
        }
        _searchVersion++;
        _cts?.Cancel();

        Selected = row.Candidate;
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
