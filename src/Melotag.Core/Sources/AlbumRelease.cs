namespace Melotag.Core.Sources;

/// <summary>专辑（release）搜索候选：专辑工作流挑选发行版用。</summary>
public sealed record ReleaseCandidate(
    string Id,
    string Title,
    string? Artist = null,
    uint? Year = null,
    int? TrackCount = null,
    string? Country = null,
    string? Format = null);

/// <summary>发行版里的一首曲目；Disc/Track 取自 medium.position 与 track.position。</summary>
public sealed record ReleaseTrack(
    uint Disc,
    uint Track,
    string Title,
    TimeSpan? Duration = null);

/// <summary>发行版详情：专辑级字段 + 完整曲目表，用于把目录里的文件映射到曲目。</summary>
public sealed record ReleaseDetail(
    string Id,
    string Title,
    IReadOnlyList<ReleaseTrack> Tracks,
    string? Artist = null,
    uint? Year = null,
    string? Country = null,
    string? Format = null,
    string? CoverUrl = null);

/// <summary>专辑工作流的「文件 ↔ 曲目」自动配对。</summary>
public static class AlbumMapping
{
    /// <summary>参与配对的文件信息：标题 / 音轨号 / 碟号 / 时长。</summary>
    public sealed record FileSpec(string? Title, uint? Track, uint? Disc, TimeSpan? Duration);

    /// <summary>标题相似度严格高于该值才自动配对（等于不算），低于它的留给人工决定。</summary>
    private const double TitleSimilarityThreshold = 0.55;

    /// <summary>时长兜底允许的最大差值（严格小于该值才配对）。</summary>
    private static readonly TimeSpan DurationTolerance = TimeSpan.FromSeconds(5);

    /// <summary>
    /// 自动配对：音轨号优先 → 标题相似度 → 时长兜底。
    /// 返回每个文件配到的曲目下标（按 <see cref="ReleaseTrack"/> 列表的原顺序），-1 表示未配对。
    /// </summary>
    public static int[] Pair(IReadOnlyList<FileSpec> files, IReadOnlyList<ReleaseTrack> tracks)
    {
        var assigned = new int[files.Count];
        Array.Fill(assigned, -1);
        var taken = new bool[tracks.Count];

        // 1) 音轨号：文件带音轨号时配同号曲目；碟号也一致时优先，否则取第一个空闲同号曲目。
        for (var i = 0; i < files.Count; i++)
        {
            if (files[i].Track is not > 0) continue;

            var fallback = -1;
            for (var j = 0; j < tracks.Count; j++)
            {
                if (taken[j] || tracks[j].Track != files[i].Track) continue;
                if (files[i].Disc is { } disc && tracks[j].Disc == disc)
                {
                    fallback = j;
                    break;
                }

                fallback = fallback < 0 ? j : fallback;
            }

            if (fallback >= 0)
            {
                assigned[i] = fallback;
                taken[fallback] = true;
            }
        }

        // 2) 标题相似度：只认达到阈值的配对，杂乱文件名宁可留空。
        for (var i = 0; i < files.Count; i++)
        {
            if (assigned[i] >= 0 || string.IsNullOrWhiteSpace(files[i].Title)) continue;

            var best = -1;
            var bestScore = TitleSimilarityThreshold;
            for (var j = 0; j < tracks.Count; j++)
            {
                if (taken[j]) continue;
                var score = MatchScore.Similarity(files[i].Title!, tracks[j].Title);
                if (score <= bestScore) continue;

                bestScore = score;
                best = j;
            }

            if (best >= 0)
            {
                assigned[i] = best;
                taken[best] = true;
            }
        }

        // 3) 时长兜底：标题对不上但时长几乎一致（±5 秒）时按最近时长配对。
        for (var i = 0; i < files.Count; i++)
        {
            if (assigned[i] >= 0 || files[i].Duration is null) continue;

            var best = -1;
            var bestDiff = DurationTolerance;
            for (var j = 0; j < tracks.Count; j++)
            {
                if (taken[j] || tracks[j].Duration is null) continue;
                var diff = (tracks[j].Duration!.Value - files[i].Duration!.Value).Duration();
                if (diff >= bestDiff) continue;

                bestDiff = diff;
                best = j;
            }

            if (best >= 0)
            {
                assigned[i] = best;
                taken[best] = true;
            }
        }

        return assigned;
    }
}
