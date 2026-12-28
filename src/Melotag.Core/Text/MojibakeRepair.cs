namespace Melotag.Core.Text;

using System.Collections.Frozen;
using System.Text;
using Melotag.Core.Models;

/// <summary>
/// 标签乱码候选。TagLib# 只给出已解码的字符串，拿不到原始字节，
/// 因此只能「按被误读的编码重新编码，再按其它编码解码」列出所有可能的结果，
/// 由用户判断哪一个才是原文本。这里不做任何可信度判断。
/// </summary>
public static class MojibakeRepair
{
    /// <summary>一次重读的结果：<see cref="Actual"/> 是解码所用的编码。</summary>
    public sealed record Candidate(string Actual, string Repaired);

    /// <summary>某个字段的全部重读候选。</summary>
    public sealed record FieldRepair(FieldKey Field, string Original, IReadOnlyList<Candidate> Candidates);

    private const int Latin1 = 28591;
    private const int Windows1252 = 1252;
    private const int Gb18030 = 54936;
    private const int Big5 = 950;
    private const int ShiftJis = 932;
    private const int Utf8 = 65001;

    /// <summary>
    /// (被误读的编码, 真实编码)。只覆盖真实存在的误读方式：ID3v2.3/2.4 的 encoding=0（Latin-1）
    /// 或按 Windows-1252 读出的标签，真实字节可能是 UTF-8 / GBK / Big5 / Shift-JIS。
    /// </summary>
    private static readonly (int ReadAs, int Actual)[] Pairs =
    [
        (Latin1, Gb18030), (Latin1, Utf8), (Latin1, Big5), (Latin1, ShiftJis),
        (Windows1252, Gb18030), (Windows1252, Utf8), (Windows1252, Big5), (Windows1252, ShiftJis),
    ];

    private static readonly FrozenDictionary<int, Encoding> Encodings = CreateEncodings();
    private static readonly FrozenDictionary<int, string> EncodingNames = CreateEncodingNames();

    private static FrozenDictionary<int, Encoding> CreateEncodings()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return new Dictionary<int, Encoding>
        {
            [Latin1] = Encoding.GetEncoding(Latin1, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback),
            [Windows1252] = Encoding.GetEncoding(Windows1252, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback),
            [Gb18030] = Encoding.GetEncoding(Gb18030, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback),
            [Big5] = Encoding.GetEncoding(Big5, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback),
            [ShiftJis] = Encoding.GetEncoding(ShiftJis, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback),
            [Utf8] = new UTF8Encoding(false, true),
        }.ToFrozenDictionary();
    }

    private static FrozenDictionary<int, string> CreateEncodingNames() => new Dictionary<int, string>
    {
        [Latin1] = "ISO-8859-1",
        [Windows1252] = "Windows-1252",
        [Gb18030] = "GB18030",
        [Big5] = "Big5",
        [ShiftJis] = "Shift-JIS",
        [Utf8] = "UTF-8",
    }.ToFrozenDictionary();

    /// <summary>扫描参与修复的文本字段（数值字段与作词字段不参与）。</summary>
    private static readonly FieldKey[] TextFields =
    [
        FieldKey.Title, FieldKey.Artist, FieldKey.Album, FieldKey.AlbumArtist,
        FieldKey.Genre, FieldKey.Comment, FieldKey.Composer, FieldKey.Lyrics,
    ];

    /// <summary>列出整组标签里所有能重读出不同结果的字段；没有候选时返回空列表。</summary>
    public static IReadOnlyList<FieldRepair> Scan(TrackTags tags)
    {
        var result = new List<FieldRepair>();

        foreach (var field in TextFields)
        {
            var value = ValueOf(tags, field);
            var candidates = Candidates(value);
            if (candidates.Count > 0)
                result.Add(new FieldRepair(field, value!, candidates));
        }

        return result;
    }

    /// <summary>
    /// 列出把 <paramref name="value"/> 按各编码重读后的结果。
    /// 只做技术性过滤：重编码/解码失败、结果与原值相同、结果含 U+FFFD 的都不返回。
    /// </summary>
    public static IReadOnlyList<Candidate> Candidates(string? value)
    {
        if (string.IsNullOrEmpty(value)) return [];

        // 纯 ASCII 按任何编码重读都还是同一串，直接跳过，避免每字段做 8 次无意义往返。
        var allAscii = true;
        foreach (var ch in value)
        {
            if (ch > 0x7F) { allAscii = false; break; }
        }
        if (allAscii) return [];

        var result = new List<Candidate>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var (readAs, actual) in Pairs)
        {
            // 先做廉价的字符范围预检，避免 Latin1/Windows-1252 对中文等字符抛编码异常。
            if (readAs == Latin1 && !CanEncodeLatin1(value)) continue;
            if (readAs == Windows1252 && !CanEncodeWindows1252(value)) continue;
            if (!TryTranscode(value, readAs, actual, out var repaired)) continue;
            if (string.Equals(repaired, value, StringComparison.Ordinal)) continue;
            if (repaired.Contains('\uFFFD')) continue;
            if (!seen.Add(repaired)) continue;

            result.Add(new Candidate(EncodingNames[actual], repaired));
        }

        return result;
    }

    private static bool CanEncodeLatin1(string value)
    {
        foreach (var ch in value)
            if (ch > 0xFF) return false;
        return true;
    }

    private static bool CanEncodeWindows1252(string value)
    {
        foreach (var ch in value)
        {
            if (ch <= 0x7F || ch is >= (char)0xA0 and <= (char)0xFF) continue;
            if (ch is '€' or '‚' or 'ƒ' or '„' or '…' or '†' or '‡' or 'ˆ' or '‰' or
                'Š' or '‹' or 'Œ' or 'Ž' or '‘' or '’' or '“' or '”' or '•' or '–' or
                '—' or '˜' or '™' or 'š' or '›' or 'œ' or 'ž' or 'Ÿ')
                continue;
            return false;
        }
        return true;
    }

    private static bool TryTranscode(string value, int readAs, int actual, out string repaired)
    {
        repaired = "";

        try
        {
            repaired = Encodings[actual].GetString(Encodings[readAs].GetBytes(value));
            return true;
        }
        catch (ArgumentException)
        {
            // 严格编码/解码失败：原串含有该编码表示不了的字符，或字节序列在该编码下非法。
            return false;
        }
    }

    private static string? ValueOf(TrackTags tags, FieldKey field) => field switch
    {
        FieldKey.Title => tags.Title,
        FieldKey.Artist => tags.Artist,
        FieldKey.Album => tags.Album,
        FieldKey.AlbumArtist => tags.AlbumArtist,
        FieldKey.Genre => tags.Genre,
        FieldKey.Comment => tags.Comment,
        FieldKey.Composer => tags.Composer,
        FieldKey.Lyrics => tags.Lyrics,
        _ => null,
    };
}
