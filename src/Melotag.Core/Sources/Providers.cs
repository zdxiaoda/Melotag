namespace Melotag.Core.Sources;

using System.Text.Json;
using Melotag.Core.Localization;

/// <summary>MusicBrainz 官方 API（要求 UA 带联系方式，且 ≤1 req/s）。</summary>
public sealed class MusicBrainzSource : TagSourceBase
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static DateTime _lastRequest = DateTime.MinValue;

    private const string SourceKey = "musicbrainz";

    public override string Id => SourceKey;
    public override string DisplayName => "MusicBrainz";
    public override SourceCapability Capabilities => SourceCapability.Tags | SourceCapability.Cover;

    public override async Task<IReadOnlyList<TagCandidate>> SearchAsync(TagQuery query, int limit, SourceCapability capability, CancellationToken ct)
    {
        var term = query.SearchText(useFileName: false, useArtist: true, useAlbum: true);
        if (string.IsNullOrWhiteSpace(term)) return [];

        await ThrottleAsync(ct);
        // 歌曲匹配要用 recording 搜索：release 搜索返回的是专辑名，会把专辑名当成歌曲名写回标签。
        var json = await Http.GetStringAsync(BuildSearchUrl(term, limit), ct);
        return Parse(json, limit, query.Album);
    }

    /// <summary>
    /// 专辑搜索。recording 搜索刻意回避了 release（会把专辑名当成歌名写回标签），
    /// 专辑工作流需要按「艺术家 + 专辑名」找发行版，因此单独提供；与 recording 搜索共用 1 req/s 限速。
    /// </summary>
    public async Task<IReadOnlyList<ReleaseCandidate>> SearchReleasesAsync(string? artist, string? album, int limit, CancellationToken ct)
    {
        var term = BuildReleaseQuery(artist, album);
        if (string.IsNullOrWhiteSpace(term)) return [];

        await ThrottleAsync(ct);
        var json = await Http.GetStringAsync(BuildReleaseSearchUrl(term, limit), ct);
        return ParseReleases(json, limit);
    }

    /// <summary>发行版详情：专辑级字段 + 完整曲目表（每专辑一次请求）。</summary>
    public async Task<ReleaseDetail?> GetReleaseAsync(string releaseId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(releaseId)) return null;

        await ThrottleAsync(ct);
        var json = await Http.GetStringAsync(BuildReleaseUrl(releaseId), ct);
        return ParseReleaseDetail(json);
    }

    /// <summary>双引号会破坏 dismax 的短语解析，查询词里直接去掉并把空白压成单空格。</summary>
    internal static string BuildReleaseQuery(string? artist, string? album) =>
        string.Join(' ', new[] { album, artist }
            .Where(part => !string.IsNullOrWhiteSpace(part))
            .SelectMany(part => part!.Replace('"', ' ').Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)));

    internal static string BuildReleaseSearchUrl(string term, int limit) =>
        $"https://musicbrainz.org/ws/2/release?query={Uri.EscapeDataString(term)}" +
        $"&fmt=json&dismax=true&limit={Math.Clamp(limit, 1, 25)}";

    internal static string BuildReleaseUrl(string releaseId) =>
        $"https://musicbrainz.org/ws/2/release/{Uri.EscapeDataString(releaseId)}" +
        "?inc=recordings+media+artist-credits&fmt=json";

    internal static IReadOnlyList<ReleaseCandidate> ParseReleases(string json, int limit)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Object ||
            !doc.RootElement.TryGetProperty("releases", out var releases) ||
            releases.ValueKind != JsonValueKind.Array) return [];

        var results = new List<ReleaseCandidate>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var release in releases.EnumerateArray())
        {
            if (release.ValueKind != JsonValueKind.Object) continue;
            if (results.Count >= Math.Max(1, limit)) break;

            var id = JsonFields.String(release, "id");
            var title = JsonFields.String(release, "title");
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(title)) continue;
            if (!seen.Add(id)) continue;

            results.Add(new ReleaseCandidate(
                Id: id,
                Title: title,
                Artist: ReadArtistCredit(release),
                Year: ReadYear(release),
                TrackCount: JsonFields.Int32(release, "track-count"),
                Country: JsonFields.String(release, "country"),
                Format: ReadFormat(release)));
        }

        return results;
    }

    internal static ReleaseDetail? ParseReleaseDetail(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) return null;

        var id = JsonFields.String(root, "id");
        var title = JsonFields.String(root, "title");
        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(title)) return null;

        var tracks = new List<ReleaseTrack>();
        if (root.TryGetProperty("media", out var media) && media.ValueKind == JsonValueKind.Array)
        {
            var discIndex = 0u;
            foreach (var medium in media.EnumerateArray())
            {
                if (medium.ValueKind != JsonValueKind.Object) continue;
                discIndex++;
                var position = JsonFields.UInt32(medium, "position");
                ReadMediumTracks(medium, position is > 0 ? position.Value : discIndex, tracks);
            }
        }

        return new ReleaseDetail(
            Id: id,
            Title: title,
            Tracks: tracks,
            Artist: ReadArtistCredit(root),
            Year: ReadYear(root),
            Country: JsonFields.String(root, "country"),
            Format: ReadFormat(root),
            CoverUrl: $"https://coverartarchive.org/release/{id}/front");
    }

    /// <summary>发行版详情用 <c>tracks</c>，部分响应仍带 recording 搜索里的 <c>track</c>。</summary>
    private static void ReadMediumTracks(JsonElement medium, uint disc, List<ReleaseTrack> target)
    {
        var tracks = medium.TryGetProperty("tracks", out var named) && named.ValueKind == JsonValueKind.Array
            ? named
            : medium.TryGetProperty("track", out var legacy) && legacy.ValueKind == JsonValueKind.Array
                ? legacy
                : default;

        if (tracks.ValueKind != JsonValueKind.Array) return;

        var index = 0u;
        foreach (var track in tracks.EnumerateArray())
        {
            if (track.ValueKind != JsonValueKind.Object) continue;
            index++;

            var recording = track.TryGetProperty("recording", out var nested) && nested.ValueKind == JsonValueKind.Object
                ? nested
                : default;

            var trackTitle = JsonFields.String(track, "title");
            if (string.IsNullOrWhiteSpace(trackTitle) && recording.ValueKind == JsonValueKind.Object)
                trackTitle = JsonFields.String(recording, "title");
            if (string.IsNullOrWhiteSpace(trackTitle)) continue;

            // position 缺失时退回 number 文本（"A1" 这类非数字编号再退回介质内序号）
            var number = JsonFields.UInt32(track, "position");
            if (number is null or 0)
            {
                number = uint.TryParse(JsonFields.String(track, "number"), out var parsed) && parsed > 0
                    ? parsed
                    : null;
                number ??= index;
            }

            var length = JsonFields.Int64(track, "length")
                ?? (recording.ValueKind == JsonValueKind.Object ? JsonFields.Int64(recording, "length") : null);

            target.Add(new ReleaseTrack(
                Disc: disc,
                Track: number.Value,
                Title: trackTitle,
                Duration: length is > 0 ? TimeSpan.FromMilliseconds(length.Value) : null));
        }
    }

    private static string? ReadFormat(JsonElement release)
    {
        if (!release.TryGetProperty("media", out var media) || media.ValueKind != JsonValueKind.Array) return null;

        foreach (var medium in media.EnumerateArray())
        {
            if (medium.ValueKind != JsonValueKind.Object) continue;
            if (JsonFields.String(medium, "format") is { Length: > 0 } format) return format;
        }

        return null;
    }

    /// <summary>
    /// dismax=true 让服务端按普通搜索转义 Lucene 特殊字符（标题里的 <c>:</c>、<c>/</c> 等不会
    /// 被当成字段查询），这是官方文档推荐的宽松搜索方式。
    /// </summary>
    internal static string BuildSearchUrl(string term, int limit) =>
        $"https://musicbrainz.org/ws/2/recording?query={Uri.EscapeDataString(term)}" +
        $"&fmt=json&dismax=true&limit={Math.Clamp(limit, 1, 25)}";

    /// <summary>
    /// 解析 recording 搜索结果。每个录音会带若干 release，优先取与当前专辑同名的版本，
    /// 其次优先官方发行，再用第一个；封面与年份取自选中的 release。
    /// </summary>
    internal static IReadOnlyList<TagCandidate> Parse(string json, int limit, string? preferredAlbum = null)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Object ||
            !doc.RootElement.TryGetProperty("recordings", out var recordings) ||
            recordings.ValueKind != JsonValueKind.Array) return [];

        var results = new List<TagCandidate>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var recording in recordings.EnumerateArray())
        {
            if (recording.ValueKind != JsonValueKind.Object) continue;
            if (results.Count >= Math.Max(1, limit)) break;

            var id = JsonFields.String(recording, "id");
            var title = JsonFields.String(recording, "title");
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(title)) continue;
            if (!seen.Add(id)) continue;

            var artist = ReadArtistCredit(recording);
            var release = SelectRelease(recording, preferredAlbum);

            string? album = null;
            uint? year = null;
            uint? track = null;
            uint? disc = null;
            string? coverUrl = null;
            string? releaseId = null;
            string? type = null;
            int? trackCount = null;

            if (release is { } chosen)
            {
                album = JsonFields.String(chosen, "title");
                year = ReadYear(chosen);
                releaseId = JsonFields.String(chosen, "id");
                // 取原图；front-500 只是 500px 缩略图，会让「保留原图」保存到 500×500。
                coverUrl = string.IsNullOrWhiteSpace(releaseId)
                    ? null
                    : $"https://coverartarchive.org/release/{releaseId}/front";
                trackCount = JsonFields.Int32(chosen, "track-count");
                type = chosen.TryGetProperty("release-group", out var group) &&
                       group.ValueKind == JsonValueKind.Object
                    ? JsonFields.String(group, "primary-type")
                    : null;
                (track, disc) = ReadTrack(chosen, id, title);
            }

            var detail = string.Join(" · ", new[]
            {
                type,
                trackCount is > 0 ? $"{trackCount} tracks" : null,
            }.Where(value => !string.IsNullOrWhiteSpace(value)));

            results.Add(new TagCandidate(
                SourceId: SourceKey,
                Title: title,
                Artist: string.IsNullOrWhiteSpace(artist) ? null : artist,
                Album: album,
                Year: year,
                Track: track,
                Disc: disc,
                // 发行类型不是流派；宁可不填，也不要往 Genre 标签写 "Album"/"Single"。
                CoverUrl: coverUrl,
                ReleaseId: releaseId,
                Detail: detail.Length == 0 ? null : detail));
        }

        return results;
    }

    /// <summary>artist-credit 的显示名优先取 credit.name，旧响应可能只带 artist.name。</summary>
    private static string? ReadArtistCredit(JsonElement recording)
    {
        if (!recording.TryGetProperty("artist-credit", out var credits) ||
            credits.ValueKind != JsonValueKind.Array)
            return null;

        var names = new List<string>();
        foreach (var credit in credits.EnumerateArray())
        {
            if (credit.ValueKind != JsonValueKind.Object) continue;

            var name = JsonFields.String(credit, "name");
            if (string.IsNullOrWhiteSpace(name) &&
                credit.TryGetProperty("artist", out var artist) &&
                artist.ValueKind == JsonValueKind.Object)
                name = JsonFields.String(artist, "name");

            if (!string.IsNullOrWhiteSpace(name)) names.Add(name.Trim());
        }

        return names.Count == 0 ? null : string.Join(" & ", names);
    }

    private static JsonElement? SelectRelease(JsonElement recording, string? preferredAlbum)
    {
        if (!recording.TryGetProperty("releases", out var releases) ||
            releases.ValueKind != JsonValueKind.Array)
            return null;

        JsonElement? first = null;
        JsonElement? official = null;
        var wanted = preferredAlbum?.Trim();

        foreach (var release in releases.EnumerateArray())
        {
            if (release.ValueKind != JsonValueKind.Object) continue;

            first ??= release;

            if (!string.IsNullOrWhiteSpace(wanted) &&
                string.Equals(JsonFields.String(release, "title")?.Trim(), wanted,
                    StringComparison.OrdinalIgnoreCase))
                return release;

            if (official is null &&
                string.Equals(JsonFields.String(release, "status"), "Official",
                    StringComparison.OrdinalIgnoreCase))
                official = release;
        }

        return official ?? first;
    }

    private static uint? ReadYear(JsonElement release) =>
        JsonFields.String(release, "date") is { Length: >= 4 } date && uint.TryParse(date[..4], out var year)
            ? year
            : null;

    private static (uint? Track, uint? Disc) ReadTrack(JsonElement release, string? recordingId, string? recordingTitle)
    {
        if (!release.TryGetProperty("media", out var media) || media.ValueKind != JsonValueKind.Array)
            return (null, null);

        uint? firstDisc = null;
        foreach (var medium in media.EnumerateArray())
        {
            if (medium.ValueKind != JsonValueKind.Object) continue;

            uint? disc = medium.TryGetProperty("position", out var position) &&
                         position.ValueKind == JsonValueKind.Number &&
                         position.TryGetUInt32(out var discNumber) && discNumber > 0
                ? discNumber
                : null;
            firstDisc ??= disc;

            if (!TryGetTrackArray(medium, out var tracks)) continue;

            foreach (var track in tracks.EnumerateArray())
            {
                if (track.ValueKind != JsonValueKind.Object) continue;

                if (!TrackMatchesRecording(track, recordingId, recordingTitle)) continue;
                if (JsonFields.String(track, "number") is { } number &&
                    uint.TryParse(number, out var trackNumber) && trackNumber > 0)
                    return (trackNumber, disc);
            }
        }

        // 找不到对应曲目时不要退回第一首，否则会把别的曲目编号写进标签。
        return (null, firstDisc);
    }

    private static bool TryGetTrackArray(JsonElement medium, out JsonElement tracks)
    {
        if (medium.TryGetProperty("track", out tracks) && tracks.ValueKind == JsonValueKind.Array)
            return true;
        if (medium.TryGetProperty("tracks", out tracks) && tracks.ValueKind == JsonValueKind.Array)
            return true;
        tracks = default;
        return false;
    }

    private static bool TrackMatchesRecording(JsonElement track, string? recordingId, string? recordingTitle)
    {
        if (!string.IsNullOrWhiteSpace(recordingId) &&
            track.TryGetProperty("recording", out var recording) &&
            recording.ValueKind == JsonValueKind.Object &&
            string.Equals(JsonFields.String(recording, "id"), recordingId, StringComparison.OrdinalIgnoreCase))
            return true;

        if (!string.IsNullOrWhiteSpace(recordingTitle) &&
            track.TryGetProperty("recording", out recording) &&
            recording.ValueKind == JsonValueKind.Object &&
            string.Equals(JsonFields.String(recording, "title"), recordingTitle, StringComparison.OrdinalIgnoreCase))
            return true;

        return !string.IsNullOrWhiteSpace(recordingTitle) &&
               string.Equals(JsonFields.String(track, "title"), recordingTitle, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task ThrottleAsync(CancellationToken ct)
    {
        await Gate.WaitAsync(ct);
        try
        {
            var elapsed = DateTime.UtcNow - _lastRequest;
            if (elapsed < TimeSpan.FromMilliseconds(1100))
                await Task.Delay(TimeSpan.FromMilliseconds(1100) - elapsed, ct);
            _lastRequest = DateTime.UtcNow;
        }
        finally
        {
            Gate.Release();
        }
    }
}

/// <summary>Cover Art Archive：按 release id 取正面封面。</summary>
public sealed class CoverArtArchiveSource : TagSourceBase
{
    public override string Id => "coverart";
    public override string DisplayName => "Cover Art Archive";
    public override SourceCapability Capabilities => SourceCapability.Cover;

    public override Task<byte[]?> DownloadCoverAsync(string coverUrl, CancellationToken ct) =>
        Http.TryGetBytesAsync(coverUrl, ct);
}

/// <summary>iTunes Search API（无需 key，按国家取值）。</summary>
public sealed class ITunesSource : TagSourceBase
{
    private readonly Func<string?> _country;

    public ITunesSource(Func<string?> country) => _country = country;

    public override string Id => "itunes";
    public override string DisplayName => "iTunes";
    public override SourceCapability Capabilities => SourceCapability.Tags | SourceCapability.Cover;

    public override async Task<IReadOnlyList<TagCandidate>> SearchAsync(TagQuery query, int limit, SourceCapability capability, CancellationToken ct)
    {
        var term = query.SearchText(useFileName: false, useArtist: true, useAlbum: false);
        if (string.IsNullOrWhiteSpace(term)) return [];

        var configured = _country();
        var country = string.IsNullOrWhiteSpace(configured) ? "US" : configured;
        var list = await SearchCountryAsync(term, limit, country, ct);
        if (list.Count == 0 && !country.Equals("US", StringComparison.OrdinalIgnoreCase))
            list = await SearchCountryAsync(term, limit, "US", ct);

        return list;
    }

    private async Task<List<TagCandidate>> SearchCountryAsync(string term, int limit, string country, CancellationToken ct)
    {
        var url = $"https://itunes.apple.com/search?term={Uri.EscapeDataString(term)}&entity=song&limit={Math.Clamp(limit, 1, 50)}&country={Uri.EscapeDataString(country)}";
        var json = await Http.GetStringAsync(url, ct);

        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Object ||
            !doc.RootElement.TryGetProperty("results", out var results) ||
            results.ValueKind != JsonValueKind.Array) return [];

        var list = new List<TagCandidate>();
        foreach (var item in results.EnumerateArray())
        {
            uint? year = null;
            if (JsonFields.String(item, "releaseDate") is { Length: >= 4 } d && uint.TryParse(d[..4], out var y)) year = y;

            var artwork = JsonFields.String(item, "artworkUrl100");
            var cover = artwork?.Replace("100x100bb", "1200x1200bb");

            list.Add(new TagCandidate(
                SourceId: Id,
                Title: JsonFields.String(item, "trackName") ?? "",
                Artist: JsonFields.String(item, "artistName"),
                Album: JsonFields.String(item, "collectionName"),
                Year: year,
                Track: JsonFields.UInt32(item, "trackNumber"),
                Disc: JsonFields.UInt32(item, "discNumber"),
                Genre: JsonFields.String(item, "primaryGenreName"),
                CoverUrl: cover,
                Detail: JsonFields.Int64(item, "trackTimeMillis") is { } ms
                    ? TimeSpan.FromMilliseconds(ms).ToString(@"m\:ss")
                    : null));
        }

        return list;
    }
}

/// <summary>Last.fm：需要用户自备 API key，未配置时返回空。</summary>
public sealed class LastFmSource : TagSourceBase
{
    private readonly Func<string?> _apiKey;

    public LastFmSource(Func<string?> apiKey) => _apiKey = apiKey;

    public override string Id => "lastfm";
    public override string DisplayName => "Last.fm";
    public override SourceCapability Capabilities => SourceCapability.Tags | SourceCapability.Cover;

    /// <summary>没有配置 API key 时不参与搜索，也不产生“请填写 key”之类的提示。</summary>
    public override bool IsConfigured => !string.IsNullOrWhiteSpace(_apiKey());

    public override async Task<IReadOnlyList<TagCandidate>> SearchAsync(TagQuery query, int limit, SourceCapability capability, CancellationToken ct)
    {
        var key = _apiKey();
        if (string.IsNullOrWhiteSpace(key)) return [];

        var track = string.IsNullOrWhiteSpace(query.Title) ? query.FileName : query.Title;
        if (string.IsNullOrWhiteSpace(track)) return [];

        var url = "https://ws.audioscrobbler.com/2.0/" +
                  $"?method=track.search&track={Uri.EscapeDataString(track!)}" +
                  (string.IsNullOrWhiteSpace(query.Artist) ? "" : $"&artist={Uri.EscapeDataString(query.Artist!)}") +
                  $"&api_key={Uri.EscapeDataString(key!)}&format=json&limit={Math.Clamp(limit, 1, 30)}";

        var json = await Http.GetStringAsync(url, ct);
        using var doc = JsonDocument.Parse(json);

        // Last.fm 出错时（key 无效、限流等）返回 error/message，而不是 results。
        if (doc.RootElement.ValueKind == JsonValueKind.Object &&
            doc.RootElement.TryGetProperty("error", out _))
        {
            var message = JsonFields.String(doc.RootElement, "message");
            LastError = string.IsNullOrWhiteSpace(message)
                ? CoreLocalizer.T("Lastfm.ServiceError")
                : CoreLocalizer.F("Lastfm.ServiceErrorWithMessage", message);
            return [];
        }

        if (doc.RootElement.ValueKind != JsonValueKind.Object ||
            !doc.RootElement.TryGetProperty("results", out var results) ||
            results.ValueKind != JsonValueKind.Object ||
            !results.TryGetProperty("trackmatches", out var matches) ||
            matches.ValueKind != JsonValueKind.Object ||
            !matches.TryGetProperty("track", out var tracks) ||
            tracks.ValueKind != JsonValueKind.Array)
            return [];

        var list = new List<TagCandidate>();
        foreach (var t in tracks.EnumerateArray())
        {
            var artist = JsonFields.String(t, "artist");
            var title = JsonFields.String(t, "name") ?? "";

            string? cover = null;
            if (t.ValueKind == JsonValueKind.Object
                && t.TryGetProperty("image", out var images)
                && images.ValueKind == JsonValueKind.Array)
            {
                foreach (var img in images.EnumerateArray())
                {
                    if (JsonFields.String(img, "size") == "extralarge")
                        cover = JsonFields.String(img, "#text");
                }
            }

            list.Add(new TagCandidate(Id, title, artist, CoverUrl: cover));
        }

        return list;
    }
}

/// <summary>LRCLIB：公开歌词 API，返回原文/同步歌词，无需 key。</summary>
public sealed class LrclibSource : TagSourceBase
{
    public override string Id => "lrclib";
    public override string DisplayName => "LRCLIB";
    public override SourceCapability Capabilities => SourceCapability.Lyrics;

    public override async Task<IReadOnlyList<TagCandidate>> SearchAsync(TagQuery query, int limit, SourceCapability capability, CancellationToken ct)
    {
        var title = string.IsNullOrWhiteSpace(query.Title) ? query.FileName : query.Title;
        if (string.IsNullOrWhiteSpace(title)) return [];

        var url = "https://lrclib.net/api/search" +
                  $"?track_name={Uri.EscapeDataString(title!)}" +
                  (string.IsNullOrWhiteSpace(query.Artist) ? "" : $"&artist_name={Uri.EscapeDataString(query.Artist!)}") +
                  (string.IsNullOrWhiteSpace(query.Album) ? "" : $"&album_name={Uri.EscapeDataString(query.Album!)}");

        var json = await Http.GetStringAsync(url, ct);
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return [];

        var list = new List<TagCandidate>();
        foreach (var item in doc.RootElement.EnumerateArray().Take(Math.Max(1, limit)))
        {
            var synced = JsonFields.String(item, "syncedLyrics");
            var plain = JsonFields.String(item, "plainLyrics");
            var lyrics = string.IsNullOrWhiteSpace(synced) ? plain : synced;

            list.Add(new TagCandidate(
                SourceId: Id,
                Title: JsonFields.String(item, "trackName") ?? "",
                Artist: JsonFields.String(item, "artistName"),
                Album: JsonFields.String(item, "albumName"),
                LyricsText: lyrics,
                Detail: string.IsNullOrWhiteSpace(synced) ? CoreLocalizer.T("Lyrics.PlainText") : CoreLocalizer.T("Lyrics.Synced")));
        }

        return list;
    }
}

/// <summary>
/// 在线接口的宽松读取：字段缺失或类型不符时返回 null，避免 GetString()/GetInt32()
/// 因为一次结构变化把整源拖成异常。
/// </summary>
file static class JsonFields
{
    public static string? String(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(property, out var value)
        && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    public static int? Int32(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(property, out var value)
        && value.ValueKind == JsonValueKind.Number
        && value.TryGetInt32(out var number)
            ? number
            : null;

    public static long? Int64(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(property, out var value)
        && value.ValueKind == JsonValueKind.Number
        && value.TryGetInt64(out var number)
            ? number
            : null;

    /// <summary>读取非负整数；负数或缺失返回 null（负数直接转 uint 会得到天文数字）。</summary>
    public static uint? UInt32(JsonElement element, string property) =>
        Int32(element, property) is { } number && number >= 0 ? (uint)number : null;
}
