namespace Melotag.Core.Tests;

using Melotag.Core.Sources;

public class KugouSourceTests
{
    [Fact]
    public void BuildCoverUrl_UsesHttpsAndLargeSize()
    {
        var url = KugouSource.BuildCoverUrl(
            "http://imge.kugou.com/stdmusic/{size}/20230920/20230920142503632013.jpg");

        Assert.Equal(
            "https://imge.kugou.com/stdmusic/1200/20230920/20230920142503632013.jpg",
            url);
    }

    [Fact]
    public void BuildCoverUrl_KeepsHttpsAndTrims()
    {
        var url = KugouSource.BuildCoverUrl(
            " https://singerimg.kugou.com/uploadpic/softhead/{size}/2026/x.jpg ");

        Assert.Equal(
            "https://singerimg.kugou.com/uploadpic/softhead/1200/2026/x.jpg",
            url);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void BuildCoverUrl_ReturnsNullForBlank(string? image) =>
        Assert.Null(KugouSource.BuildCoverUrl(image));
}
