namespace Melotag.Core.Tests;

using Melotag.Core.Sources;

public class MusicBrainzSourceTests
{
    [Fact]
    public void BuildSearchUrl_UsesRecordingSearchAndDismax()
    {
        var url = MusicBrainzSource.BuildSearchUrl("AC/DC", 999);

        Assert.StartsWith("https://musicbrainz.org/ws/2/recording?query=", url);
        Assert.Contains("AC%2FDC", url);
        Assert.Contains("dismax=true", url);
        Assert.Contains("limit=25", url);
    }

    [Fact]
    public void Parse_UsesRecordingTitleAndPrefersOfficialRelease()
    {
        const string json = """
        {
          "recordings": [
            {
              "id": "recording-1",
              "score": 100,
              "title": "晴天",
              "artist-credit": [
                { "name": "周杰伦", "artist": { "name": "周杰伦" } }
              ],
              "releases": [
                {
                  "id": "bootleg",
                  "title": "Live 2005",
                  "status": "Bootleg",
                  "date": "2005-01-01",
                  "track-count": 10,
                  "release-group": { "primary-type": "Other" },
                  "media": [
                    { "position": 1, "track": [ { "number": "3", "title": "晴天" } ] }
                  ]
                },
                {
                  "id": "official",
                  "title": "叶惠美",
                  "status": "Official",
                  "date": "2003-07-31",
                  "track-count": 11,
                  "release-group": { "primary-type": "Album" },
                  "media": [
                    { "position": 1, "track": [ { "number": "3", "title": "晴天" } ] }
                  ]
                }
              ]
            }
          ]
        }
        """;

        var candidate = Assert.Single(MusicBrainzSource.Parse(json, 10));

        Assert.Equal("晴天", candidate.Title);
        Assert.Equal("周杰伦", candidate.Artist);
        Assert.Equal("叶惠美", candidate.Album);
        Assert.Equal(2003u, candidate.Year);
        Assert.Equal(3u, candidate.Track);
        Assert.Equal(1u, candidate.Disc);
        Assert.Equal("https://coverartarchive.org/release/official/front", candidate.CoverUrl);
        Assert.Equal("official", candidate.ReleaseId);
        Assert.Contains("Album", candidate.Detail);
        // 发行类型不是流派，不能写到 Genre 标签。
        Assert.Null(candidate.Genre);
    }

    [Fact]
    public void Parse_PrefersReleaseMatchingCurrentAlbum()
    {
        const string json = """
        {
          "recordings": [
            {
              "id": "recording-2",
              "title": "Song",
              "artist-credit": [ { "artist": { "name": "Artist" } } ],
              "releases": [
                {
                  "id": "album-a",
                  "title": "Album A",
                  "status": "Official",
                  "date": "2001",
                  "media": [ { "position": 1, "track": [ { "number": "1", "title": "Song" } ] } ]
                },
                {
                  "id": "album-b",
                  "title": "Album B",
                  "status": "Bootleg",
                  "date": "2002",
                  "media": [ { "position": 2, "track": [ { "number": "4", "title": "Song" } ] } ]
                }
              ]
            }
          ]
        }
        """;

        var candidate = Assert.Single(MusicBrainzSource.Parse(json, 10, preferredAlbum: "Album B"));

        Assert.Equal("Artist", candidate.Artist);
        Assert.Equal("Album B", candidate.Album);
        Assert.Equal(2002u, candidate.Year);
        Assert.Equal(4u, candidate.Track);
        Assert.Equal(2u, candidate.Disc);
        Assert.Equal("https://coverartarchive.org/release/album-b/front", candidate.CoverUrl);
    }

    [Fact]
    public void Parse_KeepsCandidateWhenRecordingHasNoRelease()
    {
        const string json = """
        {
          "recordings": [
            {
              "id": "recording-3",
              "title": "Standalone",
              "artist-credit": [ { "name": "Artist" } ]
            }
          ]
        }
        """;

        var candidate = Assert.Single(MusicBrainzSource.Parse(json, 10));

        Assert.Equal("Standalone", candidate.Title);
        Assert.Equal("Artist", candidate.Artist);
        Assert.Null(candidate.Album);
        Assert.Null(candidate.CoverUrl);
        Assert.Null(candidate.Detail);
    }

    [Fact]
    public void BuildReleaseSearchUrl_UsesReleaseSearchAndDismax()
    {
        var url = MusicBrainzSource.BuildReleaseSearchUrl("叶惠美 周杰伦", 999);

        Assert.StartsWith("https://musicbrainz.org/ws/2/release?query=", url);
        Assert.Contains("dismax=true", url);
        Assert.Contains("limit=25", url);
    }

    [Fact]
    public void BuildReleaseQuery_DropsQuotesAndBlankParts()
    {
        Assert.Equal("叶惠美 周杰伦", MusicBrainzSource.BuildReleaseQuery("周杰伦", "叶惠美"));
        Assert.Equal("叶惠美", MusicBrainzSource.BuildReleaseQuery(null, " 叶惠美 "));
        Assert.Equal("周杰伦", MusicBrainzSource.BuildReleaseQuery("周杰伦", "  "));
        Assert.Equal("Live 2005", MusicBrainzSource.BuildReleaseQuery(null, "\"Live\" 2005"));
        Assert.Equal(string.Empty, MusicBrainzSource.BuildReleaseQuery(null, null));
    }

    [Fact]
    public void BuildReleaseUrl_RequestsRecordingsAndMedia()
    {
        var url = MusicBrainzSource.BuildReleaseUrl("rel-1");

        Assert.Equal(
            "https://musicbrainz.org/ws/2/release/rel-1?inc=recordings+media+artist-credits&fmt=json",
            url);
    }

    [Fact]
    public void ParseReleases_ReadsCandidatesAndDropsDuplicates()
    {
        const string json = """
        {
          "releases": [
            {
              "id": "rel-1",
              "title": "叶惠美",
              "date": "2003-07-31",
              "country": "TW",
              "track-count": 11,
              "artist-credit": [ { "name": "周杰伦", "artist": { "name": "周杰伦" } } ],
              "media": [ { "format": "CD", "track-count": 11 } ]
            },
            { "id": "rel-1", "title": "叶惠美（重复）" },
            { "id": "rel-2", "title": "Live 2005", "date": "2005", "media": [ { "format": "DVD" } ] }
          ]
        }
        """;

        var releases = MusicBrainzSource.ParseReleases(json, 10);

        Assert.Equal(2, releases.Count);
        Assert.Equal("rel-1", releases[0].Id);
        Assert.Equal("叶惠美", releases[0].Title);
        Assert.Equal("周杰伦", releases[0].Artist);
        Assert.Equal(2003u, releases[0].Year);
        Assert.Equal(11, releases[0].TrackCount);
        Assert.Equal("TW", releases[0].Country);
        Assert.Equal("CD", releases[0].Format);

        Assert.Equal("rel-2", releases[1].Id);
        Assert.Null(releases[1].Artist);
        Assert.Equal(2005u, releases[1].Year);
        Assert.Null(releases[1].TrackCount);
        Assert.Equal("DVD", releases[1].Format);
    }

    [Fact]
    public void ParseReleases_RespectsLimitAndIgnoresInvalidJson()
    {
        const string json = """
        {
          "releases": [
            { "id": "a", "title": "A" },
            { "id": "b", "title": "B" },
            { "title": "无 id" }
          ]
        }
        """;

        Assert.Equal(2, MusicBrainzSource.ParseReleases(json, 10).Count);
        Assert.Single(MusicBrainzSource.ParseReleases(json, 1));
        Assert.Empty(MusicBrainzSource.ParseReleases("{}", 10));
        Assert.Empty(MusicBrainzSource.ParseReleases("""{ "releases": "nope" }""", 10));
    }

    [Fact]
    public void ParseReleaseDetail_ReadsTracksAcrossMedia()
    {
        const string json = """
        {
          "id": "rel-1",
          "title": "叶惠美",
          "date": "2003-07-31",
          "country": "TW",
          "artist-credit": [ { "name": "周杰伦" } ],
          "media": [
            {
              "position": 1,
              "format": "CD",
              "tracks": [
                { "position": 1, "number": "1", "title": "以父之名", "length": 330000 },
                { "position": 2, "number": "2", "title": "晴天", "recording": { "title": "晴天", "length": 269000 } }
              ]
            },
            {
              "position": 2,
              "format": "CD",
              "tracks": [
                { "number": "A1", "title": "Bonus" }
              ]
            }
          ]
        }
        """;

        var detail = Assert.IsType<ReleaseDetail>(MusicBrainzSource.ParseReleaseDetail(json));

        Assert.Equal("rel-1", detail.Id);
        Assert.Equal("叶惠美", detail.Title);
        Assert.Equal("周杰伦", detail.Artist);
        Assert.Equal(2003u, detail.Year);
        Assert.Equal("TW", detail.Country);
        Assert.Equal("CD", detail.Format);
        Assert.Equal("https://coverartarchive.org/release/rel-1/front", detail.CoverUrl);

        Assert.Equal(3, detail.Tracks.Count);

        Assert.Equal(1u, detail.Tracks[0].Disc);
        Assert.Equal(1u, detail.Tracks[0].Track);
        Assert.Equal("以父之名", detail.Tracks[0].Title);
        Assert.Equal(TimeSpan.FromSeconds(330), detail.Tracks[0].Duration);

        // 标题与时长可以只出现在 recording 上
        Assert.Equal("晴天", detail.Tracks[1].Title);
        Assert.Equal(TimeSpan.FromSeconds(269), detail.Tracks[1].Duration);

        // "A1" 这类非数字编号退回介质内序号，缺失时长保持 null
        Assert.Equal(2u, detail.Tracks[2].Disc);
        Assert.Equal(1u, detail.Tracks[2].Track);
        Assert.Equal("Bonus", detail.Tracks[2].Title);
        Assert.Null(detail.Tracks[2].Duration);
    }

    [Fact]
    public void ParseReleaseDetail_UsesMediumOrderWhenPositionMissing()
    {
        const string json = """
        {
          "id": "rel-2",
          "title": "合辑",
          "media": [
            { "track": [ { "number": "3", "title": "Third" } ] },
            { "track": [ { "position": 1, "title": "First" } ] }
          ]
        }
        """;

        var detail = Assert.IsType<ReleaseDetail>(MusicBrainzSource.ParseReleaseDetail(json));

        Assert.Equal(2, detail.Tracks.Count);
        Assert.Equal(1u, detail.Tracks[0].Disc);
        Assert.Equal(3u, detail.Tracks[0].Track);
        Assert.Equal(2u, detail.Tracks[1].Disc);
        Assert.Equal(1u, detail.Tracks[1].Track);
    }

    [Fact]
    public void ParseReleaseDetail_ReturnsNullWithoutIdentity()
    {
        Assert.Null(MusicBrainzSource.ParseReleaseDetail("""{ "error": "Not Found" }"""));
        Assert.Null(MusicBrainzSource.ParseReleaseDetail("""{ "id": "rel-1" }"""));
        Assert.Null(MusicBrainzSource.ParseReleaseDetail("[]"));
    }
}
