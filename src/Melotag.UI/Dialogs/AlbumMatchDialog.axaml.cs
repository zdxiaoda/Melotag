namespace Melotag.UI.Dialogs;

using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using CommunityToolkit.Mvvm.ComponentModel;
using Melotag.Core.Merge;
using Melotag.Core.Models;
using Melotag.Core.Sources;
using Melotag.UI.Localization;
using Melotag.UI.ViewModels;

/// <summary>
/// 专辑匹配：选中行（无选中=全部）按目录分组，挑选 MusicBrainz 发行版后
/// 预览「文件 ↔ 曲目」映射，确认后按覆盖规则写回内存标签。仅 MusicBrainz 一个源，
/// 受其 1 req/s 限速保护；逐专辑串行处理，可取消。
/// </summary>
public partial class AlbumMatchDialog : ModalView
{
    private const string SourceId = "musicbrainz";
    private const int ReleaseLimit = 10;

    private readonly MainWindowViewModel? _vm;
    private readonly MusicBrainzSource? _mb;
    private readonly ObservableCollection<AlbumGroupViewModel> _groups = [];
    // 取消后要能重建（见 RenewToken），不能是 readonly。
    private CancellationTokenSource _cts = new();
    // 当前详情（曲目表）请求的独立取消源：切换分组/发行版时取消上一个，避免占用 MusicBrainz 限速配额。
    private CancellationTokenSource? _detailCts;

    private bool _updating;
    private bool _busy;
    private bool _detailLoading;
    private bool _detached;
    private int _detailVersion;

    public AlbumMatchDialog()
    {
        InitializeComponent();
        HookNarrowMode();
        GroupCombo.ItemsSource = _groups.Select(g => g.LabelWithCount).ToArray();
        DetachedFromVisualTree += (_, _) =>
        {
            _detached = true;
            _cts.Cancel();
            _detailCts?.Cancel();
        };
    }

    public AlbumMatchDialog(MainWindowViewModel vm, IReadOnlyList<TrackRowViewModel> rows) : this()
    {
        _vm = vm;
        // 尊重用户在设置里禁用 MusicBrainz 的选择，禁用时不再发起 API 请求。
        _mb = vm.Settings.Sources.Tags.Contains(SourceId, StringComparer.OrdinalIgnoreCase)
            ? vm.Search.Find(SourceId) as MusicBrainzSource
            : null;

        RuleCombo.ItemsSource = new[]
        {
            Localizer.T("Merge.FillEmptyOnly"),
            Localizer.T("Merge.Replace"),
            Localizer.T("Merge.KeepExisting"),
        };
        RuleCombo.SelectedIndex = 1;

        foreach (var group in rows
                     .Where(r => r.Status is not (TrackStatus.Failed or TrackStatus.Skipped))
                     .GroupBy(GroupKeyOf)
                     .Select(g => new AlbumGroupViewModel(g)))
            _groups.Add(group);

        // 下拉框绑定的只是字符串标签，分组变化后要整体重建。
        GroupCombo.ItemsSource = _groups.Select(g => g.LabelWithCount).ToArray();
        GroupCombo.SelectedIndex = _groups.Count > 0 ? 0 : -1;

        if (_mb is null)
        {
            Message.Text = Localizer.T("AlbumMatch.SourceMissing");
            UpdateBusy();
            return;
        }

        UpdateBusy();
        if (_groups.Count > 0)
            _ = SearchAllAsync();
    }

    private OverwriteRule Rule => RuleCombo.SelectedIndex switch
    {
        1 => OverwriteRule.Replace,
        2 => OverwriteRule.KeepExisting,
        _ => OverwriteRule.FillEmptyOnly,
    };

    private AlbumGroupViewModel? Current =>
        GroupCombo.SelectedIndex >= 0 && GroupCombo.SelectedIndex < _groups.Count
            ? _groups[GroupCombo.SelectedIndex]
            : null;

    /// <summary>
    /// 分组键：目录内仍按专辑+专辑艺术家+碟号细分，避免同目录不同专辑/合辑被整组覆盖；
    /// Android 未打标签单文件不共享空键，各自成组。
    /// </summary>
    private static string GroupKeyOf(TrackRowViewModel row)
    {
        // 多碟专辑按目录+专辑+专辑艺术家分组，不因碟号不同拆成多个工作流。
        var tags = new TrackTags
        {
            Album = row.Album,
            AlbumArtist = row.AlbumArtist,
        };
        var directory = row.Source?.DirectoryKey;
        if (!string.IsNullOrWhiteSpace(directory))
            return $"dir\u0001{directory}\u0001{TagGroupKeys.AlbumDisc(tags)}";

        if (string.IsNullOrWhiteSpace(row.Album))
            return $"file\u0001{row.Key}";

        return $"tag\u0001{TagGroupKeys.AlbumDisc(tags)}";
    }

    private void OnGroupChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_updating) return;
        SelectGroup(Current);
    }

    private void OnReleaseChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_updating || Current is not { } group) return;

        group.ReleaseIndex = ReleaseCombo.SelectedIndex;
        ReleaseMeta.Text = DescribeRelease(group.Selected);
        _ = LoadDetailAsync(group);
    }

    private void OnSearchAll(object? sender, RoutedEventArgs e) => _ = SearchAllAsync();

    private void OnCancel(object? sender, RoutedEventArgs e)
    {
        _cts.Cancel();
        _detailCts?.Cancel();
        Message.Text = Localizer.T("Search.Cancelled");
    }

    private void OnClose(object? sender, RoutedEventArgs e)
    {
        _cts.Cancel();
        _detailCts?.Cancel();
        Close(false);
    }

    private void RefreshGroupMeta(AlbumGroupViewModel? group) =>
        GroupMeta.Text = group is null
            ? ""
            : string.IsNullOrWhiteSpace(group.Status)
                ? Localizer.F("AlbumMatch.GroupFiles", group.Rows.Count)
                : $"{Localizer.F("AlbumMatch.GroupFiles", group.Rows.Count)} · {group.Status}";

    private AlbumGroupViewModel? _selectedGroup;

    private void SelectGroup(AlbumGroupViewModel? group)
    {
        if (!ReferenceEquals(_selectedGroup, group))
        {
            _selectedGroup = group;
            _detailVersion++;
            var previous = _detailCts;
            _detailCts = null;
            _detailLoading = false;
            previous?.Cancel();
            UpdateBusy();
        }

        RefreshGroupMeta(group);
        RefreshReleaseCombo(group);
        ShowMapping(group);
        if (group?.Selected is not null && group.Detail is null)
            _ = LoadDetailAsync(group);
        else if (group is not null && group.Selected is null)
            _ = LoadDetailAsync(group);
    }

    private void RefreshReleaseCombo(AlbumGroupViewModel? group)
    {
        _updating = true;
        try
        {
            ReleaseCombo.ItemsSource = group is null
                ? Array.Empty<string>()
                : group.CandidateLabels.Count > 0
                    ? group.CandidateLabels
                    : new[] { Localizer.T("AlbumMatch.NoCandidates") };
            ReleaseCombo.SelectedIndex = group?.ReleaseIndex ?? -1;
            ReleaseMeta.Text = DescribeRelease(group?.Selected);
        }
        finally
        {
            _updating = false;
        }
    }

    private static string? DescribeRelease(ReleaseCandidate? candidate)
    {
        if (candidate is null) return null;

        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(candidate.Artist)) parts.Add(candidate.Artist);
        if (candidate.TrackCount is > 0) parts.Add(Localizer.F("AlbumMatch.Tracks", candidate.TrackCount.Value));
        if (!string.IsNullOrWhiteSpace(candidate.Country)) parts.Add(candidate.Country);
        if (!string.IsNullOrWhiteSpace(candidate.Format)) parts.Add(candidate.Format);
        return parts.Count == 0 ? null : string.Join(" · ", parts);
    }

    private void UpdateBusy()
    {
        var busy = _busy;
        SearchButton.IsEnabled = !busy;
        ApplyButton.IsEnabled = !busy;
        // 详情加载期间也允许取消。
        CancelButton.IsEnabled = busy || _detailLoading;
    }

    /// <summary>
    /// 取消过的令牌源不可复用（后续操作会立即被判定为已取消）；
    /// 每个长操作开始前若上一轮已取消则重建一个干净的令牌源。
    /// </summary>
    private CancellationToken RenewToken()
    {
        if (_cts.IsCancellationRequested)
        {
            _cts.Dispose();
            _cts = new CancellationTokenSource();
        }

        return _cts.Token;
    }

    /// <summary>逐专辑串行搜索全部发行版候选；MusicBrainz 静态限速自动排队。</summary>
    private async Task SearchAllAsync()
    {
        if (_mb is null || _busy || _detached) return;

        _busy = true;
        UpdateBusy();

        var canceled = false;
        try
        {
            var token = RenewToken();
            for (var i = 0; i < _groups.Count; i++)
            {
                if (token.IsCancellationRequested)
                {
                    canceled = true;
                    break;
                }

                var group = _groups[i];
                var previousStatus = group.Status;
                group.Status = Localizer.T("AlbumMatch.Searching");
                Message.Text = Localizer.F("AlbumMatch.SearchProgress", i + 1, _groups.Count, group.Label);

                try
                {
                    var candidates = await _mb.SearchReleasesAsync(group.SearchArtist, group.SearchAlbum, ReleaseLimit, token);
                    group.SetCandidates(candidates);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    group.Status = previousStatus;
                    if (GroupCombo.SelectedIndex == i) RefreshGroupMeta(group);
                    canceled = true;
                    break;
                }
                catch (Exception ex)
                {
                    group.SetError(ex.Message);
                }

                // 搜索结果到达后刷新当前选中的分组（其余分组等用户切换时再刷新）。
                if (GroupCombo.SelectedIndex == i)
                    SelectGroup(group);
            }
        }
        finally
        {
            _busy = false;
            UpdateBusy();

            // 搜索期间 SelectGroup 触发的详情加载会被 _busy 挡住，结束后统一补一次；取消后不再自动发起新请求。
            if (!canceled && !_detached && Current is { } current)
                SelectGroup(current);
        }
    }

    /// <summary>拉取当前分组的曲目表并重建映射预览；切换分组/发行版或关闭时取消上一个请求，过期结果直接丢弃。</summary>
    private async Task LoadDetailAsync(AlbumGroupViewModel group)
    {
        if (_mb is null || _busy || _detached) return;

        var candidate = group.Selected;
        if (candidate is null)
        {
            group.ClearDetail();
            ShowMapping(group);
            if (Current == group) RefreshGroupMeta(group);
            return;
        }

        if (group.Detail is { } detail && detail.Id == candidate.Id)
        {
            ShowMapping(group);
            if (Current == group) RefreshGroupMeta(group);
            return;
        }

        var previous = _detailCts;
        var cts = new CancellationTokenSource();
        _detailCts = cts;
        previous?.Cancel();
        var token = cts.Token;

        var version = ++_detailVersion;
        _detailLoading = true;
        UpdateBusy();
        group.Status = Localizer.T("AlbumMatch.Loading");
        if (Current == group) RefreshGroupMeta(group);

        try
        {
            var loaded = await _mb.GetReleaseAsync(candidate.Id, token);
            if (version != _detailVersion || Current != group) return;

            if (loaded is null)
                group.ClearDetail();
            else
                group.SetDetail(loaded);

            ShowMapping(group);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // 被新请求/用户取消/关闭取代：保持现状（新一轮请求会自行刷新状态）。
            if (version == _detailVersion && Current == group)
                group.ClearDetail();
        }
        catch (Exception ex)
        {
            if (version == _detailVersion && Current == group)
            {
                group.SetError(ex.Message);
                ShowMapping(group);
            }
        }
        finally
        {
            if (ReferenceEquals(_detailCts, cts))
            {
                _detailCts = null;
                _detailLoading = false;
                UpdateBusy();
            }
            cts.Dispose();

            if (version == _detailVersion && Current == group)
                RefreshGroupMeta(group);
        }
    }

    private void ShowMapping(AlbumGroupViewModel? group)
    {
        group?.EnsureMapping();
        MappingList.ItemsSource = group?.Mapping ?? Array.Empty<MappingRow>();
        MappingHint.IsVisible = group is null || group.Mapping is not { Count: > 0 };
    }

    private async void OnApply(object? sender, RoutedEventArgs e)
    {
        if (_vm is null || _mb is null || _busy || _detached) return;

        if (_vm.IsBusy)
        {
            Message.Text = Localizer.T("Status.Busy");
            return;
        }

        var ready = _groups.Where(g => g.Selected is not null).ToList();
        if (ready.Count == 0)
        {
            Message.Text = Localizer.T("AlbumMatch.NeedRelease");
            return;
        }

        _busy = true;
        UpdateBusy();

        var token = RenewToken();
        var overwrite = new OverwriteOptions { Default = Rule, PicturesRule = Rule };
        var includeCover = CoverCheck.IsChecked == true;
        var applied = 0;
        var failed = 0;
        var canceled = false;

        try
        {
            foreach (var group in ready)
            {
                if (token.IsCancellationRequested)
                {
                    canceled = true;
                    break;
                }

                Message.Text = Localizer.F("AlbumMatch.Applying", applied + failed + 1, ready.Count, group.Label);
                try
                {
                    var candidate = group.Selected!;
                    var detail = group.Detail is { } existing && existing.Id == candidate.Id
                        ? existing
                        : await _mb.GetReleaseAsync(candidate.Id, token);
                    if (detail is null)
                    {
                        failed++;
                        continue;
                    }

                    group.SetDetail(detail);
                    group.EnsureMapping();

                    foreach (var row in group.Mapping!)
                    {
                        var track = row.Selected;
                        // 未配对的行只写专辑级字段（专辑/专辑艺术家/年份），不动标题与编号。
                        var tags = new TagCandidate(
                            SourceId,
                            Title: track?.Title ?? "",
                            Album: detail.Title,
                            AlbumArtist: detail.Artist,
                            Year: detail.Year,
                            Track: track?.Track,
                            Disc: track?.Disc);

                        await _vm.ApplyCandidateAsync(
                            row.Row, tags, overwrite,
                            includeCover: false, resort: false, spoolCoverToDisk: true,
                            cancellationToken: token);
                    }

                    if (includeCover && !string.IsNullOrWhiteSpace(detail.CoverUrl))
                        await _vm.ApplyCoverToRowsAsync(
                            group.Rows, SourceId, detail.CoverUrl, overwrite.Default,
                            spoolToDisk: true, cancellationToken: token);

                    applied++;
                    group.Status = Localizer.T("AlbumMatch.Applied");
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    canceled = true;
                    break;
                }
                catch (Exception ex)
                {
                    failed++;
                    group.SetError(ex.Message);
                }
            }

            _vm.RefreshSort();

            if (!canceled && !_detached && Current is { } current)
                SelectGroup(current);

            var skipped = _groups.Count - ready.Count;
            Message.Text = canceled
                ? Localizer.T("Search.Cancelled")
                : Localizer.F("AlbumMatch.Summary", applied, skipped, failed);
        }
        finally
        {
            _busy = false;
            UpdateBusy();
        }
    }
}

/// <summary>专辑分组：一组同目录（或同标签键）的文件 + 发行版候选与曲目映射。</summary>
public sealed partial class AlbumGroupViewModel : ObservableObject
{
    private IReadOnlyList<ReleaseCandidate> _candidates = [];

    public AlbumGroupViewModel(IGrouping<string, TrackRowViewModel> group)
    {
        Rows = group.ToList();
        Label = DeriveLabel(group);
        SearchAlbum = FirstNonEmpty(Rows.Select(r => r.Album), Label) ?? Label;
        SearchArtist = MajorityArtist(Rows);
        Status = "";
    }

    public string Label { get; }

    public string LabelWithCount => $"{Label} ({Rows.Count})";

    public IReadOnlyList<TrackRowViewModel> Rows { get; }

    public string SearchAlbum { get; }

    public string? SearchArtist { get; }

    [ObservableProperty]
    private string status = "";

    public IReadOnlyList<ReleaseCandidate> Candidates => _candidates;

    public IReadOnlyList<string> CandidateLabels { get; private set; } = [];

    public ReleaseCandidate? Selected =>
        ReleaseIndex >= 1 && ReleaseIndex <= _candidates.Count ? _candidates[ReleaseIndex - 1] : null;

    [ObservableProperty]
    private int releaseIndex = -1;

    public ReleaseDetail? Detail { get; private set; }

    public IReadOnlyList<MappingRow>? Mapping { get; private set; }

    public void SetCandidates(IReadOnlyList<ReleaseCandidate> candidates)
    {
        _candidates = candidates;
        // 下拉第 0 项固定是「不应用」：默认不选发行版，只有用户明确挑选的专辑才会在应用时写回。
        CandidateLabels = new[] { Localizer.T("AlbumMatch.NoRelease") }
            .Concat(candidates.Select(LabelOf))
            .ToArray();
        ReleaseIndex = 0;
        Status = candidates.Count > 0 ? "" : Localizer.T("AlbumMatch.NoCandidates");
        // 新一轮候选作废上一个发行版的曲目映射，避免预览残留旧映射。
        Detail = null;
        Mapping = null;
        OnPropertyChanged(nameof(Candidates));
        OnPropertyChanged(nameof(CandidateLabels));
        OnPropertyChanged(nameof(Selected));
    }

    public void SetDetail(ReleaseDetail? detail)
    {
        Detail = detail;
        Mapping = null;
        Status = "";
    }

    public void ClearDetail()
    {
        Detail = null;
        Mapping = null;
        Status = "";
    }

    public void SetError(string message) => Status = Localizer.F("AlbumMatch.SearchFailed", message);

    /// <summary>构建映射（未构建过时自动配对）；保留用户已手动调整过的映射。</summary>
    public void EnsureMapping()
    {
        if (Detail is null || Mapping is not null) return;

        var ordered = Rows
            .OrderBy(r => r.DiscNumber ?? 1)
            .ThenBy(r => r.TrackNumber ?? uint.MaxValue)
            .ThenBy(r => r.FileName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var tracks = Detail.Tracks
            .OrderBy(t => t.Disc)
            .ThenBy(t => t.Track)
            .ToList();

        var specs = ordered.Select(r => new AlbumMapping.FileSpec(
            r.Title, r.TrackNumber, r.DiscNumber, r.Info?.Duration)).ToList();
        var assigned = AlbumMapping.Pair(specs, tracks);

        // 下拉第 0 项固定是「不配对」，曲目从第 1 项开始。
        var slots = new List<ReleaseTrack?> { null };
        slots.AddRange(tracks);

        Mapping = ordered
            .Select((row, index) => new MappingRow(row, slots, assigned[index] >= 0 ? assigned[index] + 1 : 0))
            .ToList();
    }

    private static string LabelOf(ReleaseCandidate candidate)
    {
        var parts = new List<string> { candidate.Title };
        if (candidate.Year is > 0) parts.Add(candidate.Year.Value.ToString());
        if (candidate.TrackCount is > 0) parts.Add(Localizer.F("AlbumMatch.Tracks", candidate.TrackCount.Value));
        if (!string.IsNullOrWhiteSpace(candidate.Country)) parts.Add(candidate.Country);
        if (!string.IsNullOrWhiteSpace(candidate.Format)) parts.Add(candidate.Format);
        return string.Join(" · ", parts);
    }

    private static string DeriveLabel(IGrouping<string, TrackRowViewModel> group)
    {
        if (group.Key.StartsWith("dir\u0001", StringComparison.Ordinal))
        {
            var directory = group.Key["dir\u0001".Length..].Split('\u0001', 2)[0];
            var segments = directory.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
            var last = segments.Length > 0 ? segments[^1] : directory;
            if (!string.IsNullOrWhiteSpace(last))
            {
                try
                {
                    return Uri.UnescapeDataString(last);
                }
                catch
                {
                    return last;
                }
            }
        }

        var album = FirstNonEmpty(group.Select(r => r.Album), null);
        return string.IsNullOrWhiteSpace(album) ? Localizer.T("AlbumMatch.Unnamed") : album!;
    }

    private static string? MajorityArtist(IReadOnlyList<TrackRowViewModel> rows)
    {
        var best = rows
            .Select(r => FirstNonEmpty([r.AlbumArtist, r.Artist], null))
            .Where(a => !string.IsNullOrWhiteSpace(a))
            .GroupBy(a => a!.Trim(), StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count())
            .FirstOrDefault();
        return best?.Key;
    }

    private static string? FirstNonEmpty(IEnumerable<string?> values, string? fallback) =>
        values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v)) ?? fallback;
}

/// <summary>映射预览的一行：一个文件 + 可改配的曲目下拉（第 0 项 = 不配对）。</summary>
public sealed partial class MappingRow : ObservableObject
{
    private readonly IReadOnlyList<ReleaseTrack?> _slots;

    public MappingRow(TrackRowViewModel row, IReadOnlyList<ReleaseTrack?> slots, int optionIndex)
    {
        Row = row;
        _slots = slots;
        FileName = row.FileName;
        Current = BuildCurrent(row);
        Options = slots.Select(TrackLabel).ToArray()!;
        OptionIndex = optionIndex;
    }

    public TrackRowViewModel Row { get; }

    public string FileName { get; }

    /// <summary>当前标签的标题/音轨/碟号摘要。</summary>
    public string Current { get; }

    public IReadOnlyList<string> Options { get; }

    [ObservableProperty]
    private int optionIndex;

    public ReleaseTrack? Selected =>
        OptionIndex >= 0 && OptionIndex < _slots.Count ? _slots[OptionIndex] : null;

    public string? SelectedText => Selected is { } track
        ? $"{Localizer.T("AlbumMatch.Track")}: {TrackLabel(track)}"
        : null;

    /// <summary>配对到的标题与当前标题的相似度（0..1）；未配对时不显示。</summary>
    public double Similarity =>
        Selected is { } track && !string.IsNullOrWhiteSpace(Row.Title)
            ? MatchScore.Similarity(Row.Title!, track.Title)
            : 0;

    public string SimilarityText =>
        Selected is null || string.IsNullOrWhiteSpace(Row.Title)
            ? ""
            : $"⚠ {Localizer.F("AlbumMatch.Similarity", Math.Round(Similarity * 100))}";

    /// <summary>相似度过低的配对高亮提示；文件本身没有标题时不警告（音轨号配对是可信的）。</summary>
    public bool LowSimilarity => Selected is not null && !string.IsNullOrWhiteSpace(Row.Title) && Similarity < 0.5;

    partial void OnOptionIndexChanged(int value)
    {
        OnPropertyChanged(nameof(Selected));
        OnPropertyChanged(nameof(SelectedText));
        OnPropertyChanged(nameof(Similarity));
        OnPropertyChanged(nameof(SimilarityText));
        OnPropertyChanged(nameof(LowSimilarity));
    }

    private static string TrackLabel(ReleaseTrack? track)
    {
        if (track is null) return Localizer.T("AlbumMatch.Unmapped");
        var parts = new List<string> { $"{track.Disc}-{track.Track}", track.Title };
        if (track.Duration is { } duration)
            parts.Add($"{(int)duration.TotalMinutes}:{duration.Seconds:00}");
        return string.Join(" · ", parts);
    }

    private static string BuildCurrent(TrackRowViewModel row)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(row.Title)) parts.Add(row.Title);
        if (row.TrackNumber is > 0)
            parts.Add($"{Localizer.T("Field.Track")} {row.TrackNumber}");
        if (row.DiscNumber is > 0)
            parts.Add($"{Localizer.T("Field.Disc")} {row.DiscNumber}");
        return string.Join(" · ", parts);
    }
}