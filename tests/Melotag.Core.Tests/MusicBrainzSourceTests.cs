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
}
