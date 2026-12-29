namespace Melotag.Core.Models;

using System.Globalization;
using System.Text;

/// <summary>标签分组键的唯一实现，避免健康扫描/音轨重排/专辑匹配/重复项各自拼接导致行为漂移。</summary>
public static class TagGroupKeys
{
    public static string AlbumDisc(TrackTags tags) => string.Join(
        '\u0001',
        Normalize(tags.Album),
        Normalize(tags.AlbumArtist),
        tags.Disc?.ToString(CultureInfo.InvariantCulture) ?? "");

    public static string TitleArtist(TrackTags tags) =>
        Normalize(tags.Title) + "\u0001" + Normalize(tags.Artist);

    private static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        try
        {
            return value.Normalize(NormalizationForm.FormC).Trim().ToLowerInvariant();
        }
        catch (ArgumentException)
        {
            return value.Trim().ToLowerInvariant();
        }
    }
}
