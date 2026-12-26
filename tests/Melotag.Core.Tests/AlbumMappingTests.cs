namespace Melotag.Core.Tests;

using Melotag.Core.Sources;

public class AlbumMappingTests
{
    private static ReleaseTrack Track(uint disc, uint track, string title, int? seconds = null) =>
        new(disc, track, title, seconds is null ? null : TimeSpan.FromSeconds(seconds.Value));

    [Fact]
    public void Pair_TrackNumbersMatchInOrder()
    {
        var files = new AlbumMapping.FileSpec[]
        {
            new("A", 2, 1, null),
            new("B", 1, 1, null),
            new("C", 3, 1, null),
        };
        var tracks = new[] { Track(1, 1, "One"), Track(1, 2, "Two"), Track(1, 3, "Three") };

        var assigned = AlbumMapping.Pair(files, tracks);

        Assert.Equal([1, 0, 2], assigned);
    }

    [Fact]
    public void Pair_PrefersTrackOnTheSameDisc()
    {
        var files = new AlbumMapping.FileSpec[] { new("A", 1, 2, null) };
        var tracks = new[] { Track(1, 1, "One"), Track(2, 1, "One") };

        var assigned = AlbumMapping.Pair(files, tracks);

        Assert.Equal([1], assigned);
    }

    [Fact]
    public void Pair_TitleSimilarityWhenTrackNumbersMissing()
    {
        var files = new AlbumMapping.FileSpec[]
        {
            new("晴天", null, 1, null),
            new("以父之名", null, 1, null),
        };
        var tracks = new[] { Track(1, 1, "以父之名"), Track(1, 2, "晴天") };

        var assigned = AlbumMapping.Pair(files, tracks);

        Assert.Equal([1, 0], assigned);
    }

    [Fact]
    public void Pair_LowSimilarityStaysUnmapped()
    {
        var files = new AlbumMapping.FileSpec[] { new("Completely Different", null, 1, null) };
        var tracks = new[] { Track(1, 1, "Something Else Entirely") };

        var assigned = AlbumMapping.Pair(files, tracks);

        Assert.Equal([-1], assigned);
    }

    [Fact]
    public void Pair_DurationFallbackWithinTolerance()
    {
        var files = new AlbumMapping.FileSpec[] { new("x", null, 1, TimeSpan.FromSeconds(201)) };
        var tracks = new[] { Track(1, 1, "One", 10), Track(1, 2, "Two", 200) };

        var assigned = AlbumMapping.Pair(files, tracks);

        Assert.Equal([1], assigned);
    }

    [Fact]
    public void Pair_DurationOutsideToleranceStaysUnmapped()
    {
        var files = new AlbumMapping.FileSpec[] { new("x", null, 1, TimeSpan.FromSeconds(30)) };
        var tracks = new[] { Track(1, 1, "One", 200) };

        var assigned = AlbumMapping.Pair(files, tracks);

        Assert.Equal([-1], assigned);
    }

    [Fact]
    public void Pair_TrackNumberWinsOverDurationMismatch()
    {
        // 音轨号一致即使时长差得远也按音轨号配对（时长兜底只在音轨号缺失时参与）。
        var files = new AlbumMapping.FileSpec[] { new("x", 1, 1, TimeSpan.FromSeconds(30)) };
        var tracks = new[] { Track(1, 1, "One", 200) };

        var assigned = AlbumMapping.Pair(files, tracks);

        Assert.Equal([0], assigned);
    }

    [Fact]
    public void Pair_DoesNotAssignSameTrackTwice()
    {
        // 两个文件都只有标题相似度信号且指向同一曲目时，先到先得，第二个保持未配对。
        var files = new AlbumMapping.FileSpec[]
        {
            new("Same Title", null, 1, null),
            new("Same Title", null, 1, null),
        };
        var tracks = new[] { Track(1, 1, "Same Title") };

        var assigned = AlbumMapping.Pair(files, tracks);

        Assert.Equal([0, -1], assigned);
    }

    [Fact]
    public void Pair_EmptyInputsReturnEmptyAssignment()
    {
        var assigned = AlbumMapping.Pair([], []);

        Assert.Empty(assigned);
    }

    [Fact]
    public void Pair_TitleSimilarityAtExactThresholdStaysUnmapped()
    {
        // 0.55 是开区间边界：数学上恰好等于阈值的相似度（11 个相同字符 + 9 个替换，1 - 9/20）不配对。
        var left = new string('A', 11) + new string('B', 9);
        var right = new string('A', 11) + new string('C', 9);

        Assert.True(MatchScore.Similarity(left, right) <= 0.55);
        Assert.Equal([-1], AlbumMapping.Pair([new AlbumMapping.FileSpec(left, null, 1, null)], [Track(1, 1, right)]));
    }

    [Fact]
    public void Pair_DurationAtExactToleranceStaysUnmapped()
    {
        // 差值恰好 5 秒不配对，必须严格小于。
        var files = new AlbumMapping.FileSpec[] { new(null, null, 1, TimeSpan.FromSeconds(100)) };
        var tracks = new[] { Track(1, 1, "One", 105) };

        Assert.Equal([-1], AlbumMapping.Pair(files, tracks));
    }
}