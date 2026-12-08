namespace Melotag.Core.Tests;

using System.Text;
using Melotag.Core.Health;
using Melotag.Core.Models;

public class HealthScannerTests
{
    static HealthScannerTests() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    [Fact]
    public void Scan_CompleteTrack_ReportsNoIssues()
    {
        var track = Track("周杰伦 - 晴天.flac", CompleteTags());

        var report = Assert.Single(HealthScanner.Scan([track]));

        Assert.Empty(report.Issues);
    }

    [Fact]
    public void Scan_BlankTags_ReportsEveryMissingField()
    {
        var track = Track("晴天.mp3", new TrackTags { Title = "晴天" }, hasCover: false);

        var report = Assert.Single(HealthScanner.Scan([track]));
        var kinds = report.Issues.Select(i => i.Kind).ToList();

        Assert.Contains(HealthIssueKind.MissingArtist, kinds);
        Assert.Contains(HealthIssueKind.MissingAlbum, kinds);
        Assert.Contains(HealthIssueKind.MissingYear, kinds);
        Assert.Contains(HealthIssueKind.MissingTrackNumber, kinds);
        Assert.Contains(HealthIssueKind.MissingLyrics, kinds);
        Assert.Contains(HealthIssueKind.MissingCover, kinds);
        Assert.DoesNotContain(HealthIssueKind.MissingTitle, kinds);
    }

    [Fact]
    public void Scan_TrackNumberGap_ReportsMissingNumbersOnFollowingRow()
    {
        var tracks = new[]
        {
            Track("a.flac", CompleteTags(track: 1)),
            Track("b.flac", CompleteTags(track: 2)),
            Track("c.flac", CompleteTags(track: 5)),
        };

        var reports = HealthScanner.Scan(tracks);

        Assert.DoesNotContain(reports[0].Issues, i => i.Kind == HealthIssueKind.TrackNumberGap);
        Assert.DoesNotContain(reports[1].Issues, i => i.Kind == HealthIssueKind.TrackNumberGap);

        var gap = Assert.Single(reports[2].Issues, i => i.Kind == HealthIssueKind.TrackNumberGap);
        Assert.Equal("3, 4", gap.Detail);
    }

    [Fact]
    public void Scan_TrackNumbersAcrossDifferentAlbums_AreNotGrouped()
    {
        var tracks = new[]
        {
            Track("a.flac", CompleteTags(track: 1)),
            Track("b.flac", CompleteTags(track: 5, album: "另一张专辑")),
        };

        var reports = HealthScanner.Scan(tracks);

        Assert.DoesNotContain(reports[1].Issues, i => i.Kind == HealthIssueKind.TrackNumberGap);
    }

    [Fact]
    public void Scan_SameTitleAndArtistWithSimilarDuration_ReportsDuplicates()
    {
        var tracks = new[]
        {
            Track("a.flac", CompleteTags(), duration: TimeSpan.FromSeconds(200)),
            Track("b.flac", CompleteTags(), duration: TimeSpan.FromSeconds(201)),
            Track("c.flac", CompleteTags(), duration: TimeSpan.FromSeconds(240)),
        };

        var reports = HealthScanner.Scan(tracks);

        Assert.Contains(reports[0].Issues, i => i.Kind == HealthIssueKind.SuspectedDuplicate);
        Assert.Contains(reports[1].Issues, i => i.Kind == HealthIssueKind.SuspectedDuplicate);
        Assert.DoesNotContain(reports[2].Issues, i => i.Kind == HealthIssueKind.SuspectedDuplicate);
    }

    [Fact]
    public void Scan_FileNameWithoutTitleOrArtist_ReportsMismatch()
    {
        var track = Track("track01.flac", CompleteTags());

        var report = Assert.Single(HealthScanner.Scan([track]));

        Assert.Contains(report.Issues, i => i.Kind == HealthIssueKind.FileNameMismatch);
    }

    [Fact]
    public void Scan_SmallCover_ReportsActualSize()
    {
        var track = Track("周杰伦 - 晴天.flac", CompleteTags(), cover: new CoverSize(200, 180));

        var report = Assert.Single(HealthScanner.Scan([track]));
        var issue = Assert.Single(report.Issues, i => i.Kind == HealthIssueKind.SmallCover);

        Assert.Equal("200×180", issue.Detail);
    }

    [Fact]
    public void Scan_CoverSizeUnknown_SkipsResolutionCheck()
    {
        var track = Track("周杰伦 - 晴天.flac", CompleteTags());

        var report = Assert.Single(HealthScanner.Scan([track]));

        Assert.DoesNotContain(report.Issues, i => i.Kind == HealthIssueKind.SmallCover);
    }

    [Fact]
    public void Scan_MojibakeField_ReportsFieldWithCandidates()
    {
        var tags = CompleteTags();
        tags.Title = Encoding.Latin1.GetString(Encoding.GetEncoding(54936).GetBytes("晴天"));

        var report = Assert.Single(HealthScanner.Scan([Track("周杰伦 - 晴天.flac", tags)]));
        var issue = Assert.Single(report.Issues, i => i.Kind == HealthIssueKind.Mojibake);

        Assert.Equal(FieldKey.Title, issue.Field);
    }

    private static TrackTags CompleteTags(uint? track = 1, string album = "叶惠美") => new()
    {
        Title = "晴天",
        Artist = "周杰伦",
        Album = album,
        AlbumArtist = "周杰伦",
        Year = 2003,
        Track = track,
        Lyrics = "故事的小黄花",
    };

    private static HealthTrack Track(
        string fileName,
        TrackTags tags,
        bool hasCover = true,
        TimeSpan? duration = null,
        CoverSize? cover = null) =>
        new(fileName, fileName, tags, hasCover, duration ?? TimeSpan.FromSeconds(240), cover);
}
