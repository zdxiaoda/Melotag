namespace Melotag.Core.Models;

using System.Globalization;

/// <summary>标签分组键的唯一实现，避免健康扫描/音轨重排/专辑匹配/重复项各自拼接导致行为漂移。</summary>
public static class TagGroupKeys
{
    public static string AlbumDisc(TrackTags tags) => string.Join(
        '\u0001',
        tags.Album?.Trim().ToLowerInvariant() ?? "",
        tags.AlbumArtist?.Trim().ToLowerInvariant() ?? "",
        tags.Disc?.ToString(CultureInfo.InvariantCulture) ?? "");

    public static string TitleArtist(TrackTags tags) =>
        (tags.Title?.Trim().ToLowerInvariant() ?? "") + "\u0001" +
        (tags.Artist?.Trim().ToLowerInvariant() ?? "");
}
