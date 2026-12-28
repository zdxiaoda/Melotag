namespace Melotag.Core.Health;

using System.Globalization;
using Melotag.Core.Models;
using Melotag.Core.Text;

public enum HealthIssueKind
{
    MissingTitle,
    MissingArtist,
    MissingAlbum,
    MissingYear,
    MissingTrackNumber,
    MissingLyrics,
    MissingCover,
    SmallCover,
    TrackNumberGap,
    FileNameMismatch,
    Mojibake,
    SuspectedDuplicate,
}

public sealed record CoverSize(int Width, int Height);

/// <summary>体检输入：一行里与检查相关的全部信息。</summary>
public sealed record HealthTrack(
    string Key,
    string FileName,
    TrackTags Tags,
    bool HasCover,
    TimeSpan? Duration = null,
    /// <summary>封面尺寸；只有调用方真的读了图才提供，否则跳过分辨率检查。</summary>
    CoverSize? Cover = null);

public sealed record HealthIssue(HealthIssueKind Kind, FieldKey? Field = null, string? Detail = null);

public sealed record HealthRowReport(HealthTrack Track, IReadOnlyList<HealthIssue> Issues);

public sealed record HealthScanOptions(int MinCoverEdge = 300);

/// <summary>标签体检：纯内存检查，不读文件、不联网。</summary>
public static class HealthScanner
{
    public static IReadOnlyList<HealthRowReport> Scan(
        IReadOnlyList<HealthTrack> tracks,
        HealthScanOptions? options = null)
    {
        options ??= new HealthScanOptions();

        var issues = new List<List<HealthIssue>>(tracks.Count);
        for (var i = 0; i < tracks.Count; i++)
            issues.Add([]);

        for (var i = 0; i < tracks.Count; i++)
            AddRowIssues(tracks[i], issues[i], options);

        AddTrackNumberGaps(tracks, issues);
        AddSuspectedDuplicates(tracks, issues);

        var reports = new List<HealthRowReport>(tracks.Count);
        for (var i = 0; i < tracks.Count; i++)
            reports.Add(new HealthRowReport(tracks[i], issues[i]));

        return reports;
    }

    private static void AddRowIssues(HealthTrack track, List<HealthIssue> issues, HealthScanOptions options)
    {
        var tags = track.Tags;

        if (string.IsNullOrWhiteSpace(tags.Title))
            issues.Add(new HealthIssue(HealthIssueKind.MissingTitle, FieldKey.Title));
        if (string.IsNullOrWhiteSpace(tags.Artist))
            issues.Add(new HealthIssue(HealthIssueKind.MissingArtist, FieldKey.Artist));
        if (string.IsNullOrWhiteSpace(tags.Album))
            issues.Add(new HealthIssue(HealthIssueKind.MissingAlbum, FieldKey.Album));
        if (tags.Year is null)
            issues.Add(new HealthIssue(HealthIssueKind.MissingYear, FieldKey.Year));
        if (tags.Track is null)
            issues.Add(new HealthIssue(HealthIssueKind.MissingTrackNumber, FieldKey.Track));
        if (string.IsNullOrWhiteSpace(tags.Lyrics))
            issues.Add(new HealthIssue(HealthIssueKind.MissingLyrics, FieldKey.Lyrics));

        if (!track.HasCover)
            issues.Add(new HealthIssue(HealthIssueKind.MissingCover));
        else if (track.Cover is { } cover && Math.Min(cover.Width, cover.Height) < options.MinCoverEdge)
            issues.Add(new HealthIssue(
                HealthIssueKind.SmallCover,
                Detail: cover.Width.ToString(CultureInfo.InvariantCulture) + "×" +
                        cover.Height.ToString(CultureInfo.InvariantCulture)));

        if (IsFileNameMismatch(track))
            issues.Add(new HealthIssue(HealthIssueKind.FileNameMismatch, FieldKey.Title));

        foreach (var repair in MojibakeRepair.Scan(tags))
            issues.Add(new HealthIssue(HealthIssueKind.Mojibake, repair.Field));
    }

    /// <summary>文件名里既没有标题也没有艺术家时视为不一致；两者都缺时无从判断。</summary>
    private static bool IsFileNameMismatch(HealthTrack track)
    {
        var name = Path.GetFileNameWithoutExtension(track.FileName);
        if (string.IsNullOrWhiteSpace(name)) return false;

        var title = track.Tags.Title?.Trim();
        var artist = track.Tags.Artist?.Trim();
        var hasTitle = !string.IsNullOrEmpty(title);
        var hasArtist = !string.IsNullOrEmpty(artist);
        if (!hasTitle && !hasArtist) return false;

        var containsTitle = hasTitle && name.Contains(title!, StringComparison.OrdinalIgnoreCase);
        var containsArtist = hasArtist && name.Contains(artist!, StringComparison.OrdinalIgnoreCase);

        return !containsTitle && !containsArtist;
    }

    /// <summary>同专辑同碟内音轨号跳号；缺失的号码记在跳号之后的那一行上。</summary>
    private static void AddTrackNumberGaps(IReadOnlyList<HealthTrack> tracks, List<List<HealthIssue>> issues)
    {
        var groups = new Dictionary<string, List<int>>(StringComparer.Ordinal);

        for (var i = 0; i < tracks.Count; i++)
        {
            var tags = tracks[i].Tags;
            // 没有专辑的行不成组：把互不相干的歌按音轨号找缺口只会制造噪声。
            if (tags.Track is not { } number || string.IsNullOrWhiteSpace(tags.Album)) continue;

            var key = TagGroupKeys.AlbumDisc(tags);
            if (!groups.TryGetValue(key, out var list)) groups[key] = list = [];
            list.Add(i);
        }

        foreach (var list in groups.Values)
        {
            if (list.Count < 2) continue;

            var ordered = list.OrderBy(i => tracks[i].Tags.Track!.Value).ToList();
            for (var k = 1; k < ordered.Count; k++)
            {
                var previous = tracks[ordered[k - 1]].Tags.Track!.Value;
                var current = tracks[ordered[k]].Tags.Track!.Value;
                if (current <= (long)previous + 1) continue;

                // 只生成有限个示例，绝不按 uint 差值逐个数枚举；用 long 避免 uint.MaxValue 回绕。
                const long maxListed = 50;
                var missingCount = (long)current - previous - 1;
                var detail = missingCount > maxListed
                    ? string.Create(CultureInfo.InvariantCulture, $"{(long)previous + 1}–{(long)current - 1}")
                    : string.Join(", ", Enumerable.Range(0, (int)missingCount)
                        .Select(offset => ((long)previous + 1 + offset).ToString(CultureInfo.InvariantCulture)));
                issues[ordered[k]].Add(new HealthIssue(
                    HealthIssueKind.TrackNumberGap, FieldKey.Track, detail));
            }
        }
    }

    /// <summary>标题与艺术家相同、时长相差不超过 2 秒的行视为疑似重复。</summary>
    private static void AddSuspectedDuplicates(IReadOnlyList<HealthTrack> tracks, List<List<HealthIssue>> issues)
    {
        var groups = new Dictionary<string, List<int>>(StringComparer.Ordinal);

        for (var i = 0; i < tracks.Count; i++)
        {
            var tags = tracks[i].Tags;
            if (string.IsNullOrWhiteSpace(tags.Title) || string.IsNullOrWhiteSpace(tags.Artist)) continue;

            var key = TagGroupKeys.TitleArtist(tags);
            if (!groups.TryGetValue(key, out var list)) groups[key] = list = [];
            list.Add(i);
        }

        foreach (var list in groups.Values)
        {
            if (list.Count < 2) continue;

            // 大分组按已验证的重复配对限流，避免占位标签（数百首同名）触发 O(k²) 问题爆炸。
            const int maxComparisons = 2000;
            const int maxReportsPerRow = 8;
            var comparisons = 0;
            for (var a = 0; a < list.Count && comparisons < maxComparisons; a++)
            {
                for (var b = a + 1; b < list.Count && comparisons < maxComparisons; b++)
                {
                    comparisons++;
                    if (!AreDuplicates(tracks[list[a]], tracks[list[b]])) continue;
                    if (issues[list[a]].Count(i => i.Kind == HealthIssueKind.SuspectedDuplicate) >= maxReportsPerRow ||
                        issues[list[b]].Count(i => i.Kind == HealthIssueKind.SuspectedDuplicate) >= maxReportsPerRow)
                        continue;

                    issues[list[a]].Add(new HealthIssue(
                        HealthIssueKind.SuspectedDuplicate, Detail: tracks[list[b]].FileName));
                    issues[list[b]].Add(new HealthIssue(
                        HealthIssueKind.SuspectedDuplicate, Detail: tracks[list[a]].FileName));
                }
            }
        }
    }

    public static bool AreDuplicates(HealthTrack left, HealthTrack right)
    {
        if (left.Duration is not { } a || right.Duration is not { } b) return false;
        if (a <= TimeSpan.Zero || b <= TimeSpan.Zero) return false;
        return Math.Abs((a - b).TotalSeconds) <= 2;
    }
}
