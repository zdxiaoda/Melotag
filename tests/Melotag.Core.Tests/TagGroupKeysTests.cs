namespace Melotag.Core.Tests;

using Melotag.Core.Models;

public class TagGroupKeysTests
{
    [Fact]
    public void TitleArtist_TreatsCanonicallyEquivalentUnicodeAsSameGroup()
    {
        var nfc = new TrackTags { Title = "Café が", Artist = "Ångström" };
        var nfd = new TrackTags { Title = "Cafe\u0301 か\u3099", Artist = "A\u030Angstro\u0308m" };

        Assert.Equal(TagGroupKeys.TitleArtist(nfc), TagGroupKeys.TitleArtist(nfd));
    }

    [Fact]
    public void AlbumDisc_TreatsCanonicallyEquivalentUnicodeAsSameGroup()
    {
        var nfc = new TrackTags { Album = "Café", AlbumArtist = "Ångström", Disc = 2 };
        var nfd = new TrackTags { Album = "Cafe\u0301", AlbumArtist = "A\u030Angstro\u0308m", Disc = 2 };

        Assert.Equal(TagGroupKeys.AlbumDisc(nfc), TagGroupKeys.AlbumDisc(nfd));
    }
}
