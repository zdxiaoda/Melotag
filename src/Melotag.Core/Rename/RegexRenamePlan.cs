namespace Melotag.Core.Rename;

using System.Text.RegularExpressions;
using Melotag.Core.Localization;
using Melotag.Core.Models;

/// <summary>正则模式：第 N 个捕获组映射到某个字段。用于"从文件名反写标签"。</summary>
public sealed class RegexRenamePlan
{
    private RegexRenamePlan(Regex pattern, IReadOnlyDictionary<int, FieldKey> groupMap)
    {
        Pattern = pattern;
        GroupMap = groupMap;
    }

    public Regex Pattern { get; }
    public IReadOnlyDictionary<int, FieldKey> GroupMap { get; }

    public static RegexRenamePlan Create(string pattern, IReadOnlyDictionary<int, FieldKey> groupMap)
    {
        if (string.IsNullOrWhiteSpace(pattern))
            throw new ArgumentException(CoreLocalizer.T("Rename.Regex.Empty"), nameof(pattern));
        if (groupMap.Count == 0)
            throw new ArgumentException(CoreLocalizer.T("Rename.Regex.NoGroups"), nameof(groupMap));
        if (groupMap.Keys.Any(k => k <= 0))
            throw new ArgumentException(CoreLocalizer.T("Rename.Regex.GroupStart"), nameof(groupMap));
        if (groupMap.Values.Distinct().Count() != groupMap.Count)
            throw new ArgumentException(CoreLocalizer.T("Rename.Regex.DuplicateField"), nameof(groupMap));

        var regex = new Regex(pattern, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
        var maxGroup = regex.GetGroupNumbers().DefaultIfEmpty(0).Max();
        if (groupMap.Keys.Any(k => k > maxGroup))
            throw new ArgumentException(CoreLocalizer.F("Rename.Regex.UnknownGroup", maxGroup), nameof(groupMap));

        return new RegexRenamePlan(regex, new Dictionary<int, FieldKey>(groupMap));
    }

    /// <summary>
    /// 返回实际匹配到的字段值（仅包含非空捕获组）；不匹配（含匹配超时）返回 null。
    /// 反写标签时必须只覆盖这里返回的字段，不能把未映射字段一并清空。
    /// </summary>
    public IReadOnlyDictionary<FieldKey, string>? MapFields(string input)
    {
        Match match;
        try
        {
            match = Pattern.Match(input);
        }
        catch (RegexMatchTimeoutException)
        {
            // 灾难性回溯：当作不匹配，不要拖垮批量反写
            return null;
        }

        if (!match.Success) return null;

        var result = new Dictionary<FieldKey, string>();
        foreach (var (group, field) in GroupMap)
        {
            // Create 已经保证 group 在范围内
            if (!match.Groups[group].Success) continue;
            var value = match.Groups[group].Value.Trim();
            if (value.Length == 0) continue;
            result[field] = value;
        }

        return result;
    }

    /// <summary>返回仅包含被映射字段的标签集合；不匹配（含匹配超时）返回 null。</summary>
    public TrackTags? Map(string input)
    {
        var fields = MapFields(input);
        if (fields is null) return null;

        var result = new TrackTags();
        foreach (var (field, value) in fields)
        {
            switch (field)
            {
                case FieldKey.Title: result.Title = value; break;
                case FieldKey.Artist: result.Artist = value; break;
                case FieldKey.Album: result.Album = value; break;
                case FieldKey.AlbumArtist: result.AlbumArtist = value; break;
                case FieldKey.Genre: result.Genre = value; break;
                case FieldKey.Comment: result.Comment = value; break;
                case FieldKey.Composer: result.Composer = value; break;
                case FieldKey.Lyricist: result.Lyricist = value; break;
                case FieldKey.Lyrics: result.Lyrics = value; break;
                case FieldKey.Year when uint.TryParse(value, out var year): result.Year = year; break;
                case FieldKey.Track when uint.TryParse(value, out var track): result.Track = track; break;
                case FieldKey.Disc when uint.TryParse(value, out var disc): result.Disc = disc; break;
            }
        }

        return result;
    }
}
